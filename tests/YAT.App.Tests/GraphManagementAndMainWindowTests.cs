using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Graphs;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Graphs.Export;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class GraphManagementAndMainWindowTests : IDisposable
{
    private readonly string _tempDir;

    public GraphManagementAndMainWindowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ui07a-tests", Guid.NewGuid().ToString("N"));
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public string? Text { get; set; }
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult(Text);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) =>
            Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }

    [Fact]
    public void MinimizeRestoreAllTracksOnlyBatchMinimizedGraphsAndFocusesMainWindow()
    {
        var vm = new OpenGraphsViewModel();
        var mainFocusCount = 0;
        vm.SetFocusMainWindow(() => mainFocusCount++);

        var g1Minimized = false;
        var g2Minimized = true; // Already individually minimized before Minimize All
        var g3Minimized = false;

        var g1 = vm.Add("Graph 1", () => g1Minimized = false,
            isMinimized: () => g1Minimized,
            batchMinimize: () => { if (g1Minimized) return false; g1Minimized = true; return true; },
            batchRestore: () => g1Minimized = false);

        var g2 = vm.Add("Graph 2", () => g2Minimized = false,
            isMinimized: () => g2Minimized,
            batchMinimize: () => { if (g2Minimized) return false; g2Minimized = true; return true; },
            batchRestore: () => g2Minimized = false);

        var g3 = vm.Add("Graph 3", () => g3Minimized = false,
            isMinimized: () => g3Minimized,
            batchMinimize: () => { if (g3Minimized) return false; g3Minimized = true; return true; },
            batchRestore: () => g3Minimized = false);

        Assert.Equal("Minimize All", vm.MinimizeRestoreAllButtonText);
        Assert.False(vm.HasBatchMinimizedGraphs);

        // Minimize All: minimizes g1 and g3, skips already-minimized g2, focuses MainWindow
        vm.MinimizeRestoreAllCommand.Execute(null);

        Assert.True(g1Minimized);
        Assert.True(g2Minimized);
        Assert.True(g3Minimized);
        Assert.True(g1.IsBatchMinimized);
        Assert.False(g2.IsBatchMinimized);
        Assert.True(g3.IsBatchMinimized);
        Assert.Equal(1, mainFocusCount);
        Assert.True(vm.HasBatchMinimizedGraphs);
        Assert.Equal("Restore All", vm.MinimizeRestoreAllButtonText);

        // Restore All: restores ONLY g1 and g3; g2 remains minimized
        vm.MinimizeRestoreAllCommand.Execute(null);

        Assert.False(g1Minimized);
        Assert.True(g2Minimized);
        Assert.False(g3Minimized);
        Assert.False(g1.IsBatchMinimized);
        Assert.False(g3.IsBatchMinimized);
        Assert.False(vm.HasBatchMinimizedGraphs);
        Assert.Equal("Minimize All", vm.MinimizeRestoreAllButtonText);
    }

    [Fact]
    public void IndividualRestoreOrClosureResetsBatchMinimizeButtonState()
    {
        var vm = new OpenGraphsViewModel();
        var g1Min = false;
        var g2Min = false;

        var g1 = vm.Add("Graph 1", () => g1Min = false,
            isMinimized: () => g1Min,
            batchMinimize: () => { g1Min = true; return true; },
            batchRestore: () => g1Min = false);

        var g2 = vm.Add("Graph 2", () => g2Min = false,
            isMinimized: () => g2Min,
            batchMinimize: () => { g2Min = true; return true; },
            batchRestore: () => g2Min = false);

        vm.MinimizeRestoreAllCommand.Execute(null);
        Assert.Equal("Restore All", vm.MinimizeRestoreAllButtonText);

        // User individually restores g1
        g1Min = false;
        vm.NotifyItemWindowStateChanged(g1, isMinimized: false);
        Assert.False(g1.IsBatchMinimized);
        Assert.Equal("Restore All", vm.MinimizeRestoreAllButtonText); // g2 still batch-minimized

        // g2 is closed
        vm.Remove(g2);
        Assert.False(vm.HasBatchMinimizedGraphs);
        Assert.Equal("Minimize All", vm.MinimizeRestoreAllButtonText);
    }

    [Fact(Explicit = true)]
    public void OwnerMinimizeAndTaskbarRestore_PreservesExplicitlyMinimizedGraphWindowsAndManagerState()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                long fakeTick = 10_000;
                var openGraphs = new OpenGraphsViewModel();
                var owner = new Window { Title = "Main", Width = 800, Height = 500 };
                var exportFactory = new AvaloniaGraphExportWorkflowFactory(
                    new GraphExportService(),
                    new PowerPointGraphExporter());
                var presenter = new AvaloniaGraphWindowPresenter(owner, exportFactory, null, openGraphs, () => fakeTick);

                owner.Show();
                Dispatcher.UIThread.RunJobs();

                var g1 = new Window { Title = "Graph 1", Width = 360, Height = 260, ShowInTaskbar = false };
                var g2 = new Window { Title = "Graph 2", Width = 360, Height = 260, ShowInTaskbar = false };
                var g3 = new Window { Title = "Graph 3", Width = 360, Height = 260, ShowInTaskbar = false };
                var item1 = presenter.TrackWindow(openGraphs, g1, null, GraphType.ScatterPlot);
                var item2 = presenter.TrackWindow(openGraphs, g2, null, GraphType.Histogram);
                var item3 = presenter.TrackWindow(openGraphs, g3, null, GraphType.ProbabilityPlot);
                g1.Show(owner);
                g2.Show(owner);
                g3.Show(owner);
                Dispatcher.UIThread.RunJobs();

                // Single taskbar entry invariant
                Assert.False(g1.ShowInTaskbar);
                Assert.False(g2.ShowInTaskbar);
                Assert.False(g3.ShowInTaskbar);

                // 1. Minimize All -> all 3 graphs minimized, button switches to Restore All
                openGraphs.MinimizeRestoreAllCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(WindowState.Minimized, g1.WindowState);
                Assert.Equal(WindowState.Minimized, g2.WindowState);
                Assert.Equal(WindowState.Minimized, g3.WindowState);
                Assert.True(openGraphs.HasBatchMinimizedGraphs);
                Assert.Equal("Restore All", openGraphs.MinimizeRestoreAllButtonText);

                // 2. Owner minimizes via taskbar, then restores via taskbar
                owner.WindowState = WindowState.Minimized;
                Dispatcher.UIThread.RunJobs();

                // Simulate Win32 restoring owned window BEFORE owner finishes leaving Minimized (Order B)
                g2.WindowState = WindowState.Normal;
                Assert.Equal(WindowState.Minimized, g2.WindowState);

                // Owner restores via taskbar
                owner.WindowState = WindowState.Normal;

                // Simulate Win32 restoring owned windows AFTER owner leaves Minimized (Order A, within suppression window)
                fakeTick += 50;
                g1.WindowState = WindowState.Normal;
                g3.WindowState = WindowState.Normal;
                Dispatcher.UIThread.RunJobs();

                // All 3 must remain Minimized and Graph Manager must stay in Restore All state
                Assert.Equal(WindowState.Minimized, g1.WindowState);
                Assert.Equal(WindowState.Minimized, g2.WindowState);
                Assert.Equal(WindowState.Minimized, g3.WindowState);
                Assert.True(item1.IsBatchMinimized);
                Assert.True(item2.IsBatchMinimized);
                Assert.True(item3.IsBatchMinimized);
                Assert.Equal("Restore All", openGraphs.MinimizeRestoreAllButtonText);

                // 3. Explicit Activate on g1 right after owner restore -> ONLY g1 restores
                openGraphs.BringToFrontCommand.Execute(item1);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(WindowState.Normal, g1.WindowState);
                Assert.False(item1.IsBatchMinimized);
                Assert.Equal(WindowState.Minimized, g2.WindowState);
                Assert.Equal(WindowState.Minimized, g3.WindowState);
                Assert.Equal("Restore All", openGraphs.MinimizeRestoreAllButtonText);

                // 4. Advance clock past suppression window; make g2 individually minimized (not batch)
                fakeTick += AvaloniaGraphWindowPresenter.OwnerRestoreSuppressionMs + 100;
                g2.WindowState = WindowState.Normal;
                Dispatcher.UIThread.RunJobs();
                Assert.False(item2.IsBatchMinimized);
                g2.WindowState = WindowState.Minimized; // individual minimize
                Dispatcher.UIThread.RunJobs();

                // Mixed state: g1=Normal, g2=Individually Minimized, g3=Batch Minimized
                owner.WindowState = WindowState.Minimized;
                Dispatcher.UIThread.RunJobs();
                owner.WindowState = WindowState.Normal;
                fakeTick += 20;
                g2.WindowState = WindowState.Normal; // simulated taskbar un-minimize
                g3.WindowState = WindowState.Normal; // simulated taskbar un-minimize
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(WindowState.Normal, g1.WindowState);
                Assert.Equal(WindowState.Minimized, g2.WindowState);
                Assert.Equal(WindowState.Minimized, g3.WindowState);
                Assert.False(item2.IsBatchMinimized);
                Assert.True(item3.IsBatchMinimized);

                // 5. Restore All restores ONLY batch-minimized g3, leaving individually minimized g2 minimized
                openGraphs.MinimizeRestoreAllCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(WindowState.Normal, g3.WindowState);
                Assert.Equal(WindowState.Minimized, g2.WindowState);
                Assert.Equal("Minimize All", openGraphs.MinimizeRestoreAllButtonText);

                // 6. Cleanup on close
                g1.Close();
                g2.Close();
                g3.Close();
                owner.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(openGraphs.Items);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    [Fact(Explicit = true)]
    public void MainWindowPolish_AndGraphWindowTaskbarBehavior_CapturesLightAndDarkScreenshots()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var dir = Path.Combine(FindRepoRoot(), "artifacts", "ui-07a");
                Directory.CreateDirectory(dir);

                try
                {
                    var composition = new CompositionRoot(TimeProvider.System, _tempDir);
                    var clipboard = new StubClipboard();
                    var dialogs = new StubLifecycleDialogs();
                    using var workspace = composition.CreateProjectWorkspace();
                    var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);
                    RunAndPump(lifecycle.StartAsync());

                    var openGraphs = new OpenGraphsViewModel();
                    var mainWin = new MainWindow { Width = 1100, Height = 640 };
                    var exportFactory = new AvaloniaGraphExportWorkflowFactory(
                        new GraphExportService(),
                        new PowerPointGraphExporter());
                    var presenter = new AvaloniaGraphWindowPresenter(mainWin, exportFactory, null, openGraphs);
                    var analysisResults = new FakeAnalysisResultPresenter();
                    var shell = composition.CreateMainWindowShellViewModel(
                        lifecycle,
                        composition.CreateGraphSetup(new FakeGraphSetupDialogs(), presenter),
                        composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), analysisResults),
                        composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), analysisResults),
                        openGraphs: openGraphs);

                    mainWin.DataContext = shell;
                    mainWin.Show();
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(760, mainWin.MinWidth);
                    Assert.Equal(480, mainWin.MinHeight);

                    var minRestoreBtn = mainWin.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "MinimizeRestoreAllGraphsButton");
                    Assert.NotNull(minRestoreBtn);
                    Assert.Equal("Minimize All", minRestoreBtn!.Content);

                    // Simulate owned independent graph windows (ShowInTaskbar = false)
                    var g1 = new Window { Title = "Scatterplot of Idsat_mA vs Vth_V", Width = 420, Height = 300, ShowInTaskbar = false };
                    var g2 = new Window { Title = "Probability Plot of Vth_V", Width = 420, Height = 300, ShowInTaskbar = false, WindowState = WindowState.Maximized };
                    g1.Show(mainWin);
                    g2.Show(mainWin);

                    var g2Prev = g2.WindowState;
                    openGraphs.Add(g1.Title!, () => AvaloniaGraphWindowPresenter.BringToFront(g1), g1.Close,
                        graphType: GraphType.ScatterPlot,
                        sourceWorksheetName: "Sheet1",
                        isMinimized: () => g1.WindowState == WindowState.Minimized,
                        batchMinimize: () => { if (g1.WindowState == WindowState.Minimized) return false; g1.WindowState = WindowState.Minimized; return true; },
                        batchRestore: () => g1.WindowState = WindowState.Normal);
                    openGraphs.Add(g2.Title!, () => AvaloniaGraphWindowPresenter.BringToFront(g2, g2Prev), g2.Close,
                        graphType: GraphType.ProbabilityPlot,
                        sourceWorksheetName: "Sheet1",
                        isMinimized: () => g2.WindowState == WindowState.Minimized,
                        batchMinimize: () => { if (g2.WindowState == WindowState.Minimized) return false; g2Prev = g2.WindowState; g2.WindowState = WindowState.Minimized; return true; },
                        batchRestore: () => g2.WindowState = g2Prev);

                    app.RequestedThemeVariant = ThemeVariant.Light;
                    Dispatcher.UIThread.RunJobs();
                    Capture(mainWin, Path.Combine(dir, "after-mainwindow-light.png"));

                    // Minimize All -> verifies Restore All button & maximized state preservation
                    openGraphs.MinimizeRestoreAllCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(WindowState.Minimized, g1.WindowState);
                    Assert.Equal(WindowState.Minimized, g2.WindowState);
                    Assert.Equal("Restore All", minRestoreBtn.Content);
                    Capture(mainWin, Path.Combine(dir, "after-graphs-minimized-light.png"));

                    openGraphs.MinimizeRestoreAllCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(WindowState.Normal, g1.WindowState);
                    Assert.Equal(WindowState.Maximized, g2.WindowState);
                    Assert.Equal("Minimize All", minRestoreBtn.Content);

                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    Dispatcher.UIThread.RunJobs();
                    Capture(mainWin, Path.Combine(dir, "after-mainwindow-dark.png"));

                    g1.Close();
                    g2.Close();
                    mainWin.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                finally
                {
                    app.RequestedThemeVariant = originalTheme;
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        }

        thread.Start();
        thread.Join();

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
            Thread.Sleep(15);
        }

        task.GetAwaiter().GetResult();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "YAT.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static void Capture(Window window, string path)
    {
        var pixelSize = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height)));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
    }
}
