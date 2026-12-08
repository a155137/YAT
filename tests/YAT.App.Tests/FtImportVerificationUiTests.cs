using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class FtImportVerificationUiTests : IDisposable
{
    private readonly string _tempDir;

    public FtImportVerificationUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e04d-ui", Guid.NewGuid().ToString("N"));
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
    public void Step3VerificationUi_RendersAllStatesAtNormalAndMinimumSizes_WithoutClipping()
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

                var artifactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ft-e04d"));
                Directory.CreateDirectory(artifactDir);

                var dataDir = Path.Combine(_tempDir, "data");
                Directory.CreateDirectory(dataDir);
                File.WriteAllText(
                    Path.Combine(dataDir, "E320BD-262.20261123111219.LOTA_TQB01RXAA1_F1_1_20261122171516_20261123110911.csv"),
                    "UNIT_ID,SOFT_BIN,SITE_NUM,VERY_LONG_MEASUREMENT_PARAMETER_NAME_VDD_CORE_MV\n1,01,1,1.25\n",
                    new UTF8Encoding(false));

                var profile = CreateProfile();
                var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj"));
                using var workspace = composition.CreateProjectWorkspace();
                var clipboard = new StubClipboard();
                var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
                RunAndPump(lifecycle.StartAsync());

                using var vm = new FtImportWizardViewModel(new StubProfileStore(profile), new StubDialogs { FilesToPick = Directory.GetFiles(dataDir) }, lifecycle.CurrentSession!, []);
                var win = new FtImportWizardWindow(vm)
                {
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
                win.Show();
                PumpFrames();

                RunAndPump(vm.AddFilesCommand.ExecuteAsync(null));
                RunAndPump(vm.NextCommand.ExecuteAsync(null));
                vm.SelectAllItemsCommand.Execute(null);
                RunAndPump(vm.NextCommand.ExecuteAsync(null));
                PumpFrames();

                // 1. Normal size (940x640), checked
                AssertNoClipping(win);
                SaveShot(win, Path.Combine(artifactDir, "01-step3-normal-checked.png"));

                // 2. Unchecked state
                vm.VerifyImportedData = false;
                PumpFrames();
                AssertNoClipping(win);
                SaveShot(win, Path.Combine(artifactDir, "02-step3-normal-unchecked.png"));
                vm.VerifyImportedData = true;

                // 3. Verifying progress state
                SetProp(vm, nameof(FtImportWizardViewModel.IsImporting), true);
                vm.ApplyProgressSnapshot(new FtImportProgress(
                    FtImportProgressPhase.Verifying, 1, 2,
                    "E320BD-262.20261123111219.LOTA_LONG_STAGE_NAME_FT1_F1_1.csv",
                    10_000, 8_000, 2_000, VerifiedRowCount: 4_800, CheckedMeasurementValueCount: 4_800));
                PumpFrames();
                AssertNoClipping(win);
                SaveShot(win, Path.Combine(artifactDir, "03-step3-verifying-progress.png"));
                SetProp(vm, nameof(FtImportWizardViewModel.IsImporting), false);

                // 4. Mismatch report at minimum window size (780x520)
                win.Width = win.MinWidth;
                win.Height = win.MinHeight;
                var mismatch = new FtImportVerificationResult(
                    FtImportVerificationStatus.Mismatch,
                    FtImportVerificationFailureKind.DataMismatch,
                    IsComplete: true,
                    CheckedSourceFileCount: 2,
                    Metrics: new FtImportVerificationMetrics(10_000, 8_000, 8_000, 8_000, 5, 40_000, 1, TimeSpan.FromSeconds(0.84)),
                    TotalMismatchCount: 3,
                    RepresentativeMismatches:
                    [
                        new("MeasurementValue", "E320BD_LOTA_LONG_FILENAME_F1_1.csv", 1428, 1105, "VERY_LONG_MEASUREMENT_PARAMETER_NAME_VDD_CORE_MV", "1.25", "1.26", "diff"),
                        new("NullVsZero", "E320BD_LOTA_LONG_FILENAME_F1_1.csv", 1429, 1106, "VERY_LONG_MEASUREMENT_PARAMETER_NAME_VDD_CORE_MV", "NULL", "0", "null vs zero"),
                        new("SystemColumnValue", "E320BD_LOTA_LONG_FILENAME_F1_1.csv", 1430, 1107, "Bin", "01", "1", "leading zero")
                    ],
                    SourceParsingErrors: [],
                    SourceIntegrityErrors: [],
                    Limitations: FtImportVerificationResult.StandardLimitations,
                    SummaryMessage: "Verification mismatch detected: 3 discrepancy(ies).");
                InvokeApplyReport(vm, mismatch);
                vm.ProgressPhaseText = "Verification mismatch detected. Transaction rolled back; no Worksheet was created.";
                PumpFrames();
                AssertNoClipping(win);
                SaveShot(win, Path.Combine(artifactDir, "04-step3-minsize-mismatch-report.png"));

                // 5. Execution failure & Cancelled states
                var failed = mismatch with
                {
                    Status = FtImportVerificationStatus.Failed,
                    FailureKind = FtImportVerificationFailureKind.ExecutionFailed,
                    IsComplete = false,
                    TotalMismatchCount = 0,
                    RepresentativeMismatches = []
                };
                InvokeApplyReport(vm, failed);
                vm.ProgressPhaseText = "Verification failed. Transaction rolled back; no Worksheet was created.";
                PumpFrames();
                AssertNoClipping(win);
                var copyBtn = win.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "CopyVerificationReportButton");
                Assert.NotNull(copyBtn);
                Assert.True(copyBtn!.IsEffectivelyVisible && copyBtn.IsEnabled && copyBtn.Bounds.Width > 0);
                SaveShot(win, Path.Combine(artifactDir, "05-step3-execution-failed.png"));

                // 6. Cancelled verification state
                var cancelled = failed with
                {
                    Status = FtImportVerificationStatus.Cancelled,
                    FailureKind = FtImportVerificationFailureKind.Cancelled,
                    SummaryMessage = "Verification cancelled before commit."
                };
                InvokeApplyReport(vm, cancelled);
                vm.ProgressPhaseText = "Verification cancelled. Transaction rolled back; no Worksheet was created.";
                PumpFrames();
                AssertNoClipping(win);
                SaveShot(win, Path.Combine(artifactDir, "06-step3-cancelled.png"));

                win.Close();
                PumpFrames();

                // 7. MainWindow nonblocking Passed summary after wizard closes
                var shell = composition.CreateMainWindowShellViewModel(
                    lifecycle,
                    composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
                    composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                    composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
                    ftImportWizard: new FtImportWizardController(
                        new StubProfileStore(profile),
                        () => new StubDialogs { FilesToPick = Directory.GetFiles(dataDir) },
                        new AutoPassedPresenter("WS_PASSED_UI"),
                        () => lifecycle.CurrentSession,
                        () => lifecycle.Project));
                var mainWin = new MainWindow
                {
                    DataContext = shell,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                mainWin.Show();
                PumpFrames();
                RunAndPump(shell.ImportFtDatalogCommand.ExecuteAsync(null));
                PumpFrames();
                Assert.True(shell.HasOperationStatusText);
                Assert.Contains("Verification Passed", shell.OperationStatusText);
                SaveShot(mainWin, Path.Combine(artifactDir, "07-mainwindow-passed-status.png"));
                mainWin.Close();
                PumpFrames();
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

    private static void AssertNoClipping(Window win)
    {
        var names = new[]
        {
            "WorksheetNameTextBox",
            "VerifyImportedDataCheckBox",
            "ProgressPhaseText",
            "ImportButton",
            "BackButton",
            "CloseButton"
        };

        foreach (var n in names)
        {
            var c = win.GetVisualDescendants().OfType<Control>().FirstOrDefault(x => x.Name == n);
            Assert.NotNull(c);
            if (c!.IsEffectivelyVisible)
            {
                Assert.True(c.Bounds.Width > 0 && c.Bounds.Height > 0, $"Control '{n}' has zero bounds: {c.Bounds}");
                var bottomRight = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), win);
                Assert.True(bottomRight.HasValue);
                Assert.True(bottomRight!.Value.X <= win.Bounds.Width + 1, $"Control '{n}' overflows right edge: {bottomRight.Value.X} > {win.Bounds.Width}");
                Assert.True(bottomRight.Value.Y <= win.Bounds.Height + 1, $"Control '{n}' overflows bottom edge: {bottomRight.Value.Y} > {win.Bounds.Height}");
            }
        }
    }

    private static void SetProp(object obj, string name, object value) =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(obj, value);

    private static void InvokeApplyReport(FtImportWizardViewModel vm, FtImportVerificationResult result) =>
        vm.GetType().GetMethod("ApplyVerificationReport", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [result]);

    private static void RunAndPump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for async UI task while pumping dispatcher.");
            }

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(15);
        }

        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static void PumpFrames()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(25);
        }
    }

    private static void SaveShot(Window win, string path)
    {
        var px = new PixelSize(Math.Max(1, (int)win.Width), Math.Max(1, (int)win.Height));
        using var rtb = new RenderTargetBitmap(px, new Vector(96, 96));
        rtb.Render(win);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
        Assert.True(File.Exists(path));
    }

    private static ImportProfile CreateProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "UI_Test_Profile",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
            Mode = FilenameRuleMode.Structured,
            SegmentDelimiters = ['.', '_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.FixedRange, SegmentIndex = 4, StartIndex = 0, Length = 2 },
            Retest = new FilenameRetestRule
            {
                RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 4 },
                RetestMarker = "R",
                RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 4, Marker = "R" }
            },
            FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 5 }
        },
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            CompositeFields = [],
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["99"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };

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

    private sealed class StubDialogs : IFtImportWizardDialogs
    {
        public IReadOnlyList<string> FilesToPick { get; init; } = [];
        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) => Task.FromResult(FilesToPick);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
    }

    private sealed class AutoPassedPresenter(string worksheetName) : IFtImportWizardPresenter
    {
        public async Task<FtStreamingImportResult?> ShowAsync(FtImportWizardViewModel viewModel)
        {
            await viewModel.InitializeAsync(CancellationToken.None);
            await viewModel.AddFilesCommand.ExecuteAsync(null);
            await viewModel.NextCommand.ExecuteAsync(null);
            viewModel.SelectAllItemsCommand.Execute(null);
            await viewModel.NextCommand.ExecuteAsync(null);
            viewModel.WorksheetName = worksheetName;
            await viewModel.StartImportCommand.ExecuteAsync(null);
            return viewModel.CommittedResult;
        }
    }

    private sealed class StubProfileStore(params ImportProfile[] profiles) : IImportProfileStore
    {
        public ImportProfileStoreSnapshot Enumerate() => new(profiles, []);
        public ImportProfile? Load(Guid id) => profiles.FirstOrDefault(p => p.Id == id);
        public void Create(ImportProfile profile) { }
        public void Update(ImportProfile profile) { }
        public void Delete(Guid id) { }
    }
}
