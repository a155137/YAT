using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Entities;

namespace YAT.Infrastructure.Persistence.DuckDb;

// Test-only fault-injection phases for DuckDbAtomicWorksheetPasteExecutor. Always null in production.
internal enum DuckDbAtomicPastePhase
{
    AfterGateAcquired,
    AfterTransactionBegin,
    AfterPrepare,
    AfterRawTableCreate,
    BeforeAppenderClose,
    AfterAppenderClose,
    AfterRawCatalogUpdate,
    AfterRetireReplacedStorage,
    AfterColumnMetadataSaved,
    AfterWorksheetMetadataUpdated,
    BeforeCommit,
    AfterCommit,
    BeforeRollback
}

// Single-transaction atomic clipboard paste executor (worksheet validation, in-transaction column preparation,
// raw block table creation, DuckDB Appender streaming/block writes, raw catalog updates, replaced storage
// retirement, worksheet_column metadata inserts/updates, and worksheet row/column count & timestamp updates)
// over a shared DuckDbProjectDatabase connection and serialization gate.
public sealed class DuckDbAtomicWorksheetPasteExecutor : IAtomicWorksheetPasteExecutor
{
    private readonly DuckDbProjectDatabase _database;
    private readonly TimeProvider _timeProvider;

    public DuckDbAtomicWorksheetPasteExecutor(DuckDbProjectDatabase database, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _timeProvider = timeProvider;
    }

    // Test-only fault-injection hooks. Always null in production.
    internal Action<DuckDbAtomicPastePhase>? PhaseHook { get; set; }

    internal Action? BeforeRollbackHook { get; set; }

    internal Action? BeforeAppenderClearHook { get; set; }

    internal Action? BeforeAppenderDisposeHook { get; set; }

    internal Action<int>? BeforeAppendRowHook { get; set; }

    public Task<int> ExecuteBlockAsync(
        Guid worksheetId,
        Func<IReadOnlyList<WorksheetColumn>, (AtomicWorksheetPasteMutation Mutation, RawDataBlock Block)> prepare,
        CancellationToken cancellationToken = default)
    {
        var committed = false;
        try
        {
            ArgumentNullException.ThrowIfNull(prepare);
            cancellationToken.ThrowIfCancellationRequested();

            var rowCount = _database.Execute(
                connection =>
                {
                    var written = ExecuteCore(
                        connection,
                        worksheetId,
                        existingColumns =>
                        {
                            var (mutation, block) = prepare(existingColumns);
                            ArgumentNullException.ThrowIfNull(mutation);
                            ArgumentNullException.ThrowIfNull(block);
                            return (
                                mutation,
                                (Func<string, long>)(tableName =>
                                {
                                    DuckDbWorksheetRawDataStore.AppendRows(
                                        connection,
                                        tableName,
                                        block,
                                        cancellationToken,
                                        _database,
                                        () => PhaseHook?.Invoke(DuckDbAtomicPastePhase.BeforeAppenderClose),
                                        () => PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterAppenderClose),
                                        BeforeAppendRowHook,
                                        BeforeAppenderClearHook,
                                        BeforeAppenderDisposeHook);
                                    return block.RowCount;
                                }));
                        },
                        "block",
                        cancellationToken,
                        out committed);
                    return checked((int)written);
                },
                cancellationToken);

            return Task.FromResult(rowCount);
        }
        catch (OperationCanceledException canceledException) when (!committed && cancellationToken.IsCancellationRequested)
        {
            if (_database.IsFaulted)
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The atomic clipboard paste was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException<int>(faulted);
            }

