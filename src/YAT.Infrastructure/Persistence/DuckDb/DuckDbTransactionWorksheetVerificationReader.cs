using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Domain.Enums;

namespace YAT.Infrastructure.Persistence.DuckDb;

/// <summary>
/// Transaction-scoped, read-only DuckDB verification reader operating directly on the already-open
/// connection and held database gate inside <see cref="DuckDbAtomicWorksheetCreator"/>.
/// Uses bounded sequential row_index windows to keep DuckDB native sort/scan memory bounded
/// even on wide datasets under constrained memory limits, while validating physical row_index
/// statistics and per-row continuity. Never acquires the database gate.
/// </summary>
internal sealed class DuckDbTransactionWorksheetVerificationReader : IWorksheetVerificationReader, IDisposable
{
    internal const int DefaultWindowRows = 4_096;
    internal const int MinWindowRows = 256;
    internal const int MaxWindowCells = 2_097_152; // 4,096 rows up to 512 columns; scales down for wider tables.
    private const int CursorCancellationStride = 4_096;

    private readonly DuckDBConnection _connection;
    private readonly Guid _worksheetId;
    private readonly Guid _expectedBlockId;
    private readonly string _expectedTableName;
    private readonly int? _windowRowsOverride;
    private DuckDbBoundedVerificationRowCursor? _activeCursor;
    private bool _disposed;

    public DuckDbTransactionWorksheetVerificationReader(
        DuckDBConnection connection,
        Guid worksheetId,
        Guid expectedBlockId,
        string expectedTableName,
        int? windowRowsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedTableName);
        if (windowRowsOverride.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(windowRowsOverride.Value, 1);
        }

