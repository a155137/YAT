using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.Ingestion;

// Executes a planned column-oriented paste. When an IAtomicWorksheetPasteExecutor is provided (all production
// persistent sessions), validation, raw block write, catalog update, replaced storage retirement, column metadata
// persistence, and worksheet metadata updates run in one atomic storage transaction. The non-atomic repository
// fallback is retained only for legacy in-memory/test compositions without an atomic executor.
public sealed class PasteExecutionService
{
    private readonly IWorksheetRepository _worksheets;
    private readonly IWorksheetColumnRepository _columns;
    private readonly IWorksheetRawDataStore _rawDataStore;
    private readonly IAtomicWorksheetPasteExecutor? _atomicPasteExecutor;

    public PasteExecutionService(
        IWorksheetRepository worksheets,
        IWorksheetColumnRepository columns,
        IWorksheetRawDataStore rawDataStore,
        IAtomicWorksheetPasteExecutor? atomicPasteExecutor = null)
    {
        _worksheets = worksheets;
        _columns = columns;
        _rawDataStore = rawDataStore;
        _atomicPasteExecutor = atomicPasteExecutor;
    }

    public async Task<PasteExecutionResult> ExecuteAsync(
        WorksheetPastePlan plan,
        ParsedTabularData data,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(data);

        // Phase A: prepare. No persistence side effects until the whole paste has been prepared.
        EnsurePlanDescribesData(plan, data);
        cancellationToken.ThrowIfCancellationRequested();

        if (_atomicPasteExecutor is not null)
        {
            PreparedColumn[]? preparedInTransaction = null;
            var writtenRowCount = await _atomicPasteExecutor.ExecuteBlockAsync(
                plan.WorksheetId,
                existingColumns =>
                {
                    var prepared = PrepareColumns(plan, existingColumns);
                    var rawColumns = new RawDataColumn[plan.ColumnCount];
                    for (var i = 0; i < plan.ColumnCount; i++)
                    {
                        rawColumns[i] = ConvertColumn(prepared[i].Column, plan.Columns[i], data);
                    }

                    var block = new RawDataBlock(rawColumns);
                    preparedInTransaction = prepared;
                    return (BuildMutation(existingColumns, prepared), block);
                },
                cancellationToken);

            return BuildResult(plan, writtenRowCount, preparedInTransaction!);
        }

        var (preparedColumns, _) = await PrepareColumnsAsync(plan, cancellationToken);
        var legacyRawColumns = new RawDataColumn[plan.ColumnCount];
        for (var i = 0; i < plan.ColumnCount; i++)
        {
            legacyRawColumns[i] = ConvertColumn(preparedColumns[i].Column, plan.Columns[i], data);
        }

        var legacyBlock = new RawDataBlock(legacyRawColumns);
        cancellationToken.ThrowIfCancellationRequested();

        // Phase B: persist (legacy non-atomic fallback for test/in-memory compositions).
        await _rawDataStore.WriteColumnsAsync(plan.WorksheetId, legacyBlock, cancellationToken);
        await PersistMetadataAsync(preparedColumns);

        // Phase C: metadata-only result.
        return BuildResult(plan, legacyBlock.RowCount, preparedColumns);
    }

    // Streaming paste execution directly from tabular text without materializing ParsedTabularData or RawDataBlock.
    //
    // Plan/text pairing contract: plan and text must come from the same PlanFromText call. Phase A verifies header
    // alignment and column metadata; Phase B verifies cell counts per row, numeric parseability for Numeric columns,
    // and exact DataRowCount at end-of-stream inside the atomic paste transaction (so any mismatch rolls back). Header
    // and row-count checks do not establish full content identity between distinct texts with identical structure and
    // types; the caller is responsible for passing the same text that was planned.
    public async Task<PasteExecutionResult> ExecuteFromTextAsync(
        WorksheetPastePlan plan,
        string text,
        CancellationToken cancellationToken = default) =>
        (await ExecuteFromTextWithColumnsAsync(plan, text, cancellationToken)).Result;