            return Task.FromCanceled<int>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<int>(exception);
        }
    }

    public Task<long> ExecuteStreamingAsync(
        Guid worksheetId,
        Func<IReadOnlyList<WorksheetColumn>, AtomicWorksheetPasteMutation> prepare,
        Action<IRawDataRowWriter> writeRows,
        CancellationToken cancellationToken = default)
    {
        var committed = false;
        try
        {
            ArgumentNullException.ThrowIfNull(prepare);
            ArgumentNullException.ThrowIfNull(writeRows);
            cancellationToken.ThrowIfCancellationRequested();

            var rowCount = _database.Execute(
                connection => ExecuteCore(
                    connection,
                    worksheetId,
                    existingColumns =>
                    {
                        var mutation = prepare(existingColumns);
                        ArgumentNullException.ThrowIfNull(mutation);
                        return (
                            mutation,
                            (Func<string, long>)(tableName =>
                                DuckDbWorksheetRawDataStore.AppendStreamingRows(
                                    connection,
                                    tableName,
                                    mutation.RawSchema,
                                    writeRows,
                                    cancellationToken,
                                    _database,
                                    () => PhaseHook?.Invoke(DuckDbAtomicPastePhase.BeforeAppenderClose),
                                    () => PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterAppenderClose),
                                    BeforeAppenderClearHook,
                                    BeforeAppenderDisposeHook)));
                    },
                    "columns",
                    cancellationToken,
                    out committed),
                cancellationToken);

            return Task.FromResult(rowCount);
        }
        catch (OperationCanceledException canceledException) when (!committed && cancellationToken.IsCancellationRequested)
        {
            if (_database.IsFaulted)
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The atomic clipboard paste was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException<long>(faulted);
            }

            return Task.FromCanceled<long>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<long>(exception);
        }
    }

    private long ExecuteCore(
        DuckDBConnection connection,
        Guid worksheetId,
        Func<IReadOnlyList<WorksheetColumn>, (AtomicWorksheetPasteMutation Mutation, Func<string, long> AppendRows)> prepareAndBindWriter,
        string schemaParamName,
        CancellationToken cancellationToken,
        out bool committed)
    {
        committed = false;

        PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterGateAcquired);
        cancellationToken.ThrowIfCancellationRequested();

        using var transaction = connection.BeginTransaction();
        try
        {
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterTransactionBegin);
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Validate worksheet and read current column metadata inside the transaction.
            var worksheet = DuckDbWorksheetRepository.GetById(connection, worksheetId)
                ?? throw new EntityNotFoundException(nameof(Worksheet), worksheetId);

            var existingColumns = DuckDbWorksheetColumnRepository.GetByWorksheetId(connection, worksheetId);
            var (mutation, appendRows) = prepareAndBindWriter(existingColumns);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterPrepare);
            cancellationToken.ThrowIfCancellationRequested();

            var rawSchema = mutation.RawSchema;
            if (rawSchema.Count == 0)
            {
                throw new ArgumentException("A paste must contain at least one column.", schemaParamName);
            }

            // 2. Verify no target raw column belongs to another worksheet.
            var previous = DuckDbRawCatalog.FindColumns(connection, rawSchema.Select(column => column.ColumnId).ToArray());
            var foreignColumn = previous.Values.FirstOrDefault(column => column.WorksheetId != worksheetId);
            if (foreignColumn is not null)
            {
                throw new ArgumentException($"Raw column '{foreignColumn.ColumnId}' belongs to a different worksheet.", schemaParamName);
            }

            // 3. Create physical raw block table and append/stream rows via DuckDB Appender.
            var blockId = Guid.NewGuid();
            var tableName = DuckDbIdentifiers.BlockTable(blockId);
            DuckDbWorksheetRawDataStore.CreateBlockTable(connection, tableName, rawSchema);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterRawTableCreate);
            cancellationToken.ThrowIfCancellationRequested();

            var writtenRowCount = appendRows(tableName);

            // 4. Register raw block and upsert raw column catalog pointers.
            DuckDbRawCatalog.InsertBlock(connection, blockId, worksheetId, tableName, writtenRowCount);
            DuckDbRawCatalog.UpsertColumns(connection, worksheetId, blockId, rawSchema);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterRawCatalogUpdate);
            cancellationToken.ThrowIfCancellationRequested();

            // 5. Retire replaced physical columns and empty old raw blocks.
            DuckDbWorksheetRawDataStore.RetireReplacedStorage(connection, previous.Values);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterRetireReplacedStorage);
            cancellationToken.ThrowIfCancellationRequested();

            // 6. Persist added and updated worksheet column metadata.
            var now = DuckDbMetadata.ToStoredTimestamp(_timeProvider.GetUtcNow());
            var added = mutation.AddedColumns.ToArray();
            var updated = mutation.UpdatedColumns.ToArray();
            DuckDbWorksheetColumnRepository.InsertColumns(connection, added, now, _database);
            DuckDbWorksheetColumnRepository.UpdateColumns(connection, updated, now, _database);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterColumnMetadataSaved);
            cancellationToken.ThrowIfCancellationRequested();

            // 7. Update worksheet row count, column count, and UpdatedAt timestamp.
            var effectiveRowCount = DuckDbRawCatalog.GetWorksheetRowCount(connection, worksheetId);
            var updatedAt = now < worksheet.UpdatedAt ? worksheet.UpdatedAt : now;
            var updatedWorksheet = new Worksheet
            {
                Id = worksheet.Id,
                ProjectId = worksheet.ProjectId,
                Name = worksheet.Name,
                RowCount = effectiveRowCount,
                ColumnCount = mutation.FinalColumnCount,
                CreatedAt = worksheet.CreatedAt,
                UpdatedAt = updatedAt
            };
            DuckDbWorksheetRepository.Update(connection, updatedWorksheet);
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterWorksheetMetadataUpdated);
            cancellationToken.ThrowIfCancellationRequested();

            // 8. Definitive commit boundary: everything above succeeds or rolls back together.
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.BeforeCommit);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            committed = true;
            PhaseHook?.Invoke(DuckDbAtomicPastePhase.AfterCommit);

            return writtenRowCount;
        }
        catch (Exception primaryException)
        {
            if (!committed)
            {
                DuckDbTransactions.RollBackOrFault(
                    _database,
                    transaction,
                    primaryException,
                    BeforeRollbackHook ?? (PhaseHook is null ? null : () => PhaseHook.Invoke(DuckDbAtomicPastePhase.BeforeRollback)));
            }

            if (primaryException is DuckDBException duckException)
            {
                var translated = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    $"The clipboard paste storage operation failed: {duckException.Message}",
                    duckException);
                DuckDbTransactions.CopyCleanupDiagnostics(duckException, translated);
                throw translated;
            }

            throw;
        }
    }
}
