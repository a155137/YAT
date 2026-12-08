using System.Globalization;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Domain.Entities;

namespace YAT.Infrastructure.Persistence.DuckDb;

// Test-only fault-injection phases for DuckDbAtomicWorksheetDeleter. Always null in production.
internal enum DuckDbAtomicWorksheetDeletePhase
{
    AfterGateAcquired,
    AfterTransactionBegin,
    AfterOwnershipValidated,
    AfterFirstBlockDropped,
    AfterRawDataDeleted,
    AfterMetadataDeleted,
    BeforeCommit,
    AfterCommit,
    BeforeRollback
}

// Single-transaction atomic worksheet deleter: validates worksheet & project ownership and bidirectional
// raw_block/raw_column/physical-table integrity, drops owned blk_* tables and catalog rows, deletes
// worksheet_column and worksheet metadata, updates project.updated_at, and preserves unrelated worksheet
// positions and data over a shared DuckDbProjectDatabase connection and serialization gate.
public sealed class DuckDbAtomicWorksheetDeleter : IAtomicWorksheetDeleter
{
    private readonly DuckDbProjectDatabase _database;
    private readonly TimeProvider _timeProvider;

    public DuckDbAtomicWorksheetDeleter(DuckDbProjectDatabase database, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _database = database;
        _timeProvider = timeProvider;
    }

    // Test-only fault-injection hooks. Always null in production.
    internal Action<DuckDbAtomicWorksheetDeletePhase>? PhaseHook { get; set; }

    internal Action? BeforeRollbackHook { get; set; }

