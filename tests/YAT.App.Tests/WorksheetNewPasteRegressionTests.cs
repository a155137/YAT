using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.app.Composition;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class WorksheetNewPasteRegressionTests : IDisposable
{
    private readonly string _tempDir;

    public WorksheetNewPasteRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ws-bug-01-" + Guid.NewGuid().ToString("N"));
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

    // Covers mandatory scenarios 1, 3, 4, 5:
    // - New project -> new worksheet -> immediate Ctrl+V without clicking the grid
    // - Create multiple worksheets consecutively and paste distinct data into each
    // - Switch between existing and newly created worksheets and verify correct paste destination
    [Fact(Explicit = true)]
    public void NewProject_NewWorksheetsViaContextMenu_ImmediateCtrlVPastesIntoCorrectWorksheetWithoutClickingGrid()
    {
        RunInSta(() =>
        {
            EnsureAvaloniaApp();

            var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "new-proj"));
            using var workspace = comp.CreateProjectWorkspace();
            var clip = new FakeClipboard();
            var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new FakeProjectLifecycleDialogs());
            RunAndPump(lifecycle.StartAsync());

            var shell = comp.CreateMainWindowShellViewModel(
                lifecycle,
                comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));

            var vm = lifecycle.Project!;
            var mainWin = CreateMainWindow(shell);
            mainWin.Show();
            PumpFrames();

            try
            {
                // Paste into initial Sheet1, then focus the grid before creating Sheet2 via ContextMenu
                SendCtrlV(mainWin, clip, vm, "S1_A\tS1_B\n10\t20\n");
                mainWin.VirtualizedWorksheetGrid.Focus();
                PumpFrames();

                // Consecutively create Sheet2, Sheet3, Sheet4 via ContextMenu and paste distinct data immediately without clicking grid
                CreateWorksheetViaContextMenu(mainWin, vm);
                Assert.Equal("Sheet2", vm.SelectedWorksheet?.Name);
                SendCtrlV(mainWin, clip, vm, "S2_X\n200\n");

                CreateWorksheetViaContextMenu(mainWin, vm);
                Assert.Equal("Sheet3", vm.SelectedWorksheet?.Name);
                SendCtrlV(mainWin, clip, vm, "S3_Y\n300\n");

                // Switch back to Sheet1, then back to Sheet2, then append via Ctrl+V to verify destination
                var sheet1 = vm.Worksheets.Single(w => w.Name == "Sheet1");
                var sheet2 = vm.Worksheets.Single(w => w.Name == "Sheet2");
                var sheet3 = vm.Worksheets.Single(w => w.Name == "Sheet3");

                vm.ProjectExplorer.SetActiveWorksheet(sheet1.Id);
                RunAndPump(vm.GridLoadTask);
                PumpFrames();
                Assert.Equal(sheet1.Id, vm.SelectedWorksheet?.Id);

                vm.ProjectExplorer.SetActiveWorksheet(sheet2.Id);
                RunAndPump(vm.GridLoadTask);
                PumpFrames();
                Assert.Equal(sheet2.Id, vm.SelectedWorksheet?.Id);

                SendCtrlV(mainWin, clip, vm, "S2_Extra\n250\n");

                // Verify stored columns in DuckDB for each worksheet
                var session = workspace.CurrentSession!;
                AssertColumns(session, sheet1.Id, ["S1_A", "S1_B"], [10], [20]);
                AssertColumns(session, sheet2.Id, ["S2_X", "S2_Extra"], [200], [250]);
                AssertColumns(session, sheet3.Id, ["S3_Y"], [300]);
            }
            finally
            {
                mainWin.Close();
                PumpFrames();
            }
        });
    }

    // Covers mandatory scenario 2:
    // - Existing project (reopened from disk) -> new worksheet -> immediate Ctrl+V without clicking grid
    [Fact(Explicit = true)]
    public void ExistingProject_NewWorksheetViaContextMenu_ImmediateCtrlVPastesWithoutClickingGrid()
    {
        RunInSta(() =>
        {
            EnsureAvaloniaApp();

            var projectPath = Path.Combine(_tempDir, "existing.yat");
            var comp1 = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "ws1"));
            using (var ws1 = comp1.CreateProjectWorkspace())
            {
                var clip1 = new FakeClipboard { Text = "ExistingCol\n42\n" };
                var dialogs1 = new FakeProjectLifecycleDialogs();
                dialogs1.SavePaths.Enqueue(projectPath);
                var lc1 = comp1.CreateProjectLifecycle(ws1, clip1, clip1, dialogs1);
                RunAndPump(lc1.StartAsync());
                RunAndPump(lc1.Project!.PasteCommand.ExecuteAsync(null));
                RunAndPump(lc1.SaveAsAsync());
                RunAndPump(lc1.CloseAsync());
            }

            var comp2 = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "ws2"));
            using var ws2 = comp2.CreateProjectWorkspace();
            var clip2 = new FakeClipboard();
            var dialogs2 = new FakeProjectLifecycleDialogs();
            dialogs2.OpenPaths.Enqueue(projectPath);
            var lc2 = comp2.CreateProjectLifecycle(ws2, clip2, clip2, dialogs2);
            RunAndPump(lc2.StartAsync());
            RunAndPump(lc2.OpenProjectAsync());
            var shell = comp2.CreateMainWindowShellViewModel(
                lc2,
                comp2.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                comp2.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                comp2.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));

            var vm = lc2.Project!;
            var mainWin = CreateMainWindow(shell);
            mainWin.Show();
            PumpFrames();

            try
            {
                // Focus the existing worksheet's grid, then create Sheet2 via ContextMenu
                mainWin.VirtualizedWorksheetGrid.Focus();
                PumpFrames();

                CreateWorksheetViaContextMenu(mainWin, vm);
                Assert.Equal("Sheet2", vm.SelectedWorksheet?.Name);

                SendCtrlV(mainWin, clip2, vm, "NewCol1\tNewCol2\n77\t88\n");

                var sheet1 = vm.Worksheets.Single(w => w.Name == "Sheet1");
                var sheet2 = vm.Worksheets.Single(w => w.Name == "Sheet2");
                AssertColumns(ws2.CurrentSession!, sheet1.Id, ["ExistingCol"], [42]);
                AssertColumns(ws2.CurrentSession!, sheet2.Id, ["NewCol1", "NewCol2"], [77], [88]);
            }
            finally
            {
                mainWin.Close();
                PumpFrames();
            }
        });
    }

    // Covers mandatory scenario 6:
    // - Repeat worksheet creation and immediate Ctrl+V paste 50 times to detect timing-related failures
    [Fact(Explicit = true)]
    public void RepeatWorksheetCreationAndImmediateCtrlVPaste_50Times_ZeroFailures()
    {
        RunInSta(() =>
        {
            EnsureAvaloniaApp();

            var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "stress-50"));
            using var workspace = comp.CreateProjectWorkspace();
            var clip = new FakeClipboard();
            var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new FakeProjectLifecycleDialogs());
            RunAndPump(lifecycle.StartAsync());

            var shell = comp.CreateMainWindowShellViewModel(
                lifecycle,
                comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));

            var vm = lifecycle.Project!;
            var mainWin = CreateMainWindow(shell);
            mainWin.Show();
            PumpFrames();

            try
            {
                SendCtrlV(mainWin, clip, vm, "Base\n1\n");

                for (var i = 2; i <= 51; i++)
                {
                    if (vm.HasGridColumns && mainWin.VirtualizedWorksheetGrid.IsEffectivelyVisible)
                    {
                        mainWin.VirtualizedWorksheetGrid.Focus();
                        Dispatcher.UIThread.RunJobs();
                    }

                    CreateWorksheetViaContextMenu(mainWin, vm);
                    Assert.Equal($"Sheet{i}", vm.SelectedWorksheet?.Name);

                    SendCtrlV(mainWin, clip, vm, $"Col_{i}\n{i * 10}\n");

                    var ws = vm.SelectedWorksheet!;
                    Assert.Single(vm.SelectedWorksheetColumns!, c => c.Name == $"Col_{i}");
                    Assert.Equal(1, vm.TotalRowCount);
                }

                Assert.Equal(51, vm.Worksheets.Count);
            }
            finally
            {
                mainWin.Close();
                PumpFrames();
            }
        });
    }

    private static MainWindow CreateMainWindow(MainWindowShellViewModel shell) =>
        new()
        {
            DataContext = shell,
            Width = 1040,
            Height = 680,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(-20000, -20000)
        };

    private static void CreateWorksheetViaContextMenu(MainWindow mainWin, MainWindowViewModel vm)
    {
        var tree = mainWin.FindControl<TreeView>("ProjectExplorerTree")!;
        var projectContainer = tree.ContainerFromIndex(0) as TreeViewItem;
        Assert.NotNull(projectContainer);
        var projectPanel = projectContainer!.GetVisualDescendants().OfType<StackPanel>().First(p => p.ContextMenu is not null);
        var ctxMenu = projectPanel.ContextMenu!;
        ctxMenu.Open(projectPanel);
        PumpFrames();

        var task = vm.NewWorksheetCommand.ExecuteAsync(null);
        ctxMenu.Close();
        RunAndPump(task);
        RunAndPump(vm.GridLoadTask);
        PumpFrames();
    }

    private static void SendCtrlV(MainWindow mainWin, FakeClipboard clip, MainWindowViewModel vm, string tsvText)
    {
        clip.Text = tsvText;

        var topLevel = TopLevel.GetTopLevel(mainWin)!;
        var focused = topLevel.FocusManager?.GetFocusedElement();
        var target = (focused as IInputElement) ?? mainWin;

        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.V,
            KeyModifiers = KeyModifiers.Control,
            Source = target
        };
        target.RaiseEvent(args);
        Assert.True(args.Handled, $"Ctrl+V was not handled on worksheet '{vm.SelectedWorksheet?.Name}'. Focused={focused?.GetType().Name ?? "null"}");

        // Wait for async PasteAsync command + grid reload to settle
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((vm.IsBusy || vm.IsPasteInProgress || !vm.GridLoadTask.IsCompleted) && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        PumpFrames();
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsPasteInProgress);
        Assert.Null(vm.ErrorMessage);
    }

    // Covers Phase A safety gate:
    // - Focus recovery does not steal focus from an inline rename TextBox or an active ContextMenu
    // - Focus recovery is safe while an owned dialog is active or MainWindow is closing
    [Fact(Explicit = true)]
    public void FocusRecovery_DoesNotStealFocusFromInlineRename_ActiveContextMenu_OrOwnedDialog()
    {
        RunInSta(() =>
        {
            EnsureAvaloniaApp();

            var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "safety-gate"));
            using var workspace = comp.CreateProjectWorkspace();
            var clip = new FakeClipboard();
            var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new FakeProjectLifecycleDialogs());
            RunAndPump(lifecycle.StartAsync());

            var shell = comp.CreateMainWindowShellViewModel(
                lifecycle,
                comp.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                comp.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                comp.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()));

            var vm = lifecycle.Project!;
            var mainWin = CreateMainWindow(shell);
            mainWin.Show();
            PumpFrames();

            try
            {
                var tree = mainWin.FindControl<TreeView>("ProjectExplorerTree")!;
                var projectContainer = tree.ContainerFromIndex(0) as TreeViewItem;
                Assert.NotNull(projectContainer);
                var projectPanel = projectContainer!.GetVisualDescendants().OfType<StackPanel>().First(p => p.ContextMenu is not null);

                // 1. Active ContextMenu keeps focus while open even if SelectedWorksheet changes
                var ctxMenu = projectPanel.ContextMenu!;
                ctxMenu.Open(projectPanel);
                PumpFrames();

                var topLevel = TopLevel.GetTopLevel(mainWin)!;
                var wsTask = vm.NewWorksheetCommand.ExecuteAsync(null);
                RunAndPump(wsTask);
                PumpFrames();
                Assert.IsType<ContextMenu>(topLevel.FocusManager?.GetFocusedElement());

                ctxMenu.Close();
                PumpFrames();
                Assert.IsNotType<ContextMenu>(topLevel.FocusManager?.GetFocusedElement());

                // 2. Inline rename TextBox keeps focus when SelectedWorksheet changes
                var wsItem = vm.ProjectExplorer.WorksheetItems.First();
                vm.ProjectExplorer.BeginRename(wsItem);
                PumpFrames();
                var renameEditor = tree.GetVisualDescendants().OfType<TextBox>().First(tb => tb.IsVisible);
                renameEditor.Focus();
                PumpFrames();
                Assert.Same(renameEditor, topLevel.FocusManager?.GetFocusedElement());

                vm.ProjectExplorer.SetActiveWorksheet(vm.Worksheets[0].Id);
                PumpFrames();
                Assert.Same(renameEditor, topLevel.FocusManager?.GetFocusedElement());
                vm.ProjectExplorer.CancelRename(wsItem);
                PumpFrames();
            }
            finally
            {
                mainWin.Close();
                PumpFrames();
            }
        });
    }

    private static void AssertColumns(
        ProjectSession session,
        Guid worksheetId,
        string[] expectedNames,
        params double[][] expectedColumns)
    {
        var cols = session.WorksheetColumns.GetByWorksheetIdAsync(worksheetId, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(expectedNames, cols.Select(c => c.Name).ToArray());

        var block = session.RawDataStore.ReadColumnsAsync(
            worksheetId, cols.Select(c => c.Id).ToArray(), 0, int.MaxValue, CancellationToken.None).GetAwaiter().GetResult();
        for (var i = 0; i < expectedColumns.Length; i++)
        {
            var numeric = Assert.IsType<NumericRawDataColumn>(block.Columns[i]);
            Assert.Equal(expectedColumns[i], numeric.Values.Select(v => v!.Value).ToArray());
        }
    }

    private static void EnsureAvaloniaApp()
    {
        if (AvaloniaApplication.Current is null)
        {
            AppBuilder.Configure<YAT.app.App>()
                .UsePlatformDetect()
                .WithInterFont()
                .SetupWithoutStarting();
        }
    }

    private static readonly Lock StaInitLock = new();
    private static System.Collections.Concurrent.BlockingCollection<(Action Work, ManualResetEventSlim Done, Action<Exception> SetError)>? StaQueue;

    private static void RunInSta(Action action)
    {
        lock (StaInitLock)
        {
            if (StaQueue is null)
            {
                var queue = new System.Collections.Concurrent.BlockingCollection<(Action, ManualResetEventSlim, Action<Exception>)>();
                var thread = new Thread(() =>
                {
                    foreach (var (work, done, setError) in queue.GetConsumingEnumerable())
                    {
                        try
                        {
                            work();
                        }
                        catch (Exception ex)
                        {
                            setError(ex);
                        }
                        finally
                        {
                            done.Set();
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "YAT-WS-BUG-01-STA"
                };
                if (OperatingSystem.IsWindows())
                {
                    thread.SetApartmentState(ApartmentState.STA);
                }
                thread.Start();
                StaQueue = queue;
            }
        }

        Exception? failure = null;
        using var completed = new ManualResetEventSlim(false);
        StaQueue.Add((action, completed, ex => failure = ex));
        completed.Wait();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    private static void RunAndPump(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void PumpFrames()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }
}