        _connection = connection;
        _worksheetId = worksheetId;
        _expectedBlockId = expectedBlockId;
        _expectedTableName = expectedTableName;
        _windowRowsOverride = windowRowsOverride;
    }

    internal int LastOpenedWindowCount => _activeCursor?.WindowCount ?? 0;
    internal int LastWindowSizeRows => _activeCursor?.WindowSizeRows ?? 0;
    internal long LastMaxCellsPerWindow => _activeCursor?.MaxCellsPerWindow ?? 0;

    internal static int ComputeWindowRows(int totalColumnCount, int? overrideRows = null)
    {
        if (overrideRows.HasValue)
        {
            return overrideRows.Value;
        }

        var cols = Math.Max(1, totalColumnCount);
        var byCellBudget = MaxWindowCells / cols;
        return Math.Clamp(byCellBudget, MinWindowRows, DefaultWindowRows);
    }

    public WorksheetVerificationSnapshot GetSnapshot(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var worksheet = DuckDbWorksheetRepository.GetById(_connection, _worksheetId)
            ?? throw new InvalidOperationException($"Transaction-local worksheet '{_worksheetId}' was not found.");

        var columns = DuckDbWorksheetColumnRepository.GetByWorksheetId(_connection, _worksheetId);

        // 1. Validate raw_block ownership and identity for this worksheet.
        var blocks = ReadWorksheetBlocks(_connection, _worksheetId);
        if (blocks.Count != 1)
        {
            throw new InvalidOperationException(
                $"Expected exactly 1 raw_block for worksheet '{_worksheetId}', but found {blocks.Count}.");
        }

        var block = blocks[0];
        if (block.BlockId != _expectedBlockId
            || !string.Equals(block.TableName, _expectedTableName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"raw_block ownership mismatch for worksheet '{_worksheetId}': expected ({_expectedBlockId}, '{_expectedTableName}'), actual ({block.BlockId}, '{block.TableName}').");
        }

        // 2. Read raw_column entries owned by this worksheet and validate block correspondence.
        var rawColumns = ReadWorksheetRawColumns(_connection, _worksheetId);

        // 3. Independently inspect physical DuckDB table schema (column names and native types).
        var physicalSchema = ReadPhysicalTableSchema(_connection, block.TableName);
        if (!physicalSchema.TryGetValue(DuckDbIdentifiers.RowIndexColumn, out var rowIndexType)
            || !string.Equals(rowIndexType, "BIGINT", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Physical block table '{block.TableName}' has invalid or missing '{DuckDbIdentifiers.RowIndexColumn}' column (type: '{rowIndexType ?? "<missing>"}').");
        }

        var physicalDataCols = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (colName, colType) in physicalSchema)
        {
            if (!string.Equals(colName, DuckDbIdentifiers.RowIndexColumn, StringComparison.Ordinal))
            {
                physicalDataCols[colName] = colType;
            }
        }

        // Validate 1-to-1 correspondence between raw_column entries and physical table columns (names + native types).
        var validPhysicalIds = new List<Guid>(rawColumns.Count);
        var matchedPhysicalNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rc in rawColumns)
        {
            if (rc.BlockId != block.BlockId)
            {
                continue;
            }

            if (!physicalDataCols.TryGetValue(rc.PhysicalName, out var actualDuckType))
            {
                continue;
            }

            var expectedDuckType = rc.DataType == WorksheetDataType.Numeric ? "DOUBLE" : "VARCHAR";
            if (!string.Equals(actualDuckType, expectedDuckType, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!matchedPhysicalNames.Add(rc.PhysicalName))
            {
                continue;
            }

            validPhysicalIds.Add(rc.ColumnId);
        }

        foreach (var physName in physicalDataCols.Keys)
        {
            if (!matchedPhysicalNames.Contains(physName))
            {
                validPhysicalIds.Add(Guid.Empty);
            }
        }

        // 4. Obtain actual physical row count directly from blk_<id> without trusting raw_block.row_count.
        var quotedTable = DuckDbIdentifiers.Quote(block.TableName);
        var physicalRowCount = Convert.ToInt64(
            DuckDbRawCatalog.Scalar(_connection, $"SELECT COUNT(*) FROM {quotedTable}"),
            CultureInfo.InvariantCulture);

        if (block.RowCount != physicalRowCount)
        {
            throw new InvalidOperationException(
                $"raw_block.row_count ({block.RowCount}) does not match actual physical row count ({physicalRowCount}) in '{block.TableName}'.");
        }

        return new WorksheetVerificationSnapshot(
            Worksheet: worksheet,
            Columns: Array.AsReadOnly(columns.ToArray()),
            PhysicalRowCount: physicalRowCount,
            PhysicalColumnIds: Array.AsReadOnly(validPhysicalIds.ToArray()));
    }

    public IWorksheetVerificationRowCursor OpenRowCursor(
        IReadOnlyList<Guid> columnIds,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(columnIds);
        cancellationToken.ThrowIfCancellationRequested();

        if (columnIds.Count == 0)
        {
            throw new ArgumentException("At least one column ID is required to open a verification row cursor.", nameof(columnIds));
        }

        _activeCursor?.Dispose();
        _activeCursor = null;

        var rawColumns = ReadWorksheetRawColumns(_connection, _worksheetId);
        var rawById = new Dictionary<Guid, RawColumnRow>(rawColumns.Count);
        foreach (var rc in rawColumns)
        {
            if (rc.BlockId == _expectedBlockId)
            {
                rawById[rc.ColumnId] = rc;
            }
        }

        var quotedTable = DuckDbIdentifiers.Quote(_expectedTableName);
        var selectList = new StringBuilder($"SELECT {DuckDbIdentifiers.RowIndexColumn}");
        for (var i = 0; i < columnIds.Count; i++)
        {
            if (!rawById.TryGetValue(columnIds[i], out var rc))
            {
                throw new InvalidOperationException(
                    $"Requested verification column '{columnIds[i]}' is not owned by worksheet '{_worksheetId}' block '{_expectedBlockId}'.");
            }

            selectList.Append(", ");
            selectList.Append(DuckDbIdentifiers.Quote(rc.PhysicalName));
        }

        // Bounded-range pre-flight physical row_index statistics without unbounded full-table ORDER BY or DISTINCT.
        var (totalCount, nonNullCount, minIdx, maxIdx) = ReadRowIndexStats(_connection, quotedTable);
        if (nonNullCount != totalCount)
        {
            throw new InvalidOperationException(
                $"Physical block table '{_expectedTableName}' contains {totalCount - nonNullCount} NULL row_index value(s).");
        }

        if (totalCount > 0)
        {
            if (!minIdx.HasValue || !maxIdx.HasValue)
            {
                throw new InvalidOperationException($"Physical block table '{_expectedTableName}' failed row_index statistics validation.");
            }

            if (minIdx.Value < 0)
            {
                throw new InvalidOperationException(
                    $"Physical block table '{_expectedTableName}' contains negative row_index (min={minIdx.Value}).");
            }

            if (minIdx.Value > 0)
            {
                throw new InvalidOperationException(
                    $"Physical block table '{_expectedTableName}' is missing initial row_index 0 (min={minIdx.Value}).");
            }

            var expectedMax = checked(totalCount - 1);
            if (maxIdx.Value != expectedMax)
            {
                throw new InvalidOperationException(
                    $"Physical block table '{_expectedTableName}' row_index bounds [{minIdx.Value}..{maxIdx.Value}] do not match contiguous physical row count {totalCount}.");
            }
        }

        var windowSql =
            $"{selectList} FROM {quotedTable} " +
            $"WHERE {DuckDbIdentifiers.RowIndexColumn} >= $lo AND {DuckDbIdentifiers.RowIndexColumn} < $hi " +
            $"ORDER BY {DuckDbIdentifiers.RowIndexColumn}";

        var windowRows = ComputeWindowRows(columnIds.Count, _windowRowsOverride);
        var cursor = new DuckDbBoundedVerificationRowCursor(
            this,
            _connection,
            windowSql,
            columnIds.Count,
            totalCount,
            windowRows,
            cancellationToken);
        _activeCursor = cursor;
        return cursor;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _activeCursor?.Dispose();
        _activeCursor = null;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void OnCursorDisposed(DuckDbBoundedVerificationRowCursor cursor)
    {
        if (ReferenceEquals(_activeCursor, cursor))
        {
            _activeCursor = null;
        }
    }

    private static (long TotalCount, long NonNullCount, long? MinIdx, long? MaxIdx) ReadRowIndexStats(
        DuckDBConnection connection,
        string quotedTable)
    {
        var ri = DuckDbIdentifiers.RowIndexColumn;
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            $"SELECT COUNT(*), COUNT({ri}), MIN({ri}), MAX({ri}) FROM {quotedTable}");
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("Failed to read physical row_index statistics.");
        }

        var totalCount = reader.GetInt64(0);
        var nonNullCount = reader.GetInt64(1);
        long? minIdx = reader.IsDBNull(2) ? null : reader.GetInt64(2);
        long? maxIdx = reader.IsDBNull(3) ? null : reader.GetInt64(3);
        return (totalCount, nonNullCount, minIdx, maxIdx);
    }

    private static List<(Guid BlockId, string TableName, long RowCount)> ReadWorksheetBlocks(DuckDBConnection connection, Guid worksheetId)
    {
        var results = new List<(Guid, string, long)>();
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            "SELECT block_id, table_name, row_count FROM raw_block WHERE worksheet_id = $ws",
            ("ws", worksheetId));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return results;
    }

    private static List<RawColumnRow> ReadWorksheetRawColumns(DuckDBConnection connection, Guid worksheetId)
    {
        var results = new List<RawColumnRow>();
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            "SELECT column_id, block_id, physical_name, data_type FROM raw_column WHERE worksheet_id = $ws",
            ("ws", worksheetId));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var typeStr = reader.GetString(3);
            if (!Enum.TryParse<WorksheetDataType>(typeStr, ignoreCase: false, out var dataType))
            {
                throw new InvalidOperationException($"Unsupported raw_column data_type '{typeStr}'.");
            }

            results.Add(new RawColumnRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), dataType));
        }

        return results;
    }

    private static Dictionary<string, string> ReadPhysicalTableSchema(DuckDBConnection connection, string tableName)
    {
        var schema = new Dictionary<string, string>(StringComparer.Ordinal);
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            $"PRAGMA table_info({DuckDbConnections.Literal(tableName)})");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            schema[reader.GetString(1)] = reader.GetString(2);
        }

        return schema;
    }

    private sealed record RawColumnRow(
        Guid ColumnId,
        Guid BlockId,
        string PhysicalName,
        WorksheetDataType DataType);

    private sealed class DuckDbBoundedVerificationRowCursor(
        DuckDbTransactionWorksheetVerificationReader parent,
        DuckDBConnection connection,
        string windowSql,
        int columnCount,
        long totalRowCount,
        int windowSizeRows,
        CancellationToken cancellationToken) : IWorksheetVerificationRowCursor
    {
        private DuckDBCommand? _currentCommand;
        private DuckDBDataReader? _currentReader;
        private long _nextWindowLo;
        private long _rowsRead;
        private long _currentRowIndex;
        private long _currentWindowRows;
        private long _maxObservedWindowRows;
        private bool _hasCurrent;
        private bool _exhausted;
        private bool _disposed;

        public int ColumnCount => columnCount;

        public int WindowCount { get; private set; }

        public int WindowSizeRows => windowSizeRows;

        public long MaxCellsPerWindow => _maxObservedWindowRows * columnCount;

        public long CurrentRowIndex
        {
            get
            {
                ThrowIfUnavailable();
                if (!_hasCurrent)
                {
                    throw new InvalidOperationException("Cursor is not positioned on a valid row.");
                }

                return _currentRowIndex;
            }
        }

        public bool MoveNext()
        {
            ThrowIfUnavailable();
            if (_exhausted)
            {
                return false;
            }

            while (true)
            {
                if (_rowsRead % CursorCancellationStride == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (_currentReader is not null)
                {
                    if (_currentReader.Read())
                    {
                        if (_currentReader.IsDBNull(0))
                        {
                            throw new InvalidOperationException("Physical block table contains a NULL row_index value.");
                        }

                        _currentRowIndex = _currentReader.GetInt64(0);
                        _hasCurrent = true;
                        _rowsRead++;
                        _currentWindowRows++;
                        if (_currentWindowRows > _maxObservedWindowRows)
                        {
                            _maxObservedWindowRows = _currentWindowRows;
                        }

                        return true;
                    }

                    // Complete disposal of the current window before opening the next window.
                    CloseCurrentWindow();
                }

                if (_nextWindowLo >= totalRowCount)
                {
                    _hasCurrent = false;
                    _exhausted = true;
                    if (_rowsRead != totalRowCount)
                    {
                        throw new InvalidOperationException(
                            $"Bounded verification cursor emitted {_rowsRead} row(s), expected {totalRowCount}.");
                    }

                    return false;
                }

                OpenNextWindow();
            }
        }

        public bool IsNull(int columnIndex)
        {
            ThrowIfUnavailable();
            return _currentReader!.IsDBNull(columnIndex + 1);
        }

        public string GetString(int columnIndex)
        {
            ThrowIfUnavailable();
            return _currentReader!.GetString(columnIndex + 1);
        }

        public double GetDouble(int columnIndex)
        {
            ThrowIfUnavailable();
            return _currentReader!.GetDouble(columnIndex + 1);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _hasCurrent = false;
            try
            {
                CloseCurrentWindow();
            }
            finally
            {
                parent.OnCursorDisposed(this);
            }
        }

        private void OpenNextWindow()
        {
            cancellationToken.ThrowIfCancellationRequested();

            var lo = _nextWindowLo;
            var step = Math.Min((long)windowSizeRows, totalRowCount - lo);
            var hi = checked(lo + step);

            DuckDBCommand? cmd = null;
            DuckDBDataReader? reader = null;
            try
            {
                cmd = DuckDbRawCatalog.CreateCommand(connection, windowSql, ("lo", lo), ("hi", hi));
                reader = cmd.ExecuteReader();
                _currentCommand = cmd;
                _currentReader = reader;
                _currentWindowRows = 0;
                _nextWindowLo = hi;
                WindowCount++;
            }
            catch
            {
                reader?.Dispose();
                cmd?.Dispose();
                throw;
            }
        }

        private void CloseCurrentWindow()
        {
            var reader = _currentReader;
            var cmd = _currentCommand;
            _currentReader = null;
            _currentCommand = null;
            try
            {
                reader?.Dispose();
            }
            finally
            {
                cmd?.Dispose();
            }
        }

        private void ThrowIfUnavailable()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            parent.ThrowIfDisposed();
        }
    }
}