    public Task<DeletedWorksheetResult> DeleteWorksheetAsync(
        Guid projectId,
        Guid worksheetId,
        CancellationToken cancellationToken = default)
    {
        var committed = false;
        try
        {
            if (projectId == Guid.Empty)
            {
                throw new ArgumentException("ProjectId must not be empty.", nameof(projectId));
            }

            if (worksheetId == Guid.Empty)
            {
                throw new ArgumentException("WorksheetId must not be empty.", nameof(worksheetId));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var result = _database.Execute(
                connection => DeleteWorksheetCore(connection, projectId, worksheetId, cancellationToken, out committed),
                cancellationToken);

            return Task.FromResult(result);
        }
        catch (OperationCanceledException canceledException) when (!committed && cancellationToken.IsCancellationRequested)
        {
            if (_database.IsFaulted)
            {
                var faulted = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The atomic worksheet deletion was canceled, but native cleanup failed and the project database is no longer usable.",
                    canceledException);
                DuckDbTransactions.CopyCleanupDiagnostics(canceledException, faulted);
                return Task.FromException<DeletedWorksheetResult>(faulted);
            }

            return Task.FromCanceled<DeletedWorksheetResult>(cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<DeletedWorksheetResult>(exception);
        }
    }

    private DeletedWorksheetResult DeleteWorksheetCore(
        DuckDBConnection connection,
        Guid projectId,
        Guid worksheetId,
        CancellationToken cancellationToken,
        out bool committed)
    {
        committed = false;

        PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterGateAcquired);
        cancellationToken.ThrowIfCancellationRequested();

        using var transaction = connection.BeginTransaction();
        try
        {
            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterTransactionBegin);
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Validate target worksheet existence and project ownership inside the transaction.
            var worksheet = DuckDbWorksheetRepository.GetById(connection, worksheetId)
                ?? throw new EntityNotFoundException(nameof(Worksheet), worksheetId);

            if (worksheet.ProjectId != projectId)
            {
                throw new RawDataStorageException(
                    $"Worksheet '{worksheetId}' belongs to project '{worksheet.ProjectId}', not '{projectId}'.");
            }

            var projectExists = Convert.ToInt64(
                DuckDbRawCatalog.Scalar(connection, "SELECT count(*) FROM project WHERE id = $project", ("project", projectId)),
                CultureInfo.InvariantCulture) > 0;
            if (!projectExists)
            {
                throw new RawDataStorageException($"Owning project '{projectId}' does not exist in project metadata.");
            }

            // 2. Gather complete resource inventory and validate bidirectional ownership before any destructive SQL.
            var worksheetColumnIds = DuckDbWorksheetColumnRepository
                .GetByWorksheetId(connection, worksheetId)
                .Select(c => c.Id)
                .ToHashSet();

            var ownedBlocks = QueryRawBlocksForWorksheet(connection, worksheetId);
            var ownedBlockMap = ownedBlocks.ToDictionary(b => b.BlockId);
            var ownedRawColumns = QueryRawColumnsForWorksheet(connection, worksheetId);

            // Every raw_column belonging to this worksheet must map to a known worksheet_column and an owned raw_block.
            foreach (var rawCol in ownedRawColumns)
            {
                if (!worksheetColumnIds.Contains(rawCol.ColumnId))
                {
                    throw new RawDataStorageException(
                        $"Raw column '{rawCol.ColumnId}' for worksheet '{worksheetId}' has no matching worksheet_column.");
                }

                if (!ownedBlockMap.ContainsKey(rawCol.BlockId))
                {
                    throw new RawDataStorageException(
                        $"Raw column '{rawCol.ColumnId}' for worksheet '{worksheetId}' references block '{rawCol.BlockId}' not owned by the worksheet.");
                }
            }

            // Reverse-ownership check: no target worksheet_column may be referenced by a raw_column owned by another worksheet
            // (even when that raw_column points to an unrelated block).
            var reverseForeignColCount = Convert.ToInt64(
                DuckDbRawCatalog.Scalar(
                    connection,
                    "SELECT count(*) FROM raw_column r JOIN worksheet_column wc ON wc.id = r.column_id " +
                    "WHERE wc.worksheet_id = $ws AND r.worksheet_id <> $ws",
                    ("ws", worksheetId)),
                CultureInfo.InvariantCulture);
            if (reverseForeignColCount > 0)
            {
                throw new RawDataStorageException(
                    $"Target worksheet '{worksheetId}' has {reverseForeignColCount} worksheet_column(s) referenced by raw_column row(s) belonging to another worksheet.");
            }

            // Validate every owned raw_block: canonical table name, no cross-worksheet references, no table aliases, physical existence.
            foreach (var block in ownedBlocks)
            {
                var expectedTable = DuckDbIdentifiers.BlockTable(block.BlockId);
                if (!string.Equals(block.TableName, expectedTable, StringComparison.Ordinal))
                {
                    throw new RawDataStorageException(
                        $"Raw block '{block.BlockId}' has non-canonical table name '{block.TableName}' (expected '{expectedTable}').");
                }

                var foreignColCount = Convert.ToInt64(
                    DuckDbRawCatalog.Scalar(
                        connection,
                        "SELECT count(*) FROM raw_column WHERE block_id = $block AND worksheet_id <> $ws",
                        ("block", block.BlockId),
                        ("ws", worksheetId)),
                    CultureInfo.InvariantCulture);
                if (foreignColCount > 0)
                {
                    throw new RawDataStorageException(
                        $"Raw block '{block.BlockId}' is referenced by {foreignColCount} raw_column row(s) belonging to another worksheet.");
                }

                var aliasCount = Convert.ToInt64(
                    DuckDbRawCatalog.Scalar(
                        connection,
                        "SELECT count(*) FROM raw_block WHERE table_name = $table AND block_id <> $block",
                        ("table", block.TableName),
                        ("block", block.BlockId)),
                    CultureInfo.InvariantCulture);
                if (aliasCount > 0)
                {
                    throw new RawDataStorageException(
                        $"Physical table '{block.TableName}' is aliased by another raw_block entry.");
                }

                if (!DuckDbProjectSchema.TableExists(connection, block.TableName))
                {
                    throw new RawDataStorageException(
                        $"Physical table '{block.TableName}' for raw_block '{block.BlockId}' is missing.");
                }
            }

            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterOwnershipValidated);
            cancellationToken.ThrowIfCancellationRequested();

            // 3. Delete raw_column catalog entries, drop owned physical block tables (strict, no IF EXISTS), and delete raw_block rows.
            if (ownedRawColumns.Count > 0)
            {
                DuckDbRawCatalog.Execute(
                    connection,
                    "DELETE FROM raw_column WHERE worksheet_id = $ws",
                    ("ws", worksheetId));
            }

