using System.Globalization;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Features.Worksheets.DeleteWorksheet;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class DuckDbAtomicWorksheetDeleterTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuckDbAtomicWorksheetDeleterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ws-e02b-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task Positive_PopulatedMultiBlockEmptyMetadataOnlyFinalAndMultiWorksheet_PreservesSurvivorsAndOrder()
    {
        var dbPath = Path.Combine(_tempRoot, "positive.yat");
        var copyPath = Path.Combine(_tempRoot, "positive_copy.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new ManualTimeProvider(BaseTime);

        Guid projectId;
        Guid wsEmptyId;
        Guid wsMetaOnlyId;
        Guid wsMultiBlockId;
        Guid wsSurvivor1Id;
        Guid wsSurvivor2Id;
        Guid[] s1ColIds;

        using (var db = storage.Create(dbPath))
        {
            var projRepo = new DuckDbProjectRepository(db);
            var wsRepo = new DuckDbWorksheetRepository(db);
            var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
            var rawStore = new DuckDbWorksheetRawDataStore(db);

            var proj = new Project { Id = Guid.NewGuid(), Name = "P_E02B", CreatedAt = BaseTime, UpdatedAt = BaseTime };
            await projRepo.AddAsync(proj, Token);
            projectId = proj.Id;

            // 1. Survivor 1 (position 0)
            wsSurvivor1Id = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsSurvivor1Id, ProjectId = projectId, Name = "S1", RowCount = 2, ColumnCount = 2, CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token);
            var s1c0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsSurvivor1Id, Index = 0, Name = "Lot", DataType = WorksheetDataType.String };
            var s1c1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsSurvivor1Id, Index = 1, Name = "Vdd", DataType = WorksheetDataType.Numeric };
            await colRepo.AddAsync(s1c0, Token);
            await colRepo.AddAsync(s1c1, Token);
            await rawStore.WriteColumnsAsync(wsSurvivor1Id,
                new RawDataBlock([new StringRawDataColumn(s1c0.Id, ["L1", "L2"]), new NumericRawDataColumn(s1c1.Id, [1.1, 2.2])]), Token);
            s1ColIds = [s1c0.Id, s1c1.Id];

            // 2. Multi-block worksheet (position 1) -> 2 distinct blk_* tables via two WriteColumnsAsync calls on different columns
            wsMultiBlockId = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsMultiBlockId, ProjectId = projectId, Name = "MultiBlk", RowCount = 2, ColumnCount = 2, CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token);
            var mb0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsMultiBlockId, Index = 0, Name = "A", DataType = WorksheetDataType.Numeric };
            var mb1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsMultiBlockId, Index = 1, Name = "B", DataType = WorksheetDataType.String };
            await colRepo.AddAsync(mb0, Token);
            await colRepo.AddAsync(mb1, Token);
            await rawStore.WriteColumnsAsync(wsMultiBlockId, new RawDataBlock([new NumericRawDataColumn(mb0.Id, [10.0, 20.0])]), Token);
            await rawStore.WriteColumnsAsync(wsMultiBlockId, new RawDataBlock([new StringRawDataColumn(mb1.Id, ["x", "y"])]), Token);
            Assert.Equal(2, CountRows(db, $"SELECT count(*) FROM raw_block WHERE worksheet_id = '{wsMultiBlockId}'"));

            // 3. Empty worksheet (position 2)
            wsEmptyId = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsEmptyId, ProjectId = projectId, Name = "EmptyWS", RowCount = 0, ColumnCount = 0, CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token);

            // 4. Metadata-only worksheet (position 3, columns exist without raw_block/raw_column)
            wsMetaOnlyId = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsMetaOnlyId, ProjectId = projectId, Name = "MetaOnly", RowCount = 0, ColumnCount = 1, CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token);
            await colRepo.AddAsync(new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsMetaOnlyId, Index = 0, Name = "EmptyCol", DataType = WorksheetDataType.Numeric }, Token);

            // 5. Survivor 2 (position 4)
            wsSurvivor2Id = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsSurvivor2Id, ProjectId = projectId, Name = "S2", RowCount = 0, ColumnCount = 0, CreatedAt = BaseTime, UpdatedAt = BaseTime }, Token);

            tp.Advance(TimeSpan.FromMinutes(5));
            var handler = new DeleteWorksheetHandler(new DuckDbAtomicWorksheetDeleter(db, tp));

            var r1 = await handler.HandleAsync(new DeleteWorksheetCommand(projectId, wsMultiBlockId), Token);
            var r2 = await handler.HandleAsync(new DeleteWorksheetCommand(projectId, wsEmptyId), Token);
            var r3 = await handler.HandleAsync(new DeleteWorksheetCommand(projectId, wsMetaOnlyId), Token);
            Assert.Equal("MultiBlk", r1.WorksheetName);
            Assert.Equal("EmptyWS", r2.WorksheetName);
            Assert.Equal("MetaOnly", r3.WorksheetName);

            // Stale repeated deletion fails safely
            await Assert.ThrowsAsync<EntityNotFoundException>(() =>
                handler.HandleAsync(new DeleteWorksheetCommand(projectId, wsMultiBlockId), Token));

            // Surviving order S1 (pos 0), S2 (pos 4) preserved without renumbering S2 unnecessarily
            var survivors = await wsRepo.GetByProjectIdAsync(projectId, Token);
            Assert.Equal([wsSurvivor1Id, wsSurvivor2Id], survivors.Select(w => w.Id));
            Assert.Equal(0L, QueryScalarLong(db, $"SELECT position FROM worksheet WHERE id = '{wsSurvivor1Id}'"));
            Assert.Equal(4L, QueryScalarLong(db, $"SELECT position FROM worksheet WHERE id = '{wsSurvivor2Id}'"));

            // Project updated_at updated
            var updatedProj = await projRepo.GetByIdAsync(projectId, Token);
            Assert.Equal(BaseTime.AddMinutes(5), updatedProj!.UpdatedAt);

            // Can create & populate another worksheet after deletion
            var wsNewId = Guid.NewGuid();
            await wsRepo.AddAsync(new Worksheet { Id = wsNewId, ProjectId = projectId, Name = "NewAfterDel", RowCount = 1, ColumnCount = 1, CreatedAt = tp.GetUtcNow(), UpdatedAt = tp.GetUtcNow() }, Token);
            var nc0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = wsNewId, Index = 0, Name = "Val", DataType = WorksheetDataType.Numeric };
            await colRepo.AddAsync(nc0, Token);
            await rawStore.WriteColumnsAsync(wsNewId, new RawDataBlock([new NumericRawDataColumn(nc0.Id, [99.5])]), Token);
            Assert.Equal(5L, QueryScalarLong(db, $"SELECT position FROM worksheet WHERE id = '{wsNewId}'"));

            // Verify zero orphan metadata or blk_* tables for deleted worksheets
            AssertNoWorksheetRemnants(db, wsMultiBlockId);
            AssertNoWorksheetRemnants(db, wsEmptyId);
            AssertNoWorksheetRemnants(db, wsMetaOnlyId);
            AssertPhysicalBlocksMatchCatalog(db);

            // Save & Save As
            await db.CheckpointAsync(Token);
            await db.SaveCopyAsync(copyPath, overwrite: true, Token);
        }

        // Reopen both original and copied DBs and verify persistence + survivor cells
        foreach (var path in new[] { dbPath, copyPath })
        {
            using var reopened = storage.Open(path);
            var wsRepo = new DuckDbWorksheetRepository(reopened);
            var list = await wsRepo.GetByProjectIdAsync(projectId, Token);
            Assert.Equal(["S1", "S2", "NewAfterDel"], list.Select(w => w.Name));

            var block = await new DuckDbWorksheetRawDataStore(reopened).ReadColumnsAsync(wsSurvivor1Id, s1ColIds, 0, 2, Token);
            Assert.Equal(["L1", "L2"], ((StringRawDataColumn)block.Columns[0]).Values);
            Assert.Equal([1.1, 2.2], ((NumericRawDataColumn)block.Columns[1]).Values);
            AssertPhysicalBlocksMatchCatalog(reopened);
        }

        // Delete final remaining worksheets down to 0
        using (var db = storage.Open(dbPath))
        {
            var handler = new DeleteWorksheetHandler(new DuckDbAtomicWorksheetDeleter(db, tp));
            var all = await new DuckDbWorksheetRepository(db).GetByProjectIdAsync(projectId, Token);
            foreach (var ws in all)
            {
                await handler.HandleAsync(new DeleteWorksheetCommand(projectId, ws.Id), Token);
            }
            Assert.Empty(await new DuckDbWorksheetRepository(db).GetByProjectIdAsync(projectId, Token));
            Assert.Equal(0L, CountRows(db, "SELECT count(*) FROM raw_block"));
            Assert.Equal(0L, CountRows(db, "SELECT count(*) FROM raw_column"));
            Assert.Equal(0L, CountRows(db, "SELECT count(*) FROM worksheet_column"));
            AssertPhysicalBlocksMatchCatalog(db);
        }
    }

    [Fact]
    public async Task OwnershipControls_RejectCorruptOrForeignState_FailClosedWithoutModifyingAnything()
    {
        var dbPath = Path.Combine(_tempRoot, "ownership.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new ManualTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (projId, ws1Id, ws2Id, _, _) = await SeedTwoWorksheetsAsync(db, tp);
        var deleter = new DuckDbAtomicWorksheetDeleter(db, tp);

        // 1. Unknown WorksheetId
        await Assert.ThrowsAsync<EntityNotFoundException>(() =>
            deleter.DeleteWorksheetAsync(projId, Guid.NewGuid(), Token));

        // 2. Wrong ProjectId ownership
        await Assert.ThrowsAsync<RawDataStorageException>(() =>
            deleter.DeleteWorksheetAsync(Guid.NewGuid(), ws1Id, Token));
        Assert.NotNull(await new DuckDbWorksheetRepository(db).GetByIdAsync(ws1Id, Token));

        // 3. Target raw_column referencing an unrelated block
        var ws1BlockId = QueryScalarGuid(db, $"SELECT block_id FROM raw_block WHERE worksheet_id = '{ws1Id}' LIMIT 1");
        var ws2BlockId = QueryScalarGuid(db, $"SELECT block_id FROM raw_block WHERE worksheet_id = '{ws2Id}' LIMIT 1");
        var ws1ColId = QueryScalarGuid(db, $"SELECT column_id FROM raw_column WHERE worksheet_id = '{ws1Id}' LIMIT 1");

        ExecuteSql(db, $"UPDATE raw_column SET block_id = '{ws2BlockId}' WHERE column_id = '{ws1ColId}'");
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        ExecuteSql(db, $"UPDATE raw_column SET block_id = '{ws1BlockId}' WHERE column_id = '{ws1ColId}'");

        // 4. Unrelated raw_column referencing target block
        var ws2ColId = QueryScalarGuid(db, $"SELECT column_id FROM raw_column WHERE worksheet_id = '{ws2Id}' LIMIT 1");
        ExecuteSql(db, $"UPDATE raw_column SET block_id = '{ws1BlockId}' WHERE column_id = '{ws2ColId}'");
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        ExecuteSql(db, $"UPDATE raw_column SET block_id = '{ws2BlockId}' WHERE column_id = '{ws2ColId}'");

        // 5. Duplicate/alias physical table in raw_block
        var ws1Table = DuckDbIdentifiers.BlockTable(ws1BlockId);
        var aliasBlockId = Guid.NewGuid();
        db.Execute(c => { DuckDbRawCatalog.InsertBlock(c, aliasBlockId, ws2Id, ws1Table, 1); return 0; }, Token);
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        db.Execute(c => { DuckDbRawCatalog.DeleteBlock(c, aliasBlockId); return 0; }, Token);

        // 6. Non-canonical table_name
        ExecuteSql(db, $"UPDATE raw_block SET table_name = 'bad_name' WHERE block_id = '{ws1BlockId}'");
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        ExecuteSql(db, $"UPDATE raw_block SET table_name = '{ws1Table}' WHERE block_id = '{ws1BlockId}'");

        // 7. Orphan raw_column with no matching worksheet_column
        var orphanColId = Guid.NewGuid();
        db.Execute(c => { DuckDbRawCatalog.UpsertColumn(c, orphanColId, ws1Id, ws1BlockId, "c_orphan", WorksheetDataType.Numeric); return 0; }, Token);
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        db.Execute(c => { DuckDbRawCatalog.DeleteColumn(c, orphanColId); return 0; }, Token);

        // 7b. Target worksheet_column referenced by raw_column belonging to another worksheet and unrelated block
        var foreignRefColId = Guid.NewGuid();
        await new DuckDbWorksheetColumnRepository(db, tp).AddAsync(
            new WorksheetColumn { Id = foreignRefColId, WorksheetId = ws1Id, Index = 1, Name = "ForeignRef", DataType = WorksheetDataType.Numeric }, Token);
        db.Execute(c => { DuckDbRawCatalog.UpsertColumn(c, foreignRefColId, ws2Id, ws2BlockId, "c_foreign_ref", WorksheetDataType.Numeric); return 0; }, Token);
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));
        db.Execute(c => { DuckDbRawCatalog.DeleteColumn(c, foreignRefColId); return 0; }, Token);
        await new DuckDbWorksheetColumnRepository(db, tp).DeleteAsync(foreignRefColId, Token);

        // 8. Missing target physical table (must fail closed, never hidden by DROP TABLE IF EXISTS)
        ExecuteSql(db, $"DROP TABLE {DuckDbIdentifiers.Quote(ws1Table)}");
        await Assert.ThrowsAsync<RawDataStorageException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));

        // ws2 remains untouched through all rejected attempts
        Assert.NotNull(await new DuckDbWorksheetRepository(db).GetByIdAsync(ws2Id, Token));
    }

    [Theory]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.AfterTransactionBegin))]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.AfterOwnershipValidated))]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.AfterFirstBlockDropped))]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.AfterRawDataDeleted))]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.AfterMetadataDeleted))]
    [InlineData(nameof(DuckDbAtomicWorksheetDeletePhase.BeforeCommit))]
    public async Task RollbackControls_InjectedFailureAtAnyPhase_RollsBackAndDatabaseRemainsUsable(string phaseName)
    {
        var failPhase = Enum.Parse<DuckDbAtomicWorksheetDeletePhase>(phaseName);
        var dbPath = Path.Combine(_tempRoot, $"rb_{failPhase}.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new ManualTimeProvider(BaseTime);

        using var db = storage.Create(dbPath);
        var (projId, ws1Id, ws2Id, ws1ColIds, ws2ColIds) = await SeedTwoWorksheetsAsync(db, tp);

        var deleter = new DuckDbAtomicWorksheetDeleter(db, tp)
        {
            PhaseHook = p => { if (p == failPhase) throw new InvalidOperationException($"Injected {failPhase}"); }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => deleter.DeleteWorksheetAsync(projId, ws1Id, Token));

        // Both worksheets and all cells intact; DB usable
        Assert.Equal(2, (await new DuckDbWorksheetRepository(db).GetByProjectIdAsync(projId, Token)).Count);
        var b1 = await new DuckDbWorksheetRawDataStore(db).ReadColumnsAsync(ws1Id, ws1ColIds, 0, 1, Token);
        var b2 = await new DuckDbWorksheetRawDataStore(db).ReadColumnsAsync(ws2Id, ws2ColIds, 0, 1, Token);
        Assert.Equal([42.0], ((NumericRawDataColumn)b1.Columns[0]).Values);
        Assert.Equal([84.0], ((NumericRawDataColumn)b2.Columns[0]).Values);
        AssertPhysicalBlocksMatchCatalog(db);

        // Clean retry succeeds
        deleter.PhaseHook = null;
        var res = await deleter.DeleteWorksheetAsync(projId, ws1Id, Token);
        Assert.Equal(ws1Id, res.WorksheetId);
    }

    [Fact]
    public async Task CancellationRollbackFailureAndPostCommitCancellation_PreserveAr04Contracts()
    {
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new ManualTimeProvider(BaseTime);

        // 1. Cancel before transaction and after destructive step -> rollback cleanly
        var dbPath1 = Path.Combine(_tempRoot, "cancel.yat");
        using (var db = storage.Create(dbPath1))
        {
            var (projId, ws1Id, _, _, _) = await SeedTwoWorksheetsAsync(db, tp);
            using var cts1 = new CancellationTokenSource();
            var d1 = new DuckDbAtomicWorksheetDeleter(db, tp)
            {
                PhaseHook = p => { if (p == DuckDbAtomicWorksheetDeletePhase.AfterFirstBlockDropped) cts1.Cancel(); }
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => d1.DeleteWorksheetAsync(projId, ws1Id, cts1.Token));
            Assert.NotNull(await new DuckDbWorksheetRepository(db).GetByIdAsync(ws1Id, Token));
            AssertPhysicalBlocksMatchCatalog(db);

            // 2. Post-commit cancellation returns success without claiming rollback
            using var ctsPost = new CancellationTokenSource();
            var dPost = new DuckDbAtomicWorksheetDeleter(db, tp)
            {
                PhaseHook = p => { if (p == DuckDbAtomicWorksheetDeletePhase.AfterCommit) ctsPost.Cancel(); }
            };
            var res = await dPost.DeleteWorksheetAsync(projId, ws1Id, ctsPost.Token);
            Assert.Equal(ws1Id, res.WorksheetId);
            Assert.Null(await new DuckDbWorksheetRepository(db).GetByIdAsync(ws1Id, Token));
        }

        // 3. Rollback failure -> MarkFaulted and subsequent operations rejected
        var dbPath2 = Path.Combine(_tempRoot, "faulted.yat");
        using (var db = storage.Create(dbPath2))
        {
            var (projId, ws1Id, ws2Id, _, _) = await SeedTwoWorksheetsAsync(db, tp);
            var dFault = new DuckDbAtomicWorksheetDeleter(db, tp)
            {
                PhaseHook = p => { if (p == DuckDbAtomicWorksheetDeletePhase.AfterFirstBlockDropped) throw new InvalidOperationException("primary-fail"); },
                BeforeRollbackHook = () => throw new IOException("rollback-io-fail")
            };

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() => dFault.DeleteWorksheetAsync(projId, ws1Id, Token));
            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            Assert.True(db.IsFaulted);
            await Assert.ThrowsAsync<ProjectStorageException>(() => new DuckDbWorksheetRepository(db).GetByIdAsync(ws2Id, Token));
        }
    }

    private static async Task<(Guid ProjId, Guid Ws1Id, Guid Ws2Id, Guid[] Ws1Cols, Guid[] Ws2Cols)> SeedTwoWorksheetsAsync(
        DuckDbProjectDatabase db, TimeProvider tp)
    {
        var proj = new Project { Id = Guid.NewGuid(), Name = "P", CreatedAt = tp.GetUtcNow(), UpdatedAt = tp.GetUtcNow() };
        await new DuckDbProjectRepository(db).AddAsync(proj, Token);
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var raw = new DuckDbWorksheetRawDataStore(db);

        var ws1Id = Guid.NewGuid();
        await wsRepo.AddAsync(new Worksheet { Id = ws1Id, ProjectId = proj.Id, Name = "WS1", RowCount = 1, ColumnCount = 1, CreatedAt = tp.GetUtcNow(), UpdatedAt = tp.GetUtcNow() }, Token);
        var c1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1Id, Index = 0, Name = "C1", DataType = WorksheetDataType.Numeric };
        await colRepo.AddAsync(c1, Token);
        await raw.WriteColumnsAsync(ws1Id, new RawDataBlock([new NumericRawDataColumn(c1.Id, [42.0])]), Token);

        var ws2Id = Guid.NewGuid();
        await wsRepo.AddAsync(new Worksheet { Id = ws2Id, ProjectId = proj.Id, Name = "WS2", RowCount = 1, ColumnCount = 1, CreatedAt = tp.GetUtcNow(), UpdatedAt = tp.GetUtcNow() }, Token);
        var c2 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws2Id, Index = 0, Name = "C2", DataType = WorksheetDataType.Numeric };
        await colRepo.AddAsync(c2, Token);
        await raw.WriteColumnsAsync(ws2Id, new RawDataBlock([new NumericRawDataColumn(c2.Id, [84.0])]), Token);

        return (proj.Id, ws1Id, ws2Id, [c1.Id], [c2.Id]);
    }

    private static void AssertNoWorksheetRemnants(DuckDbProjectDatabase db, Guid worksheetId)
    {
        Assert.Equal(0L, CountRows(db, $"SELECT count(*) FROM worksheet WHERE id = '{worksheetId}'"));
        Assert.Equal(0L, CountRows(db, $"SELECT count(*) FROM worksheet_column WHERE worksheet_id = '{worksheetId}'"));
        Assert.Equal(0L, CountRows(db, $"SELECT count(*) FROM raw_column WHERE worksheet_id = '{worksheetId}'"));
        Assert.Equal(0L, CountRows(db, $"SELECT count(*) FROM raw_block WHERE worksheet_id = '{worksheetId}'"));
    }

    private static void AssertPhysicalBlocksMatchCatalog(DuckDbProjectDatabase db)
    {
        db.Execute(conn =>
        {
            var catalogTables = new HashSet<string>(StringComparer.Ordinal);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT table_name FROM raw_block";
                using var r = cmd.ExecuteReader();
                while (r.Read()) catalogTables.Add(r.GetString(0));
            }

            var physicalTables = new HashSet<string>(StringComparer.Ordinal);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT table_name FROM duckdb_tables() WHERE database_name = current_database() AND schema_name = 'main' AND table_name LIKE 'blk_%'";
                using var r = cmd.ExecuteReader();
                while (r.Read()) physicalTables.Add(r.GetString(0));
            }

            Assert.Equal(catalogTables, physicalTables);
            return 0;
        }, Token);
    }

    private static void ExecuteSql(DuckDbProjectDatabase db, string sql) =>
        db.Execute(conn => { DuckDbRawCatalog.Execute(conn, sql); return 0; }, Token);

    private static long CountRows(DuckDbProjectDatabase db, string sql) =>
        db.Execute(conn => Convert.ToInt64(DuckDbRawCatalog.Scalar(conn, sql), CultureInfo.InvariantCulture), Token);

    private static long QueryScalarLong(DuckDbProjectDatabase db, string sql) => CountRows(db, sql);

    private static Guid QueryScalarGuid(DuckDbProjectDatabase db, string sql) =>
        db.Execute(conn => (Guid)DuckDbRawCatalog.Scalar(conn, sql)!, Token);

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
