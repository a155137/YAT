using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Entities;

namespace YAT.Infrastructure.Persistence.DuckDb;

// Test-only fault-injection phases for DuckDbAtomicWorksheetColumnDeleter. Always null in production.
internal enum DuckDbAtomicColumnDeletePhase
{
    AfterGateAcquired,
    AfterTransactionBegin,
    AfterFirstRawColumnDropped,
    AfterRawDataDeleted,
    AfterMetadataDeleted,
    AfterColumnsReindexed,
    AfterWorksheetMetadataUpdated,
    BeforeCommit,
    AfterCommit,
    BeforeRollback
}

// Single-transaction atomic worksheet column deleter (physical raw columns / empty raw blocks, raw catalog entries,
// worksheet_column metadata, contiguous reindexing of surviving columns, and worksheet column/row count updates)
// over a shared DuckDbProjectDatabase connection and serialization gate.
public sealed class DuckDbAtomicWorksheetColumnDeleter : IAtomicWorksheetColumnDeleter
{
    private readonly DuckDbProjectDatabase _database;
    private readonly TimeProvider _timeProvider;

    public DuckDbAtomicWorksheetColumnDeleter(DuckDbProjectDatabase database, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _timeProvider = timeProvider;
    }

    // Test-only fault-injection hooks. Always null in production.
    internal Action<DuckDbAtomicColumnDeletePhase>? PhaseHook { get; set; }

    internal Action? BeforeRollbackHook { get; set; }

    public Task<IReadOnlyList<WorksheetColumn>> DeleteColumnsAsync(
        Guid worksheetId,
        IReadOnlyList<Guid> columnIds,
        CancellationToken cancellationToken = default)
    {
        var committed = false;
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

            var columnIdList = columnIds.ToArray();
            var remaining = _database.Execute(
                connection => DeleteColumnsCore(connection, worksheetId, columnIdList, cancellationToken, out committed),
                cancellationToken);

            return Task.FromResult(remaining);
        }
        catch (OperationCanceledException canceledException) when (!committed && cancellationToken.IsCancellationRequested)
        {
            if (_database.IsFaulted)
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The atomic column deletion was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException<IReadOnlyList<WorksheetColumn>>(faulted);
            }

            return Task.FromCanceled<IReadOnlyList<WorksheetColumn>>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<IReadOnlyList<WorksheetColumn>>(exception);
        }
    }

    private IReadOnlyList<WorksheetColumn> DeleteColumnsCore(
        DuckDBConnection connection,
        Guid worksheetId,
        Guid[] columnIds,
        CancellationToken cancellationToken,
        out bool committed)
    {
        committed = false;

        PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterGateAcquired);
        cancellationToken.ThrowIfCancellationRequested();

        using var transaction = connection.BeginTransaction();
        try
        {
            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterTransactionBegin);
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Validate worksheet and target columns inside the transaction.
            var worksheet = DuckDbWorksheetRepository.GetById(connection, worksheetId)
                ?? throw new EntityNotFoundException(nameof(Worksheet), worksheetId);

            var columns = DuckDbWorksheetColumnRepository.GetByWorksheetId(connection, worksheetId);
            var worksheetColumnIds = columns.Select(column => column.Id).ToHashSet();
            foreach (var columnId in columnIds)
            {
                if (!worksheetColumnIds.Contains(columnId))
                {
                    throw new EntityNotFoundException(nameof(WorksheetColumn), columnId);
                }
            }

            // 2. Retire physical raw storage and raw catalog entries for columns that have raw data.
            var rawCatalog = DuckDbRawCatalog.FindColumns(connection, columnIds);
            var foreignColumn = rawCatalog.Values.FirstOrDefault(column => column.WorksheetId != worksheetId);
            if (foreignColumn is not null)
            {
                throw new RawDataStorageException($"Raw column '{foreignColumn.ColumnId}' belongs to a different worksheet.");
            }

            var retiredRaw = columnIds
                .Where(rawCatalog.ContainsKey)
                .Select(id => rawCatalog[id])
                .ToArray();

            if (retiredRaw.Length > 0)
            {
                foreach (var rawCol in retiredRaw)
                {
                    DuckDbRawCatalog.DeleteColumn(connection, rawCol.ColumnId);
                }

                var droppedAny = false;
                DuckDbWorksheetRawDataStore.RetireReplacedStorage(connection, retiredRaw, () =>
                {
                    if (!droppedAny)
                    {
                        droppedAny = true;
                        PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterFirstRawColumnDropped);
                    }
                });
            }

            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterRawDataDeleted);
            cancellationToken.ThrowIfCancellationRequested();

            // 3. Delete worksheet column metadata.
            DuckDbWorksheetColumnRepository.DeleteByIds(connection, columnIds);
            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterMetadataDeleted);
            cancellationToken.ThrowIfCancellationRequested();

            // 4. Reindex surviving columns contiguously (0..N-1) while preserving Ids, order, and metadata.
            var now = DuckDbMetadata.ToStoredTimestamp(_timeProvider.GetUtcNow());
            var deletedSet = columnIds.ToHashSet();
            var survivors = columns.Where(column => !deletedSet.Contains(column.Id)).ToArray();
            var reindexed = new WorksheetColumn[survivors.Length];
            var shifted = new List<WorksheetColumn>();
            for (var position = 0; position < survivors.Length; position++)
            {
                var column = survivors[position];
                if (column.Index == position)
                {
                    reindexed[position] = column;
                    continue;
                }

                var updatedColumn = new WorksheetColumn
                {
                    Id = column.Id,
                    WorksheetId = column.WorksheetId,
                    Index = position,
                    Name = column.Name,
                    DataType = column.DataType,
                    SemanticType = column.SemanticType,
                    Unit = column.Unit
                };
                reindexed[position] = updatedColumn;
                shifted.Add(updatedColumn);
            }

            if (shifted.Count > 0)
            {
                DuckDbWorksheetColumnRepository.UpdateColumns(connection, shifted.ToArray(), now, _database);
            }

            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterColumnsReindexed);
            cancellationToken.ThrowIfCancellationRequested();

            // 5. Update worksheet column count, effective row count, and updated_at timestamp.
            var survivingRowCount = DuckDbRawCatalog.GetWorksheetRowCount(connection, worksheetId);
            var updatedWorksheet = new Worksheet
            {
                Id = worksheet.Id,
                ProjectId = worksheet.ProjectId,
                Name = worksheet.Name,
                RowCount = survivingRowCount,
                ColumnCount = reindexed.Length,
                CreatedAt = worksheet.CreatedAt,
                UpdatedAt = now
            };
            DuckDbWorksheetRepository.Update(connection, updatedWorksheet);
            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterWorksheetMetadataUpdated);
            cancellationToken.ThrowIfCancellationRequested();

            // 6. Commit boundary: everything above succeeds or rolls back together.
            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.BeforeCommit);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            committed = true;
            PhaseHook?.Invoke(DuckDbAtomicColumnDeletePhase.AfterCommit);

            return Array.AsReadOnly(reindexed);
        }
        catch (Exception primaryException)
        {
            if (!committed)
            {
                DuckDbTransactions.RollBackOrFault(
                    _database,
                    transaction,
                    primaryException,
                    BeforeRollbackHook ?? (PhaseHook is null ? null : () => PhaseHook.Invoke(DuckDbAtomicColumnDeletePhase.BeforeRollback)));
            }

            if (primaryException is DuckDBException duckException)
            {
                var translated = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The worksheet column deletion failed.",
                    duckException);
                DuckDbTransactions.CopyCleanupDiagnostics(duckException, translated);
                throw translated;
            }

            throw;
        }
    }
}
