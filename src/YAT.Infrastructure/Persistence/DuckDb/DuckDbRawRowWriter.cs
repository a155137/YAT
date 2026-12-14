using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Domain.Enums;

namespace YAT.Infrastructure.Persistence.DuckDb;

// The IRawDataRowWriter of a streaming raw write: appends each row (row_index, then one value per schema column) to a
// block table through a DuckDB appender, so no per-column value arrays exist. String values are encoded as UTF-8 into
// one reusable scratch buffer with Encoding.UTF8 - the same encoder (and the same U+FFFD replacement of unpaired
// surrogates) the string overload of the appender uses - and appended as bytes, so no string is allocated per cell.
//
// Protocol violations throw InvalidOperationException; a non-finite number throws ArgumentException. Cancellation is
// checked every CancellationCheckInterval written values (row starts included), so a single very wide row is still
// checked at bounded intervals. Detach ends the writer's lifetime: any later call throws ObjectDisposedException.
internal sealed class DuckDbRawRowWriter : ILotScopedRawDataRowWriter
{
    internal const int CancellationCheckInterval = 16_384;

    private const int InitialScratchBytes = 4096;

    private DuckDBAppender? _appender;
    private readonly DuckDBConnection? _connection;
    private readonly string? _tableName;
    private readonly DuckDbProjectDatabase? _database;
    private readonly WorksheetDataType[] _types;
    private readonly CancellationToken _cancellationToken;
    private IDuckDBAppenderRow? _row;
    private int _nextColumn;
    private int _workSinceCheck;
    private byte[]? _scratch;
    private bool _detached;
    private bool _inLot;
    private long _lotStartRowCount;

    public DuckDbRawRowWriter(
        DuckDBAppender appender,
        IReadOnlyList<RawColumnSchema> columns,
        CancellationToken cancellationToken,
        DuckDBConnection? connection = null,
        string? tableName = null,
        DuckDbProjectDatabase? database = null)
    {
        _appender = appender;
        _connection = connection;
        _tableName = tableName;
        _database = database;
        _types = columns.Select(column => column.DataType).ToArray();
        _cancellationToken = cancellationToken;
    }

    internal DuckDBAppender? CurrentAppender => _appender;

    internal bool HasClosedCurrentAppender { get; private set; }

    internal Action? BeforeDeleteHook { get; set; }

    internal Action? BeforeReopenAppenderHook { get; set; }

    // Rows begun and ended so far.
    public long RowCount { get; private set; }

    // Test probes: how often the scratch buffer was (re)allocated, and its current size.
    internal int ScratchAllocations { get; private set; }

    internal int ScratchCapacity => _scratch?.Length ?? 0;

    public bool IsRowOpen => _row is not null;

    public bool IsInLot => _inLot;

    public void BeginLot()
    {
        ThrowIfDetached();
        if (_row is not null)
        {
            throw new InvalidOperationException("Cannot begin a lot while a row is open.");
        }

        if (_inLot)
        {
            throw new InvalidOperationException("A lot is already active.");
        }

        if (_connection is null || string.IsNullOrEmpty(_tableName))
        {
            throw new NotSupportedException("Lot-scoped recovery is not supported by this writer.");
        }

        _lotStartRowCount = RowCount;
        _inLot = true;
    }

    public void CommitLot()
    {
        ThrowIfDetached();
        if (_row is not null)
        {
            throw new InvalidOperationException("Cannot commit a lot while a row is open.");
        }

        if (!_inLot)
        {
            throw new InvalidOperationException("No active lot to commit.");
        }

        _inLot = false;
    }

    public void DiscardLot()
    {
        ThrowIfDetached();
        if (_row is not null)
        {
            throw new InvalidOperationException("Cannot discard a lot while a row is open.");
        }

        if (!_inLot)
        {
            throw new InvalidOperationException("No active lot to discard.");
        }

        if (_connection is null || string.IsNullOrEmpty(_tableName))
        {
            throw new NotSupportedException("Lot-scoped recovery is not supported by this writer.");
        }

        var previousAppender = _appender ?? throw new InvalidOperationException("No active DuckDB appender is available.");
        _nextColumn = 0;

        // Flush/close current appender so rows written so far become visible to DELETE within the same transaction.
        // Only mark HasClosedCurrentAppender after Close() succeeds so CleanupOnExit can still Clear() on Close failure.
        previousAppender.Close();
        HasClosedCurrentAppender = true;

        try
        {
            previousAppender.Dispose();
        }
        catch (Exception disposeException)
        {
            _appender = null;
            _database?.MarkFaulted(
                $"The project database connection is unavailable because DuckDB appender cleanup failed during lot discard: {disposeException.Message}");
            throw;
        }

        // Ownership of previousAppender is now cleanly released; if DELETE or CreateAppender throws,
        // CleanupOnExit sees CurrentAppender == null and does not double-dispose.
        _appender = null;

        BeforeDeleteHook?.Invoke();

        // Remove all rows written since _lotStartRowCount inside the active transaction.
        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"DELETE FROM {DuckDbIdentifiers.Quote(_tableName)} WHERE \"row_index\" >= $startRow";
            cmd.Parameters.Add(new DuckDBParameter("startRow", _lotStartRowCount));
            cmd.ExecuteNonQuery();
        }

