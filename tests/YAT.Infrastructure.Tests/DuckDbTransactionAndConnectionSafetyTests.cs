using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.FtImport;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class DuckDbTransactionAndConnectionSafetyTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;
    private readonly DuckDbProjectStorage _storage;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuckDbTransactionAndConnectionSafetyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ar04b-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "storage"));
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<(DuckDbProjectDatabase Db, Project Project, Worksheet Sheet, WorksheetColumn Col)> CreateProjectAsync(string? filePath = null)
    {
        var tp = new FixedTimeProvider(BaseTime);
        var db = filePath is null ? _storage.CreateTemporary() : _storage.Create(filePath);
        var projectRepo = new DuckDbProjectRepository(db);
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "AR04B_Project",
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };
        await projectRepo.AddAsync(project, Token);

        var sheet = new Worksheet
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Name = "Sheet1",
            RowCount = 2,
            ColumnCount = 1,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };
        await wsRepo.AddAsync(sheet, Token);

        var col = new WorksheetColumn
        {
            Id = Guid.NewGuid(),
            WorksheetId = sheet.Id,
            Index = 0,
            Name = "V1",
            DataType = WorksheetDataType.Numeric
        };
        await colRepo.AddAsync(col, Token);
        await rawStore.WriteColumnsAsync(sheet.Id, new RawDataBlock([new NumericRawDataColumn(col.Id, [1.0, 2.0])]), Token);
        return (db, project, sheet, col);
    }

    private async Task AssertFaultedRejectsAllOperationsAsync(DuckDbProjectDatabase db, Project project, Worksheet sheet, WorksheetColumn col)
    {
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, new FixedTimeProvider(BaseTime));
        var rawStore = new DuckDbWorksheetRawDataStore(db);
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        // 1. Worksheet reads
        await Assert.ThrowsAsync<ProjectStorageException>(() => rawStore.ReadColumnsAsync(sheet.Id, [col.Id], 0, 2, Token));
        // 2. Worksheet writes / clipboard persistence
        await Assert.ThrowsAsync<ProjectStorageException>(() =>
            rawStore.WriteColumnsAsync(sheet.Id, new RawDataBlock([new NumericRawDataColumn(col.Id, [3.0, 4.0])]), Token));
        // 3. Metadata changes
        await Assert.ThrowsAsync<ProjectStorageException>(() =>
            wsRepo.AddAsync(new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "S2", CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token));
        await Assert.ThrowsAsync<ProjectStorageException>(() =>
            colRepo.AddAsync(new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = sheet.Id, Index = 1, Name = "C2", DataType = WorksheetDataType.Numeric }, Token));
        // 4. FT Import (Atomic worksheet creation)
        await Assert.ThrowsAsync<ProjectStorageException>(() =>
            creator.CreateWorksheetAsync(new AtomicWorksheetCreateRequest(project.Id, "FT_Fail", [new("X", WorksheetDataType.Numeric)]), _ => { }, Token));
        // 5. Save / CHECKPOINT
        await Assert.ThrowsAsync<ProjectStorageException>(() => db.CheckpointAsync(Token));
        // 6. Save As
        var dest = Path.Combine(_tempRoot, $"after-fault-{Guid.NewGuid():N}.yat");
        var saveAsEx = await Assert.ThrowsAsync<ProjectStorageException>(() => db.SaveCopyAsync(dest, Token));
        Assert.Equal(ProjectStorageError.StorageFailure, saveAsEx.Error);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task AppendRows_FailureAfterPartialData_PreservesPrimaryExceptionAndAllowsSubsequentOperation()
    {
        var (db, _, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                // Fail on row 1 *after* CreateRow().AppendValue(rowIndex) and before EndRow() (partial row!).
                BeforeAppendRowHook = rowIndex =>
                {
                    if (rowIndex == 1) throw new InvalidOperationException("injected-partial-row-failure");
                }
            };
            var block = new RawDataBlock([new NumericRawDataColumn(col.Id, [10.0, 20.0])]);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteColumnsAsync(sheet.Id, block, Token));
            Assert.Equal("injected-partial-row-failure", ex.Message);

            // Subsequent valid operation succeeds on the recovered connection.
            store.BeforeAppendRowHook = null;
            await store.WriteColumnsAsync(sheet.Id, new RawDataBlock([new NumericRawDataColumn(col.Id, [30.0, 40.0])]), Token);
            var read = await store.ReadColumnsAsync(sheet.Id, [col.Id], 0, 2, Token);
            var nums = Assert.IsType<NumericRawDataColumn>(read.Columns[0]);
            Assert.Equal([30.0, 40.0], nums.Values);
        }
    }

    [Fact]
    public async Task AppendRows_CancellationMidWrite_PreservesOperationCanceledAndAllowsSubsequentOperation()
    {
        var (db, _, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db);
            const int rowCount = 20_000; // exceeds CancellationCheckInterval (16_384)
            var values = new double?[rowCount];
            for (var i = 0; i < rowCount; i++) values[i] = i;

            using var cts = new CancellationTokenSource();
            var col2 = new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = sheet.Id,
                Index = 1,
                Name = "V2",
                DataType = WorksheetDataType.Numeric
            };
            await new DuckDbWorksheetColumnRepository(db, new FixedTimeProvider(BaseTime)).AddAsync(col2, Token);

            cts.CancelAfter(1);
            // Guarantee cancellation triggers before or during loop
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.WriteColumnsAsync(sheet.Id, new RawDataBlock([new NumericRawDataColumn(col2.Id, values)]), cts.Token));

            // Subsequent write succeeds cleanly.
            await store.WriteColumnsAsync(sheet.Id, new RawDataBlock([new NumericRawDataColumn(col.Id, [7.0, 8.0])]), Token);
            var read = await store.ReadColumnsAsync(sheet.Id, [col.Id], 0, 2, Token);
            Assert.Equal([7.0, 8.0], Assert.IsType<NumericRawDataColumn>(read.Columns[0]).Values);
        }
    }

    [Fact]
    public async Task AppendRows_ClearFailure_FaultsConnectionAndPreservesDiagnostics()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                BeforeAppendRowHook = _ => throw new InvalidOperationException("injected-append-failure"),
                BeforeAppenderClearHook = () => throw new IOException("injected-clear-failure")
            };
            var block = new RawDataBlock([new NumericRawDataColumn(col.Id, [1.0, 2.0])]);

            var primary = await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteColumnsAsync(sheet.Id, block, Token));
            var cleanup = Assert.IsType<IOException>(primary.Data[DuckDbAtomicWorksheetCreator.AppenderCleanupExceptionDataKey]);
            Assert.Equal("injected-clear-failure", cleanup.Message);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task AppendRows_DisposeFailure_FaultsConnectionAndPreservesDiagnostics()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                BeforeAppendRowHook = _ => throw new InvalidOperationException("injected-append-failure"),
                BeforeAppenderDisposeHook = () => throw new IOException("injected-dispose-failure")
            };
            var block = new RawDataBlock([new NumericRawDataColumn(col.Id, [1.0, 2.0])]);

            var primary = await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteColumnsAsync(sheet.Id, block, Token));
            var cleanup = Assert.IsType<IOException>(primary.Data[DuckDbAtomicWorksheetCreator.AppenderCleanupExceptionDataKey]);
            Assert.Equal("injected-dispose-failure", cleanup.Message);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task AppendRows_IncompleteVarcharRow_ClearFailure_SkipsDisposeAvoidsNativeCrashAndFaultsConnection()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var strCol = new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = sheet.Id,
                Index = 1,
                Name = "Label",
                DataType = WorksheetDataType.String
            };
            await new DuckDbWorksheetColumnRepository(db, new FixedTimeProvider(BaseTime)).AddAsync(strCol, Token);

            var disposeHookCalled = false;
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                // Fail after CreateRow().AppendValue(rowIndex) and BEFORE appending VARCHAR column -> incomplete VARCHAR row.
                BeforeAppendRowHook = _ => throw new InvalidOperationException("injected-incomplete-varchar-row"),
                BeforeAppenderClearHook = () => throw new IOException("injected-clear-failure"),
                BeforeAppenderDisposeHook = () => disposeHookCalled = true
            };
            var block = new RawDataBlock([new StringRawDataColumn(strCol.Id, ["A", "B"])]);

            var primary = await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteColumnsAsync(sheet.Id, block, Token));
            Assert.False(disposeHookCalled, "Dispose must be skipped after Clear failure to avoid DuckDB.NET 1.5.5 0xC0000005.");
            var cleanup = Assert.IsType<IOException>(primary.Data[DuckDbAtomicWorksheetCreator.AppenderCleanupExceptionDataKey]);
            Assert.Equal("injected-clear-failure", cleanup.Message);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task AppendRows_CancellationWithCleanupFailure_SurfacesStorageFailureInsteadOfHidingFaultedState()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            using var cts = new CancellationTokenSource();
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                BeforeAppendRowHook = rowIndex =>
                {
                    if (rowIndex == 0)
                    {
                        cts.Cancel();
                        cts.Token.ThrowIfCancellationRequested();
                    }
                },
                BeforeAppenderClearHook = () => throw new IOException("injected-cancel-cleanup-failure")
            };
            var block = new RawDataBlock([new NumericRawDataColumn(col.Id, [1.0, 2.0])]);

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => store.WriteColumnsAsync(sheet.Id, block, cts.Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
            var cleanup = Assert.IsType<IOException>(ex.Data[DuckDbAtomicWorksheetCreator.AppenderCleanupExceptionDataKey]);
            Assert.Equal("injected-cancel-cleanup-failure", cleanup.Message);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task WriteBlock_RollbackFailure_FaultsConnectionAndRejectsAllSubsequentOperations()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                BeforeAppendRowHook = _ => throw new InvalidOperationException("injected-append-failure"),
                BeforeRollbackHook = () => throw new IOException("injected-rollback-failure")
            };
            var block = new RawDataBlock([new NumericRawDataColumn(col.Id, [1.0, 2.0])]);

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => store.WriteColumnsAsync(sheet.Id, block, Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            var agg = Assert.IsType<AggregateException>(ex.InnerException);
            Assert.Equal(2, agg.InnerExceptions.Count);
            Assert.IsType<InvalidOperationException>(agg.InnerExceptions[0]);
            Assert.IsType<IOException>(agg.InnerExceptions[1]);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task DeleteColumns_RollbackFailure_FaultsConnectionAndRejectsAllSubsequentOperations()
    {
        var (db, project, sheet, col) = await CreateProjectAsync();
        using (db)
        {
            var store = new DuckDbWorksheetRawDataStore(db)
            {
                BeforeRollbackHook = () => throw new IOException("injected-delete-rollback-failure")
            };

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() =>
                store.DeleteColumnsAsync(sheet.Id, [Guid.NewGuid()], Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            var agg = Assert.IsType<AggregateException>(ex.InnerException);
            Assert.Equal(2, agg.InnerExceptions.Count);
            Assert.IsType<EntityNotFoundException>(agg.InnerExceptions[0]);
            Assert.IsType<IOException>(agg.InnerExceptions[1]);

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task SaveCopy_CopySucceedsDetachFails_FaultsConnectionAndPreservesProjectAndDestinationFiles()
    {
        var srcPath = Path.Combine(_tempRoot, "src.yat");
        var destPath = Path.Combine(_tempRoot, "dest.yat");
        var (db, project, sheet, col) = await CreateProjectAsync(srcPath);
        File.WriteAllText(destPath, "EXISTING_DEST_CONTENT");

        using (db)
        {
            db.BeforeDetachHook = _ => throw new IOException("injected-detach-failure");

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => db.SaveCopyAsync(destPath, overwrite: true, Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            Assert.IsType<IOException>(ex.InnerException);

            // Existing destination file and original source file remain intact.
            Assert.Equal("EXISTING_DEST_CONTENT", File.ReadAllText(destPath));
            Assert.True(File.Exists(srcPath));

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task SaveCopy_CopyFailsAndDetachFails_FaultsConnectionAndPreservesBothExceptions()
    {
        var srcPath = Path.Combine(_tempRoot, "src2.yat");
        var destPath = Path.Combine(_tempRoot, "dest2.yat");
        var (db, project, sheet, col) = await CreateProjectAsync(srcPath);

        using (db)
        {
            db.BeforeCopyHook = _ => throw new InvalidOperationException("injected-copy-failure");
            db.BeforeDetachHook = _ => throw new IOException("injected-detach-failure");

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => db.SaveCopyAsync(destPath, overwrite: false, Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            var agg = Assert.IsType<AggregateException>(ex.InnerException);
            Assert.Equal(2, agg.InnerExceptions.Count);
            Assert.IsType<InvalidOperationException>(agg.InnerExceptions[0]);
            Assert.IsType<IOException>(agg.InnerExceptions[1]);
            Assert.False(File.Exists(destPath));

            await AssertFaultedRejectsAllOperationsAsync(db, project, sheet, col);
        }
    }

    [Fact]
    public async Task SaveCopy_RecoverableCopyFailureWithSuccessfulDetach_LeavesConnectionUsable()
    {
        var srcPath = Path.Combine(_tempRoot, "src3.yat");
        var destPath = Path.Combine(_tempRoot, "dest3.yat");
        var (db, _, _, _) = await CreateProjectAsync(srcPath);

        using (db)
        {
            db.BeforeCopyHook = _ => throw new InvalidOperationException("injected-recoverable-copy-failure");

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => db.SaveCopyAsync(destPath, overwrite: false, Token));
            Assert.Equal(ProjectStorageError.CopyFailed, ex.Error);
            Assert.False(File.Exists(destPath));

            // Subsequent Save As succeeds cleanly once hook is cleared.
            db.BeforeCopyHook = null;
            await db.SaveCopyAsync(destPath, overwrite: false, Token);
            Assert.True(File.Exists(destPath));
        }
    }

    [Fact]
    public async Task FaultedDatabase_ConcurrentGateWaiter_IsRejectedWithStorageFailure()
    {
        var (db, _, _, _) = await CreateProjectAsync();
        using (db)
        {
            using var enteredGate = new ManualResetEventSlim(false);
            using var releaseGate = new ManualResetEventSlim(false);

            var faultingTask = Task.Run(() =>
            {
                try
                {
                    db.Execute<int>(_ =>
                    {
                        enteredGate.Set();
                        releaseGate.Wait(Token);
                        db.MarkFaulted("Faulted while another caller was waiting on gate.");
                        throw new InvalidOperationException("boom");
                    }, Token);
                }
                catch (InvalidOperationException)
                {
                }
            }, Token);

            Assert.True(enteredGate.Wait(TimeSpan.FromSeconds(5), Token));
            var waiterTask = Task.Run(() => db.CheckpointAsync(Token), Token);
            Thread.Sleep(50);
            releaseGate.Set();

            await faultingTask;
            var waiterEx = await Assert.ThrowsAsync<ProjectStorageException>(() => waiterTask);
            Assert.Equal(ProjectStorageError.StorageFailure, waiterEx.Error);
        }
    }
}