    // Same streaming paste execution, also returning the committed worksheet column list ordered by (Index, Id)
    // so callers do not need a separate post-commit metadata query that could fail after commit.
    public async Task<(PasteExecutionResult Result, IReadOnlyList<WorksheetColumn> WorksheetColumns)> ExecuteFromTextWithColumnsAsync(
        WorksheetPastePlan plan,
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(text);

        // Phase A: prepare. No persistence side effects until headers, plan, worksheet and column state are verified.
        EnsurePlanDescribesTextHeader(plan, text);
        cancellationToken.ThrowIfCancellationRequested();

        if (_atomicPasteExecutor is not null)
        {
            PreparedColumn[]? preparedInTransaction = null;
            IReadOnlyList<WorksheetColumn>? finalColumnsInTransaction = null;
            await _atomicPasteExecutor.ExecuteStreamingAsync(
                plan.WorksheetId,
                existingColumns =>
                {
                    var prepared = PrepareColumns(plan, existingColumns);
                    preparedInTransaction = prepared;
                    finalColumnsInTransaction = BuildFinalWorksheetColumns(plan, existingColumns, prepared);
                    return BuildMutation(existingColumns, prepared);
                },
                writer => StreamRows(plan, text, writer),
                cancellationToken);

            return (BuildResult(plan, plan.DataRowCount, preparedInTransaction!), finalColumnsInTransaction!);
        }

        var (preparedColumns, existingForLegacy) = await PrepareColumnsAsync(plan, cancellationToken);
        var schema = preparedColumns
            .Select(prepared => new RawColumnSchema(prepared.Column.Id, prepared.Column.DataType))
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();

        // Phase B: persist via row-major streaming (legacy non-atomic fallback for test/in-memory compositions).
        await _rawDataStore.WriteColumnsAsync(
            plan.WorksheetId,
            schema,
            writer => StreamRows(plan, text, writer),
            cancellationToken);

        await PersistMetadataAsync(preparedColumns);

        // Phase C: metadata-only result.
        return (
            BuildResult(plan, plan.DataRowCount, preparedColumns),
            BuildFinalWorksheetColumns(plan, existingForLegacy, preparedColumns));
    }

    private async Task<(PreparedColumn[] Prepared, IReadOnlyList<WorksheetColumn> Existing)> PrepareColumnsAsync(
        WorksheetPastePlan plan,
        CancellationToken cancellationToken)
    {
        var worksheet = await _worksheets.GetByIdAsync(plan.WorksheetId, cancellationToken);
        if (worksheet is null)
        {
            throw new EntityNotFoundException(nameof(Worksheet), plan.WorksheetId);
        }

        var existingColumns = await _columns.GetByWorksheetIdAsync(plan.WorksheetId, cancellationToken);
        return (PrepareColumns(plan, existingColumns), existingColumns);
    }

    private static PreparedColumn[] PrepareColumns(WorksheetPastePlan plan, IReadOnlyList<WorksheetColumn> existingColumns)
    {
        var replacedColumns = FindReplacedColumns(plan, existingColumns);
        EnsurePlanIsCurrent(plan, existingColumns);

        var preparedColumns = new PreparedColumn[plan.ColumnCount];
        for (var i = 0; i < plan.ColumnCount; i++)
        {
            var planned = plan.Columns[i];
            var replaced = replacedColumns.GetValueOrDefault(planned.TargetColumnIndex);

            // New instances only: repositories may hand out their stored objects, so loaded columns are never mutated.
            var column = new WorksheetColumn
            {
                Id = replaced?.Id ?? Guid.NewGuid(),
                WorksheetId = plan.WorksheetId,
                Index = planned.TargetColumnIndex,
                Name = planned.FinalHeader,
                DataType = planned.DataType,
                SemanticType = null,
                Unit = null
            };

            preparedColumns[i] = new PreparedColumn(column, IsNew: replaced is null);
        }

        return preparedColumns;
    }

    private static AtomicWorksheetPasteMutation BuildMutation(
        IReadOnlyList<WorksheetColumn> existingColumns,
        PreparedColumn[] preparedColumns)
    {
        var added = new List<WorksheetColumn>();
        var updated = new List<WorksheetColumn>();
        var rawSchema = new RawColumnSchema[preparedColumns.Length];
        for (var i = 0; i < preparedColumns.Length; i++)
        {
            var prepared = preparedColumns[i];
            rawSchema[i] = new RawColumnSchema(prepared.Column.Id, prepared.Column.DataType);
            if (prepared.IsNew)
            {
                added.Add(prepared.Column);
            }
            else
            {
                updated.Add(prepared.Column);
            }
        }

        return new AtomicWorksheetPasteMutation(
            added,
            updated,
            rawSchema,
            existingColumns.Count + added.Count);
    }

    private Task PersistMetadataAsync(PreparedColumn[] preparedColumns)
    {
        var added = new List<WorksheetColumn>();
        var updated = new List<WorksheetColumn>();
        foreach (var prepared in preparedColumns)
        {
            if (prepared.IsNew)
            {
                added.Add(prepared.Column);
            }
            else
            {
                updated.Add(prepared.Column);
            }
        }

        return _columns.SaveBatchAsync(added, updated, CancellationToken.None);
    }