            var droppedAny = false;
            foreach (var block in ownedBlocks)
            {
                DuckDbRawCatalog.Execute(connection, $"DROP TABLE {DuckDbIdentifiers.Quote(block.TableName)}");
                DuckDbRawCatalog.DeleteBlock(connection, block.BlockId);
                if (!droppedAny)
                {
                    droppedAny = true;
                    PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterFirstBlockDropped);
                }
            }

            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterRawDataDeleted);
            cancellationToken.ThrowIfCancellationRequested();

            // 4. Delete worksheet_column metadata, worksheet row (preserving unrelated worksheet positions), and update project.updated_at.
            DuckDbMetadata.Execute(
                connection,
                "DELETE FROM worksheet_column WHERE worksheet_id = $ws",
                ("ws", worksheetId));

            var deletedWorksheets = DuckDbMetadata.Execute(
                connection,
                "DELETE FROM worksheet WHERE id = $ws AND project_id = $proj",
                ("ws", worksheetId),
                ("proj", projectId));
            if (deletedWorksheets != 1)
            {
                throw new RawDataStorageException(
                    $"Expected to delete 1 worksheet row for '{worksheetId}', but deleted {deletedWorksheets}.");
            }

            var nowOffset = _timeProvider.GetUtcNow();
            var now = DuckDbMetadata.ToStoredTimestamp(nowOffset);
            var updatedProjects = DuckDbMetadata.Execute(
                connection,
                "UPDATE project SET updated_at = $updated WHERE id = $proj",
                ("updated", now),
                ("proj", projectId));
            if (updatedProjects != 1)
            {
                throw new RawDataStorageException(
                    $"Expected to update 1 project row for '{projectId}', but updated {updatedProjects}.");
            }

            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterMetadataDeleted);
            cancellationToken.ThrowIfCancellationRequested();

            // 5. Commit boundary: everything above succeeds or rolls back atomically.
            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.BeforeCommit);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            committed = true;
            PhaseHook?.Invoke(DuckDbAtomicWorksheetDeletePhase.AfterCommit);

            return new DeletedWorksheetResult(projectId, worksheetId, worksheet.Name, nowOffset);
        }
        catch (Exception primaryException)
        {
            if (!committed)
            {
                DuckDbTransactions.RollBackOrFault(
                    _database,
                    transaction,
                    primaryException,
                    BeforeRollbackHook ?? (PhaseHook is null ? null : () => PhaseHook.Invoke(DuckDbAtomicWorksheetDeletePhase.BeforeRollback)));
            }

            if (primaryException is DuckDBException duckException)
            {
                var translated = new ProjectStorageException(
                    ProjectStorageError.StorageFailure,
                    "The worksheet deletion failed.",
                    duckException);
                DuckDbTransactions.CopyCleanupDiagnostics(duckException, translated);
                throw translated;
            }

            throw;
        }
    }

    private sealed record OwnedRawBlock(Guid BlockId, string TableName, long RowCount);

    private sealed record OwnedRawColumn(Guid ColumnId, Guid BlockId);

    private static List<OwnedRawBlock> QueryRawBlocksForWorksheet(DuckDBConnection connection, Guid worksheetId)
    {
        var blocks = new List<OwnedRawBlock>();
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            "SELECT block_id, table_name, row_count FROM raw_block WHERE worksheet_id = $ws ORDER BY block_id",
            ("ws", worksheetId));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            blocks.Add(new OwnedRawBlock(reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return blocks;
    }

    private static List<OwnedRawColumn> QueryRawColumnsForWorksheet(DuckDBConnection connection, Guid worksheetId)
    {
        var cols = new List<OwnedRawColumn>();
        using var cmd = DuckDbRawCatalog.CreateCommand(
            connection,
            "SELECT column_id, block_id FROM raw_column WHERE worksheet_id = $ws",
            ("ws", worksheetId));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(new OwnedRawColumn(reader.GetGuid(0), reader.GetGuid(1)));
        }

        return cols;
    }
}
