using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Enums;

namespace YAT.Infrastructure.Persistence.DuckDb;

// DuckDB implementation of IWorksheetRawDataStore for one project database: either a project database shared with the
// metadata repositories (DuckDbProjectDatabase, which owns the connection), or its own connection to a raw data file.
// Each write creates a block table blk_<id>(row_index, c_<columnId>, ...) and moves raw_column catalog pointers
// to it in one explicit transaction. Committed live values are never updated; retired physical columns and
// blocks are dropped. row_index is the logical worksheet row, so columns from different blocks align on it.
// DuckDB exceptions are translated to RawDataStorageException and never leave this class.
public sealed class DuckDbWorksheetRawDataStore : IWorksheetRawDataStore, IDisposable
{
    private const int CancellationCheckInterval = 16_384;

    private readonly DuckDbRawDataStoreSettings? _settings;
    private readonly DuckDbProjectDatabase? _database;
    private readonly Lock _gate = new();
    private DuckDBConnection? _connection;
    private bool _disposed;

    public DuckDbWorksheetRawDataStore(DuckDbRawDataStoreSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    // Uses the project database's shared connection; the database (not this store) owns and closes it.
    public DuckDbWorksheetRawDataStore(DuckDbProjectDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
    }

    // Test-only fault injection between write phases (a column delete raises AfterCleanup). Always null in production.
    internal Action<DuckDbRawWritePhase>? WritePhaseHook { get; set; }

    // Narrow test-only fault injection hooks for rollback and appender cleanup paths. Always null in production.
    internal Action? BeforeRollbackHook { get; set; }
    internal Action? BeforeAppenderClearHook { get; set; }
    internal Action? BeforeAppenderDisposeHook { get; set; }
    internal Action<int>? BeforeAppendRowHook { get; set; }

    public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(block);
            cancellationToken.ThrowIfCancellationRequested();

            var schema = block.Columns
                .Select(column => new RawColumnSchema(column.ColumnId, column.DataType))
                .ToArray();
            Execute(connection => WriteColumnsCore(
                connection,
                worksheetId,
                schema,
                nameof(block),
                tableName =>
                {
                    AppendRows(connection, tableName, block, cancellationToken);
                    return block.RowCount;
                },
                cancellationToken), cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException canceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_database is { IsFaulted: true })
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The raw data write was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException(faulted);
            }

            return Task.FromCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    public Task WriteColumnsAsync(
        Guid worksheetId,
        IReadOnlyList<RawColumnSchema> columns,
        Action<IRawDataRowWriter> writeRows,
        CancellationToken cancellationToken)
    {
        try
        {
            var schema = ValidateSchema(columns);
            ArgumentNullException.ThrowIfNull(writeRows);
            cancellationToken.ThrowIfCancellationRequested();

            Execute(connection => WriteColumnsCore(
                connection,
                worksheetId,
                schema,
                nameof(columns),
                tableName => AppendStreamingRows(connection, tableName, schema, writeRows, cancellationToken),
                cancellationToken), cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException canceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_database is { IsFaulted: true })
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The raw data write was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException(faulted);
            }

            return Task.FromCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    public Task<RawDataBlock> ReadColumnsAsync(
        Guid worksheetId,
        IReadOnlyList<Guid> columnIds,
        long rowOffset,
        int rowCount,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(columnIds);
            if (columnIds.Count == 0)
            {
                throw new ArgumentException("At least one column id is required.", nameof(columnIds));
            }

            if (columnIds.Distinct().Count() != columnIds.Count)
            {
                throw new ArgumentException("Column ids must not contain duplicates.", nameof(columnIds));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(rowOffset);
            ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
            cancellationToken.ThrowIfCancellationRequested();

            var block = Execute(connection => ReadColumns(connection, worksheetId, columnIds, rowOffset, rowCount, cancellationToken), cancellationToken);
            return Task.FromResult(block);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<RawDataBlock>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<RawDataBlock>(exception);
        }
    }

    public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(connection => DuckDbRawCatalog.GetWorksheetRowCount(connection, worksheetId), cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<long>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<long>(exception);
        }
    }