    private static IReadOnlyList<WorksheetColumn> BuildFinalWorksheetColumns(
        WorksheetPastePlan plan,
        IReadOnlyList<WorksheetColumn> existingColumns,
        PreparedColumn[] preparedColumns)
    {
        var lastTargetIndex = plan.StartColumnIndex + plan.ColumnCount - 1;
        var finalColumns = existingColumns
            .Where(column => column.Index < plan.StartColumnIndex || column.Index > lastTargetIndex)
            .Concat(preparedColumns.Select(prepared => prepared.Column))
            .OrderBy(column => column.Index)
            .ThenBy(column => column.Id)
            .ToArray();
        return Array.AsReadOnly(finalColumns);
    }

    private static PasteExecutionResult BuildResult(
        WorksheetPastePlan plan,
        int rowCount,
        PreparedColumn[] preparedColumns)
    {
        var pastedColumns = preparedColumns
            .Select(prepared => new PastedColumn(
                prepared.Column.Id,
                prepared.Column.Index,
                prepared.Column.Name,
                prepared.Column.DataType,
                prepared.IsNew))
            .ToArray();

        return new PasteExecutionResult(
            plan.WorksheetId,
            plan.StartColumnIndex,
            rowCount,
            Array.AsReadOnly(pastedColumns));
    }

    // A plan and its data are produced together by the caller; a mismatch is a programming error.
    private static void EnsurePlanDescribesData(WorksheetPastePlan plan, ParsedTabularData data)
    {
        if (plan.ColumnCount != data.Headers.Count || plan.Columns.Count != data.Headers.Count)
        {
            throw new ArgumentException(
                $"The paste plan describes {plan.Columns.Count} columns, but the data has {data.Headers.Count}.", nameof(data));
        }

        if (plan.DataRowCount != data.Rows.Count)
        {
            throw new ArgumentException(
                $"The paste plan describes {plan.DataRowCount} data rows, but the data has {data.Rows.Count}.", nameof(data));
        }

        EnsurePlanHeadersMatch(plan, data.Headers, nameof(data));
    }

    private static void EnsurePlanDescribesTextHeader(WorksheetPastePlan plan, string text)
    {
        var headers = TabularTextScanner.ReadHeaderLine(text);
        EnsurePlanHeadersMatch(plan, headers, nameof(text));
    }

    private static void EnsurePlanHeadersMatch(WorksheetPastePlan plan, IReadOnlyList<string> headers, string dataParamName)
    {
        if (plan.ColumnCount != headers.Count || plan.Columns.Count != headers.Count)
        {
            throw new ArgumentException(
                $"The paste plan describes {plan.Columns.Count} columns, but the data has {headers.Count}.", dataParamName);
        }

        for (var i = 0; i < plan.Columns.Count; i++)
        {
            var planned = plan.Columns[i];
            if (planned.SourceColumnIndex != i
                || planned.TargetColumnIndex != (long)plan.StartColumnIndex + i
                || !string.Equals(planned.OriginalHeader, headers[i], StringComparison.Ordinal))
            {
                throw new ArgumentException($"Planned column {i} does not match the data.", nameof(plan));
            }

            if (planned.DataType is not (WorksheetDataType.Numeric or WorksheetDataType.String))
            {
                throw new ArgumentException($"Planned column {i} has unsupported data type {planned.DataType}.", nameof(plan));
            }
        }
    }

    private static void StreamRows(WorksheetPastePlan plan, string text, IRawDataRowWriter writer)
    {
        var columns = plan.Columns;
        var columnCount = columns.Count;
        var lines = new TabularTextScanner.TsvLineEnumerator(text.AsSpan());
        if (!lines.MoveNext())
        {
            throw new ValidationException("Tabular text must not be empty.");
        }

        var row = 0;
        var lineNumber = 1;
        while (lines.MoveNext())
        {
            lineNumber++;
            if (row >= plan.DataRowCount)
            {
                throw new ArgumentException(
                    $"The paste plan describes {plan.DataRowCount} data rows, but the data has more.", nameof(text));
            }

            writer.BeginRow();
            var cells = new TabularTextScanner.TsvCellEnumerator(lines.Current);
            for (var col = 0; col < columnCount; col++)
            {
                if (!cells.MoveNext())
                {
                    throw new ValidationException(
                        $"Line {lineNumber} has {(col == 1 ? "1 cell" : $"{col} cells")}, but the header has {(columnCount == 1 ? "1 column" : $"{columnCount} columns")}.");
                }

                var cell = cells.Current;
                if (cell.IsWhiteSpace())
                {
                    writer.WriteNull();
                    continue;
                }

                var planned = columns[col];
                if (planned.DataType == WorksheetDataType.String)
                {
                    writer.WriteString(cell);
                }
                else
                {
                    if (!NumericCellParser.TryParse(cell, out var value))
                    {
                        throw new ArgumentException(
                            $"Column '{planned.FinalHeader}' is planned as Numeric, but data row {row + 1} contains the non-numeric value '{cell.ToString()}'.",
                            nameof(text));
                    }

                    writer.WriteDouble(value);
                }
            }

            if (cells.MoveNext())
            {
                var cellCount = columnCount + 1;
                while (cells.MoveNext())
                {
                    cellCount++;
                }

                throw new ValidationException(
                    $"Line {lineNumber} has {cellCount} cells, but the header has {(columnCount == 1 ? "1 column" : $"{columnCount} columns")}.");
            }

            writer.EndRow();
            row++;
        }

        if (row != plan.DataRowCount)
        {
            throw new ArgumentException(
                $"The paste plan describes {plan.DataRowCount} data rows, but the data has {row}.", nameof(text));
        }
    }

