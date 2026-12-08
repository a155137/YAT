using System.Text;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Analyses;
using YAT.Application.Exceptions;
using YAT.Application.Features.Worksheets.CreateWorksheet;
using YAT.Application.Features.Worksheets.DeleteWorksheet;
using YAT.Application.Graphs;
using YAT.app.Analyses;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.App.Tests;

public sealed class DeleteWorksheetIntegrationTests : IDisposable
{
    private readonly string _tempDir;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DeleteWorksheetIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ws-e02c-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task Session_PersistentDeletion_NotifiesOnce_AndRejectsUnsupportedOrStaleSession()
    {
        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj1"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new StubClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());

        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;
        var projectId = vm.CurrentProject!.Id;
        var ws2 = await session.CreateWorksheetAsync(new CreateWorksheetCommand(projectId, "WS2"), Token);

        var modCount = 0;
        session.ProjectModified += (_, _) => modCount++;

        // Stale ProjectId rejected with 0 notifications
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.DeleteWorksheetAsync(Guid.NewGuid(), ws2.Id, Token));
        Assert.Equal(0, modCount);

        // Actual persistent deletion raises ProjectModified exactly once
        await session.DeleteWorksheetAsync(projectId, ws2.Id, Token);
        Assert.Equal(1, modCount);
        Assert.True(session.IsWorksheetDeleted(ws2.Id));

        // Repeated/pre-commit failure raises no notification
        await Assert.ThrowsAnyAsync<Exception>(() =>
            session.DeleteWorksheetAsync(projectId, ws2.Id, Token));
        Assert.Equal(1, modCount);

