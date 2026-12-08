using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Infrastructure.Persistence.DuckDb;

public sealed class DuckDbWorksheetExportReader : IWorksheetExportReader
{
    internal const int DefaultWindowRows = 4_096;
    internal const int MinWindowRows = 256;
    internal const int MaxWindowCells = 2_097_152;

    private readonly DuckDbProjectDatabase _database;
    private readonly int? _windowRowsOverride;

    public DuckDbWorksheetExportReader(DuckDbProjectDatabase database)
        : this(database, windowRowsOverride: null)
    {
    }

    internal DuckDbWorksheetExportReader(DuckDbProjectDatabase database, int? windowRowsOverride)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (windowRowsOverride.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(windowRowsOverride.Value, 1);
        }

        _database = database;
        _windowRowsOverride = windowRowsOverride;
    }

    internal static int ComputeWindowRows(int totalColumnCount, int? overrideRows = null)
    {
        if (overrideRows.HasValue)
        {
            return overrideRows.Value;
        }

        var cols = Math.Max(1, totalColumnCount);
        var byCellBudget = Math.Max(1, MaxWindowCells / cols);
        return Math.Min(byCellBudget, DefaultWindowRows);
    }

    public Task<TResult> ExecuteReadAsync<TResult>(
        Guid projectId,
        ExcelExportScope scope,
        Guid? worksheetId,
        Func<IWorksheetExportReadSession, CancellationToken, TResult> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(
            () => _database.Execute(
                connection =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var worksheets = LoadTargetWorksheets(connection, projectId, scope, worksheetId);
                    var snapshots = new List<WorksheetExportSnapshot>(worksheets.Count);
                    foreach (var worksheet in worksheets)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var columns = DuckDbWorksheetColumnRepository.GetByWorksheetId(connection, worksheet.Id);
                        var rowCount = DuckDbRawCatalog.GetWorksheetRowCount(connection, worksheet.Id);
                        snapshots.Add(new WorksheetExportSnapshot(worksheet, columns, rowCount));
                    }

                    using var session = new ReadSession(connection, snapshots, _windowRowsOverride);
                    return action(session, cancellationToken);
                },
                cancellationToken),
            cancellationToken);
    }

    private static List<Worksheet> LoadTargetWorksheets(
        DuckDBConnection connection,
        Guid projectId,
        ExcelExportScope scope,
        Guid? worksheetId)
    {
        if (scope == ExcelExportScope.CurrentWorksheet)
        {
            if (worksheetId is not { } targetId)
            {
                throw new ValidationException("Select a worksheet before exporting.");
            }

            var worksheet = DuckDbWorksheetRepository.GetById(connection, targetId);
            if (worksheet is null || worksheet.ProjectId != projectId)
            {
                throw new EntityNotFoundException(nameof(Worksheet), targetId);
            }

            return [worksheet];
        }

        return DuckDbWorksheetRepository.GetByProjectId(connection, projectId);
    }

    private sealed class ReadSession : IWorksheetExportReadSession
    {
        private readonly DuckDBConnection _connection;
        private readonly Dictionary<Guid, WorksheetExportSnapshot> _byId;
        private readonly int? _windowRowsOverride;
        private readonly Lock _lock = new();
        private BoundedExportRowCursor? _activeCursor;
        private bool _disposed;

        public ReadSession(
            DuckDBConnection connection,
            IReadOnlyList<WorksheetExportSnapshot> worksheets,
            int? windowRowsOverride)
        {
            _connection = connection;
            Worksheets = worksheets;
            _byId = worksheets.ToDictionary(w => w.Worksheet.Id);
            _windowRowsOverride = windowRowsOverride;
        }

        public IReadOnlyList<WorksheetExportSnapshot> Worksheets { get; }

        public IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_byId.TryGetValue(worksheetId, out var snapshot))
                {
                    throw new EntityNotFoundException(nameof(Worksheet), worksheetId);
                }

                _activeCursor?.Dispose();
                _activeCursor = null;

                var cursor = CreateCursor(snapshot, cancellationToken);
                _activeCursor = cursor;
                return cursor;
            }
        }

        private BoundedExportRowCursor CreateCursor(WorksheetExportSnapshot snapshot, CancellationToken cancellationToken)
        {
            var columns = snapshot.Columns;
            var totalRowCount = snapshot.RowCount;
            if (columns.Count == 0 || totalRowCount == 0)
            {
                return new BoundedExportRowCursor(
                    this,
                    _connection,
                    null,
                    columns,
                    totalRowCount,
                    windowSizeRows: 1,
                    cancellationToken);
            }

            var columnIds = columns.Select(c => c.Id).ToArray();
            var catalog = DuckDbRawCatalog.FindColumns(_connection, columnIds);

            var physicalColumns = new DuckDbCatalogColumn?[columns.Count];
            var blocks = new List<(Guid BlockId, string TableName)>();
            var blockSet = new HashSet<Guid>();

            for (var i = 0; i < columns.Count; i++)
            {
                if (catalog.TryGetValue(columns[i].Id, out var catCol)
                    && catCol.WorksheetId == snapshot.Worksheet.Id)
                {
                    physicalColumns[i] = catCol;
                    if (blockSet.Add(catCol.BlockId))
                    {
                        blocks.Add((catCol.BlockId, catCol.TableName));
                    }
                }
            }

            if (blocks.Count == 0)
            {
                return new BoundedExportRowCursor(
                    this,
                    _connection,
                    null,
                    columns,
                    totalRowCount,
                    windowSizeRows: 1,
                    cancellationToken);
            }

            var aliasByBlock = blocks
                .Select((b, idx) => (b.BlockId, Alias: $"b{idx}"))
                .ToDictionary(x => x.BlockId, x => x.Alias);

            var sql = new StringBuilder($"SELECT w.{DuckDbIdentifiers.RowIndexColumn}");
            for (var i = 0; i < columns.Count; i++)
            {
                var p = physicalColumns[i];
                if (p is null)
                {
                    var nullType = columns[i].DataType == WorksheetDataType.Numeric ? "DOUBLE" : "VARCHAR";
                    sql.Append($", CAST(NULL AS {nullType})");
                }
                else
                {
                    sql.Append($", {aliasByBlock[p.BlockId]}.{DuckDbIdentifiers.Quote(p.PhysicalName)}");
                }
            }

            sql.Append($" FROM range($start, $end) AS w({DuckDbIdentifiers.RowIndexColumn})");
            foreach (var (blockId, tableName) in blocks)
            {
                var blockCols = string.Concat(
                    physicalColumns
                        .Where(p => p is not null && p.BlockId == blockId)
                        .Select(p => $", {DuckDbIdentifiers.Quote(p!.PhysicalName)}"));
                var alias = aliasByBlock[blockId];
                sql.Append(
                    $" LEFT JOIN (SELECT {DuckDbIdentifiers.RowIndexColumn}{blockCols} FROM {DuckDbIdentifiers.Quote(tableName)}" +
                    $" WHERE {DuckDbIdentifiers.RowIndexColumn} >= $start AND {DuckDbIdentifiers.RowIndexColumn} < $end) {alias}" +
                    $" ON {alias}.{DuckDbIdentifiers.RowIndexColumn} = w.{DuckDbIdentifiers.RowIndexColumn}");
            }

            sql.Append($" ORDER BY w.{DuckDbIdentifiers.RowIndexColumn}");

            var windowSizeRows = ComputeWindowRows(columns.Count, _windowRowsOverride);
            return new BoundedExportRowCursor(
                this,
                _connection,
                sql.ToString(),
                columns,
                totalRowCount,
                windowSizeRows,
                cancellationToken);
        }

        internal bool IsDisposed
        {
            get
            {
                lock (_lock)
                {
                    return _disposed;
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _activeCursor?.Dispose();
                _activeCursor = null;
            }
        }
    }

    private sealed class BoundedExportRowCursor : IWorksheetExportRowCursor
    {
        private const int CancellationStride = 4_096;

        private readonly ReadSession _session;
        private readonly DuckDBConnection _connection;
        private readonly string? _windowSql;
        private readonly IReadOnlyList<WorksheetColumn> _columns;
        private readonly long _totalRowCount;
        private readonly int _windowSizeRows;
        private readonly CancellationToken _cancellationToken;
        private readonly Lock _disposeLock = new();

        private DuckDBCommand? _currentCommand;
        private DuckDBDataReader? _currentReader;
        private long _nextWindowStart;
        private long _currentRowIndex = -1;
        private long _rowsRead;
        private bool _hasRow;
        private bool _disposed;

        public BoundedExportRowCursor(
            ReadSession session,
            DuckDBConnection connection,
            string? windowSql,
            IReadOnlyList<WorksheetColumn> columns,
            long totalRowCount,
            int windowSizeRows,
            CancellationToken cancellationToken)
        {
            _session = session;
            _connection = connection;
            _windowSql = windowSql;
            _columns = columns;
            _totalRowCount = totalRowCount;
            _windowSizeRows = windowSizeRows;
            _cancellationToken = cancellationToken;
        }

        public int ColumnCount => _columns.Count;

        public long TotalRowCount => _totalRowCount;

        public long CurrentRowIndex
        {
            get
            {
                ThrowIfUnavailable();
                return _hasRow
                    ? _currentRowIndex
                    : throw new InvalidOperationException("Cursor is not positioned on a valid row.");
            }
        }

        public bool MoveNext()
        {
            ThrowIfUnavailable();
            if (_windowSql is null || _totalRowCount == 0)
            {
                _hasRow = false;
                return false;
            }

            if (_rowsRead % CancellationStride == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            while (true)
            {
                if (_currentReader is not null && _currentReader.Read())
                {
                    var expectedRowIndex = _rowsRead;
                    var actualRowIndex = _currentReader.GetInt64(0);
                    if (actualRowIndex != expectedRowIndex)
                    {
                        throw new RawDataStorageException(
                            $"The export row query returned row_index {actualRowIndex} instead of expected {expectedRowIndex}.");
                    }

                    _currentRowIndex = actualRowIndex;
                    _rowsRead++;
                    _hasRow = true;
                    return true;
                }

                DisposeCurrentReader();
                if (_nextWindowStart >= _totalRowCount)
                {
                    _hasRow = false;
                    return false;
                }

                OpenNextWindow();
            }
        }

        public bool IsNull(int columnIndex)
        {
            ValidateColumnAccess(columnIndex);
            return _currentReader!.IsDBNull(columnIndex + 1);
        }

        public double GetDouble(int columnIndex)
        {
            ValidateColumnAccess(columnIndex);
            return _currentReader!.GetDouble(columnIndex + 1);
        }

        public string GetString(int columnIndex)
        {
            ValidateColumnAccess(columnIndex);
            return _currentReader!.GetString(columnIndex + 1);
        }

        private void OpenNextWindow()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var start = _nextWindowStart;
            var end = Math.Min(_totalRowCount, start + _windowSizeRows);
            _nextWindowStart = end;

            _currentCommand = DuckDbRawCatalog.CreateCommand(
                _connection,
                _windowSql!,
                ("start", start),
                ("end", end));
            _currentReader = _currentCommand.ExecuteReader();
        }

        private void ValidateColumnAccess(int columnIndex)
        {
            ThrowIfUnavailable();
            if (!_hasRow || _currentReader is null)
            {
                throw new InvalidOperationException("Cursor is not positioned on a valid row.");
            }

            if ((uint)columnIndex >= (uint)_columns.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(columnIndex));
            }
        }

        private void ThrowIfUnavailable()
        {
            ObjectDisposedException.ThrowIf(_disposed || _session.IsDisposed, this);
        }

        private void DisposeCurrentReader()
        {
            _currentReader?.Dispose();
            _currentReader = null;
            _currentCommand?.Dispose();
            _currentCommand = null;
        }

        public void Dispose()
        {
            lock (_disposeLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                DisposeCurrentReader();
            }
        }
    }
}
