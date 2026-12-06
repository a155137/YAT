using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Analyses;
using YAT.Application.Features.Projects.CreateProject;
using YAT.Application.Features.Projects.RenameProject;
using YAT.Application.Features.Worksheets.AddWorksheetColumn;
using YAT.Application.Features.Worksheets.CreateWorksheet;
using YAT.Application.Features.Worksheets.DeleteWorksheetColumns;
using YAT.Application.Features.Worksheets.RenameWorksheet;
using YAT.Application.Filtering;
using YAT.Application.Graphs;
using YAT.Application.Ingestion;
using YAT.Application.Queries;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.ViewModels;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;
using YAT.Infrastructure.Persistence.InMemory;

namespace YAT.App.Tests;

public sealed class MetadataQueryOptimizationTests
{
    [Fact]
    public async Task ProjectLoad_WorksheetSwitch_Paging_HorizontalScroll_AndFtImport_EliminateRedundantMetadataQueries()
    {
        using var dir = new TemporaryDirectory();
        var counters = new QueryCounters();
        var (session, projectId, ws1, ws2) = await CreateSeededCountingSessionAsync(dir.File("proj.duckdb"), counters);

        var mainVm = new MainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(mainVm, session, coordinator);

        counters.Reset();

        // 1. LoadProjectAsync: ProjectMetadataQueryService.LoadAsync loads project (1), worksheets (1), columns (2).
        //    Bridge + LoadGridPageAsync must NOT re-query GetByIdAsync or GetByWorksheetIdAsync.
        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;
        bridge.SyncFromViewModel();

        Assert.Equal(ws1.Id, mainVm.SelectedWorksheet?.Id);
        Assert.Equal(64, mainVm.GridColumns.Count);
        Assert.Equal(600, mainVm.TotalRowCount);
        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(2, counters.ColumnsGetByWorksheetId); // Only the 2 calls inside ProjectMetadataQueryService.LoadAsync

        counters.Reset();

        // 2. Horizontal scroll across 2 blocks (cols 0..63): 0 metadata queries, 0 row-count queries.
        coordinator.RequestVisibleColumns(0, 31);
        await WaitForCoordinatorAsync(coordinator);
        coordinator.RequestVisibleColumns(32, 63);
        await WaitForCoordinatorAsync(coordinator);

        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(0, counters.ColumnsGetByWorksheetId);
        Assert.Equal(0, counters.RawGetWorksheetRowCount);
        Assert.True(counters.RawReadColumns >= 2);

        counters.Reset();

        // 3. Vertical paging (NextPage -> PreviousPage): 0 metadata queries, 0 row-count queries.
        await mainVm.NextPageCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;
        Assert.Equal(500, mainVm.GridRowOffset);
        Assert.Equal(100, mainVm.GridPageRowCount);

        await mainVm.PreviousPageCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;
        Assert.Equal(0, mainVm.GridRowOffset);
        Assert.Equal(500, mainVm.GridPageRowCount);

        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(0, counters.ColumnsGetByWorksheetId);
        Assert.Equal(0, counters.RawGetWorksheetRowCount);

        counters.Reset();

        // 4. Rapid worksheet switch to ws2 (already loaded in ProjectMetadata): 0 metadata queries.
        mainVm.SelectedWorksheet = mainVm.Worksheets.Single(w => w.Id == ws2.Id);
        await mainVm.GridLoadTask;

        Assert.Equal(ws2.Id, mainVm.SelectedWorksheet.Id);
        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(0, counters.ColumnsGetByWorksheetId);
        Assert.Equal(1, counters.RawGetWorksheetRowCount);

        counters.Reset();

        // 5. FT Import (PublishImportedWorksheetAsync): 0 metadata queries.
        var ws3 = new Worksheet { Id = Guid.NewGuid(), ProjectId = projectId, Name = "FT_Imported", RowCount = 10 };
        var ws3Cols = new[]
        {
            new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws3.Id, Index = 0, Name = "SITE", DataType = WorksheetDataType.Numeric },
            new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws3.Id, Index = 1, Name = "VOUT", DataType = WorksheetDataType.Numeric }
        };
        await mainVm.PublishImportedWorksheetAsync(ws3, ws3Cols);
        await mainVm.GridLoadTask;

        Assert.Equal(ws3.Id, mainVm.SelectedWorksheet.Id);
        Assert.Equal(2, mainVm.GridColumns.Count);
        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(0, counters.ColumnsGetByWorksheetId);
    }

    [Fact]
    public async Task RapidWorksheetSwitching_CancelsObsoleteLoadAndRejectsStaleResults()
    {
        var projects = new InMemoryProjectRepository();
        var worksheets = new InMemoryWorksheetRepository();
        var worksheetColumns = new InMemoryWorksheetColumnRepository();
        var gatedRawStore = new GatedRawDataStore();

        var session = BuildSession(projects, worksheets, worksheetColumns, gatedRawStore, new StubClipboard());
        var mainVm = new MainWindowViewModel(session);
        await mainVm.CreateDefaultWorkspaceAsync();
        await mainVm.NewWorksheetCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        var ws1 = mainVm.Worksheets[0];
        var ws2 = mainVm.Worksheets[1];

        gatedRawStore.RowCounts[ws1.Id] = 111;
        gatedRawStore.RowCounts[ws2.Id] = 222;

        // Pause ws1's row count query when switching back to ws1.
        var ws1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ws1Release = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        gatedRawStore.GateForWorksheet(ws1.Id, ct =>
        {
            ws1Started.TrySetResult();
            return ws1Release.Task.WaitAsync(ct);
        });

        mainVm.SelectedWorksheet = ws1;
        var ws1LoadTask = mainVm.GridLoadTask;
        await ws1Started.Task;

        // Rapidly switch to ws2 while ws1 is still pending.
        mainVm.SelectedWorksheet = ws2;
        var ws2LoadTask = mainVm.GridLoadTask;
        await ws2LoadTask;

        Assert.Equal(ws2.Id, mainVm.SelectedWorksheet.Id);
        Assert.Equal(222, mainVm.TotalRowCount);

        // Release stale ws1 result (or cancellation) - must NOT overwrite ws2.
        ws1Release.TrySetResult(111);
        await ws1LoadTask;

        Assert.Equal(ws2.Id, mainVm.SelectedWorksheet.Id);
        Assert.Equal(222, mainVm.TotalRowCount);
        Assert.Null(mainVm.ErrorMessage);
    }

    [Fact]
    public async Task PasteAndDeleteColumns_KeepMetadataAndViewportConsistentInDuckDb()
    {
        using var dir = new TemporaryDirectory();
        var counters = new QueryCounters();
        var clipboard = new StubClipboard { Text = "A\tB\tC\n1\t2\t3\n4\t5\t6\n" };
        var (session, _, ws1, _) = await CreateSeededCountingSessionAsync(dir.File("paste_del.duckdb"), counters, columnCount: 2, rowCount: 2, clipboard: clipboard);

        var mainVm = new MainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(mainVm, session, coordinator);

        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;

        counters.Reset();

        // Paste 3 columns starting at index 2 -> total 5 columns.
        await mainVm.PasteCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        Assert.Equal(5, mainVm.GridColumns.Count);
        Assert.Equal(2, mainVm.TotalRowCount);
        // 1 call inside PasteExecutionService (AR-06 atomic validation); 0 redundant calls from UI refresh or viewport bridge.
        Assert.Equal(1, counters.WorksheetGetById);

        // Load block 0 into coordinator and verify 5 columns present.
        coordinator.RequestVisibleColumns(0, 4);
        await WaitForCoordinatorAsync(coordinator);
        var snapAfterPaste = coordinator.CreateRenderSnapshot(0, 4);
        Assert.Equal(5, snapAfterPaste.Columns.Count);

        counters.Reset();

        // Delete column index 1 -> total 4 columns, reindexed 0..3.
        mainVm.SelectColumn(mainVm.SelectedWorksheetColumns![1].Id);
        await mainVm.DeleteSelectedColumnsCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        Assert.Equal(4, mainVm.GridColumns.Count);
        Assert.Equal([0, 1, 2, 3], mainVm.GridColumns.Select(c => c.Index).ToArray());

        coordinator.RequestVisibleColumns(0, 3);
        await WaitForCoordinatorAsync(coordinator);
        var snapAfterDelete = coordinator.CreateRenderSnapshot(0, 3);
        Assert.Equal(4, snapAfterDelete.Columns.Count);
    }

    [Fact]
    public async Task ProjectReplacementDuringPendingQuery_RetiresGracefullyWithoutErrors()
    {
        var projects = new InMemoryProjectRepository();
        var worksheets = new InMemoryWorksheetRepository();
        var worksheetColumns = new InMemoryWorksheetColumnRepository();
        var gatedRawStore = new GatedRawDataStore();

        var session = BuildSession(projects, worksheets, worksheetColumns, gatedRawStore, new StubClipboard());
        var mainVm = new MainWindowViewModel(session);
        await mainVm.CreateDefaultWorkspaceAsync();
        await mainVm.NewWorksheetCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        var ws1 = mainVm.Worksheets[0];
        var ws1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ws1Release = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        gatedRawStore.GateForWorksheet(ws1.Id, ct =>
        {
            ws1Started.TrySetResult();
            return ws1Release.Task.WaitAsync(ct);
        });

        mainVm.SelectedWorksheet = ws1;
        var pendingLoad = mainVm.GridLoadTask;
        await ws1Started.Task;

        // Simulate project replacement retiring the old session while a query is pending.
        var suspendTask = session.SuspendAsync(TestContext.Current.CancellationToken);
        ws1Release.TrySetResult(50);
        await suspendTask;
        session.Retire();
        await pendingLoad;

        // Subsequent queries on retired session fail with ProjectSessionClosedException, not corrupting state.
        await Assert.ThrowsAsync<ProjectSessionClosedException>(() =>
            session.LoadWorksheetRowCountAsync(ws1.Id, TestContext.Current.CancellationToken));
        Assert.Null(mainVm.ErrorMessage);
    }

    [Fact]
    public async Task LargeWorksheetVirtualization_1000Columns_RespectsBlockCacheWithoutRedundantMetadataQueries()
    {
        using var dir = new TemporaryDirectory();
        var counters = new QueryCounters();
        var (session, _, ws1, _) = await CreateSeededCountingSessionAsync(dir.File("large_1000.duckdb"), counters, columnCount: 1000, rowCount: 550);

        var mainVm = new MainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(mainVm, session, coordinator);

        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;

        Assert.Equal(1000, mainVm.GridColumns.Count);
        Assert.Equal(550, mainVm.TotalRowCount);
        counters.Reset();

        // Scroll across 10 distinct 32-column blocks (exceeding MaxCachedBlocks = 8).
        for (var block = 0; block < 10; block++)
        {
            var first = block * WorksheetViewportDataCoordinator.BlockColumnCount;
            coordinator.RequestVisibleColumns(first, first + 10);
            await WaitForCoordinatorAsync(coordinator);
        }

        Assert.Equal(0, counters.WorksheetGetById);
        Assert.Equal(0, counters.ColumnsGetByWorksheetId);
        Assert.Equal(0, counters.RawGetWorksheetRowCount);
        Assert.Equal(WorksheetViewportDataCoordinator.MaxCachedBlocks, coordinator.CachedBlockCount);

        var snap = coordinator.CreateRenderSnapshot(9 * 32, 9 * 32 + 5);
        Assert.Equal(1000, snap.Columns.Count);
        Assert.Equal(500, snap.PageRowCount);
        Assert.True(snap.TryGetColumn(9 * 32, out _));
    }

    [Fact]
    public async Task GetColumnWindowAsync_FastPath_RejectsCrossWorksheetColumns()
    {
        using var dir = new TemporaryDirectory();
        var counters = new QueryCounters();
        var (session, _, ws1, ws2) = await CreateSeededCountingSessionAsync(dir.File("cross_ws.duckdb"), counters, columnCount: 2, rowCount: 2);

        var mainVm = new MainWindowViewModel(session);
        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;

        var ws1Col = mainVm.SelectedWorksheetColumns![0];
        await Assert.ThrowsAsync<ArgumentException>(() =>
            session.LoadWorksheetColumnWindowAsync(ws2.Id, 0, [ws1Col], 10, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FewerRowOverwriteOnLongestColumn_AndCompleteColumnDeletion_PreserveDisplayedValuesAndPageBounds()
    {
        using var dir = new TemporaryDirectory();
        var counters = new QueryCounters();
        var clipboard = new StubClipboard();
        // Start with 2 columns, 550 rows (2 pages: 500 + 50).
        var (session, _, ws1, _) = await CreateSeededCountingSessionAsync(dir.File("shrink.duckdb"), counters, columnCount: 2, rowCount: 550, clipboard: clipboard);

        var mainVm = new MainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(mainVm, session, coordinator);

        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;

        // Navigate to page 2 (rows 500..549).
        await mainVm.NextPageCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;
        Assert.Equal(500, coordinator.RowOffset);
        Assert.Equal(50, coordinator.PageRowCount);

        // Overwrite col 0 and col 1 with fewer rows (3 rows total), resetting to page 1.
        mainVm.SelectColumn(mainVm.SelectedWorksheetColumns![0].Id);
        clipboard.Text = "X0\tX1\n10.5\t20.5\n30.5\t40.5\n50.5\t60.5\n";
        await mainVm.PasteCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        Assert.Equal(0, coordinator.RowOffset);
        Assert.Equal(3, coordinator.TotalRowCount);
        Assert.Equal(3, coordinator.PageRowCount);

        coordinator.RequestVisibleColumns(0, 1);
        await WaitForCoordinatorAsync(coordinator);
        var snap = coordinator.CreateRenderSnapshot(0, 1);
        Assert.True(snap.TryGetColumn(0, out var col0Data));
        var numericCol0 = Assert.IsType<NumericRawDataColumn>(col0Data!.Values);
        Assert.Equal([10.5, 30.5, 50.5], numericCol0.Values.ToArray());

        // SetPage beyond TotalRowCount must yield 0 page rows safely without throwing.
        coordinator.SetPage(500);
        Assert.Equal(0, coordinator.PageRowCount);

        // Complete column deletion leaves empty worksheet (0 columns, 0 rows).
        mainVm.SelectColumn(mainVm.SelectedWorksheetColumns[0].Id);
        mainVm.ToggleColumnSelection(mainVm.SelectedWorksheetColumns[1].Id);
        await mainVm.DeleteSelectedColumnsCommand.ExecuteAsync(null);
        await mainVm.GridLoadTask;

        Assert.Empty(mainVm.GridColumns);
        Assert.Empty(coordinator.Columns);
        Assert.Equal(0, coordinator.TotalRowCount);
        Assert.Equal(0, coordinator.PageRowCount);
    }

    [Fact]
    public async Task GenerationRejection_RejectsLateBlockResult_EvenWhenQueryIgnoresCancellation()
    {
        var projects = new InMemoryProjectRepository();
        var worksheets = new InMemoryWorksheetRepository();
        var worksheetColumns = new InMemoryWorksheetColumnRepository();
        var rawStore = new InMemoryRawStoreWithIgnoringBlockGate();

        var now = DateTimeOffset.UtcNow;
        var project = new Project { Id = Guid.NewGuid(), Name = "GenProj", CreatedAt = now, UpdatedAt = now };
        await projects.AddAsync(project, CancellationToken.None);
        var ws1 = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "S1", RowCount = 2, CreatedAt = now, UpdatedAt = now };
        var ws2 = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "S2", RowCount = 2, CreatedAt = now, UpdatedAt = now };
        await worksheets.AddAsync(ws1, CancellationToken.None);
        await worksheets.AddAsync(ws2, CancellationToken.None);
        var c1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 0, Name = "C1", DataType = WorksheetDataType.Numeric };
        var c2 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws2.Id, Index = 0, Name = "C2", DataType = WorksheetDataType.Numeric };
        await worksheetColumns.SaveBatchAsync([c1, c2], [], CancellationToken.None);

        var blockStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockRelease = new TaskCompletionSource<RawDataBlock>(TaskCreationOptions.RunContinuationsAsynchronously);
        rawStore.GateRead(ws1.Id, c1.Id, () =>
        {
            blockStarted.TrySetResult();
            return blockRelease.Task; // Intentionally ignores CancellationToken!
        });
        rawStore.SetData(ws2.Id, c2.Id, [99.0, 100.0]);

        var session = BuildSession(projects, worksheets, worksheetColumns, rawStore, new StubClipboard(), project.Id);
        var mainVm = new MainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(mainVm, session, coordinator);

        await mainVm.LoadProjectAsync(ws1.Id);
        await mainVm.GridLoadTask;

        coordinator.RequestVisibleColumns(0, 0);
        await blockStarted.Task;

        // Switch to ws2 while ws1's block read ignores cancellation.
        mainVm.SelectedWorksheet = mainVm.Worksheets.Single(w => w.Id == ws2.Id);
        // Release ws1's stale block right after switching so session gate unblocks for ws2.
        blockRelease.SetResult(new RawDataBlock([new NumericRawDataColumn(c1.Id, [1.0, 2.0])]));

        await mainVm.GridLoadTask;
        coordinator.RequestVisibleColumns(0, 0);
        await WaitForCoordinatorAsync(coordinator);

        var snap = coordinator.CreateRenderSnapshot(0, 0);
        Assert.Equal(ws2.Id, snap.WorksheetId);
        Assert.True(snap.TryGetColumn(0, out var c2Data));
        Assert.Equal("C2", c2Data!.Column.Name);
        var c2Values = Assert.IsType<NumericRawDataColumn>(c2Data.Values);
        Assert.Equal([99.0, 100.0], c2Values.Values.ToArray());
    }

    private static async Task WaitForCoordinatorAsync(WorksheetViewportDataCoordinator coordinator)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (coordinator.IsBusy && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.False(coordinator.IsBusy);
    }

    private static async Task<(MainWindowSession Session, Guid ProjectId, Worksheet Ws1, Worksheet Ws2)> CreateSeededCountingSessionAsync(
        string dbPath,
        QueryCounters counters,
        int columnCount = 64,
        int rowCount = 600,
        StubClipboard? clipboard = null)
    {
        var projects = new CountingProjectRepository(new InMemoryProjectRepository(), counters);
        var worksheets = new CountingWorksheetRepository(new InMemoryWorksheetRepository(), counters);
        var worksheetColumns = new CountingWorksheetColumnRepository(new InMemoryWorksheetColumnRepository(), counters);
        var rawStore = new CountingRawDataStore(new DuckDbWorksheetRawDataStore(new DuckDbRawDataStoreSettings(dbPath)), counters);

        var now = DateTimeOffset.UtcNow;
        var project = new Project { Id = Guid.NewGuid(), Name = "OptProj", CreatedAt = now, UpdatedAt = now };
        await projects.AddAsync(project, CancellationToken.None);

        var ws1 = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "Sheet1", RowCount = rowCount, CreatedAt = now, UpdatedAt = now };
        var ws2 = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "Sheet2", RowCount = 10, CreatedAt = now, UpdatedAt = now };
        await worksheets.AddAsync(ws1, CancellationToken.None);
        await worksheets.AddAsync(ws2, CancellationToken.None);

        var cols1 = Enumerable.Range(0, columnCount)
            .Select(i => new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = i, Name = $"C{i}", DataType = WorksheetDataType.Numeric })
            .ToArray();
        await worksheetColumns.SaveBatchAsync(cols1, [], CancellationToken.None);

        var values = Enumerable.Range(0, rowCount).Select(r => (double?)r).ToArray();
        await rawStore.WriteColumnsAsync(
            ws1.Id,
            new RawDataBlock(cols1.Select(c => new NumericRawDataColumn(c.Id, values)).ToArray()),
            CancellationToken.None);

        var ws2Col = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws2.Id, Index = 0, Name = "S2C0", DataType = WorksheetDataType.Numeric };
        await worksheetColumns.AddAsync(ws2Col, CancellationToken.None);
        await rawStore.WriteColumnsAsync(
            ws2.Id,
            new RawDataBlock([new NumericRawDataColumn(ws2Col.Id, Enumerable.Range(0, 10).Select(r => (double?)r).ToArray())]),
            CancellationToken.None);

        var session = BuildSession(projects, worksheets, worksheetColumns, rawStore, clipboard ?? new StubClipboard(), project.Id);
        return (session, project.Id, ws1, ws2);
    }

    private static MainWindowSession BuildSession(
        IProjectRepository projects,
        IWorksheetRepository worksheets,
        IWorksheetColumnRepository worksheetColumns,
        IWorksheetRawDataStore rawDataStore,
        StubClipboard clipboard,
        Guid? projectId = null)
    {
        var pasteExecution = new PasteExecutionService(worksheets, worksheetColumns, rawDataStore);
        return new MainWindowSession(
            new CreateProjectHandler(projects, TimeProvider.System),
            new RenameProjectHandler(projects, TimeProvider.System),
            new CreateWorksheetHandler(projects, worksheets, TimeProvider.System),
            new RenameWorksheetHandler(worksheets, TimeProvider.System),
            new AddWorksheetColumnHandler(worksheets, worksheetColumns),
            clipboard,
            clipboard,
            new WorksheetPastePlanner(new ColumnDataTypeDetector()),
            pasteExecution,
            worksheetColumns,
            new WorksheetDataQueryService(worksheets, worksheetColumns, rawDataStore),
            new DeleteWorksheetColumnsHandler(worksheets, worksheetColumns, rawDataStore),
            new WorksheetColumnsTsvExporter(worksheets, worksheetColumns, rawDataStore),
            new ProjectMetadataQueryService(projects, worksheets, worksheetColumns),
            new GraphDataQueryService(worksheets, worksheetColumns, rawDataStore),
            new FilterValuesQueryService(worksheetColumns, rawDataStore),
            new AnalysisDataQueryService(worksheets, worksheetColumns, rawDataStore),
            projectId);
    }

    private sealed class QueryCounters
    {
        public int WorksheetGetById;
        public int ColumnsGetByWorksheetId;
        public int RawGetWorksheetRowCount;
        public int RawReadColumns;

        public void Reset()
        {
            WorksheetGetById = 0;
            ColumnsGetByWorksheetId = 0;
            RawGetWorksheetRowCount = 0;
            RawReadColumns = 0;
        }
    }

    private sealed class CountingProjectRepository(IProjectRepository inner, QueryCounters counters) : IProjectRepository
    {
        public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetByIdAsync(id, cancellationToken);
        public Task AddAsync(Project project, CancellationToken cancellationToken = default) => inner.AddAsync(project, cancellationToken);
        public Task UpdateAsync(Project project, CancellationToken cancellationToken = default) => inner.UpdateAsync(project, cancellationToken);
        private readonly QueryCounters _unused = counters;
    }

    private sealed class CountingWorksheetRepository(IWorksheetRepository inner, QueryCounters counters) : IWorksheetRepository
    {
        public Task<Worksheet?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref counters.WorksheetGetById);
            return inner.GetByIdAsync(id, cancellationToken);
        }
        public Task<IReadOnlyList<Worksheet>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default) => inner.GetByProjectIdAsync(projectId, cancellationToken);
        public Task AddAsync(Worksheet worksheet, CancellationToken cancellationToken = default) => inner.AddAsync(worksheet, cancellationToken);
        public Task UpdateAsync(Worksheet worksheet, CancellationToken cancellationToken = default) => inner.UpdateAsync(worksheet, cancellationToken);
    }

    private sealed class CountingWorksheetColumnRepository(IWorksheetColumnRepository inner, QueryCounters counters) : IWorksheetColumnRepository
    {
        public Task<IReadOnlyList<WorksheetColumn>> GetByWorksheetIdAsync(Guid worksheetId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref counters.ColumnsGetByWorksheetId);
            return inner.GetByWorksheetIdAsync(worksheetId, cancellationToken);
        }
        public Task AddAsync(WorksheetColumn column, CancellationToken cancellationToken = default) => inner.AddAsync(column, cancellationToken);
        public Task UpdateAsync(WorksheetColumn column, CancellationToken cancellationToken = default) => inner.UpdateAsync(column, cancellationToken);
        public Task DeleteAsync(Guid columnId, CancellationToken cancellationToken = default) => inner.DeleteAsync(columnId, cancellationToken);
        public Task SaveBatchAsync(IReadOnlyList<WorksheetColumn> added, IReadOnlyList<WorksheetColumn> updated, CancellationToken cancellationToken = default) =>
            inner.SaveBatchAsync(added, updated, cancellationToken);
    }

    private sealed class CountingRawDataStore(IWorksheetRawDataStore inner, QueryCounters counters) : IWorksheetRawDataStore
    {
        public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken = default) =>
            inner.WriteColumnsAsync(worksheetId, block, cancellationToken);
        public Task WriteColumnsAsync(Guid worksheetId, IReadOnlyList<RawColumnSchema> columns, Action<IRawDataRowWriter> writeRows, CancellationToken cancellationToken = default) =>
            inner.WriteColumnsAsync(worksheetId, columns, writeRows, cancellationToken);
        public Task<RawDataBlock> ReadColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, long rowOffset, int rowCount, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref counters.RawReadColumns);
            return inner.ReadColumnsAsync(worksheetId, columnIds, rowOffset, rowCount, cancellationToken);
        }
        public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref counters.RawGetWorksheetRowCount);
            return inner.GetWorksheetRowCountAsync(worksheetId, cancellationToken);
        }
        public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken = default) =>
            inner.GetStoredColumnIdsAsync(worksheetId, cancellationToken);
        public Task<RawDistinctValues> GetDistinctValuesAsync(Guid worksheetId, Guid columnId, int limit, CancellationToken cancellationToken = default) =>
            inner.GetDistinctValuesAsync(worksheetId, columnId, limit, cancellationToken);
        public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default) =>
            inner.DeleteColumnsAsync(worksheetId, columnIds, cancellationToken);
    }

    private sealed class GatedRawDataStore : IWorksheetRawDataStore
    {
        private readonly Dictionary<Guid, Func<CancellationToken, Task<long>>> _gates = [];
        public Dictionary<Guid, long> RowCounts { get; } = [];

        public void GateForWorksheet(Guid worksheetId, Func<CancellationToken, Task<long>> gate) => _gates[worksheetId] = gate;

        public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WriteColumnsAsync(Guid worksheetId, IReadOnlyList<RawColumnSchema> columns, Action<IRawDataRowWriter> writeRows, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<RawDataBlock> ReadColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, long rowOffset, int rowCount, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RawDataBlock([]));
        public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken = default)
        {
            if (_gates.TryGetValue(worksheetId, out var gate))
            {
                return gate(cancellationToken);
            }

            return Task.FromResult(RowCounts.TryGetValue(worksheetId, out var count) ? count : 0L);
        }
        public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
        public Task<RawDistinctValues> GetDistinctValuesAsync(Guid worksheetId, Guid columnId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<RawDistinctValues>(new NumericRawDistinctValues(columnId, [], false, false));
        public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class InMemoryRawStoreWithIgnoringBlockGate : IWorksheetRawDataStore
    {
        private readonly Dictionary<Guid, (Guid ColId, Func<Task<RawDataBlock>> Gate)> _readGates = [];
        private readonly Dictionary<Guid, (Guid ColId, double?[] Values)> _data = [];

        public void GateRead(Guid worksheetId, Guid colId, Func<Task<RawDataBlock>> gate) => _readGates[worksheetId] = (colId, gate);
        public void SetData(Guid worksheetId, Guid colId, double?[] values) => _data[worksheetId] = (colId, values);

        public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WriteColumnsAsync(Guid worksheetId, IReadOnlyList<RawColumnSchema> columns, Action<IRawDataRowWriter> writeRows, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<RawDataBlock> ReadColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, long rowOffset, int rowCount, CancellationToken cancellationToken = default)
        {
            if (_readGates.TryGetValue(worksheetId, out var gateEntry))
            {
                return gateEntry.Gate();
            }

            if (_data.TryGetValue(worksheetId, out var entry) && columnIds.Contains(entry.ColId))
            {
                return Task.FromResult(new RawDataBlock([new NumericRawDataColumn(entry.ColId, entry.Values)]));
            }

            return Task.FromResult(new RawDataBlock([]));
        }
        public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_data.TryGetValue(worksheetId, out var entry) ? (long)entry.Values.Length : 2L);
        public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(_data.TryGetValue(worksheetId, out var entry)
                ? new HashSet<Guid> { entry.ColId }
                : _readGates.TryGetValue(worksheetId, out var gateEntry)
                    ? new HashSet<Guid> { gateEntry.ColId }
                    : new HashSet<Guid>());
        public Task<RawDistinctValues> GetDistinctValuesAsync(Guid worksheetId, Guid columnId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<RawDistinctValues>(new NumericRawDistinctValues(columnId, [], false, false));
        public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public string? Text { get; set; }
        public Task<string?> ReadTextAsync(CancellationToken ct = default) => Task.FromResult(Text);
        public Task WriteTextAsync(string text, CancellationToken ct = default)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }
}
