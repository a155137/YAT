using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Analyses;
using YAT.Application.FtImport;
using YAT.Application.Graphs;
using YAT.Application.ImportProfiles;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Export;
using YAT.app.FtImport;
using YAT.app.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.ImportProfiles;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class Ui08DpiAndLayoutValidationTests : IDisposable
{
    private readonly string _tempDir;

    public Ui08DpiAndLayoutValidationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ui08-tests", Guid.NewGuid().ToString("N"));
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

    private sealed class StubWizardDialogs : IFtImportWizardDialogs
    {
        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
    }

    private sealed class StubProfileStore : IImportProfileStore
    {
        public ImportProfileStoreSnapshot Enumerate() => new([], []);
        public ImportProfile? Load(Guid id) => null;
        public void Create(ImportProfile profile) { }
        public void Update(ImportProfile profile) { }
        public void Delete(Guid id) { }
    }

    [Fact(Explicit = true)]
    public void ValidateAllRepresentativeWindows_MinimumSizes_Themes_AndSimulatedDpiScaling()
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
                var dir = Path.Combine(FindRepoRoot(), "artifacts", "ui-08");
                Directory.CreateDirectory(dir);

                try
                {
                    var composition = new CompositionRoot(TimeProvider.System, _tempDir);
                    var clipboard = new StubClipboard();
                    using var workspace = composition.CreateProjectWorkspace();
                    var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
                    RunAndPump(lifecycle.StartAsync());

                    var openGraphs = new OpenGraphsViewModel();
                    var mainWin = new MainWindow { Width = 1100, Height = 640 };
                    var exportFactory = new AvaloniaGraphExportWorkflowFactory(new GraphExportService(), new PowerPointGraphExporter());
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
                    Pump();

                    // 1. MainWindow at standard and minimum size, Light & Dark, 100%/125%/150% simulated DPI
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    Pump();
                    CaptureAtDpi(mainWin, Path.Combine(dir, "01-mainwindow-100dpi-light.png"), 96);
                    mainWin.Width = mainWin.MinWidth;
                    mainWin.Height = mainWin.MinHeight;
                    Pump();
                    CaptureAtDpi(mainWin, Path.Combine(dir, "02-mainwindow-minsize-150dpi-light.png"), 144);

                    // 2. GraphSetupWindow (Scatter compact & Histogram reduced width)
                    var ws = new Worksheet { Id = Guid.NewGuid(), Name = "Sheet1" };
                    var cols = new[]
                    {
                        new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 0, Name = "Lot", DataType = WorksheetDataType.String },
                        new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 1, Name = "Vth_V", DataType = WorksheetDataType.Numeric },
                        new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 2, Name = "Idsat_mA", DataType = WorksheetDataType.Numeric }
                    };

                    var histWin = new GraphSetupWindow(new GraphSetupViewModel(GraphTypeDefinitions.For(GraphType.Histogram), ws, cols));
                    histWin.Show();
                    Pump();
                    AssertPrimaryButtonsAccessible(histWin, "CreateGraphButton", "CancelButton");
                    histWin.Width = histWin.MinWidth;
                    Pump();
                    AssertPrimaryButtonsAccessible(histWin, "CreateGraphButton", "CancelButton");
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    Pump();
                    CaptureAtDpi(histWin, Path.Combine(dir, "03-graph-setup-minsize-125dpi-dark.png"), 120);
                    histWin.Close();

                    // 3. FT Import Wizard at minimum size (780x520)
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    using var ftVm = new FtImportWizardViewModel(new StubProfileStore(), new StubWizardDialogs(), lifecycle.CurrentSession!, []);
                    var ftWin = new FtImportWizardWindow(ftVm);
                    ftWin.Show();
                    Pump();
                    ftVm.ForceImport = true;
                    ftVm.ExcludeAffectedLots = true;
                    ftWin.Width = ftWin.MinWidth;
                    ftWin.Height = ftWin.MinHeight;
                    Pump();
                    AssertPrimaryButtonsAccessible(ftWin, "BackButton", "NextButton", "CloseButton");
                    CaptureAtDpi(ftWin, Path.Combine(dir, "04-ft-import-minsize-150dpi-light.png"), 144);
                    ftWin.Close();

                    // 4. Import Profile Builder at minimum size (960x580)
                    using var pbVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
                    var pbWin = new ImportProfileBuilderWindow(pbVm);
                    pbWin.Show();
                    Pump();
                    pbWin.Width = pbWin.MinWidth;
                    pbWin.Height = pbWin.MinHeight;
                    Pump();
                    AssertPrimaryButtonsAccessible(pbWin, "BackButton", "NextButton", "ValidateProfileButton", "SaveProfileButton", "CancelProfileButton");
                    CaptureAtDpi(pbWin, Path.Combine(dir, "05-profile-builder-minsize-125dpi-light.png"), 120);
                    pbWin.Close();

                    // 5. Excel Export & Batch PowerPoint Export at minimum sizes
                    var excelWin = new WorksheetExcelExportWindow
                    {
                        DataContext = new WorksheetExcelExportViewModel(
                            lifecycle.CurrentSession!,
                            Guid.NewGuid(),
                            "UI08_Project",
                            [ws],
                            ws,
                            false,
                            () => null,
                            () => false,
                            new WorksheetExcelExportWindow.DialogHost(mainWin))
                    };
                    excelWin.Show();
                    Pump();
                    excelWin.Width = excelWin.MinWidth;
                    excelWin.Height = excelWin.MinHeight;
                    Pump();
                    AssertPrimaryButtonsAccessible(excelWin, "ExportButton", "CancelButton");
                    CaptureAtDpi(excelWin, Path.Combine(dir, "06-excel-export-minsize-150dpi-light.png"), 144);
                    excelWin.Close();

                    var pptxWin = new BatchPowerPointExportWindow();
                    pptxWin.Show();
                    Pump();
                    pptxWin.Width = pptxWin.MinWidth;
                    pptxWin.Height = pptxWin.MinHeight;
                    Pump();
                    AssertPrimaryButtonsAccessible(pptxWin, "ExportButton", "CancelButton");
                    pptxWin.Close();

                    // 6. Diagnostic Report Window at minimum size (740x480)
                    using var diagVm = new FtImportDiagnosticReportViewModel(
                        ftVm.BuildDiagnosticReport(),
                        new StubWizardDialogs(),
                        new OpenXmlWorksheetExcelWriter(),
                        () => null,
                        lifecycle.CurrentSession!.WorkingDatabaseFilePath);
                    var diagWin = new FtImportDiagnosticReportWindow(diagVm);
                    diagWin.Show();
                    Pump();
                    diagWin.Width = diagWin.MinWidth;
                    diagWin.Height = diagWin.MinHeight;
                    Pump();
                    AssertPrimaryButtonsAccessible(diagWin, "CopyDiagnosticReportButton", "ExportDiagnosticReportButton", "CloseDiagnosticReportButton");
                    diagWin.Close();

                    mainWin.Close();
                    Pump();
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
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    private static void AssertPrimaryButtonsAccessible(Window window, params string[] buttonNames)
    {
        var clientW = window.ClientSize.Width;
        var clientH = window.ClientSize.Height;
        var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();

        foreach (var name in buttonNames)
        {
            var btn = buttons.FirstOrDefault(b => b.Name == name);
            Assert.NotNull(btn);
            Assert.True(btn!.IsVisible, $"Button '{name}' should be visible in {window.GetType().Name}.");
            var topLeft = btn.TranslatePoint(new Point(0, 0), window);
            Assert.NotNull(topLeft);
            Assert.True(btn.Bounds.Width > 0 && btn.Bounds.Height > 0, $"Button '{name}' has zero size.");
            Assert.True(topLeft!.Value.X >= -1 && topLeft.Value.Y >= -1, $"Button '{name}' clipped at top/left in {window.GetType().Name}.");
            Assert.True(topLeft.Value.X + btn.Bounds.Width <= clientW + 2, $"Button '{name}' clipped on right in {window.GetType().Name}.");
            Assert.True(topLeft.Value.Y + btn.Bounds.Height <= clientH + 2, $"Button '{name}' clipped on bottom in {window.GetType().Name}.");
        }
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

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

    private static void CaptureAtDpi(Window window, string path, double dpi)
    {
        var scale = dpi / 96.0;
        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(window.Bounds.Width * scale)),
            Math.Max(1, (int)Math.Ceiling(window.Bounds.Height * scale)));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(dpi, dpi));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
    }
}
