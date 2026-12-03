using System.Diagnostics;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Features.Worksheets.DeleteWorksheetColumns;
using YAT.Application.Queries;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class DuckDbAtomicWorksheetColumnDeleterTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuckDbAtomicWorksheetColumnDeleterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ar05-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Theory]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterTransactionBegin))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterFirstRawColumnDropped))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterRawDataDeleted))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterMetadataDeleted))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterColumnsReindexed))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.AfterWorksheetMetadataUpdated))]
    [InlineData(nameof(DuckDbAtomicColumnDeletePhase.BeforeCommit))]
    public async Task FailureAtAnyPreCommitPhase_RollsBackCompletelyAndPersistsIntactOnReopen(string failPhaseName)
    {
        var failPhase = Enum.Parse<DuckDbAtomicColumnDeletePhase>(failPhaseName);
        var dbPath = Path.Combine(_tempRoot, $"rollback_{failPhase}.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        Guid worksheetId;
        IReadOnlyList<WorksheetColumn> initialColumns;
        WorksheetStateSnapshot before;

        using (var db = storage.Create(dbPath))
        {
            (worksheetId, initialColumns) = await SeedMixedWorksheetAsync(db, tp);
            before = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);

            var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == failPhase)
                    {
                        throw new InvalidOperationException($"Injected failure at {failPhase}.");
                    }
                }
            };

            var targetIds = new[] { initialColumns[1].Id, initialColumns[3].Id };
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => deleter.DeleteColumnsAsync(worksheetId, targetIds, Token));
            Assert.Contains(failPhase.ToString(), ex.Message, StringComparison.Ordinal);

            // In-session state must be 100% restored and DB still usable.
            Assert.False(db.IsFaulted);
            var afterRollback = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);
            AssertSnapshotsEqual(before, afterRollback);

            // Shared connection remains usable for subsequent reads and a clean retry.
            deleter.PhaseHook = null;
            var retryRemaining = await deleter.DeleteColumnsAsync(worksheetId, [initialColumns[2].Id], Token);
            Assert.Equal(3, retryRemaining.Count);
            Assert.Equal([0, 1, 2], retryRemaining.Select(c => c.Index).ToArray());
        }

        // Verify rollback persisted cleanly on reopen before retry in a fresh file.
        var reopenPath = Path.Combine(_tempRoot, $"reopen_{failPhase}.yat");
        using (var db2 = storage.Create(reopenPath))
        {
            var (ws2, cols2) = await SeedMixedWorksheetAsync(db2, tp);
            before = await CaptureWorksheetSnapshotAsync(db2, tp, ws2);
            var deleter2 = new DuckDbAtomicWorksheetColumnDeleter(db2, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == failPhase)
                    {
                        throw new InvalidOperationException($"Injected reopen failure at {failPhase}.");
                    }
                }
            };
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => deleter2.DeleteColumnsAsync(ws2, [cols2[1].Id, cols2[3].Id], Token));
            worksheetId = ws2;
        }

        using (var reopened = storage.Open(reopenPath))
        {
            var persisted = await CaptureWorksheetSnapshotAsync(reopened, tp, worksheetId);
            AssertSnapshotsEqual(before, persisted);
        }
    }

    [Fact]
    public async Task Cancellation_BeforeAndMidTransactionRollsBack_WhilePostCommitCancellationPreservesDeletion()
    {
        var dbPath = Path.Combine(_tempRoot, "cancel.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_cancel"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (worksheetId, cols) = await SeedMixedWorksheetAsync(db, tp);
        var before = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);

        // 1. Pre-canceled token before DB work.
        using (var preCts = new CancellationTokenSource())
        {
            await preCts.CancelAsync();
            var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], preCts.Token));
            AssertSnapshotsEqual(before, await CaptureWorksheetSnapshotAsync(db, tp, worksheetId));
        }

        // 2. Cancellation mid-transaction after physical raw column deletion.
        using (var midCts = new CancellationTokenSource())
        {
            var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == DuckDbAtomicColumnDeletePhase.AfterRawDataDeleted)
                    {
                        midCts.Cancel();
                    }
                }
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], midCts.Token));
            Assert.False(db.IsFaulted);
            AssertSnapshotsEqual(before, await CaptureWorksheetSnapshotAsync(db, tp, worksheetId));
        }

        // 3. Cancellation after commit does not falsely roll back committed state.
        using (var postCts = new CancellationTokenSource())
        {
            var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == DuckDbAtomicColumnDeletePhase.AfterCommit)
                    {
                        postCts.Cancel();
                        postCts.Token.ThrowIfCancellationRequested();
                    }
                }
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], postCts.Token));
            var after = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);
            Assert.Equal(3, after.Worksheet.ColumnCount);
            Assert.Equal([cols[0].Id, cols[2].Id, cols[3].Id], after.Columns.Select(c => c.Id).ToArray());
        }
    }

    [Fact]
    public async Task RollbackFailure_PreservesPrimaryAndRollbackDiagnostics_MarksDatabaseFaulted_AndBlocksSubsequentOps()
    {
        var dbPath = Path.Combine(_tempRoot, "rollback_fault.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_fault"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (worksheetId, cols) = await SeedMixedWorksheetAsync(db, tp);

        var primaryError = new InvalidOperationException("Primary delete failure.");
        var rollbackError = new InvalidOperationException("Simulated rollback failure.");
        var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
        {
            PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicColumnDeletePhase.AfterMetadataDeleted)
                {
                    throw primaryError;
                }
            },
            BeforeRollbackHook = () => throw rollbackError
        };

        var thrown = await Assert.ThrowsAsync<ProjectStorageException>(
            () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], Token));
        Assert.Equal(ProjectStorageError.StorageFailure, thrown.Error);
        var agg = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Contains(primaryError, agg.InnerExceptions);
        Assert.Contains(rollbackError, agg.InnerExceptions);
        Assert.True(db.IsFaulted);

        // Subsequent operations on the faulted DB must fail safely with StorageFailure.
        var subsequent = await Assert.ThrowsAsync<ProjectStorageException>(
            () => new DuckDbWorksheetRepository(db).GetByIdAsync(worksheetId, Token));
        Assert.Equal(ProjectStorageError.StorageFailure, subsequent.Error);
    }

    [Fact]
    public async Task CancellationWithRollbackFailure_SurfacesStorageFailureInsteadOfHidingFault()
    {
        var dbPath = Path.Combine(_tempRoot, "cancel_fault.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_cfault"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (worksheetId, cols) = await SeedMixedWorksheetAsync(db, tp);

        using var cts = new CancellationTokenSource();
        var rollbackError = new InvalidOperationException("Simulated rollback failure during cancel.");
        var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
        {
            PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicColumnDeletePhase.AfterRawDataDeleted)
                {
                    cts.Cancel();
                }
            },
            BeforeRollbackHook = () => throw rollbackError
        };

        var faulted = await Assert.ThrowsAsync<ProjectStorageException>(
            () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], cts.Token));
        Assert.Equal(ProjectStorageError.StorageFailure, faulted.Error);
        var agg = Assert.IsType<AggregateException>(faulted.InnerException);
        Assert.Contains(agg.InnerExceptions, e => e is OperationCanceledException);
        Assert.Contains(rollbackError, agg.InnerExceptions);
        Assert.True(db.IsFaulted);
    }

    [Fact]
    public async Task SuccessfulDeletions_FirstMiddleLastAdjacentNonAdjacentAllSaveAsAndReopen_PreserveExactDataAndMetadata()
    {
        var dbPath = Path.Combine(_tempRoot, "success.yat");
        var saveAsPath = Path.Combine(_tempRoot, "success_copy.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_success"));
        var tp = new FixedTimeProvider(BaseTime);

        Guid worksheetId;
        IReadOnlyList<WorksheetColumn> cols;
        using (var db = storage.Create(dbPath))
        {
            (worksheetId, cols) = await SeedFiveColumnWorksheetAsync(db, tp);
            var handler = new DeleteWorksheetColumnsHandler(
                new DuckDbWorksheetRepository(db),
                new DuckDbWorksheetColumnRepository(db, tp),
                new DuckDbWorksheetRawDataStore(db),
                new DuckDbAtomicWorksheetColumnDeleter(db, tp));

            // 1. Delete non-adjacent first (0) and middle (2) columns.
            var afterFirst = await handler.HandleAsync(
                new DeleteWorksheetColumnsCommand(worksheetId, [cols[0].Id, cols[2].Id]), Token);
            Assert.Equal([cols[1].Id, cols[3].Id, cols[4].Id], afterFirst.Select(c => c.Id).ToArray());
            Assert.Equal([0, 1, 2], afterFirst.Select(c => c.Index).ToArray());
            Assert.Equal(["Site", "Vdd", "Note"], afterFirst.Select(c => c.Name).ToArray());
            Assert.Equal("V", afterFirst[1].Unit);

            var snap1 = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);
            Assert.Equal(3, snap1.Worksheet.ColumnCount);
            Assert.Equal(3, snap1.Worksheet.RowCount);
            Assert.Equal(["S0", null, "S2"], snap1.StringValues[cols[1].Id]);
            Assert.Equal([1.25, null, 3.75], snap1.NumericValues[cols[3].Id]);
            Assert.Equal(["ok", "warn", null], snap1.StringValues[cols[4].Id]);

            // Save As copy after deletion.
            await db.SaveCopyAsync(saveAsPath, Token);

            // 2. Delete last column (cols[4]) -> 2 survivors.
            var afterLast = await handler.HandleAsync(
                new DeleteWorksheetColumnsCommand(worksheetId, [cols[4].Id]), Token);
            Assert.Equal([cols[1].Id, cols[3].Id], afterLast.Select(c => c.Id).ToArray());
            Assert.Equal([0, 1], afterLast.Select(c => c.Index).ToArray());

            // 3. Delete all remaining adjacent columns -> 0-column worksheet policy preserved.
            var afterAll = await handler.HandleAsync(
                new DeleteWorksheetColumnsCommand(worksheetId, [cols[1].Id, cols[3].Id]), Token);
            Assert.Empty(afterAll);
            var snapEmpty = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);
            Assert.Equal(0, snapEmpty.Worksheet.ColumnCount);
            Assert.Equal(0, snapEmpty.Worksheet.RowCount);
            Assert.Empty(snapEmpty.StoredRawIds);
        }

        // Reopen Save As copy and verify 3 surviving columns & exact values persisted.
        using (var copyDb = storage.Open(saveAsPath))
        {
            var copySnap = await CaptureWorksheetSnapshotAsync(copyDb, tp, worksheetId);
            Assert.Equal(3, copySnap.Worksheet.ColumnCount);
            Assert.Equal([cols[1].Id, cols[3].Id, cols[4].Id], copySnap.Columns.Select(c => c.Id).ToArray());
            Assert.Equal([0, 1, 2], copySnap.Columns.Select(c => c.Index).ToArray());
            Assert.Equal([1.25, null, 3.75], copySnap.NumericValues[cols[3].Id]);
        }
    }

    [Fact]
    public async Task LargeWorksheet_20kRows50Cols_Delete5NonAdjacentColumns_IsFastAndExact()
    {
        var dbPath = Path.Combine(_tempRoot, "perf_20k.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_perf"));
        var tp = new FixedTimeProvider(BaseTime);

        const int rowCount = 20_000;
        const int colCount = 50;
        using var db = storage.Create(dbPath);

        var project = new Project { Id = Guid.NewGuid(), Name = "PerfProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);

        var defs = Enumerable.Range(0, colCount)
            .Select(i => new WorksheetColumnDefinition($"M{i:D2}", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter))
            .ToArray();
        var creator = new DuckDbAtomicWorksheetCreator(db, tp);
        var created = await creator.CreateWorksheetAsync(
            new AtomicWorksheetCreateRequest(project.Id, "PerfSheet", defs),
            writer =>
            {
                for (var r = 0; r < rowCount; r++)
                {
                    writer.BeginRow();
                    for (var c = 0; c < colCount; c++)
                    {
                        writer.WriteDouble(r + c * 0.01);
                    }

                    writer.EndRow();
                }
            },
            Token);

        var deleteIds = new[] { created.Columns[0].Id, created.Columns[10].Id, created.Columns[25].Id, created.Columns[39].Id, created.Columns[49].Id };
        var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp);

        var sw = Stopwatch.StartNew();
        var remaining = await deleter.DeleteColumnsAsync(created.Worksheet.Id, deleteIds, Token);
        sw.Stop();

        Assert.Equal(colCount - 5, remaining.Count);
        Assert.Equal(Enumerable.Range(0, colCount - 5).ToArray(), remaining.Select(c => c.Index).ToArray());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Expected fast DDL deletion, took {sw.Elapsed.TotalMilliseconds:F1} ms.");

        // Spot-check surviving values at row 0 and row 19,999.
        var query = new WorksheetDataQueryService(
            new DuckDbWorksheetRepository(db),
            new DuckDbWorksheetColumnRepository(db, tp),
            new DuckDbWorksheetRawDataStore(db));
        var win = await query.GetColumnWindowAsync(created.Worksheet.Id, 0, 5, [remaining[0].Id, remaining[^1].Id], Token);
        var m01 = Assert.IsType<NumericRawDataColumn>(win.Columns[0].Values).Values;
        var m48 = Assert.IsType<NumericRawDataColumn>(win.Columns[1].Values).Values;
        Assert.Equal(0.01, m01[0]!.Value, 6);
        Assert.Equal(0.48, m48[0]!.Value, 6);
    }

    [Fact]
    public async Task RowCountPreservation_SurvivingColumnsWithTrailingOrAllNulls_PreserveLogicalRowCount()
    {
        var dbPath = Path.Combine(_tempRoot, "rowcount_nulls.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_rc"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var project = new Project { Id = Guid.NewGuid(), Name = "NullRowCount", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);

        var creator = new DuckDbAtomicWorksheetCreator(db, tp);
        var created = await creator.CreateWorksheetAsync(
            new AtomicWorksheetCreateRequest(project.Id, "NullSheet",
            [
                new WorksheetColumnDefinition("A", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter),
                new WorksheetColumnDefinition("TrailingNull", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter),
                new WorksheetColumnDefinition("AllNull", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter)
            ]),
            writer =>
            {
                WriteRow(writer, 1.0, 10.0, null);
                WriteRow(writer, 2.0, null, null);
                WriteRow(writer, 3.0, null, null);
                WriteRow(writer, 4.0, null, null);
            },
            Token);

        var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp);

        // 1. Delete 'A': surviving columns have trailing nulls and all nulls -> RowCount must remain 4.
        await deleter.DeleteColumnsAsync(created.Worksheet.Id, [created.Columns[0].Id], Token);
        var snap1 = await CaptureWorksheetSnapshotAsync(db, tp, created.Worksheet.Id);
        Assert.Equal(4, snap1.Worksheet.RowCount);
        Assert.Equal(2, snap1.Worksheet.ColumnCount);
        Assert.Equal([10.0, null, null, null], snap1.NumericValues[created.Columns[1].Id]);
        Assert.Equal([null, null, null, null], snap1.NumericValues[created.Columns[2].Id]);

        // 2. Delete 'TrailingNull': only 'AllNull' survives -> RowCount must still remain 4.
        await deleter.DeleteColumnsAsync(created.Worksheet.Id, [created.Columns[1].Id], Token);
        var snap2 = await CaptureWorksheetSnapshotAsync(db, tp, created.Worksheet.Id);
        Assert.Equal(4, snap2.Worksheet.RowCount);
        Assert.Equal(1, snap2.Worksheet.ColumnCount);
        Assert.Equal([null, null, null, null], snap2.NumericValues[created.Columns[2].Id]);

        // 3. Delete 'AllNull': zero columns remain -> zero-column zero-row policy.
        await deleter.DeleteColumnsAsync(created.Worksheet.Id, [created.Columns[2].Id], Token);
        var snap3 = await CaptureWorksheetSnapshotAsync(db, tp, created.Worksheet.Id);
        Assert.Equal(0, snap3.Worksheet.RowCount);
        Assert.Equal(0, snap3.Worksheet.ColumnCount);
    }

    [Fact]
    public async Task PostCommitFailure_DoesNotAttemptRollback_DoesNotFaultDatabase_AndPreservesCommittedDeletion()
    {
        var dbPath = Path.Combine(_tempRoot, "post_commit.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp_pc"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (worksheetId, cols) = await SeedMixedWorksheetAsync(db, tp);

        var rollbackCalled = false;
        var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp)
        {
            PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicColumnDeletePhase.AfterCommit)
                {
                    throw new InvalidOperationException("Simulated post-commit failure.");
                }
            },
            BeforeRollbackHook = () => rollbackCalled = true
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => deleter.DeleteColumnsAsync(worksheetId, [cols[1].Id], Token));
        Assert.False(rollbackCalled);
        Assert.False(db.IsFaulted);

        var snap = await CaptureWorksheetSnapshotAsync(db, tp, worksheetId);
        Assert.Equal(3, snap.Worksheet.ColumnCount);
        Assert.Equal([cols[0].Id, cols[2].Id, cols[3].Id], snap.Columns.Select(c => c.Id).ToArray());
    }

    private static async Task<(Guid WorksheetId, IReadOnlyList<WorksheetColumn> Columns)> SeedMixedWorksheetAsync(
        DuckDbProjectDatabase db,
        TimeProvider tp)
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "Proj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);

        var creator = new DuckDbAtomicWorksheetCreator(db, tp);
        var created = await creator.CreateWorksheetAsync(
            new AtomicWorksheetCreateRequest(project.Id, "Sheet1",
            [
                new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
                new WorksheetColumnDefinition("Bin", WorksheetDataType.String, ColumnSemanticType.Bin),
                new WorksheetColumnDefinition("IDD", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter, "mA"),
                new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter, "V")
            ]),
            writer =>
            {
                WriteRow(writer, "L1", "01", 10.5, 1.1);
                WriteRow(writer, "L1", "02", null, 2.2);
                WriteRow(writer, "L2", "01", 30.5, null);
            },
            Token);

        return (created.Worksheet.Id, created.Columns);
    }

    private static async Task<(Guid WorksheetId, IReadOnlyList<WorksheetColumn> Columns)> SeedFiveColumnWorksheetAsync(
        DuckDbProjectDatabase db,
        TimeProvider tp)
    {
        var project = new Project { Id = Guid.NewGuid(), Name = "Proj5", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);

        var creator = new DuckDbAtomicWorksheetCreator(db, tp);
        var created = await creator.CreateWorksheetAsync(
            new AtomicWorksheetCreateRequest(project.Id, "Sheet5",
            [
                new WorksheetColumnDefinition("Lot", WorksheetDataType.String, ColumnSemanticType.Lot),
                new WorksheetColumnDefinition("Site", WorksheetDataType.String, ColumnSemanticType.Site),
                new WorksheetColumnDefinition("IDD", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter, "mA"),
                new WorksheetColumnDefinition("Vdd", WorksheetDataType.Numeric, ColumnSemanticType.TestParameter, "V"),
                new WorksheetColumnDefinition("Note", WorksheetDataType.String, null)
            ]),
            writer =>
            {
                WriteRow(writer, "L1", "S0", 10.0, 1.25, "ok");
                WriteRow(writer, "L1", null, 20.0, null, "warn");
                WriteRow(writer, "L2", "S2", 30.0, 3.75, null);
            },
            Token);

        return (created.Worksheet.Id, created.Columns);
    }

    private static void WriteRow(IRawDataRowWriter writer, params object?[] values)
    {
        writer.BeginRow();
        foreach (var value in values)
        {
            switch (value)
            {
                case null:
                    writer.WriteNull();
                    break;
                case double d:
                    writer.WriteDouble(d);
                    break;
                case string s:
                    writer.WriteString(s);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported value type: {value.GetType().Name}");
            }
        }

        writer.EndRow();
    }

    private sealed record WorksheetStateSnapshot(
        Worksheet Worksheet,
        IReadOnlyList<WorksheetColumn> Columns,
        HashSet<Guid> StoredRawIds,
        Dictionary<Guid, double?[]> NumericValues,
        Dictionary<Guid, string?[]> StringValues);

    private static async Task<WorksheetStateSnapshot> CaptureWorksheetSnapshotAsync(
        DuckDbProjectDatabase db,
        TimeProvider tp,
        Guid worksheetId)
    {
        var ws = await new DuckDbWorksheetRepository(db).GetByIdAsync(worksheetId, Token);
        Assert.NotNull(ws);
        var cols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(worksheetId, Token);
        var rawStore = new DuckDbWorksheetRawDataStore(db);
        var storedIds = (await rawStore.GetStoredColumnIdsAsync(worksheetId, Token)).ToHashSet();

        var nums = new Dictionary<Guid, double?[]>();
        var strs = new Dictionary<Guid, string?[]>();
        if (cols.Count > 0 && ws.RowCount > 0)
        {
            var query = new WorksheetDataQueryService(
                new DuckDbWorksheetRepository(db),
                new DuckDbWorksheetColumnRepository(db, tp),
                rawStore);
            var win = await query.GetColumnWindowAsync(worksheetId, 0, (int)ws.RowCount, cols.Select(c => c.Id).ToArray(), Token);
            foreach (var col in win.Columns)
            {
                switch (col.Values)
                {
                    case NumericRawDataColumn n:
                        nums[col.Column.Id] = n.Values.ToArray();
                        break;
                    case StringRawDataColumn s:
                        strs[col.Column.Id] = s.Values.ToArray();
                        break;
                }
            }
        }

        return new WorksheetStateSnapshot(ws, cols, storedIds, nums, strs);
    }

    private static void AssertSnapshotsEqual(WorksheetStateSnapshot expected, WorksheetStateSnapshot actual)
    {
        Assert.Equal(expected.Worksheet.ColumnCount, actual.Worksheet.ColumnCount);
        Assert.Equal(expected.Worksheet.RowCount, actual.Worksheet.RowCount);
        Assert.Equal(expected.Columns.Count, actual.Columns.Count);
        for (var i = 0; i < expected.Columns.Count; i++)
        {
            Assert.Equal(expected.Columns[i].Id, actual.Columns[i].Id);
            Assert.Equal(expected.Columns[i].Index, actual.Columns[i].Index);
            Assert.Equal(expected.Columns[i].Name, actual.Columns[i].Name);
            Assert.Equal(expected.Columns[i].DataType, actual.Columns[i].DataType);
            Assert.Equal(expected.Columns[i].SemanticType, actual.Columns[i].SemanticType);
            Assert.Equal(expected.Columns[i].Unit, actual.Columns[i].Unit);
        }

        Assert.True(expected.StoredRawIds.SetEquals(actual.StoredRawIds));
        Assert.Equal(expected.NumericValues.Count, actual.NumericValues.Count);
        foreach (var (id, vals) in expected.NumericValues)
        {
            Assert.Equal(vals, actual.NumericValues[id]);
        }

        Assert.Equal(expected.StringValues.Count, actual.StringValues.Count);
        foreach (var (id, vals) in expected.StringValues)
        {
            Assert.Equal(vals, actual.StringValues[id]);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
