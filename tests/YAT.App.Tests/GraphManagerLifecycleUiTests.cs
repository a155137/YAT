using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    [Fact(Explicit = true)]
    public void MainWindowGraphManager_ReorderRenameActivateCloseThemesAndScreenshots()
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
                var mainWindow = new MainWindow { Width = 1000, Height = 640 };
                var exportFactory = new AvaloniaGraphExportWorkflowFactory(
                    new GraphExportService(),
                    new PowerPointGraphExporter());
                var presenter = new AvaloniaGraphWindowPresenter(mainWindow, exportFactory, null, openGraphs);
                var analysisResults = new FakeAnalysisResultPresenter();
                var shell = composition.CreateMainWindowShellViewModel(
                    lifecycle,
                    composition.CreateGraphSetup(new FakeGraphSetupDialogs(), presenter),
                    composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), analysisResults),
                    composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), analysisResults),
                    openGraphs: openGraphs);
                mainWindow.DataContext = shell;
                mainWindow.Show();
                PumpDispatcher(120);

                try
                {
                    // 1. Verify reserved Export PPTX button & empty state.
                    var pptxBtn = mainWindow.FindControl<Button>("ExportPptxPlaceholderButton");
                    Assert.NotNull(pptxBtn);
                    Assert.False(pptxBtn!.IsEnabled);

                    // 2. Open 3 graphs of different types and source worksheets.
                    presenter.ShowGraph(CreatePresentation("Histogram of Vout", GraphType.Histogram), null, 0, null, new GraphWindowSource(Guid.NewGuid(), "Lot_A"));
                    presenter.ShowGraph(CreatePresentation("Scatter of Id vs Vg", GraphType.ScatterPlot), null, 1, null, new GraphWindowSource(Guid.NewGuid(), "Lot_B"));
                    presenter.ShowGraph(CreatePresentation("Boxplot of Reg1", GraphType.BoxPlot), null, 2, null, new GraphWindowSource(Guid.NewGuid(), "Lot_C"));
                    PumpDispatcher(150);

                    Assert.Equal(3, openGraphs.Items.Count);
                    Assert.Equal("Graphs (3)", openGraphs.Header);
                    var item0 = openGraphs.Items[0];
                    var item1 = openGraphs.Items[1];
                    var item2 = openGraphs.Items[2];

                    // 3. Minimize first graph and activate it via Enter in GraphsList.
                    var graphsList = mainWindow.FindControl<ListBox>("GraphsList")!;
                    var win0 = mainWindow.OwnedWindows.OfType<GraphWindow>().First();
                    win0.WindowState = WindowState.Minimized;
                    PumpDispatcher(80);
                    graphsList.SelectedItem = item0;
                    graphsList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = graphsList });
                    PumpDispatcher(100);
                    Assert.Equal(WindowState.Normal, win0.WindowState);

                    // 4. Inline rename via BeginGraphRename + Enter key.
                    mainWindow.BeginGraphRename(item1);
                    PumpDispatcher(80);
                    item1.EditingTitle = "Custom Scatter Alias";
                    var container1 = graphsList.ContainerFromItem(item1) as ListBoxItem;
                    var editor1 = container1!.GetVisualDescendants().OfType<TextBox>().First();
                    editor1.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = editor1 });
                    PumpDispatcher(80);
                    Assert.False(item1.IsEditing);
                    Assert.Equal("Custom Scatter Alias", item1.Title);
                    Assert.Equal("Scatter of Id vs Vg", item1.CaptureSnapshot()!.Frame.Title);

                    // 5. Reorder upward & downward, and verify cancel keeps order unchanged.
                    Assert.True(openGraphs.MoveById(item2.Id, 0)); // [item2, item0, item1]
                    Assert.True(openGraphs.MoveById(item2.Id, 2)); // [item0, item1, item2]
                    Assert.True(openGraphs.MoveById(item2.Id, 0)); // [item2, item0, item1]
                    Assert.Equal([item2, item0, item1], openGraphs.Items);

                    // Cancel drag via Escape key without changing order.
                    graphsList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = graphsList });
                    Assert.Equal([item2, item0, item1], openGraphs.Items);

                    // 6. Add graph after reordering -> appends to end; close one -> preserves remaining order.
                    presenter.ShowGraph(CreatePresentation("ECDF of Vdd", GraphType.EmpiricalCdf), null, 0, null, new GraphWindowSource(Guid.NewGuid(), "Lot_D"));
                    PumpDispatcher(100);
                    var item3 = openGraphs.Items[^1];
                    Assert.Equal([item2, item0, item1, item3], openGraphs.Items);

                    openGraphs.CloseItemCommand.Execute(item0);
                    PumpDispatcher(80);
                    Assert.Equal([item2, item1, item3], openGraphs.Items);

                    // 7. Project switch preserves order.
                    RunAndPump(lifecycle.NewProjectAsync());
                    PumpDispatcher(80);
                    Assert.Equal([item2, item1, item3], openGraphs.Items);

                    // 8. Narrow layout + Light & Dark screenshots.
                    var workspaceGrid = mainWindow.FindControl<Grid>("WorkspaceGrid")!;
                    workspaceGrid.ColumnDefinitions[0].Width = new GridLength(210);
                    mainWindow.RequestedThemeVariant = ThemeVariant.Light;
                    PumpDispatcher(150);
                    var screenshotDir = Path.Combine(Path.GetTempPath(), "yat_gm03_screenshots");
                    Directory.CreateDirectory(screenshotDir);
                    CaptureWindow(mainWindow, Path.Combine(screenshotDir, "gm03_light.png"));

                    mainWindow.RequestedThemeVariant = ThemeVariant.Dark;
                    PumpDispatcher(150);
                    CaptureWindow(mainWindow, Path.Combine(screenshotDir, "gm03_dark.png"));

                    // 9. Toggle View > Graphs visibility & Close All Graphs.
                    openGraphs.TogglePanelCommand.Execute(null);
                    PumpDispatcher(60);
                    Assert.False(openGraphs.IsPanelVisible);
                    openGraphs.TogglePanelCommand.Execute(null);
                    PumpDispatcher(60);
                    Assert.True(openGraphs.IsPanelVisible);

                    openGraphs.CloseAllCommand.Execute(null);
                    PumpDispatcher(100);
                    Assert.Empty(openGraphs.Items);
                }
                finally
                {
                    openGraphs.CloseAllCommand.Execute(null);
                    PumpDispatcher(60);
                    mainWindow.Close();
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
            throw new Exception($"GM-03 UI test failed: {failure}", failure);
        }
    }

    [Fact(Explicit = true)]
    public void MainWindowGraphManager_PointerDragDrop_35ItemsScroll_MidDragClose_AndRenameFocusLoss()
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
                var broughtToFront = new List<string>();
                var mainWindow = new MainWindow { Width = 1000, Height = 640 };
                var exportFactory = new AvaloniaGraphExportWorkflowFactory(
                    new GraphExportService(),
                    new PowerPointGraphExporter());
                var presenter = new AvaloniaGraphWindowPresenter(mainWindow, exportFactory, null, openGraphs);
                var analysisResults = new FakeAnalysisResultPresenter();
                var shell = composition.CreateMainWindowShellViewModel(
                    lifecycle,
                    composition.CreateGraphSetup(new FakeGraphSetupDialogs(), presenter),
                    composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), analysisResults),
                    composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), analysisResults),
                    openGraphs: openGraphs);
                mainWindow.DataContext = shell;
                mainWindow.Show();
                PumpDispatcher(120);

                try
                {
                    // 1. Add 35 items to verify scrolling + pointer-driven drag-and-drop without unintended activation/rename/close.
                    for (var i = 0; i < 35; i++)
                    {
                        var label = $"Graph_{i:D2}";
                        openGraphs.Add(
                            label,
                            () => broughtToFront.Add(label),
                            () => { },
                            null,
                            null,
                            GraphType.Histogram,
                            Guid.NewGuid(),
                            $"Lot_{i:D2}");
                    }
                    PumpDispatcher(120);
                    Assert.Equal(35, openGraphs.Items.Count);

                    var graphsList = mainWindow.FindControl<ListBox>("GraphsList")!;
                    var firstItem = openGraphs.Items[0];
                    var thirdItem = openGraphs.Items[2];

                    // Scroll to bottom and back to top to verify VirtualizingStackPanel scrolling.
                    graphsList.ScrollIntoView(openGraphs.Items[34]);
                    PumpDispatcher(60);
                    graphsList.ScrollIntoView(firstItem);
                    PumpDispatcher(80);

                    // Helper to perform actual pointer-driven drag from sourceItem's drag handle to targetItem (top/bottom half).
                    void PointerDrag(OpenGraphItem sourceItem, OpenGraphItem targetItem, bool dropAfter, bool cancelWithEscape = false, Action? midDragAction = null)
                    {
                        graphsList.UpdateLayout();
                        var srcContainer = graphsList.ContainerFromItem(sourceItem) as ListBoxItem;
                        Assert.NotNull(srcContainer);
                        var handle = srcContainer!.GetVisualDescendants()
                            .OfType<TextBlock>()
                            .First(tb => tb.Classes.Contains("yat-graph-drag-handle"));

                        var startPt = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), mainWindow)!.Value;
                        var tgtContainer = graphsList.ContainerFromItem(targetItem) as ListBoxItem;
                        Assert.NotNull(tgtContainer);
                        var tgtOrigin = tgtContainer!.TranslatePoint(new Point(0, 0), mainWindow)!.Value;
                        var dropY = dropAfter
                            ? tgtOrigin.Y + tgtContainer.Bounds.Height * 0.8
                            : tgtOrigin.Y + tgtContainer.Bounds.Height * 0.2;
                        var endPt = new Point(startPt.X, dropY);

                        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
                        var pressedProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                        handle.RaiseEvent(new PointerPressedEventArgs(handle, pointer, mainWindow, startPt, 0, pressedProps, KeyModifiers.None));

                        var moveProps = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
                        graphsList.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, graphsList, pointer, mainWindow, new Point(startPt.X, startPt.Y + 6), 0, moveProps, KeyModifiers.None));
                        graphsList.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, graphsList, pointer, mainWindow, endPt, 0, moveProps, KeyModifiers.None));
                        PumpDispatcher(30);

                        // Insertion indicator must be visible during drag.
                        var expectedClass = dropAfter ? "drop-after" : "drop-before";
                        Assert.Contains(expectedClass, tgtContainer.Classes);

                        midDragAction?.Invoke();

                        if (cancelWithEscape)
                        {
                            graphsList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = graphsList });
                        }
                        else
                        {
                            var releasedProps = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                            graphsList.RaiseEvent(new PointerReleasedEventArgs(graphsList, pointer, mainWindow, endPt, 0, releasedProps, KeyModifiers.None, MouseButton.Left));
                        }
                        PumpDispatcher(40);
                        Assert.DoesNotContain("drop-before", tgtContainer.Classes);
                        Assert.DoesNotContain("drop-after", tgtContainer.Classes);
                    }

                    // 2. Actual pointer drag upward: Graph_02 -> before Graph_00 (index 0).
                    PointerDrag(thirdItem, firstItem, dropAfter: false);
                    Assert.Same(thirdItem, openGraphs.Items[0]);
                    Assert.Same(firstItem, openGraphs.Items[1]);
                    Assert.Empty(broughtToFront);
                    Assert.All(openGraphs.Items, item => Assert.False(item.IsEditing));

                    // 3. Actual pointer drag downward: Graph_02 -> after Graph_01 (index 2).
                    var secondItem = openGraphs.Items[2];
                    PointerDrag(thirdItem, secondItem, dropAfter: true);
                    Assert.Same(firstItem, openGraphs.Items[0]);
                    Assert.Same(secondItem, openGraphs.Items[1]);
                    Assert.Same(thirdItem, openGraphs.Items[2]);

                    // 4. Actual pointer drag canceled with Escape -> order unchanged.
                    PointerDrag(thirdItem, firstItem, dropAfter: false, cancelWithEscape: true);
                    Assert.Same(firstItem, openGraphs.Items[0]);
                    Assert.Same(thirdItem, openGraphs.Items[2]);

                    // 5. Dragged graph closed mid-drag -> safe cancellation without exception.
                    var closingItem = openGraphs.Items[3];
                    PointerDrag(closingItem, firstItem, dropAfter: false, midDragAction: () => openGraphs.Remove(closingItem));
                    Assert.Equal(34, openGraphs.Items.Count);
                    Assert.Same(firstItem, openGraphs.Items[0]);

                    // 6. Rename with Enter, Escape, and LostFocus.
                    mainWindow.BeginGraphRename(firstItem);
                    PumpDispatcher(50);
                    firstItem.EditingTitle = "LostFocus Valid";
                    var c0 = (graphsList.ContainerFromItem(firstItem) as ListBoxItem)!;
                    var ed0 = c0.GetVisualDescendants().OfType<TextBox>().First();
                    ed0.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent, ed0));
                    PumpDispatcher(40);
                    Assert.False(firstItem.IsEditing);
                    Assert.Equal("LostFocus Valid", firstItem.Title);

                    mainWindow.BeginGraphRename(firstItem);
                    PumpDispatcher(50);
                    firstItem.EditingTitle = "   ";
                    ed0.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent, ed0));
                    PumpDispatcher(40);
                    Assert.False(firstItem.IsEditing);
                    Assert.Equal("LostFocus Valid", firstItem.Title);

                    mainWindow.BeginGraphRename(firstItem);
                    PumpDispatcher(50);
                    firstItem.EditingTitle = "Escaped";
                    ed0.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = ed0 });
                    PumpDispatcher(40);
                    Assert.False(firstItem.IsEditing);
                    Assert.Equal("LostFocus Valid", firstItem.Title);
                }
                finally
                {
                    openGraphs.CloseAllCommand.Execute(null);
                    mainWindow.Close();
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
            throw new Exception($"GM-03 pointer drag/drop UI test failed: {failure}", failure);
        }
    }

    private static GraphPresentationState CreatePresentation(string title, GraphType type)
    {
        var model = new GraphRenderModel(
            title,
            new GraphAxisModel(new GraphAxisRange(0, 10), [new GraphAxisTick(0, "0"), new GraphAxisTick(10, "10")], "Value"),
            new GraphAxisModel(new GraphAxisRange(0, 5), [new GraphAxisTick(0, "0"), new GraphAxisTick(5, "5")], "Count"));
        return new GraphPresentationState(model, GraphTypeDefinitions.For(type), GraphLabelOptions.Default);
    }

    private static void CaptureWindow(Window window, string outputPath)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.Width));
        var height = Math.Max(1, (int)Math.Ceiling(window.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(outputPath);
#pragma warning restore CS0618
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
