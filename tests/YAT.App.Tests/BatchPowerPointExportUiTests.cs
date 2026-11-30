using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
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
using P = DocumentFormat.OpenXml.Presentation;

namespace YAT.App.Tests;

public sealed class BatchPowerPointExportUiTests : IDisposable
{
    private readonly string _tempDir;

    public BatchPowerPointExportUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-gm04-ui-tests", Guid.NewGuid().ToString("N"));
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
    public void BatchExport_50GraphsBenchmark_OpenXmlValidation_AndSamplePptx()
    {
        var sampleDir = Path.Combine(Path.GetTempPath(), "yat_gm04_samples");
        Directory.CreateDirectory(sampleDir);
        var outPath = Path.Combine(sampleDir, "sample_50_graphs.pptx");

        var service = new GraphExportService();
        var exporter = new PowerPointGraphExporter();
        var openGraphs = new OpenGraphsViewModel();

        for (var i = 0; i < 50; i++)
        {
            var model = new GraphRenderModel(
                $"Benchmark Graph {i + 1:D2}",
                new GraphAxisModel(new GraphAxisRange(0, 100), [new GraphAxisTick(0, "0"), new GraphAxisTick(50, "50"), new GraphAxisTick(100, "100")], "Voltage (mV)"),
                new GraphAxisModel(new GraphAxisRange(0, 20), [new GraphAxisTick(0, "0"), new GraphAxisTick(10, "10"), new GraphAxisTick(20, "20")], "Count"));
            var snap = new GraphExportSnapshot(model, null, i % 2 == 0 ? GraphThemes.Light : GraphThemes.Dark);
            openGraphs.Add($"Graph {i + 1:D2}", () => { }, () => { }, null, () => snap, GraphType.Histogram, Guid.NewGuid(), $"Lot_{(i % 5) + 1}");
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var proc = Process.GetCurrentProcess();
        var managedBefore = GC.GetTotalMemory(true);

        var sw = Stopwatch.StartNew();
        var providers = openGraphs.Items
            .Select(item => item.CaptureSnapshot()!)
            .Select<GraphExportSnapshot, Func<PowerPointSlideImage>>(snap => () =>
            {
                var themed = new GraphExportSnapshot(snap.Frame, snap.Plot, GraphThemes.Light) { Panels = snap.Panels };
                var png = service.RenderPng(themed);
                return new PowerPointSlideImage(png, GraphExportService.ExportWidth, GraphExportService.ExportHeight, "FFFFFF");
            })
            .ToList();

        exporter.SaveBatch(outPath, new BatchPowerPointOptions(4, "50-Graph Batch Benchmark"), providers, null, TestContext.Current.CancellationToken);
        sw.Stop();

        proc.Refresh();
        var managedAfter = GC.GetTotalMemory(false);

        using var doc = PresentationDocument.Open(outPath, false);
        var errors = new OpenXmlValidator().Validate(doc, TestContext.Current.CancellationToken).ToList();
        Assert.Empty(errors);
        var slides = doc.PresentationPart!.Presentation!.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(13, slides.Count); // ceil(50 / 4) = 13
        var totalPictures = doc.PresentationPart.SlideParts.Sum(sp => sp.Slide!.Descendants<P.Picture>().Count());
        Assert.Equal(50, totalPictures);

        Console.WriteLine(
            $"GM04_BENCH_50|ElapsedMs={sw.ElapsedMilliseconds}|ManagedDeltaMB={(managedAfter - managedBefore) / 1048576.0:F2}|PeakWorkingSetMB={proc.PeakWorkingSet64 / 1048576.0:F2}|PrivateMB={proc.PrivateMemorySize64 / 1048576.0:F2}|SizeKB={new FileInfo(outPath).Length / 1024.0:F1}|Slides={slides.Count}|Pictures={totalPictures}");
    }

    [Fact(Explicit = true)]
    public void BatchExportDialog_ActualUiWorkflow_MinimizedAndProjectSwitch_LightAndDarkScreenshots()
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

                var sampleDir = Path.Combine(Path.GetTempPath(), "yat_gm04_samples");
                Directory.CreateDirectory(sampleDir);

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
                PumpDispatcher(100);

                try
                {
                    presenter.ShowGraph(CreatePresentation("Histogram of Vout", GraphType.Histogram), null, 0, null, new GraphWindowSource(Guid.NewGuid(), "Lot_A"));
                    presenter.ShowGraph(CreatePresentation("Scatter of Id vs Vg", GraphType.ScatterPlot), null, 1, null, new GraphWindowSource(Guid.NewGuid(), "Lot_B"));
                    presenter.ShowGraph(CreatePresentation("Boxplot of Reg1", GraphType.BoxPlot), null, 2, null, new GraphWindowSource(Guid.NewGuid(), "Lot_C"));
                    PumpDispatcher(120);

                    // Minimize first window and switch project before export.
                    var win0 = mainWindow.OwnedWindows.OfType<GraphWindow>().First();
                    win0.WindowState = WindowState.Minimized;
                    Assert.True(openGraphs.MoveById(openGraphs.Items[2].Id, 0));
                    RunAndPump(lifecycle.NewProjectAsync());
                    PumpDispatcher(80);

                    var pptxBtn = mainWindow.FindControl<Button>("ExportPptxPlaceholderButton")!;
                    Assert.True(pptxBtn.IsEnabled);

                    var samplePptx = Path.Combine(sampleDir, "sample_ui_workflow.pptx");
                    var dialog = new BatchPowerPointExportWindow();
                    var stubDialogs = new StubBatchDialogs { SavePath = samplePptx };
                    var vm = new BatchPowerPointExportViewModel(
                        openGraphs.Items,
                        new GraphExportService(),
                        new PowerPointGraphExporter(),
                        stubDialogs)
                    {
                        SlideTitle = "UI Workflow Export"
                    };
                    dialog.DataContext = vm;
                    dialog.RequestedThemeVariant = ThemeVariant.Light;
                    dialog.Show(mainWindow);
                    PumpDispatcher(150);
                    CaptureWindow(dialog, Path.Combine(sampleDir, "gm04_dialog_light.png"));

                    dialog.RequestedThemeVariant = ThemeVariant.Dark;
                    PumpDispatcher(150);
                    CaptureWindow(dialog, Path.Combine(sampleDir, "gm04_dialog_dark.png"));

                    // Execute actual export and verify post-snapshot close/rename does not affect output.
                    var exportTask = vm.ExportCommand.ExecuteAsync(null);
                    openGraphs.TryRename(openGraphs.Items[0], "Renamed During Export");
                    win0.Close();
                    RunAndPump(exportTask);

                    Assert.Equal(samplePptx, vm.LastExportedPath);
                    using var doc = PresentationDocument.Open(samplePptx, false);
                    Assert.Empty(new OpenXmlValidator().Validate(doc));
                    Assert.Equal(3, doc.PresentationPart!.SlideParts.Single().Slide!.Descendants<P.Picture>().Count());

                    dialog.Close();
                    PumpDispatcher(60);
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
            throw new Exception($"GM-04 UI test failed: {failure}", failure);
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

    private static void RunAndPump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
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

    private sealed class StubBatchDialogs : IBatchPowerPointExportDialogs
    {
        public string? SavePath { get; set; }
        public Task<string?> PickPowerPointAsync(string suggestedFileName) => Task.FromResult(SavePath);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
        public void OpenFile(string path) { }
    }
}
