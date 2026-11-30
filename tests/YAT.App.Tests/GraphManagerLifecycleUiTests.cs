using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Graphs;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.App.Tests;

public sealed class GraphManagerLifecycleUiTests : IDisposable
{
    private readonly string _tempDir;

    public GraphManagerLifecycleUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-gm02-ui-tests", Guid.NewGuid().ToString("N"));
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

    [Fact(Explicit = true)]
    public void RealGraphWindows_SupportRegistryRenameReorderSnapshotMinimizedProjectSwitchAndCleanup()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Avalonia.Application.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .SetupWithoutStarting();
                }

                var composition = new CompositionRoot(TimeProvider.System, _tempDir);
                var clipboard = new StubClipboard();
                var dialogs = new StubLifecycleDialogs();
                using var workspace = composition.CreateProjectWorkspace();
                var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);
                lifecycle.UseMetadataOnlyGridLoad = true;
                RunAndPump(lifecycle.StartAsync());

                var openGraphs = new OpenGraphsViewModel();
                var owner = new Window { Width = 640, Height = 480, ShowInTaskbar = false };
                var exportFactory = new AvaloniaGraphExportWorkflowFactory(
                    new GraphExportService(),
                    new PowerPointGraphExporter());
                var presenter = new AvaloniaGraphWindowPresenter(owner, exportFactory, null, openGraphs);

                owner.Show();
                PumpDispatcher(80);

                try
                {
                    var ws1Id = Guid.NewGuid();
                    var ws2Id = Guid.NewGuid();

                    presenter.ShowGraph(CreateHistogramPresentation("Original Plot Title A"), null, 0, null, new GraphWindowSource(ws1Id, "Wafer_Lot_A"));
                    presenter.ShowGraph(CreateHistogramPresentation("Original Plot Title B"), null, 1, null, new GraphWindowSource(ws2Id, "Wafer_Lot_B"));
                    PumpDispatcher(120);

                    Assert.Equal(2, openGraphs.Items.Count);
                    var itemA = openGraphs.Items[0];
                    var itemB = openGraphs.Items[1];
                    Assert.NotEqual(itemA.Id, itemB.Id);
                    Assert.Equal(GraphType.Histogram, itemA.GraphType);
                    Assert.Equal(ws1Id, itemA.SourceWorksheetId);
                    Assert.Equal("Wafer_Lot_A", itemA.SourceWorksheetName);
                    Assert.Equal("Wafer_Lot_B", itemB.SourceWorksheetName);

                    // Bidirectional rename must not change internal plot title.
                    Assert.True(openGraphs.TryRename(itemA, "Manager Alias A"));
                    PumpDispatcher(60);
                    Assert.Equal("Manager Alias A", itemA.Title);
                    var snapA = itemA.CaptureSnapshot();
                    Assert.NotNull(snapA);
                    Assert.Equal("Original Plot Title A", snapA!.Frame.Title);

                    // Reorder B before A, then activate and verify order preserved.
                    Assert.True(openGraphs.Move(itemB, 0));
                    Assert.Equal([itemB, itemA], openGraphs.Items);
                    openGraphs.BringToFrontCommand.Execute(itemA);
                    PumpDispatcher(80);
                    Assert.Equal([itemB, itemA], openGraphs.Items);

                    // Minimize and capture immutable snapshot + render PNG off-screen.
                    var graphWindows = owner.OwnedWindows.OfType<GraphWindow>().ToList();
                    Assert.Equal(2, graphWindows.Count);
                    var winA = graphWindows[0];
                    winA.WindowState = WindowState.Minimized;
                    PumpDispatcher(80);
                    var minSnap = itemA.CaptureSnapshot();
                    Assert.NotNull(minSnap);
                    var exportService = new GraphExportService();
                    var pngBeforeMutations = exportService.RenderPng(minSnap!);
                    Assert.True(pngBeforeMutations.Length > 100);

                    // Mutate window (rename, zoom/pan reset, theme) and close it: prior snapshot must render identically.
                    Assert.True(openGraphs.TryRename(itemA, "Mutated Alias A"));
                    winA.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                    PumpDispatcher(80);

                    // Project switch (NewProjectAsync) disposes source project session, yet retained graphs stay usable.
                    RunAndPump(lifecycle.NewProjectAsync());
                    PumpDispatcher(80);
                    Assert.Equal(2, openGraphs.Items.Count);
                    Assert.True(openGraphs.TryRename(itemB, "Post-Switch Alias B"));
                    var snapB = itemB.CaptureSnapshot();
                    Assert.NotNull(snapB);
                    Assert.Equal("Wafer_Lot_B", itemB.SourceWorksheetName);
                    Assert.True(exportService.RenderPng(snapB!).Length > 100);

                    // Close individual, then CloseAll, then verify prior snapshot still renders identically.
                    winA.Close();
                    PumpDispatcher(80);
                    Assert.Single(openGraphs.Items);
                    Assert.Null(itemA.CaptureSnapshot());
                    var pngAfterClose = exportService.RenderPng(minSnap!);
                    Assert.Equal(pngBeforeMutations, pngAfterClose);

                    openGraphs.CloseAllCommand.Execute(null);
                    PumpDispatcher(80);
                    Assert.Empty(openGraphs.Items);
                    Assert.Null(itemB.CaptureSnapshot());

                    for (var i = 0; i < 5; i++)
                    {
                        presenter.ShowGraph(CreateHistogramPresentation($"Cycle {i}"), null, 0, null, new GraphWindowSource(ws1Id, "Wafer_Lot_A"));
                    }
                    PumpDispatcher(100);
                    Assert.Equal(5, openGraphs.Items.Count);
                    openGraphs.CloseAllCommand.Execute(null);
                    PumpDispatcher(100);
                    Assert.Empty(openGraphs.Items);
                }
                finally
                {
                    openGraphs.CloseAllCommand.Execute(null);
                    PumpDispatcher(60);
                    owner.Close();
                    PumpDispatcher(60);
                }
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
            throw new Exception($"GM-02 UI test failed: {failure}", failure);
        }
    }

    private static GraphPresentationState CreateHistogramPresentation(string title)
    {
        var model = new GraphRenderModel(
            title,
            new GraphAxisModel(new GraphAxisRange(0, 10), [new GraphAxisTick(0, "0"), new GraphAxisTick(10, "10")], "Value"),
            new GraphAxisModel(new GraphAxisRange(0, 5), [new GraphAxisTick(0, "0"), new GraphAxisTick(5, "5")], "Count"));
        return new GraphPresentationState(model, GraphTypeDefinitions.For(GraphType.Histogram), GraphLabelOptions.Default);
    }

    private static void RunAndPump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for async task while pumping dispatcher.");
            }

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }

        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void PumpDispatcher(int sleepMs)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(sleepMs);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class StubClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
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