    private static Dictionary<int, WorksheetColumn> FindReplacedColumns(
        WorksheetPastePlan plan,
        IReadOnlyList<WorksheetColumn> existingColumns)
    {
        var lastTargetIndex = plan.StartColumnIndex + plan.ColumnCount - 1;
        var replaced = new Dictionary<int, WorksheetColumn>();

        foreach (var column in existingColumns.Where(column => column.Index >= plan.StartColumnIndex && column.Index <= lastTargetIndex))
        {
            if (!replaced.TryAdd(column.Index, column))
            {
                throw new ValidationException($"The worksheet has more than one column at index {column.Index}.");
            }
        }

        return replaced;
    }

    // The plan resolved targets and unique names against the columns that existed when it was made. Verify that the
    // worksheet's column identities, indices, and metadata have not changed since planning (and that no surviving
    // column outside the target range clashes with a planned name) before any persistent mutation occurs.
    private static void EnsurePlanIsCurrent(WorksheetPastePlan plan, IReadOnlyList<WorksheetColumn> existingColumns)
    {
        var baseline = plan.PlannedColumnsBaseline;
        if (existingColumns.Count != baseline.Count)
        {
            throw new ValidationException("The worksheet changed after the paste was planned. Plan the paste again.");
        }

        var currentSorted = existingColumns
            .OrderBy(column => column.Index)
            .ThenBy(column => column.Id)
            .ToArray();

        for (var i = 0; i < baseline.Count; i++)
        {
            var expected = baseline[i];
            var actual = currentSorted[i];
            if (actual.Id != expected.Id
                || actual.Index != expected.Index
                || !string.Equals(actual.Name, expected.Name, StringComparison.Ordinal)
                || actual.DataType != expected.DataType
                || actual.SemanticType != expected.SemanticType
                || !string.Equals(actual.Unit, expected.Unit, StringComparison.Ordinal))
            {
                throw new ValidationException("The worksheet changed after the paste was planned. Plan the paste again.");
            }
        }

        var lastTargetIndex = plan.StartColumnIndex + plan.ColumnCount - 1;
        var survivingNames = existingColumns
            .Where(column => column.Index < plan.StartColumnIndex || column.Index > lastTargetIndex)
            .Select(column => column.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (plan.Columns.Any(planned => survivingNames.Contains(planned.FinalHeader)))
        {
            throw new ValidationException("The worksheet changed after the paste was planned. Plan the paste again.");
        }
    }

    // The data type was decided by the planner; conversion never re-infers it or falls back to String.
    // Empty and whitespace-only cells are null. Non-empty String cells are kept verbatim.
    private static RawDataColumn ConvertColumn(WorksheetColumn column, PlannedPasteColumn planned, ParsedTabularData data)
    {
        var rows = data.Rows;

        if (planned.DataType == WorksheetDataType.String)
        {
            var strings = new string?[rows.Count];
            for (var row = 0; row < rows.Count; row++)
            {
                var cell = rows[row][planned.SourceColumnIndex];
                strings[row] = string.IsNullOrWhiteSpace(cell) ? null : cell;
            }

            return new StringRawDataColumn(column.Id, strings);
        }

        var numbers = new double?[rows.Count];
        for (var row = 0; row < rows.Count; row++)
        {
            var cell = rows[row][planned.SourceColumnIndex];
            if (string.IsNullOrWhiteSpace(cell))
            {
                continue;
            }

            if (!NumericCellParser.TryParse(cell, out var value))
            {
                throw new ArgumentException(
                    $"Column '{planned.FinalHeader}' is planned as Numeric, but data row {row + 1} contains the non-numeric value '{cell}'.",
                    nameof(data));
            }

            numbers[row] = value;
        }

        return new NumericRawDataColumn(column.Id, numbers);
    }

    private sealed record PreparedColumn(WorksheetColumn Column, bool IsNew);
}