        RowCount = _lotStartRowCount;
        _inLot = false;

        BeforeReopenAppenderHook?.Invoke();

        // Reopen appender for subsequent Lots in the same transaction.
        _appender = _connection.CreateAppender(_tableName);
        HasClosedCurrentAppender = false;
    }

    public void BeginRow()
    {
        ThrowIfDetached();
        if (_row is not null)
        {
            throw new InvalidOperationException("The previous row has not been ended.");
        }

        if (_appender is null)
        {
            throw new InvalidOperationException("No active DuckDB appender is available.");
        }

        CountWork();
        _row = _appender.CreateRow().AppendValue(RowCount);
        _nextColumn = 0;
    }

    public void WriteNull()
    {
        NextColumn();
        _row = _row!.AppendNullValue();
    }

    public void WriteDouble(double value)
    {
        var type = NextColumnType();
        if (type != WorksheetDataType.Numeric)
        {
            throw new InvalidOperationException($"Column {_nextColumn} is {type}; a number cannot be written to it.");
        }

        if (!double.IsFinite(value))
        {
            throw new ArgumentException($"Row {RowCount} contains a non-finite numeric value ({value}).", nameof(value));
        }

        _nextColumn++;
        _row = _row!.AppendValue(value);
    }

    public void WriteString(ReadOnlySpan<char> value)
    {
        var type = NextColumnType();
        if (type != WorksheetDataType.String)
        {
            throw new InvalidOperationException($"Column {_nextColumn} is {type}; text cannot be written to it.");
        }

        // Legacy AppendValue(string) passes a null-terminated C string to DuckDB, which stops at the first NUL.
        var nulIndex = value.IndexOf('\0');
        if (nulIndex >= 0)
        {
            value = value[..nulIndex];
        }

        var bytes = EnsureScratch(value);
        var length = Encoding.UTF8.GetBytes(value, bytes);
        _nextColumn++;
        _row = _row!.AppendValue(bytes.AsSpan(0, length));
    }

    public void EndRow()
    {
        ThrowIfDetached();
        if (_row is null)
        {
            throw new InvalidOperationException("No row has been begun.");
        }

        if (_nextColumn != _types.Length)
        {
            throw new InvalidOperationException($"The row has {_nextColumn} of {_types.Length} values.");
        }

        _row.EndRow();
        _row = null;
        RowCount++;
    }

    // Ends the writer's lifetime; called by the store when the callback has returned or thrown.
    public void Detach() => _detached = true;

    private void NextColumn()
    {
        NextColumnType();
        _nextColumn++;
    }

    private WorksheetDataType NextColumnType()
    {
        ThrowIfDetached();
        if (_row is null)
        {
            throw new InvalidOperationException("No row has been begun.");
        }

        if (_nextColumn >= _types.Length)
        {
            throw new InvalidOperationException($"The row already has all {_types.Length} values.");
        }

        CountWork();
        return _types[_nextColumn];
    }

    private void CountWork()
    {
        if (++_workSinceCheck >= CancellationCheckInterval)
        {
            _workSinceCheck = 0;
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private byte[] EnsureScratch(ReadOnlySpan<char> value)
    {
        var maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (_scratch is not null && _scratch.Length >= maxBytes)
        {
            return _scratch;
        }

        // The worst case is not always needed: grow only to what this value takes (at least doubling).
        var needed = maxBytes <= InitialScratchBytes ? maxBytes : Encoding.UTF8.GetByteCount(value);
        if (_scratch is not null && _scratch.Length >= needed)
        {
            return _scratch;
        }

        var capacity = Math.Max(Math.Max(needed, InitialScratchBytes), (_scratch?.Length ?? 0) * 2);
        _scratch = new byte[capacity];
        ScratchAllocations++;
        return _scratch;
    }

    private void ThrowIfDetached() => ObjectDisposedException.ThrowIf(_detached, this);
}