    public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlySet<Guid> columnIds = Execute(connection => DuckDbRawCatalog.FindWorksheetColumnIds(connection, worksheetId), cancellationToken);
            return Task.FromResult(columnIds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<IReadOnlySet<Guid>>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<IReadOnlySet<Guid>>(exception);
        }
    }

    public Task<RawDistinctValues> GetDistinctValuesAsync(
        Guid worksheetId,
        Guid columnId,
        int limit,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            cancellationToken.ThrowIfCancellationRequested();

            var values = Execute(connection => ReadDistinctValues(connection, worksheetId, columnId, limit, cancellationToken), cancellationToken);
            return Task.FromResult(values);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<RawDistinctValues>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<RawDistinctValues>(exception);
        }
    }

    public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(columnIds);
            if (columnIds.Count == 0)
            {
                throw new ArgumentException("At least one column id is required.", nameof(columnIds));
            }

            if (columnIds.Distinct().Count() != columnIds.Count)
            {
                throw new ArgumentException("Column ids must not contain duplicates.", nameof(columnIds));
            }

            cancellationToken.ThrowIfCancellationRequested();

            Execute(connection => DeleteColumns(connection, worksheetId, columnIds, cancellationToken), cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException canceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_database is { IsFaulted: true })
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The raw data write was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException(faulted);
            }

            return Task.FromCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection?.Dispose();
            _connection = null;
        }
    }

    // Test-only probe of an effective DuckDB setting such as memory_limit or threads.
    internal string GetEffectiveSetting(string name) =>
        Execute(connection => Convert.ToString(
            DuckDbRawCatalog.Scalar(connection, "SELECT current_setting($name)", ("name", name)),
            CultureInfo.InvariantCulture) ?? string.Empty);

    private void WriteColumnsCore(
        DuckDBConnection connection,
        Guid worksheetId,
        IReadOnlyList<RawColumnSchema> schema,
        string schemaParamName,
        Func<string, long> appendRows,
        CancellationToken cancellationToken)
    {
        // Hard rule: raw appends only ever run inside this explicit transaction.
        using var transaction = connection.BeginTransaction();
        try
        {
            var previous = DuckDbRawCatalog.FindColumns(connection, schema.Select(column => column.ColumnId).ToArray());
            var foreignColumn = previous.Values.FirstOrDefault(column => column.WorksheetId != worksheetId);
            if (foreignColumn is not null)
            {
                throw new ArgumentException($"Raw column '{foreignColumn.ColumnId}' belongs to a different worksheet.", schemaParamName);
            }

            var blockId = Guid.NewGuid();
            var tableName = DuckDbIdentifiers.BlockTable(blockId);
            CreateBlockTable(connection, tableName, schema);
            var rowCount = appendRows(tableName);
            WritePhaseHook?.Invoke(DuckDbRawWritePhase.AfterAppend);

            DuckDbRawCatalog.InsertBlock(connection, blockId, worksheetId, tableName, rowCount);
            DuckDbRawCatalog.UpsertColumns(connection, worksheetId, blockId, schema);

            WritePhaseHook?.Invoke(DuckDbRawWritePhase.AfterCatalogUpdate);

            RetireReplacedStorage(connection, previous.Values);
            WritePhaseHook?.Invoke(DuckDbRawWritePhase.AfterCleanup);

            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        catch (Exception primaryException)
        {
            DuckDbTransactions.RollBackOrFault(
                _database,
                transaction,
                primaryException,
                BeforeRollbackHook);
            throw;
        }
    }

    private static RawColumnSchema[] ValidateSchema(IReadOnlyList<RawColumnSchema> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        var copy = columns.ToArray();
        if (copy.Length == 0)
        {
            throw new ArgumentException("A streaming write must contain at least one column.", nameof(columns));
        }

        if (copy.Any(column => column is null))
        {
            throw new ArgumentException("A streaming write must not contain null columns.", nameof(columns));
        }

        if (copy.Select(column => column.ColumnId).Distinct().Count() != copy.Length)
        {
            throw new ArgumentException("A streaming write must not contain the same column id twice.", nameof(columns));
        }

        return copy;
    }

    // Removes the columns' catalog entries, then retires their physical storage with the same step a replacing write
    // uses: a block left without live columns is dropped, otherwise only the retired physical columns are.
    // Live values of other columns are never touched. One explicit transaction: all or nothing.
    private void DeleteColumns(DuckDBConnection connection, Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            var catalog = DuckDbRawCatalog.FindColumns(connection, columnIds);
            var retired = columnIds
                .Select(id => catalog.TryGetValue(id, out var column) && column.WorksheetId == worksheetId
                    ? column
                    : throw new EntityNotFoundException("RawDataColumn", id))
                .ToArray();

            foreach (var column in retired)
            {
                DuckDbRawCatalog.DeleteColumn(connection, column.ColumnId);
            }

            RetireReplacedStorage(connection, retired);
            WritePhaseHook?.Invoke(DuckDbRawWritePhase.AfterCleanup);

            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        catch (Exception primaryException)
        {
            DuckDbTransactions.RollBackOrFault(
                _database,
                transaction,
                primaryException,
                BeforeRollbackHook);
            throw;
        }
    }

    internal static void CreateBlockTable(DuckDBConnection connection, string tableName, IReadOnlyList<RawColumnSchema> columns)
    {
        var sql = new StringBuilder($"CREATE TABLE {DuckDbIdentifiers.Quote(tableName)} ({DuckDbIdentifiers.RowIndexColumn} BIGINT NOT NULL");
        foreach (var column in columns)
        {
            var physicalType = column.DataType switch
            {
                WorksheetDataType.Numeric => "DOUBLE",
                WorksheetDataType.String => "VARCHAR",
                _ => throw new NotSupportedException($"Raw data type '{column.DataType}' is not supported.")
            };
            sql.Append($", {DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(column.ColumnId))} {physicalType}");
        }

        sql.Append(')');
        DuckDbRawCatalog.Execute(connection, sql.ToString());
    }

    private long AppendStreamingRows(
        DuckDBConnection connection,
        string tableName,
        IReadOnlyList<RawColumnSchema> columns,
        Action<IRawDataRowWriter> writeRows,
        CancellationToken cancellationToken) =>
        AppendStreamingRows(
            connection,
            tableName,
            columns,
            writeRows,
            cancellationToken,
            _database,
            beforeAppenderClose: null,
            afterAppenderClose: null,
            BeforeAppenderClearHook,
            BeforeAppenderDisposeHook);

    internal static long AppendStreamingRows(
        DuckDBConnection connection,
        string tableName,
        IReadOnlyList<RawColumnSchema> columns,
        Action<IRawDataRowWriter> writeRows,
        CancellationToken cancellationToken,
        DuckDbProjectDatabase? database,
        Action? beforeAppenderClose = null,
        Action? afterAppenderClose = null,
        Action? beforeAppenderClear = null,
        Action? beforeAppenderDispose = null)
    {
        DuckDBAppender? appender = null;
        DuckDbRawRowWriter? writer = null;
        var appenderClosed = false;
        Exception? primaryException = null;
        try
        {
            appender = connection.CreateAppender(tableName);
            writer = new DuckDbRawRowWriter(appender, columns, cancellationToken);
            writeRows(writer);
            if (writer.IsRowOpen)
            {
                throw new InvalidOperationException("The streaming write left an open row.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            beforeAppenderClose?.Invoke();
            appender.Close();
            appenderClosed = true;
            afterAppenderClose?.Invoke();
            return writer.RowCount;
        }
        catch (Exception exception)
        {
            primaryException = exception;
            throw;
        }
        finally
        {
            writer?.Detach();
            DuckDbAppenders.CleanupOnExit(
                database,
                appender,
                appenderClosed,
                primaryException,
                beforeAppenderClear,
                beforeAppenderDispose);
        }
    }

    private void AppendRows(DuckDBConnection connection, string tableName, RawDataBlock block, CancellationToken cancellationToken) =>
        AppendRows(
            connection,
            tableName,
            block,
            cancellationToken,
            _database,
            beforeAppenderClose: null,
            afterAppenderClose: null,
            BeforeAppendRowHook,
            BeforeAppenderClearHook,
            BeforeAppenderDisposeHook);

    internal static void AppendRows(
        DuckDBConnection connection,
        string tableName,
        RawDataBlock block,
        CancellationToken cancellationToken,
        DuckDbProjectDatabase? database,
        Action? beforeAppenderClose = null,
        Action? afterAppenderClose = null,
        Action<int>? beforeAppendRow = null,
        Action? beforeAppenderClear = null,
        Action? beforeAppenderDispose = null)
    {
        DuckDBAppender? appender = null;
        var appenderClosed = false;
        Exception? primaryException = null;
        try
        {
            appender = connection.CreateAppender(tableName);
            for (var rowIndex = 0; rowIndex < block.RowCount; rowIndex++)
            {
                if (rowIndex % CancellationCheckInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var row = appender.CreateRow().AppendValue((long)rowIndex);
                beforeAppendRow?.Invoke(rowIndex);
                foreach (var column in block.Columns)
                {
                    row = column switch
                    {
                        NumericRawDataColumn numeric when numeric.Values[rowIndex] is { } number => row.AppendValue(number),
                        StringRawDataColumn text when text.Values[rowIndex] is { } value => row.AppendValue(value),
                        NumericRawDataColumn or StringRawDataColumn => row.AppendNullValue(),
                        _ => throw new NotSupportedException($"Raw data column type '{column.GetType().Name}' is not supported.")
                    };
                }

                row.EndRow();
            }

            cancellationToken.ThrowIfCancellationRequested();
            beforeAppenderClose?.Invoke();
            appender.Close();
            appenderClosed = true;
            afterAppenderClose?.Invoke();
        }
        catch (Exception exception)
        {
            primaryException = exception;
            throw;
        }
        finally
        {
            DuckDbAppenders.CleanupOnExit(
                database,
                appender,
                appenderClosed,
                primaryException,
                beforeAppenderClear,
                beforeAppenderDispose);
        }
    }

    // Replaced columns leave their previous blocks: a block without live columns is dropped, otherwise only
    // the retired physical columns are dropped. Live values are never updated.
    internal static void RetireReplacedStorage(
        DuckDBConnection connection,
        IEnumerable<DuckDbCatalogColumn> replacedColumns,
        Action? onColumnOrBlockRetired = null)
    {
        foreach (var previousBlock in replacedColumns.GroupBy(column => (column.BlockId, column.TableName)))
        {
            var table = DuckDbIdentifiers.Quote(previousBlock.Key.TableName);
            if (DuckDbRawCatalog.CountLiveColumns(connection, previousBlock.Key.BlockId) == 0)
            {
                DuckDbRawCatalog.Execute(connection, $"DROP TABLE {table}");
                DuckDbRawCatalog.DeleteBlock(connection, previousBlock.Key.BlockId);
                onColumnOrBlockRetired?.Invoke();
                continue;
            }

            foreach (var retired in previousBlock)
            {
                DuckDbRawCatalog.Execute(connection, $"ALTER TABLE {table} DROP COLUMN {DuckDbIdentifiers.Quote(retired.PhysicalName)}");
                onColumnOrBlockRetired?.Invoke();
            }
        }
    }

    private static RawDataBlock ReadColumns(
        DuckDBConnection connection,
        Guid worksheetId,
        IReadOnlyList<Guid> columnIds,
        long rowOffset,
        int rowCount,
        CancellationToken cancellationToken)
    {
        var catalog = DuckDbRawCatalog.FindColumns(connection, columnIds);
        var requested = new DuckDbCatalogColumn[columnIds.Count];
        for (var index = 0; index < columnIds.Count; index++)
        {
            if (!catalog.TryGetValue(columnIds[index], out var column) || column.WorksheetId != worksheetId)
            {
                throw new EntityNotFoundException("RawDataColumn", columnIds[index]);
            }

            requested[index] = column;
        }

        // Rectangular result: as long as the longest requested column; shorter columns are padded with NULL.
        var longestRowCount = requested.Max(column => column.RowCount);
        var resultRowCount = rowCount == 0 || rowOffset >= longestRowCount
            ? 0
            : (int)Math.Min(rowCount, longestRowCount - rowOffset);

        var values = requested
            .Select(column => column.DataType == WorksheetDataType.Numeric ? (Array)new double?[resultRowCount] : new string?[resultRowCount])
            .ToArray();

        if (resultRowCount > 0)
        {
            ReadWindow(connection, requested, rowOffset, resultRowCount, values, cancellationToken);
        }

        return new RawDataBlock(requested
            .Select((column, index) => column.DataType == WorksheetDataType.Numeric
                ? (RawDataColumn)new NumericRawDataColumn(column.ColumnId, (double?[])values[index])
                : new StringRawDataColumn(column.ColumnId, (string?[])values[index]))
            .ToArray());
    }

    private static void ReadWindow(
        DuckDBConnection connection,
        DuckDbCatalogColumn[] requested,
        long rowOffset,
        int resultRowCount,
        Array[] values,
        CancellationToken cancellationToken)
    {
        var blocks = requested.Select(column => (column.BlockId, column.TableName)).Distinct().ToList();
        var alias = blocks.ToDictionary(block => block.BlockId, block => $"b{blocks.IndexOf(block)}");

        var sql = new StringBuilder($"SELECT w.{DuckDbIdentifiers.RowIndexColumn}");
        foreach (var column in requested)
        {
            sql.Append($", {alias[column.BlockId]}.{DuckDbIdentifiers.Quote(column.PhysicalName)}");
        }

        sql.Append($" FROM range($start, $end) AS w({DuckDbIdentifiers.RowIndexColumn})");
        foreach (var (blockId, tableName) in blocks)
        {
            var blockColumns = string.Concat(requested
                .Where(column => column.BlockId == blockId)
                .Select(column => $", {DuckDbIdentifiers.Quote(column.PhysicalName)}"));
            sql.Append(
                $" LEFT JOIN (SELECT {DuckDbIdentifiers.RowIndexColumn}{blockColumns} FROM {DuckDbIdentifiers.Quote(tableName)}" +
                $" WHERE {DuckDbIdentifiers.RowIndexColumn} >= $start AND {DuckDbIdentifiers.RowIndexColumn} < $end) {alias[blockId]}" +
                $" ON {alias[blockId]}.{DuckDbIdentifiers.RowIndexColumn} = w.{DuckDbIdentifiers.RowIndexColumn}");
        }

        sql.Append($" ORDER BY w.{DuckDbIdentifiers.RowIndexColumn}");

        using var command = DuckDbRawCatalog.CreateCommand(
            connection, sql.ToString(), ("start", rowOffset), ("end", rowOffset + resultRowCount));
        using var reader = command.ExecuteReader();

        var rowIndex = 0;
        while (reader.Read())
        {
            if (rowIndex % CancellationCheckInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (rowIndex >= resultRowCount || reader.GetInt64(0) != rowOffset + rowIndex)
            {
                throw new RawDataStorageException("The raw data window query returned rows out of sequence.");
            }

            for (var columnIndex = 0; columnIndex < requested.Length; columnIndex++)
            {
                var ordinal = columnIndex + 1;
                switch (values[columnIndex])
                {
                    case double?[] numbers:
                        numbers[rowIndex] = reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
                        break;
                    case string?[] texts:
                        texts[rowIndex] = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
                        break;
                }
            }

            rowIndex++;
        }

        if (rowIndex != resultRowCount)
        {
            throw new RawDataStorageException("The raw data window query returned an unexpected number of rows.");
        }
    }

    // A column lives in one block table, whose row_index runs over the column's own rows. Its distinct values are grouped
    // there and ordered by the first row each occurs in; one more than the limit is asked for, so a column with exactly
    // limit values and one with more are told apart without counting them all. Missing is asked for on its own, so it
    // never takes a value's place under the limit: an empty cell, or a column shorter than the worksheet.
    private static RawDistinctValues ReadDistinctValues(
        DuckDBConnection connection,
        Guid worksheetId,
        Guid columnId,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!DuckDbRawCatalog.FindColumns(connection, [columnId]).TryGetValue(columnId, out var column)
            || column.WorksheetId != worksheetId)
        {
            throw new EntityNotFoundException("RawDataColumn", columnId);
        }

        var table = DuckDbIdentifiers.Quote(column.TableName);
        var value = DuckDbIdentifiers.Quote(column.PhysicalName);
        var rowIndex = DuckDbIdentifiers.RowIndexColumn;

        var hasMissing = column.RowCount < DuckDbRawCatalog.GetWorksheetRowCount(connection, worksheetId)
            || Convert.ToBoolean(
                DuckDbRawCatalog.Scalar(connection, $"SELECT EXISTS (SELECT 1 FROM {table} WHERE {value} IS NULL)"),
                CultureInfo.InvariantCulture);

        cancellationToken.ThrowIfCancellationRequested();

        // The limit is an int validated by the caller, so it is written into the query rather than bound.
        using var command = DuckDbRawCatalog.CreateCommand(
            connection,
            $"SELECT {value}, MIN({rowIndex}) AS first_row FROM {table} WHERE {value} IS NOT NULL " +
            $"GROUP BY {value} ORDER BY first_row LIMIT {((long)limit + 1).ToString(CultureInfo.InvariantCulture)}");
        using var reader = command.ExecuteReader();

        var numbers = new List<double>();
        var seenNumbers = new HashSet<double>();
        var texts = new List<string>();
        var hasMore = false;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (numbers.Count + texts.Count == limit)
            {
                hasMore = true;
                break;
            }

            if (column.DataType == WorksheetDataType.Numeric)
            {
                // Exact equality is the identity, so -0 and 0 are one value however the database groups them.
                var number = reader.GetDouble(0);
                if (seenNumbers.Add(number))
                {
                    numbers.Add(number);
                }
            }
            else
            {
                texts.Add(reader.GetString(0));
            }
        }

        return column.DataType == WorksheetDataType.Numeric
            ? new NumericRawDistinctValues(columnId, numbers, hasMissing, hasMore)
            : new StringRawDistinctValues(columnId, texts, hasMissing, hasMore);
    }

    private void Execute(Action<DuckDBConnection> operation, CancellationToken cancellationToken = default) =>
        Execute(connection =>
        {
            operation(connection);
            return true;
        }, cancellationToken);

    private T Execute<T>(Func<DuckDBConnection, T> operation, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                return _database is not null ? _database.Execute(operation, cancellationToken) : operation(GetOpenConnection());
            }
            catch (DuckDBException exception)
            {
                throw new RawDataStorageException($"The raw data storage operation failed: {exception.Message}", exception);
            }
        }
    }

    private DuckDBConnection GetOpenConnection()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        var connection = DuckDbConnections.Open(_settings!.DataSource);
        try
        {
            DuckDbConnections.ApplyResourceLimits(connection, _settings);
            DuckDbRawCatalog.Initialize(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        _connection = connection;
        return connection;
    }
}

internal enum DuckDbRawWritePhase
{
    AfterAppend,
    AfterCatalogUpdate,
    AfterCleanup
}
