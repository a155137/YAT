using System.Diagnostics;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Ingestion;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class DuckDbAtomicWorksheetPasteExecutorTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuckDbAtomicWorksheetPasteExecutorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ar06-tests-" + Guid.NewGuid().ToString("N"));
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
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterTransactionBegin))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterPrepare))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterRawTableCreate))]
    [InlineData(nameof(DuckDbAtomicPastePhase.BeforeAppenderClose))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterAppenderClose))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterRawCatalogUpdate))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterRetireReplacedStorage))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterColumnMetadataSaved))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterWorksheetMetadataUpdated))]
    [InlineData(nameof(DuckDbAtomicPastePhase.BeforeCommit))]
    public async Task StreamingOverwriteAndExtend_FailureAtAnyPreCommitPhase_RollsBackCompletelyAndPersistsIntactOnReopen(string failPhaseName)
    {
        var failPhase = Enum.Parse<DuckDbAtomicPastePhase>(failPhaseName);
        var dbPath = Path.Combine(_tempRoot, $"stream_rollback_{failPhase}.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        const string overwriteAndExtendText =
            "LotNew\tVthNew\tAddedCol\n" +
            "L9\t0.91\t100\n" +
            "L8\t\t200\n" +
            "L7\t0.73\t\n" +
            "L6\t0.64\t400\n";

        Guid targetWsId;
        Guid otherWsId;
        FullDbSnapshot beforeTarget;
        FullDbSnapshot beforeOther;

        using (var db = storage.Create(dbPath))
        {
            (targetWsId, otherWsId) = await SeedTwoWorksheetsAsync(db, tp);
            beforeTarget = await CaptureSnapshotAsync(db, tp, targetWsId);
            beforeOther = await CaptureSnapshotAsync(db, tp, otherWsId);

            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == failPhase)
                    {
                        throw new InvalidOperationException($"Injected streaming paste failure at {failPhase}.");
                    }
                }
            };
            var service = CreatePasteService(db, tp, executor);
            var existingCols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(targetWsId, Token);
            var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
                .PlanFromText(targetWsId, existingCols, startColumnIndex: 1, overwriteAndExtendText, Token);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.ExecuteFromTextAsync(plan, overwriteAndExtendText, Token));
            Assert.Contains(failPhase.ToString(), ex.Message, StringComparison.Ordinal);

            // In-session state must be 100% unchanged and DB still usable.
            Assert.False(db.IsFaulted);
            AssertSnapshotsEqual(beforeTarget, await CaptureSnapshotAsync(db, tp, targetWsId));
            AssertSnapshotsEqual(beforeOther, await CaptureSnapshotAsync(db, tp, otherWsId));

            // Shared connection remains usable for a clean retry.
            executor.PhaseHook = null;
            var retryResult = await service.ExecuteFromTextAsync(plan, overwriteAndExtendText, Token);
            Assert.Equal(4, retryResult.RowCount);
            Assert.Equal(3, retryResult.Columns.Count);
        }

        // Verify rollback persisted cleanly across close & reopen on a fresh file without retry.
        var reopenPath = Path.Combine(_tempRoot, $"stream_reopen_{failPhase}.yat");
        using (var db2 = storage.Create(reopenPath))
        {
            (targetWsId, otherWsId) = await SeedTwoWorksheetsAsync(db2, tp);
            beforeTarget = await CaptureSnapshotAsync(db2, tp, targetWsId);
            beforeOther = await CaptureSnapshotAsync(db2, tp, otherWsId);

            var executor2 = new DuckDbAtomicWorksheetPasteExecutor(db2, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == failPhase)
                    {
                        throw new InvalidOperationException($"Injected reopen failure at {failPhase}.");
                    }
                }
            };
            var service2 = CreatePasteService(db2, tp, executor2);
            var existingCols = await new DuckDbWorksheetColumnRepository(db2, tp).GetByWorksheetIdAsync(targetWsId, Token);
            var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
                .PlanFromText(targetWsId, existingCols, startColumnIndex: 1, overwriteAndExtendText, Token);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service2.ExecuteFromTextAsync(plan, overwriteAndExtendText, Token));
        }

        using (var reopened = storage.Open(reopenPath))
        {
            AssertSnapshotsEqual(beforeTarget, await CaptureSnapshotAsync(reopened, tp, targetWsId));
            AssertSnapshotsEqual(beforeOther, await CaptureSnapshotAsync(reopened, tp, otherWsId));
        }
    }

    [Theory]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterRawTableCreate))]
    [InlineData(nameof(DuckDbAtomicPastePhase.BeforeAppenderClose))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterRawCatalogUpdate))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterColumnMetadataSaved))]
    [InlineData(nameof(DuckDbAtomicPastePhase.AfterWorksheetMetadataUpdated))]
    [InlineData(nameof(DuckDbAtomicPastePhase.BeforeCommit))]
    public async Task EmptyWorksheetPaste_FailureBeforeCommit_LeavesNoOrphanColumnsOrBlocksOnReopen(string failPhaseName)
    {
        var failPhase = Enum.Parse<DuckDbAtomicPastePhase>(failPhaseName);
        var dbPath = Path.Combine(_tempRoot, $"empty_rollback_{failPhase}.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        const string text = "Die\tVth\tNotes\n1\t0.42\tOK\n2\t\t\n";
        Guid wsId;
        FullDbSnapshot before;

        using (var db = storage.Create(dbPath))
        {
            wsId = await SeedEmptyWorksheetAsync(db, tp);
            before = await CaptureSnapshotAsync(db, tp, wsId);

            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp)
            {
                PhaseHook = phase =>
                {
                    if (phase == failPhase)
                    {
                        throw new InvalidOperationException($"Injected empty-paste failure at {failPhase}.");
                    }
                }
            };
            var service = CreatePasteService(db, tp, executor);
            var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
                .PlanFromText(wsId, [], startColumnIndex: 0, text, Token);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.ExecuteFromTextAsync(plan, text, Token));

            Assert.False(db.IsFaulted);
            AssertSnapshotsEqual(before, await CaptureSnapshotAsync(db, tp, wsId));
        }

        using (var reopened = storage.Open(dbPath))
        {
            var persisted = await CaptureSnapshotAsync(reopened, tp, wsId);
            AssertSnapshotsEqual(before, persisted);
            Assert.Empty(persisted.Columns);
            Assert.Empty(persisted.PhysicalBlockTables);
            Assert.Equal(0, persisted.Worksheet.RowCount);
            Assert.Equal(0, persisted.Worksheet.ColumnCount);
        }
    }

    [Fact]
    public async Task BlockPaste_FailureAfterPartialRowsAndAfterColumnMetadata_RollsBackCompletely()
    {
        var dbPath = Path.Combine(_tempRoot, "block_partial_rows.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        const string text = "A\tB\n10\t20\n30\t40\n50\t60\n";
        Guid wsId;
        FullDbSnapshot before;

        using (var db = storage.Create(dbPath))
        {
            (wsId, _) = await SeedTwoWorksheetsAsync(db, tp);
            before = await CaptureSnapshotAsync(db, tp, wsId);

            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp)
            {
                BeforeAppendRowHook = rowIndex =>
                {
                    if (rowIndex == 2)
                    {
                        throw new InvalidOperationException("Injected partial-row failure at row 2.");
                    }
                }
            };
            var service = CreatePasteService(db, tp, executor);
            var existingCols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(wsId, Token);
            var parsed = new TabularTextParser().Parse(text);
            var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector()).Plan(wsId, existingCols, 0, parsed);

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan, parsed, Token));
            Assert.False(db.IsFaulted);
            AssertSnapshotsEqual(before, await CaptureSnapshotAsync(db, tp, wsId));

            // Also test failure after column metadata saved in block mode.
            executor.BeforeAppendRowHook = null;
            executor.PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicPastePhase.AfterColumnMetadataSaved)
                {
                    throw new InvalidOperationException("Injected block metadata failure.");
                }
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan, parsed, Token));
            Assert.False(db.IsFaulted);
            AssertSnapshotsEqual(before, await CaptureSnapshotAsync(db, tp, wsId));
        }

        using (var reopened = storage.Open(dbPath))
        {
            AssertSnapshotsEqual(before, await CaptureSnapshotAsync(reopened, tp, wsId));
        }
    }

    [Fact]
    public async Task Cancellation_PreWorkAndMidTransactionRollBack_WhilePostCommitCancellationPreservesCommittedPaste()
    {
        var dbPath = Path.Combine(_tempRoot, "cancellation_boundaries.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        const string text = "C_New1\tC_New2\n101\tX1\n102\tX2\n";
        Guid wsId;

        using (var db = storage.Create(dbPath))
        {
            (wsId, _) = await SeedTwoWorksheetsAsync(db, tp);
            var before = await CaptureSnapshotAsync(db, tp, wsId);
            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
            var service = CreatePasteService(db, tp, executor);
            var existingCols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(wsId, Token);
            var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
                .PlanFromText(wsId, existingCols, startColumnIndex: 1, text, Token);

            // 1. Pre-work cancellation.
            using (var preCts = new CancellationTokenSource())
            {
                preCts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => service.ExecuteFromTextAsync(plan, text, preCts.Token));
                Assert.False(db.IsFaulted);
                AssertSnapshotsEqual(before, await CaptureSnapshotAsync(db, tp, wsId));
            }

            // 2. Mid-transaction cancellation at multiple phases.
            foreach (var cancelPhase in new[]
            {
                DuckDbAtomicPastePhase.AfterRawTableCreate,
                DuckDbAtomicPastePhase.BeforeAppenderClose,
                DuckDbAtomicPastePhase.AfterColumnMetadataSaved,
                DuckDbAtomicPastePhase.BeforeCommit
            })
            {
                using var midCts = new CancellationTokenSource();
                executor.PhaseHook = phase =>
                {
                    if (phase == cancelPhase)
                    {
                        midCts.Cancel();
                    }
                };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => service.ExecuteFromTextAsync(plan, text, midCts.Token));
                Assert.False(db.IsFaulted);
                AssertSnapshotsEqual(before, await CaptureSnapshotAsync(db, tp, wsId));
            }

            // 3. Post-commit cancellation: must NOT roll back and must return committed result.
            using (var postCts = new CancellationTokenSource())
            {
                executor.PhaseHook = phase =>
                {
                    if (phase == DuckDbAtomicPastePhase.AfterCommit)
                    {
                        postCts.Cancel();
                    }
                };

                var committedResult = await service.ExecuteFromTextAsync(plan, text, postCts.Token);
                Assert.True(postCts.IsCancellationRequested);
                Assert.Equal(2, committedResult.RowCount);
                Assert.Equal(["C_New1", "C_New2"], committedResult.Columns.Select(c => c.Name).ToArray());
                Assert.False(db.IsFaulted);
            }
        }

        // Verify post-commit state survived reopen.
        using (var reopened = storage.Open(dbPath))
        {
            var persisted = await CaptureSnapshotAsync(reopened, tp, wsId);
            Assert.Equal(["Site", "C_New1", "C_New2"], persisted.Columns.Select(c => c.Name).ToArray());
            Assert.Equal(3, persisted.Worksheet.ColumnCount);
            Assert.Equal(3, persisted.Worksheet.RowCount);
        }
    }

    [Fact]
    public async Task SimulatedManagedRollbackFailure_PreservesPrimaryAndRollbackExceptionsAndFaultsDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "rollback_fault.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (wsId, _) = await SeedTwoWorksheetsAsync(db, tp);

        var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp)
        {
            PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicPastePhase.AfterColumnMetadataSaved)
                {
                    throw new InvalidOperationException("Primary paste failure.");
                }
            },
            BeforeRollbackHook = () => throw new IOException("Simulated managed rollback failure.")
        };

        var service = CreatePasteService(db, tp, executor);
        var existingCols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(wsId, Token);
        const string text = "X\n1\n2\n";
        var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
            .PlanFromText(wsId, existingCols, startColumnIndex: 0, text, Token);

        var storageEx = await Assert.ThrowsAsync<ProjectStorageException>(
            () => service.ExecuteFromTextAsync(plan, text, Token));

        Assert.Equal(ProjectStorageError.StorageFailure, storageEx.Error);
        var agg = Assert.IsType<AggregateException>(storageEx.InnerException);
        Assert.Contains(agg.InnerExceptions, e => e is InvalidOperationException && e.Message.Contains("Primary paste failure."));
        Assert.Contains(agg.InnerExceptions, e => e is IOException && e.Message.Contains("Simulated managed rollback failure."));
        Assert.True(db.IsFaulted);

        // Subsequent operations on the shared database must fail with StorageFailure.
        var subsequent = await Assert.ThrowsAsync<ProjectStorageException>(
            () => new DuckDbWorksheetRepository(db).GetByIdAsync(wsId, Token));
        Assert.Equal(ProjectStorageError.StorageFailure, subsequent.Error);
    }

    [Fact]
    public async Task SimulatedManagedRollbackFailureDuringCancellation_DoesNotHideStorageFailure()
    {
        var dbPath = Path.Combine(_tempRoot, "cancel_rollback_fault.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (wsId, _) = await SeedTwoWorksheetsAsync(db, tp);

        using var cts = new CancellationTokenSource();
        var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp)
        {
            PhaseHook = phase =>
            {
                if (phase == DuckDbAtomicPastePhase.BeforeCommit)
                {
                    cts.Cancel();
                }
            },
            BeforeRollbackHook = () => throw new IOException("Simulated rollback failure during cancellation.")
        };

        var service = CreatePasteService(db, tp, executor);
        var existingCols = await new DuckDbWorksheetColumnRepository(db, tp).GetByWorksheetIdAsync(wsId, Token);
        const string text = "X\n1\n";
        var plan = new WorksheetPastePlanner(new ColumnDataTypeDetector())
            .PlanFromText(wsId, existingCols, startColumnIndex: 0, text, Token);

        var storageEx = await Assert.ThrowsAsync<ProjectStorageException>(
            () => service.ExecuteFromTextAsync(plan, text, cts.Token));

        Assert.Equal(ProjectStorageError.StorageFailure, storageEx.Error);
        Assert.True(db.IsFaulted);
    }

    [Fact]
    public async Task SuccessfulPasteRegression_AppendOverwriteRepeatedAndAfterAr05Deletion_PersistsAcrossReopen()
    {
        var dbPath = Path.Combine(_tempRoot, "regression_full.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        Guid wsId;
        Guid col0Id;
        Guid col1Id;

        using (var db = storage.Create(dbPath))
        {
            wsId = await SeedEmptyWorksheetAsync(db, tp);
            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
            var service = CreatePasteService(db, tp, executor);
            var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
            var planner = new WorksheetPastePlanner(new ColumnDataTypeDetector());

            // 1. Paste into empty worksheet with numeric, string, missing cells, and trailing empty cells.
            const string initial = "Die\tLot\tVth\n1\tL1\t0.41\n2\t\t\n3\tL3\t0.43\n";
            var plan1 = planner.PlanFromText(wsId, [], 0, initial, Token);
            var res1 = await service.ExecuteFromTextAsync(plan1, initial, Token);
            Assert.Equal(3, res1.RowCount);
            Assert.Equal(3, res1.Columns.Count);
            col0Id = res1.Columns[0].ColumnId;
            col1Id = res1.Columns[1].ColumnId;

            // 2. Append columns after existing columns.
            const string append = "Idd\tNote\n12.5\tOK\n13.5\tWARN\n14.5\t\n15.5\tEND\n";
            var colsAfter1 = await colRepo.GetByWorksheetIdAsync(wsId, Token);
            var plan2 = planner.PlanFromText(wsId, colsAfter1, 3, append, Token);
            await service.ExecuteFromTextAsync(plan2, append, Token);

            // 3. Overwrite middle column (Index 1 -> Lot) with different type & row count.
            const string overwrite = "Bin\n1\n2\n";
            var colsAfter2 = await colRepo.GetByWorksheetIdAsync(wsId, Token);
            var plan3 = planner.PlanFromText(wsId, colsAfter2, 1, overwrite, Token);
            var res3 = await service.ExecuteFromTextAsync(plan3, overwrite, Token);
            Assert.Equal(col1Id, Assert.Single(res3.Columns).ColumnId);
            Assert.False(res3.Columns[0].IsNew);

            // 4. Delete a column via AR-05 atomic column deleter, then paste again!
            var deleter = new DuckDbAtomicWorksheetColumnDeleter(db, tp);
            var colsAfter3 = await colRepo.GetByWorksheetIdAsync(wsId, Token);
            var remainingAfterDelete = await deleter.DeleteColumnsAsync(wsId, [colsAfter3[2].Id], Token);
            Assert.Equal(4, remainingAfterDelete.Count);

            const string afterDeletePaste = "Temp\n25.0\n85.0\n125.0\n";
            var plan4 = planner.PlanFromText(wsId, remainingAfterDelete, 4, afterDeletePaste, Token);
            await service.ExecuteFromTextAsync(plan4, afterDeletePaste, Token);
        }

        // Reopen and verify complete data and metadata.
        using (var reopened = storage.Open(dbPath))
        {
            var snap = await CaptureSnapshotAsync(reopened, tp, wsId);
            Assert.Equal(5, snap.Worksheet.ColumnCount);
            Assert.Equal(4, snap.Worksheet.RowCount);
            Assert.Equal(["Die", "Bin", "Idd", "Note", "Temp"], snap.Columns.Select(c => c.Name).ToArray());
            Assert.Equal([0, 1, 2, 3, 4], snap.Columns.Select(c => c.Index).ToArray());
            Assert.Equal(col0Id, snap.Columns[0].Id);
            Assert.Equal(col1Id, snap.Columns[1].Id);
            Assert.Equal(WorksheetDataType.Numeric, snap.Columns[1].DataType);

            Assert.Equal([1.0, 2.0, 3.0, null], snap.NumericValues[col0Id]);
            Assert.Equal([1.0, 2.0, null, null], snap.NumericValues[col1Id]);
            Assert.Equal([12.5, 13.5, 14.5, 15.5], snap.NumericValues[snap.Columns[2].Id]);
            Assert.Equal(["OK", "WARN", null, "END"], snap.StringValues[snap.Columns[3].Id]);
            Assert.Equal([25.0, 85.0, 125.0, null], snap.NumericValues[snap.Columns[4].Id]);
        }
    }

    [Fact]
    public async Task RepresentativeLargeStreamingAtomicPaste_CompletesEfficientlyAndPersistsCorrectly()
    {
        const int rowCount = 50_000;
        const int colCount = 10;

        var sb = new StringBuilder(rowCount * 64);
        for (var c = 0; c < colCount; c++)
        {
            if (c > 0) sb.Append('\t');
            sb.Append($"P{c}");
        }
        sb.Append('\n');
        for (var r = 0; r < rowCount; r++)
        {
            for (var c = 0; c < colCount; c++)
            {
                if (c > 0) sb.Append('\t');
                if (c == 0)
                {
                    sb.Append("DIE_").Append(r);
                }
                else
                {
                    sb.Append(r + c * 0.125);
                }
            }
            sb.Append('\n');
        }

        var tsv = sb.ToString();
        var dbPath = Path.Combine(_tempRoot, "large_paste_50k_x_10.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var wsId = await SeedEmptyWorksheetAsync(db, tp);
        var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
        var service = CreatePasteService(db, tp, executor);
        var planner = new WorksheetPastePlanner(new ColumnDataTypeDetector());

        var memBefore = GC.GetTotalMemory(forceFullCollection: true);
        var swTotal = Stopwatch.StartNew();
        var plan = planner.PlanFromText(wsId, [], 0, tsv, Token);
        var swExec = Stopwatch.StartNew();
        var result = await service.ExecuteFromTextAsync(plan, tsv, Token);
        swExec.Stop();
        swTotal.Stop();
        var memAfter = GC.GetTotalMemory(forceFullCollection: false);

        Assert.Equal(rowCount, result.RowCount);
        Assert.Equal(colCount, result.Columns.Count);

        var ws = await new DuckDbWorksheetRepository(db).GetByIdAsync(wsId, Token);
        Assert.NotNull(ws);
        Assert.Equal(rowCount, ws.RowCount);
        Assert.Equal(colCount, ws.ColumnCount);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[AR-06 Large Paste Measurement] {rowCount:N0} rows x {colCount} cols (streaming atomic paste, real .yat): " +
            $"plan+exec={swTotal.ElapsedMilliseconds} ms, execOnly={swExec.ElapsedMilliseconds} ms, " +
            $"managedDelta={(memAfter - memBefore) / (1024.0 * 1024.0):F2} MiB (excludes UI refresh).");
    }

    [Theory]
    [InlineData("TargetColumnDeleted")]
    [InlineData("TargetColumnIdChanged")]
    [InlineData("TargetColumnIndexChanged")]
    [InlineData("AdditionalColumnCreated")]
    [InlineData("TargetColumnMetadataChanged")]
    public async Task StalePastePlan_RejectsSchemaChangesBeforeAnyPersistentMutation(string mutationKind)
    {
        var dbPath = Path.Combine(_tempRoot, $"stale_plan_{mutationKind}.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (wsId, _) = await SeedTwoWorksheetsAsync(db, tp);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
        var service = CreatePasteService(db, tp, executor);
        var planner = new WorksheetPastePlanner(new ColumnDataTypeDetector());

        const string pasteText = "NewCol\n10\n20\n";
        var initialCols = await colRepo.GetByWorksheetIdAsync(wsId, Token);
        var plan = planner.PlanFromText(wsId, initialCols, startColumnIndex: 1, pasteText, Token);

        // Mutate worksheet schema between Pass 1 planning and atomic transaction execution.
        switch (mutationKind)
        {
            case "TargetColumnDeleted":
                await new DuckDbAtomicWorksheetColumnDeleter(db, tp).DeleteColumnsAsync(wsId, [initialCols[1].Id], Token);
                break;

            case "TargetColumnIdChanged":
                await colRepo.DeleteAsync(initialCols[1].Id, Token);
                await colRepo.AddAsync(new WorksheetColumn
                {
                    Id = Guid.NewGuid(),
                    WorksheetId = wsId,
                    Index = initialCols[1].Index,
                    Name = initialCols[1].Name,
                    DataType = initialCols[1].DataType,
                    SemanticType = initialCols[1].SemanticType,
                    Unit = initialCols[1].Unit
                }, Token);
                break;

            case "TargetColumnIndexChanged":
                await colRepo.UpdateAsync(new WorksheetColumn
                {
                    Id = initialCols[1].Id,
                    WorksheetId = wsId,
                    Index = 5,
                    Name = initialCols[1].Name,
                    DataType = initialCols[1].DataType,
                    SemanticType = initialCols[1].SemanticType,
                    Unit = initialCols[1].Unit
                }, Token);
                break;

            case "AdditionalColumnCreated":
                await colRepo.AddAsync(new WorksheetColumn
                {
                    Id = Guid.NewGuid(),
                    WorksheetId = wsId,
                    Index = 3,
                    Name = "ExtraCol",
                    DataType = WorksheetDataType.Numeric
                }, Token);
                break;

            case "TargetColumnMetadataChanged":
                await colRepo.UpdateAsync(new WorksheetColumn
                {
                    Id = initialCols[1].Id,
                    WorksheetId = wsId,
                    Index = initialCols[1].Index,
                    Name = initialCols[1].Name,
                    DataType = initialCols[1].DataType,
                    SemanticType = initialCols[1].SemanticType,
                    Unit = "mV"
                }, Token);
                break;

            default:
                throw new InvalidOperationException($"Unknown mutation kind: {mutationKind}");
        }

        var beforeStaleAttempt = await CaptureSnapshotAsync(db, tp, wsId);

        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => service.ExecuteFromTextAsync(plan, pasteText, Token));
        Assert.Contains("changed after the paste was planned", ex.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(db.IsFaulted);
        AssertSnapshotsEqual(beforeStaleAttempt, await CaptureSnapshotAsync(db, tp, wsId));
    }

    [Fact]
    public async Task StalePastePlan_WorksheetDeletedBetweenPlanAndExecute_ThrowsEntityNotFoundWithoutMutation()
    {
        var dbPath = Path.Combine(_tempRoot, "stale_plan_ws_deleted.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (wsId, otherWsId) = await SeedTwoWorksheetsAsync(db, tp);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
        var service = CreatePasteService(db, tp, executor);
        var planner = new WorksheetPastePlanner(new ColumnDataTypeDetector());

        const string pasteText = "NewCol\n10\n20\n";
        var initialCols = await colRepo.GetByWorksheetIdAsync(wsId, Token);
        var plan = planner.PlanFromText(wsId, initialCols, startColumnIndex: 1, pasteText, Token);

        // Delete target worksheet row before atomic paste executes.
        db.Execute(conn => DuckDbMetadata.Execute(conn, "DELETE FROM worksheet WHERE id = $id", ("id", wsId)), Token);
        var otherBefore = await CaptureSnapshotAsync(db, tp, otherWsId);

        await Assert.ThrowsAsync<EntityNotFoundException>(() => service.ExecuteFromTextAsync(plan, pasteText, Token));

        Assert.False(db.IsFaulted);
        AssertSnapshotsEqual(otherBefore, await CaptureSnapshotAsync(db, tp, otherWsId));
    }

    [Fact]
    public async Task RowCountAndRawStorageSemantics_CoversAllAppendOverwriteTrailingNullAllNullAndDeletionCases()
    {
        var dbPath = Path.Combine(_tempRoot, "rowcount_semantics.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(BaseTime);

        Guid wsId;
        using (var db = storage.Create(dbPath))
        {
            wsId = await SeedEmptyWorksheetAsync(db, tp);
            var executor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
            var service = CreatePasteService(db, tp, executor);
            var wsRepo = new DuckDbWorksheetRepository(db);
            var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
            var rawStore = new DuckDbWorksheetRawDataStore(db);
            var planner = new WorksheetPastePlanner(new ColumnDataTypeDetector());

            async Task<PasteExecutionResult> PasteAtAsync(int startIndex, string text)
            {
                var cols = await colRepo.GetByWorksheetIdAsync(wsId, Token);
                var plan = planner.PlanFromText(wsId, cols, startIndex, text, Token);
                return await service.ExecuteFromTextAsync(plan, text, Token);
            }

            // 1. Initial 4-row column with trailing null + entirely null column.
            var r1 = await PasteAtAsync(0, "Base\tAllNull\n10\t\n20\t \n30\t\n\t\n");
            var baseId = r1.Columns[0].ColumnId;
            var allNullId = r1.Columns[1].ColumnId;
            var ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(4, ws!.RowCount);
            Assert.Equal(2, ws.ColumnCount);
            Assert.Equal(4, await rawStore.GetWorksheetRowCountAsync(wsId, Token));

            // 2. Append a shorter column (2 rows) to a longer worksheet (4 rows).
            var r2 = await PasteAtAsync(2, "Short\n100\n200\n");
            var shortId = r2.Columns[0].ColumnId;
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(4, ws!.RowCount);
            Assert.Equal(3, ws.ColumnCount);

            // 3. Append a longer column (6 rows).
            var r3 = await PasteAtAsync(3, "Long\n1\n2\n3\n4\n5\n6\n");
            var longId = r3.Columns[0].ColumnId;
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(6, ws!.RowCount);
            Assert.Equal(4, ws.ColumnCount);

            // 4. Overwrite the ONLY longest column (Long, 6 rows) with shorter data (2 rows) -> RowCount shrinks to 4 (Base/AllNull).
            await PasteAtAsync(3, "LongShrunk\n91\n92\n");
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(4, ws!.RowCount);
            Assert.Equal(4, ws.ColumnCount);
            Assert.Equal(4, await rawStore.GetWorksheetRowCountAsync(wsId, Token));

            // Verify overwritten column exposes NO stale trailing values at rows 2..3.
            var shrunkBlock = await rawStore.ReadColumnsAsync(wsId, [baseId, longId], 0, 10, Token);
            Assert.Equal([10.0, 20.0, 30.0, null], Assert.IsType<NumericRawDataColumn>(shrunkBlock.Columns[0]).Values);
            Assert.Equal([91.0, 92.0, null, null], Assert.IsType<NumericRawDataColumn>(shrunkBlock.Columns[1]).Values);

            // 5. Overwrite existing column (Short, 2 rows) with more rows (5 rows) -> RowCount grows to 5.
            await PasteAtAsync(2, "ShortGrown\n11\n22\n33\n44\n55\n");
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(5, ws!.RowCount);
            Assert.Equal(4, ws.ColumnCount);

            // 6. Mixed overwrite + expansion (index 3 overwritten + index 4 added, 3 rows).
            await PasteAtAsync(3, "LongMix\tExpanded\n7\tA\n8\t\n9\tC\n");
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(5, ws!.RowCount);
            Assert.Equal(5, ws.ColumnCount);

            // 7. Delete the 5-row column (index 2 -> ShortGrown) via AR-05, then paste a 3-row column.
            await new DuckDbAtomicWorksheetColumnDeleter(db, tp).DeleteColumnsAsync(wsId, [shortId], Token);
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(4, ws!.RowCount);
            Assert.Equal(4, ws.ColumnCount);

            await PasteAtAsync(4, "AfterDel\n500\n600\n700\n");
            ws = await wsRepo.GetByIdAsync(wsId, Token);
            Assert.Equal(4, ws!.RowCount);
            Assert.Equal(5, ws.ColumnCount);

            // Verify AllNull column remained all nulls throughout (existing detector infers all-empty columns as String).
            var allNullBlock = await rawStore.ReadColumnsAsync(wsId, [allNullId], 0, 10, Token);
            Assert.Equal(4, allNullBlock.RowCount);
            Assert.All(Assert.IsType<StringRawDataColumn>(allNullBlock.Columns[0]).Values, v => Assert.Null(v));
        }

        // Reopen and confirm persisted metadata and raw catalog consistency.
        using (var reopened = storage.Open(dbPath))
        {
            var snap = await CaptureSnapshotAsync(reopened, tp, wsId);
            Assert.Equal(4, snap.Worksheet.RowCount);
            Assert.Equal(5, snap.Worksheet.ColumnCount);
            Assert.Equal(
                ["Base", "AllNull", "LongMix", "Expanded", "AfterDel"],
                snap.Columns.Select(c => c.Name).ToArray());
            Assert.Equal([0, 1, 2, 3, 4], snap.Columns.Select(c => c.Index).ToArray());
            Assert.Equal(5, snap.StoredRawColumnIds.Count);
        }
    }

    private static PasteExecutionService CreatePasteService(
        DuckDbProjectDatabase db,
        TimeProvider tp,
        DuckDbAtomicWorksheetPasteExecutor executor) =>
        new(
            new DuckDbWorksheetRepository(db),
            new DuckDbWorksheetColumnRepository(db, tp),
            new DuckDbWorksheetRawDataStore(db),
            executor);

    private static async Task<Guid> SeedEmptyWorksheetAsync(DuckDbProjectDatabase db, TimeProvider tp)
    {
        var projectRepo = new DuckDbProjectRepository(db);
        var wsRepo = new DuckDbWorksheetRepository(db);

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "AR06_Project",
            CreatedAt = tp.GetUtcNow(),
            UpdatedAt = tp.GetUtcNow()
        };
        await projectRepo.AddAsync(project, Token);

        var ws = new Worksheet
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Name = "EmptyWS",
            RowCount = 0,
            ColumnCount = 0,
            CreatedAt = tp.GetUtcNow(),
            UpdatedAt = tp.GetUtcNow()
        };
        await wsRepo.AddAsync(ws, Token);
        return ws.Id;
    }

    private static async Task<(Guid TargetWsId, Guid OtherWsId)> SeedTwoWorksheetsAsync(DuckDbProjectDatabase db, TimeProvider tp)
    {
        var projectRepo = new DuckDbProjectRepository(db);
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "AR06_Project",
            CreatedAt = tp.GetUtcNow(),
            UpdatedAt = tp.GetUtcNow()
        };
        await projectRepo.AddAsync(project, Token);

        var targetWs = new Worksheet
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Name = "TargetWS",
            RowCount = 3,
            ColumnCount = 3,
            CreatedAt = tp.GetUtcNow(),
            UpdatedAt = tp.GetUtcNow()
        };
        var otherWs = new Worksheet
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Name = "OtherWS",
            RowCount = 2,
            ColumnCount = 1,
            CreatedAt = tp.GetUtcNow(),
            UpdatedAt = tp.GetUtcNow()
        };
        await wsRepo.AddAsync(targetWs, Token);
        await wsRepo.AddAsync(otherWs, Token);

        var c0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = targetWs.Id, Index = 0, Name = "Site", DataType = WorksheetDataType.Numeric, SemanticType = ColumnSemanticType.Site, Unit = "#" };
        var c1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = targetWs.Id, Index = 1, Name = "Lot", DataType = WorksheetDataType.String, SemanticType = ColumnSemanticType.Lot, Unit = "id" };
        var c2 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = targetWs.Id, Index = 2, Name = "Vth", DataType = WorksheetDataType.Numeric, Unit = "V" };
        await colRepo.SaveBatchAsync([c0, c1, c2], [], Token);

        await rawStore.WriteColumnsAsync(targetWs.Id, new RawDataBlock(
        [
            new NumericRawDataColumn(c0.Id, [1.0, 2.0, 3.0]),
            new StringRawDataColumn(c1.Id, ["L1", "L2", "L3"]),
            new NumericRawDataColumn(c2.Id, [0.41, null, 0.43])
        ]), Token);

        var o0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = otherWs.Id, Index = 0, Name = "OtherVal", DataType = WorksheetDataType.Numeric };
        await colRepo.SaveBatchAsync([o0], [], Token);
        await rawStore.WriteColumnsAsync(otherWs.Id, new RawDataBlock([new NumericRawDataColumn(o0.Id, [99.1, 99.2])]), Token);

        return (targetWs.Id, otherWs.Id);
    }

    private sealed record FullDbSnapshot(
        Worksheet Worksheet,
        IReadOnlyList<WorksheetColumn> Columns,
        IReadOnlySet<Guid> StoredRawColumnIds,
        IReadOnlyList<string> PhysicalBlockTables,
        Dictionary<Guid, double?[]> NumericValues,
        Dictionary<Guid, string?[]> StringValues);

    private static async Task<FullDbSnapshot> CaptureSnapshotAsync(DuckDbProjectDatabase db, TimeProvider tp, Guid worksheetId)
    {
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var ws = await wsRepo.GetByIdAsync(worksheetId, Token) ?? throw new InvalidOperationException("Worksheet missing.");
        var cols = await colRepo.GetByWorksheetIdAsync(worksheetId, Token);
        var rawIds = await rawStore.GetStoredColumnIdsAsync(worksheetId, Token);

        var blockTables = db.Execute(conn =>
            DuckDbMetadata.Query(
                conn,
                "SELECT table_name FROM information_schema.tables WHERE table_schema = 'main' AND table_name LIKE 'blk_%' ORDER BY table_name",
                reader => reader.GetString(0)),
            Token);

        var numeric = new Dictionary<Guid, double?[]>();
        var strings = new Dictionary<Guid, string?[]>();
        if (cols.Count > 0 && rawIds.Count > 0)
        {
            var ids = cols.Where(c => rawIds.Contains(c.Id)).Select(c => c.Id).ToArray();
            if (ids.Length > 0)
            {
                var block = await rawStore.ReadColumnsAsync(worksheetId, ids, 0, int.MaxValue, Token);
                foreach (var rawCol in block.Columns)
                {
                    if (rawCol is NumericRawDataColumn num)
                    {
                        numeric[rawCol.ColumnId] = num.Values.ToArray();
                    }
                    else if (rawCol is StringRawDataColumn str)
                    {
                        strings[rawCol.ColumnId] = str.Values.ToArray();
                    }
                }
            }
        }

        return new FullDbSnapshot(ws, cols, rawIds, blockTables, numeric, strings);
    }

    private static void AssertSnapshotsEqual(FullDbSnapshot expected, FullDbSnapshot actual)
    {
        Assert.Equal(expected.Worksheet.Id, actual.Worksheet.Id);
        Assert.Equal(expected.Worksheet.Name, actual.Worksheet.Name);
        Assert.Equal(expected.Worksheet.RowCount, actual.Worksheet.RowCount);
        Assert.Equal(expected.Worksheet.ColumnCount, actual.Worksheet.ColumnCount);
        Assert.Equal(expected.Worksheet.CreatedAt, actual.Worksheet.CreatedAt);
        Assert.Equal(expected.Worksheet.UpdatedAt, actual.Worksheet.UpdatedAt);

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

        Assert.Equal(expected.StoredRawColumnIds.OrderBy(id => id), actual.StoredRawColumnIds.OrderBy(id => id));
        Assert.Equal(expected.PhysicalBlockTables, actual.PhysicalBlockTables);

        Assert.Equal(expected.NumericValues.Count, actual.NumericValues.Count);
        foreach (var (id, values) in expected.NumericValues)
        {
            Assert.Equal(values, actual.NumericValues[id]);
        }

        Assert.Equal(expected.StringValues.Count, actual.StringValues.Count);
        foreach (var (id, values) in expected.StringValues)
        {
            Assert.Equal(values, actual.StringValues[id]);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