        // Nonpersistent session without AtomicWorksheetDeleter throws NotSupportedException
        using var ps2 = comp.CreateProjectSession(Path.Combine(_tempDir, "ps2.yat"));
        using var nonPersistPs = new ProjectSession(
            ps2.Projects, ps2.Worksheets, ps2.WorksheetColumns, ps2.RawDataStore, ps2.PasteExecution, null);
        var inMem = comp.CreateMainWindowSession(nonPersistPs, clip, clip);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            inMem.DeleteWorksheetAsync(Guid.NewGuid(), Guid.NewGuid(), Token));
    }

    [Fact]
    public async Task WorksheetSelection_ActiveInactiveLastPositionAndFinalEmpty_BehaveCorrectly()
    {
        var (comp, workspace, lifecycle, shell) = await CreateShellAsync("sel");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;
        var pid = vm.CurrentProject!.Id;

        // Seed 3 worksheets: Sheet1 (pos 0), WS2 (pos 1), WS3 (pos 2)
        await vm.LoadProjectAsync();
        vm.WorksheetName = "WS2";
        await vm.CreateWorksheetCommand.ExecuteAsync(null);
        vm.WorksheetName = "WS3";
        await vm.CreateWorksheetCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Worksheets.Count);
        Assert.Equal("WS3", vm.SelectedWorksheet!.Name);

        // 1. Right-click inactive Sheet1 while WS3 is active -> WS3 stays active, Sheet1 removed!
        var sheet1Item = vm.ProjectExplorer.WorksheetItems.First(x => x.Name == "Sheet1");
        var confirmedPrompts = new List<(string Name, long Rows, int Cols, int Graphs)>();
        vm.ConfirmDeleteWorksheetAsync = (w, g) =>
        {
            confirmedPrompts.Add((w.Name, w.RowCount, w.ColumnCount, g));
            return Task.FromResult(true);
        };

        await vm.DeleteWorksheetCommand.ExecuteAsync(sheet1Item);
        Assert.Single(confirmedPrompts);
        Assert.Equal("Sheet1", confirmedPrompts[0].Name);
        Assert.Equal("WS3", vm.SelectedWorksheet!.Name);
        Assert.Equal(["WS2", "WS3"], vm.Worksheets.Select(w => w.Name));

        // 2. Delete active WS3 (last position) -> selects previous worksheet WS2
        var ws3Item = vm.ProjectExplorer.WorksheetItems.First(x => x.Name == "WS3");
        await vm.DeleteWorksheetCommand.ExecuteAsync(ws3Item);
        Assert.Equal("WS2", vm.SelectedWorksheet!.Name);
        Assert.Equal(["WS2"], vm.Worksheets.Select(w => w.Name));

        // 3. Cancel confirmation -> nothing deleted
        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(false);
        var ws2Item = vm.ProjectExplorer.WorksheetItems.First(x => x.Name == "WS2");
        await vm.DeleteWorksheetCommand.ExecuteAsync(ws2Item);
        Assert.Single(vm.Worksheets);

        // 4. Delete final worksheet WS2 -> empty state (SelectedWorksheet == null, Worksheets empty)
        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);
        await vm.DeleteWorksheetCommand.ExecuteAsync(ws2Item);
        Assert.Empty(vm.Worksheets);
        Assert.Null(vm.SelectedWorksheet);
        Assert.Null(vm.SelectedWorksheetColumns);
        Assert.Empty(vm.ProjectExplorer.WorksheetItems);
    }

    [Fact]
    public async Task GraphLifecycle_ClosesAssociatedOnlyAfterCommit_HandlesCloseThrow_AndPreservesSnapshots()
    {
        var (comp, workspace, lifecycle, shell) = await CreateShellAsync("graphs");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;
        vm.WorksheetName = "WS_B";
        await vm.CreateWorksheetCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Worksheets.Count);

        var wsA = vm.Worksheets[0];
        var wsB = vm.Worksheets[1];

        var closedTitles = new List<string>();
        var g1 = shell.OpenGraphs.Add("G_A1", () => { }, () => closedTitles.Add("G_A1"), graphType: GraphType.Histogram, sourceWorksheetId: wsA.Id, sourceWorksheetName: wsA.Name);
        var g2 = shell.OpenGraphs.Add("G_A2_Throws", () => { }, () => throw new InvalidOperationException("close-boom"), graphType: GraphType.BoxPlot, sourceWorksheetId: wsA.Id, sourceWorksheetName: wsA.Name);
        var gB = shell.OpenGraphs.Add(
            "G_B",
            () => { },
            () => closedTitles.Add("G_B"),
            captureSnapshot: () => new GraphExportSnapshot(
                new GraphRenderModel("G_B", new GraphAxisModel(new GraphAxisRange(0, 1), []), new GraphAxisModel(new GraphAxisRange(0, 1), [])),
                null,
                GraphThemes.Light),
            graphType: GraphType.ScatterPlot,
            sourceWorksheetId: wsB.Id,
            sourceWorksheetName: wsB.Name);

        // Confirm cancellation preserves all graph windows
        var observedGraphCount = -1;
        vm.ConfirmDeleteWorksheetAsync = (_, gCount) => { observedGraphCount = gCount; return Task.FromResult(false); };
        await vm.DeleteWorksheetCommand.ExecuteAsync(vm.ProjectExplorer.WorksheetItems.First(i => i.WorksheetId == wsA.Id));
        Assert.Equal(2, observedGraphCount);
        Assert.Equal(3, shell.OpenGraphs.Items.Count);
        Assert.Empty(closedTitles);

        // Duplicate command execution prevented while confirmation is open
        var tcs = new TaskCompletionSource<bool>();
        vm.ConfirmDeleteWorksheetAsync = (_, _) => tcs.Task;
        var firstRun = vm.DeleteWorksheetCommand.ExecuteAsync(vm.ProjectExplorer.WorksheetItems.First(i => i.WorksheetId == wsA.Id));
        Assert.False(vm.DeleteWorksheetCommand.CanExecute(vm.ProjectExplorer.WorksheetItems.First(i => i.WorksheetId == wsB.Id)));
        tcs.SetResult(true);
        await firstRun;

        // G_A1 closed, G_A2_Throws removed despite throw, G_B preserved and snapshot usable, DB deletion committed!
        Assert.Equal(["G_A1"], closedTitles);
        Assert.Single(shell.OpenGraphs.Items);
        Assert.Equal("G_B", shell.OpenGraphs.Items[0].Title);
        Assert.NotNull(gB.CaptureSnapshot());
        Assert.Contains("could not be closed cleanly", vm.ErrorMessage);
        Assert.True(session.IsWorksheetDeleted(wsA.Id));
    }

    [Fact]
    public async Task DelayedAnalysisPreparation_AfterWorksheetDeleted_SuppressesResultWindowAndReportsDeletion()
    {
        var (_, workspace, lifecycle, _) = await CreateShellAsync("delayed-analysis");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;
        var created = await session.CreateWorksheetWithStreamingDataAsync(
            "TargetWS",
            [new WorksheetColumnDefinition("V", WorksheetDataType.Numeric)],
            w => { w.BeginRow(); w.WriteDouble(1.5); w.EndRow(); },
            Token);
        await vm.LoadProjectAsync();
        var targetWs = vm.Worksheets.Single(w => w.Id == created.Worksheet.Id);

        var enteredBuild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowBuildFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new FakeAnalysisSetupDialogs
        {
            Answer = setup => new AnalysisConfiguration(setup.WorksheetId, [setup.Variables[0].WorksheetColumnId], null)
        };
        var results = new FakeAnalysisResultPresenter();
        var controller = new DescriptiveStatisticsController(
            dialogs,
            results,
            new DescriptiveStatisticsBuilder(),
            (data, ct) =>
            {
                enteredBuild.TrySetResult();
                allowBuildFinish.Task.GetAwaiter().GetResult();
                return new DescriptiveStatisticsBuilder().Build(data, ct);
            });

        var runTask = controller.ConfigureAsync(session, targetWs, Token);
        await enteredBuild.Task;

        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);
        await vm.DeleteWorksheetCommand.ExecuteAsync(
            vm.ProjectExplorer.WorksheetItems.Single(w => w.WorksheetId == targetWs.Id));

        allowBuildFinish.TrySetResult();
        await runTask;

        Assert.True(session.IsWorksheetDeleted(targetWs.Id));
        Assert.Empty(results.Shown);
        Assert.Contains(dialogs.Errors, e => e.Contains("deleted before the analysis result could be displayed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ActiveDeletion_DiscardsPendingGridLoad_AndInactiveDeletion_PreservesActiveSelectionAndCaches()
    {
        var (_, workspace, lifecycle, _) = await CreateShellAsync("grid-cache");
        using var _ = workspace;
        var session = lifecycle.CurrentSession!;
        var vm = lifecycle.Project!;

        var ws1 = await session.CreateWorksheetWithStreamingDataAsync(
            "WS1_Data",
            [new WorksheetColumnDefinition("C1", WorksheetDataType.Numeric)],
            w => { w.BeginRow(); w.WriteDouble(10.0); w.EndRow(); },
            Token);
        var ws2 = await session.CreateWorksheetWithStreamingDataAsync(
            "WS2_Data",
            [new WorksheetColumnDefinition("C2", WorksheetDataType.Numeric)],
            w => { w.BeginRow(); w.WriteDouble(20.0); w.EndRow(); },
            Token);

        await vm.LoadProjectAsync();
        var vWs1 = vm.Worksheets.Single(w => w.Id == ws1.Worksheet.Id);
        var vWs2 = vm.Worksheets.Single(w => w.Id == ws2.Worksheet.Id);

        // Load WS2 first so it is active, then delete inactive WS1 -> WS2 selection, columns and summary stay intact.
        vm.SelectedWorksheet = vWs2;
        if (vm.GridLoadTask is { } load2) await load2;
        var ws2SummaryBefore = vm.GridPageSummary;

        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);
        await vm.DeleteWorksheetCommand.ExecuteAsync(
            vm.ProjectExplorer.WorksheetItems.Single(w => w.WorksheetId == vWs1.Id));

        Assert.Equal(vWs2.Id, vm.SelectedWorksheet?.Id);
        Assert.Equal(["C2"], vm.SelectedWorksheetColumns!.Select(c => c.Name));
        Assert.Equal(ws2SummaryBefore, vm.GridPageSummary);

        // Trigger a grid load on active WS2 (via selection cycle) and immediately delete WS2 -> final state stays empty.
        vm.SelectedWorksheet = null;
        vm.SelectedWorksheet = vWs2;
        var pendingGridTask = vm.GridLoadTask;
        await vm.DeleteWorksheetCommand.ExecuteAsync(
            vm.ProjectExplorer.WorksheetItems.Single(w => w.WorksheetId == vWs2.Id));
        if (pendingGridTask is not null) await pendingGridTask;

        Assert.Equal("Sheet1", vm.SelectedWorksheet?.Name);
        Assert.NotNull(vm.SelectedWorksheetColumns);
        Assert.Empty(vm.SelectedWorksheetColumns!);
        Assert.Contains(vm.Worksheets, w => w.Name == "Sheet1");
        Assert.DoesNotContain(vm.Worksheets, w => w.Id == vWs2.Id);
    }

    [Fact]
    public async Task StorageFault_AndPreCommitCancel_PreserveState_WhilePostCommitUiExceptionPreservesCommit()
    {
        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "faults"));
        using var workspace = comp.CreateProjectWorkspace();
        var basePs = await workspace.CreateTemporaryProjectAsync(Token);
        var deleter = new ScriptedAtomicWorksheetDeleter();
        using var customPs = new ProjectSession(
            basePs.Projects,
            basePs.Worksheets,
            basePs.WorksheetColumns,
            basePs.RawDataStore,
            basePs.PasteExecution,
            basePs.Database,
            basePs.AtomicWorksheetCreator,
            basePs.AtomicWorksheetColumnDeleter,
            basePs.AtomicWorksheetPasteExecutor,
            deleter)
        {
            ProjectId = basePs.ProjectId
        };
        var clip = new StubClipboard();
        var session = comp.CreateMainWindowSession(customPs, clip, clip);

        var modCount = 0;
        session.ProjectModified += (_, _) => modCount++;

        var vm = new MainWindowViewModel(session);
        await vm.LoadProjectAsync();
        var ws = vm.Worksheets.Single();
        vm.ConfirmDeleteWorksheetAsync = (_, _) => Task.FromResult(true);

        var wsItem = new ProjectExplorerWorksheetItem(ws);

        // 1. Pre-commit cancellation -> ErrorMessage stays null, 0 ProjectModified, worksheet preserved
        deleter.NextException = new OperationCanceledException();
        await vm.DeleteWorksheetCommand.ExecuteAsync(wsItem);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(0, modCount);
        Assert.False(session.IsWorksheetDeleted(ws.Id));
        Assert.Single(vm.Worksheets);

        // 2. Storage fault -> ErrorMessage set (distinguishable from cancel), 0 ProjectModified, worksheet preserved
        deleter.NextException = new ProjectStorageException(ProjectStorageError.CannotOpen, "simulated disk fault", new IOException("io"));
        await vm.DeleteWorksheetCommand.ExecuteAsync(wsItem);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal(0, modCount);
        Assert.False(session.IsWorksheetDeleted(ws.Id));
        Assert.Single(vm.Worksheets);

        // 3. Committed deletion + post-commit UI callback exception -> 1 ProjectModified, commit preserved, message does not claim DB failure
        deleter.NextException = null;
        deleter.Inner = basePs.AtomicWorksheetDeleter;
        vm.CloseAssociatedGraphs = _ => throw new InvalidOperationException("ui-cleanup-boom");
        await vm.DeleteWorksheetCommand.ExecuteAsync(wsItem);
        Assert.Equal(1, modCount);
        Assert.True(session.IsWorksheetDeleted(ws.Id));
        Assert.Empty(vm.Worksheets);
        Assert.Contains("was deleted, but the workspace view could not be fully refreshed", vm.ErrorMessage);
    }

    private sealed class ScriptedAtomicWorksheetDeleter : IAtomicWorksheetDeleter
    {
        public Exception? NextException { get; set; }
        public IAtomicWorksheetDeleter? Inner { get; set; }

        public Task<DeletedWorksheetResult> DeleteWorksheetAsync(
            Guid projectId,
            Guid worksheetId,
            CancellationToken cancellationToken = default)
        {
            if (NextException is not null)
            {
                throw NextException;
            }

            return Inner!.DeleteWorksheetAsync(projectId, worksheetId, cancellationToken);
        }
    }

    private async Task<(CompositionRoot, ProjectWorkspace, ProjectLifecycleController, MainWindowShellViewModel)> CreateShellAsync(string name)
    {
        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, name));
        var workspace = comp.CreateProjectWorkspace();
        var clip = new StubClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        var shell = comp.CreateMainWindowShellViewModel(
            lifecycle,
            comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));
        return (comp, workspace, lifecycle, shell);
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }
}
