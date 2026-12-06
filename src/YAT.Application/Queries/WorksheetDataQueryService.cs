using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.Queries;

// Loads a bounded page of worksheet data: column metadata from the repository, values from the raw data store.
// Only columns with stored raw values are read; columns that exist only as metadata get empty (null) values.
public sealed class WorksheetDataQueryService
{
    public const int MaxPageRowCount = 500;
    public const int MaxWindowColumnCount = 64;

    private readonly IWorksheetRepository _worksheets;
    private readonly IWorksheetColumnRepository _columns;
    private readonly IWorksheetRawDataStore _rawDataStore;

    public WorksheetDataQueryService(
        IWorksheetRepository worksheets,
        IWorksheetColumnRepository columns,
        IWorksheetRawDataStore rawDataStore)
    {
        _worksheets = worksheets;
        _columns = columns;
        _rawDataStore = rawDataStore;
    }

    // Returns only the authoritative raw row count for a worksheet when columns are already known in memory.
    public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _rawDataStore.GetWorksheetRowCountAsync(worksheetId, cancellationToken);
    }

    // Returns page metadata (column definitions in Index order and row counts) without reading raw cell values.
    public async Task<WorksheetPageMetadata> GetPageMetadataAsync(
        Guid worksheetId,
        long rowOffset,
        int rowCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rowCount, MaxPageRowCount);
        cancellationToken.ThrowIfCancellationRequested();

        if (await _worksheets.GetByIdAsync(worksheetId, cancellationToken) is null)
        {
            throw new EntityNotFoundException(nameof(Worksheet), worksheetId);
        }

        var columns = await _columns.GetByWorksheetIdAsync(worksheetId, cancellationToken);
        var totalRowCount = await _rawDataStore.GetWorksheetRowCountAsync(worksheetId, cancellationToken);
        var pageRowCount = rowOffset >= totalRowCount ? 0 : (int)Math.Min(rowCount, totalRowCount - rowOffset);

        return new WorksheetPageMetadata(worksheetId, totalRowCount, rowOffset, pageRowCount, columns);
    }

    // Returns typed raw values for at most MaxWindowColumnCount requested columns on the specified row page,
    // preserving the requested column order and padding shorter/metadata-only columns with nulls.
    public async Task<WorksheetColumnWindow> GetColumnWindowAsync(
        Guid worksheetId,
        long rowOffset,
        int rowCount,
        IReadOnlyList<Guid> columnIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rowCount, MaxPageRowCount);
        ArgumentNullException.ThrowIfNull(columnIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columnIds.Count, MaxWindowColumnCount);
        cancellationToken.ThrowIfCancellationRequested();

        var requestedIds = columnIds.ToArray();
        if (requestedIds.Distinct().Count() != requestedIds.Length)
        {
            throw new ArgumentException("Column ids must not contain duplicates.", nameof(columnIds));
        }

        if (await _worksheets.GetByIdAsync(worksheetId, cancellationToken) is null)
        {
            throw new EntityNotFoundException(nameof(Worksheet), worksheetId);
        }

        var worksheetColumns = await _columns.GetByWorksheetIdAsync(worksheetId, cancellationToken);
        var columnsById = worksheetColumns.ToDictionary(column => column.Id);
        var requestedColumns = new WorksheetColumn[requestedIds.Length];
        for (var index = 0; index < requestedIds.Length; index++)
        {
            if (!columnsById.TryGetValue(requestedIds[index], out var column))
            {
                throw new EntityNotFoundException(nameof(WorksheetColumn), requestedIds[index]);
            }

            requestedColumns[index] = column;
        }

        var totalRowCount = await _rawDataStore.GetWorksheetRowCountAsync(worksheetId, cancellationToken);
        var pageRowCount = rowOffset >= totalRowCount ? 0 : (int)Math.Min(rowCount, totalRowCount - rowOffset);
        return await BuildColumnWindowAsync(worksheetId, rowOffset, pageRowCount, requestedColumns, cancellationToken);
    }

    // Fast path for callers (such as the virtualized viewport coordinator) that already hold authoritative
    // WorksheetColumn metadata and TotalRowCount in memory, avoiding redundant worksheet/column metadata queries.
    public Task<WorksheetColumnWindow> GetColumnWindowAsync(
        Guid worksheetId,
        long rowOffset,
        int rowCount,
        IReadOnlyList<WorksheetColumn> requestedColumns,
        long totalRowCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rowCount, MaxPageRowCount);
        ArgumentOutOfRangeException.ThrowIfNegative(totalRowCount);
        ArgumentNullException.ThrowIfNull(requestedColumns);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(requestedColumns.Count, MaxWindowColumnCount);
        cancellationToken.ThrowIfCancellationRequested();

        if (requestedColumns.Any(column => column.WorksheetId != worksheetId))
        {
            throw new ArgumentException("All requested columns must belong to the target worksheet.", nameof(requestedColumns));
        }

        if (requestedColumns.Select(column => column.Id).Distinct().Count() != requestedColumns.Count)
        {
            throw new ArgumentException("Column ids must not contain duplicates.", nameof(requestedColumns));
        }

        var pageRowCount = rowOffset >= totalRowCount ? 0 : (int)Math.Min(rowCount, totalRowCount - rowOffset);
        return BuildColumnWindowAsync(worksheetId, rowOffset, pageRowCount, requestedColumns, cancellationToken);
    }

    private async Task<WorksheetColumnWindow> BuildColumnWindowAsync(
        Guid worksheetId,
        long rowOffset,
        int pageRowCount,
        IReadOnlyList<WorksheetColumn> requestedColumns,
        CancellationToken cancellationToken)
    {
        var storedValues = new Dictionary<Guid, RawDataColumn>(requestedColumns.Count);
        if (requestedColumns.Count > 0 && pageRowCount > 0)
        {
            var storedColumnIds = await _rawDataStore.GetStoredColumnIdsAsync(worksheetId, cancellationToken);
            var idsToRead = requestedColumns
                .Select(column => column.Id)
                .Where(storedColumnIds.Contains)
                .ToArray();
            if (idsToRead.Length > 0)
            {
                var block = await _rawDataStore.ReadColumnsAsync(worksheetId, idsToRead, rowOffset, pageRowCount, cancellationToken);
                foreach (var values in block.Columns)
                {
                    storedValues[values.ColumnId] = values;
                }
            }
        }

        var windowColumns = new WorksheetDataPageColumn[requestedColumns.Count];
        for (var index = 0; index < requestedColumns.Count; index++)
        {
            var column = requestedColumns[index];
            windowColumns[index] = new WorksheetDataPageColumn(
                column,
                storedValues.TryGetValue(column.Id, out var values)
                    ? FitToRowCount(values, pageRowCount)
                    : EmptyValues(column, pageRowCount));
        }

        return new WorksheetColumnWindow(worksheetId, rowOffset, pageRowCount, Array.AsReadOnly(windowColumns));
    }

    // The read is padded to the longest requested column; raw columns without metadata can make the worksheet
    // longer than that, so values are padded with nulls up to the page row count.
    private static RawDataColumn FitToRowCount(RawDataColumn values, int rowCount)
    {
        if (values.RowCount == rowCount)
        {
            return values;
        }

        return values switch
        {
            NumericRawDataColumn numeric => new NumericRawDataColumn(numeric.ColumnId, Pad(numeric.Values, rowCount)),
            StringRawDataColumn text => new StringRawDataColumn(text.ColumnId, Pad(text.Values, rowCount)),
            _ => throw new InvalidOperationException($"Unsupported raw data column type {values.GetType().Name}.")
        };
    }

    private static T?[] Pad<T>(IReadOnlyList<T?> values, int rowCount)
    {
        var padded = new T?[rowCount];
        for (var row = 0; row < Math.Min(values.Count, rowCount); row++)
        {
            padded[row] = values[row];
        }

        return padded;
    }

    private static RawDataColumn EmptyValues(WorksheetColumn column, int rowCount) =>
        column.DataType == WorksheetDataType.Numeric
            ? new NumericRawDataColumn(column.Id, new double?[rowCount])
            : new StringRawDataColumn(column.Id, new string?[rowCount]);
}
