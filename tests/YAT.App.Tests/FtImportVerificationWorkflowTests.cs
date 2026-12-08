using System.Text;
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

namespace YAT.App.Tests;

public sealed class FtImportVerificationWorkflowTests : IDisposable
{
    private readonly string _tempDir;

    public FtImportVerificationWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e04d-vm-tests", Guid.NewGuid().ToString("N"));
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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Formatter_PreservesPrecision_NullVsZero_LeadingZeros_AndOmitsAbsolutePaths()
    {
        var result = new FtImportVerificationResult(
            Status: FtImportVerificationStatus.Mismatch,
            FailureKind: FtImportVerificationFailureKind.DataMismatch,
            IsComplete: false,
            CheckedSourceFileCount: 2,
            Metrics: new FtImportVerificationMetrics(
                ProcessedSourceRowCount: 10,
                ExpectedRetainedRowCount: 8,
                ActualRowCount: 8,
                ComparedRowCount: 8,
                CheckedColumnCount: 6,
                CheckedCellCount: 48,
                SingleRowBufferColumns: 2,
                Duration: TimeSpan.FromMilliseconds(420)),
            TotalMismatchCount: 25,
            RepresentativeMismatches:
            [
                new FtImportVerificationMismatch("NullVsZero", "LOT01_FT1.csv", 12, 5, "IDD", "NULL", "0", "diff"),
                new FtImportVerificationMismatch("SystemColumnValue", "LOT01_FT1.csv", 14, 6, "Bin", "01", "1", "leading zero lost"),
                new FtImportVerificationMismatch("MeasurementValue", "LOT01_FT1.csv", 15, 7, "LEAK", "1.23456789012345E-15", "1.23456789012346E-15", "tiny diff")
            ],
            SourceParsingErrors: [],
            SourceIntegrityErrors: [],
            Limitations: FtImportVerificationResult.StandardLimitations,
            SummaryMessage: "Verification mismatch detected.");

        var diagnostics = new FtImportDiagnostic[]
        {
            new(FtImportDiagnosticSeverity.Error, FtImportDiagnosticCode.VerificationMismatch, "Mismatch detected.", SourcePath: @"C:\secret\folder\LOT01_FT1.csv")
        };

        var report = FtImportVerificationReportFormatter.BuildClipboardReport("WS_TEST", result, diagnostics);

        Assert.Contains("Verification Mismatch Detected (Incomplete / Aborted)", report);
        Assert.Contains("Checked Columns: 6 total (4 system + 2 measurements)", report);
        Assert.Contains("Checked Values: 16 measurement values (48 total cells including 4 system columns)", report);
        Assert.Contains("Discrepancies: 25 total (showing 3 representative detail(s))", report);
        Assert.Contains("Expected: NULL | Actual: 0", report);
        Assert.Contains("Expected: 01 | Actual: 1", report);
        Assert.Contains("1.23456789012345E-15", report);
        Assert.Contains("1.23456789012346E-15", report);
        Assert.Contains("source row 12 (1-based) -> worksheet row 5 (0-based)", report);
        Assert.DoesNotContain(@"C:\secret\folder", report);
        Assert.Contains("Verification Scope & Limitations:", report);
    }

    [Fact]
    public async Task WizardViewModel_DefaultChecked_OffAndOnPropagation_AndSessionPreservation()
    {
        var (dataDir, profile) = CreateSampleDataset("off_on");
        var clipboard = new RecordingClipboard();
        var (workspace, session, project) = await CreateSessionAsync("sess_off_on", clipboard);
        using var _ = workspace;

        var dialogs = new StubDialogs(clipboard) { FilesToPick = Directory.GetFiles(dataDir) };
        var profileStore = new StubProfileStore(profile);

        // 1. Provisional default is checked, preserved across Back/Next, and can be toggled OFF.
        using (var vmOff = new FtImportWizardViewModel(profileStore, dialogs, session, []))
        {
            await vmOff.InitializeAsync(Token);
            Assert.True(vmOff.VerifyImportedData);

            await vmOff.AddFilesCommand.ExecuteAsync(null);
            await vmOff.NextCommand.ExecuteAsync(null);
            Assert.Equal(FtImportWizardStep.TestItems, vmOff.CurrentStep);
            vmOff.SelectAllItemsCommand.Execute(null);
            await vmOff.NextCommand.ExecuteAsync(null);
            Assert.Equal(FtImportWizardStep.Import, vmOff.CurrentStep);

            vmOff.VerifyImportedData = false;
            vmOff.BackCommand.Execute(null);
            Assert.Equal(FtImportWizardStep.TestItems, vmOff.CurrentStep);
            await vmOff.NextCommand.ExecuteAsync(null);
            Assert.False(vmOff.VerifyImportedData);

            FtStreamingImportResult? closedResult = null;
            vmOff.RequestClose += r => closedResult = r;
            vmOff.WorksheetName = "WS_OFF";
            await vmOff.StartImportCommand.ExecuteAsync(null);

            Assert.NotNull(closedResult);
            Assert.True(closedResult!.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Disabled, closedResult.VerificationResult!.Status);
        }

        // 2. With VerifyImportedData = true (default), verification runs ON and returns Passed.
        var modifiedEvents = 0;
        session.ProjectModified += (_, _) => modifiedEvents++;

        using (var vmOn = new FtImportWizardViewModel(profileStore, dialogs, session, ["WS_OFF"]))
        {
            await vmOn.InitializeAsync(Token);
            Assert.True(vmOn.VerifyImportedData);

            await vmOn.AddFilesCommand.ExecuteAsync(null);
            await vmOn.NextCommand.ExecuteAsync(null);
            vmOn.SelectAllItemsCommand.Execute(null);
            await vmOn.NextCommand.ExecuteAsync(null);

            FtStreamingImportResult? closedResult = null;
            vmOn.RequestClose += r => closedResult = r;
            vmOn.WorksheetName = "WS_ON";
            await vmOn.StartImportCommand.ExecuteAsync(null);

            Assert.NotNull(closedResult);
            Assert.True(closedResult!.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, closedResult.VerificationResult!.Status);
            Assert.Contains("verified", vmOn.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, modifiedEvents);

            // Publish via controller pattern publishes exactly once.
            await project.PublishImportedWorksheetAsync(closedResult.Worksheet!, closedResult.Columns);
            Assert.Contains(project.Worksheets, w => w.Name == "WS_ON");
        }
    }

    [Fact]
    public async Task WizardViewModel_SourceIntegrityFailure_RetainsReport_CopiesToClipboard_AllowsRetry_AndDoesNotPublish()
    {
        var (dataDir, profile) = CreateSampleDataset("retry_copy");
        var clipboard = new RecordingClipboard();
        var (workspace, session, project) = await CreateSessionAsync("sess_retry", clipboard);
        using var _ = workspace;

        var modifiedEvents = 0;
        session.ProjectModified += (_, _) => modifiedEvents++;

        var filePath = Directory.GetFiles(dataDir).Single();
        using var vm = new FtImportWizardViewModel(new StubProfileStore(profile), new StubDialogs(clipboard) { FilesToPick = [filePath] }, session, []);
        await vm.InitializeAsync(Token);

        await vm.AddFilesCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);

        // Mutate file right before StartImport so source stamp check fails before/during verification, preventing publication.
        File.WriteAllText(filePath, "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n1,01,1,9.99\n", new UTF8Encoding(false));
        vm.WorksheetName = "WS_FAIL_RETRY";
        await vm.StartImportCommand.ExecuteAsync(null);

        Assert.Null(vm.CommittedResult);
        Assert.Equal(0, modifiedEvents);
        Assert.Single(project.Worksheets); // Only initial empty/default worksheet, nothing published.
        Assert.True(vm.HasStep3Diagnostics);

        // Rescan on Step 1/2? Wait: user can Back -> Rescan -> Next -> Retry without stale state!
        vm.BackCommand.Execute(null);
        await vm.RescanSchemaCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);

        Assert.False(vm.HasStep3Diagnostics);
        Assert.False(vm.HasVerificationReport);
        Assert.Empty(vm.VerificationMismatchLines);

        // Retry succeeds now that plan was rescanned!
        FtStreamingImportResult? retried = null;
        vm.RequestClose += r => retried = r;
        await vm.StartImportCommand.ExecuteAsync(null);

        Assert.NotNull(retried);
        Assert.True(retried!.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, retried.VerificationResult!.Status);
        Assert.Equal(1, modifiedEvents);
    }

    [Fact]
    public async Task WizardViewModel_ProgressTransitions_StaleCallbacks_AndCopyReportCommand()
    {
        var (dataDir, profile) = CreateSampleDataset("progress_copy");
        var clipboard = new RecordingClipboard();
        var (workspace, session, _) = await CreateSessionAsync("sess_prog", clipboard);
        using var _ = workspace;

        var vm = new FtImportWizardViewModel(new StubProfileStore(profile), new StubDialogs(clipboard) { FilesToPick = Directory.GetFiles(dataDir) }, session, []);
        await vm.InitializeAsync(Token);
        await vm.AddFilesCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);

        // Verify progress state transitions when IsImporting = true (via internal ApplyProgressSnapshot)
        vm.GetType().GetProperty(nameof(FtImportWizardViewModel.IsImporting))!.SetValue(vm, true);
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.StreamingSource, 1, 1, "f.csv", 100, 90, 10));
        Assert.False(vm.IsVerifyingPhase);
        Assert.True(vm.IsProgressIndeterminate);

        // Zero denominator falls back to indeterminate without inventing percentages.
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "f.csv", 0, 0, 0, VerifiedRowCount: 0, CheckedMeasurementValueCount: 0));
        Assert.True(vm.IsProgressIndeterminate);

        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "f.csv", 100, 90, 10, VerifiedRowCount: 45, CheckedMeasurementValueCount: 90));
        Assert.True(vm.IsVerifyingPhase);
        Assert.False(vm.IsProgressIndeterminate);
        Assert.Equal("Verifying imported data...", vm.ProgressPhaseText);
        Assert.Equal(90, vm.VerificationProgressMax);
        Assert.Equal(45, vm.VerificationProgressValue);
        Assert.Contains("Verified Rows: 45 / 90", vm.VerificationProgressText);
        Assert.Contains("Checked Measurements: 90", vm.VerificationProgressText);

        vm.GetType().GetProperty(nameof(FtImportWizardViewModel.IsImporting))!.SetValue(vm, false);

        // Test CopyVerificationReportCommand on a populated LastVerificationResult
        var mismatchRes = new FtImportVerificationResult(
            Status: FtImportVerificationStatus.Mismatch,
            FailureKind: FtImportVerificationFailureKind.DataMismatch,
            IsComplete: true,
            CheckedSourceFileCount: 1,
            Metrics: new FtImportVerificationMetrics(10, 10, 10, 10, 5, 50, 1, TimeSpan.FromSeconds(0.5)),
            TotalMismatchCount: 1,
            RepresentativeMismatches: [new FtImportVerificationMismatch("MeasurementValue", "f.csv", 2, 0, "VDD", "1.25", "1.26", "diff")],
            SourceParsingErrors: [],
            SourceIntegrityErrors: [],
            Limitations: FtImportVerificationResult.StandardLimitations,
            SummaryMessage: "Mismatch");

        vm.GetType().GetMethod("ApplyVerificationReport", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(vm, [mismatchRes]);

        Assert.True(vm.HasVerificationReport);
        Assert.True(vm.CopyVerificationReportCommand.CanExecute(null));
        await vm.CopyVerificationReportCommand.ExecuteAsync(null);
        Assert.NotNull(clipboard.LastWrittenText);
        Assert.Contains("Verification Mismatch Detected", clipboard.LastWrittenText);
        Assert.Contains("Expected: 1.25 | Actual: 1.26", clipboard.LastWrittenText);

        // Disposal blocks any late progress callbacks.
        vm.Dispose();
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "late.csv", 1, 1, 0, 1, 1));
        Assert.DoesNotContain("late.csv", vm.ProgressFileText);
    }

    [Fact]
    public async Task MainWindowShell_PreservesPassedSummaryAfterWizardCloses_AndRetainsDisabledBehavior()
    {
        var (dataDir, profile) = CreateSampleDataset("shell_close");
        var clipboard = new RecordingClipboard();
        var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "shell_proj"));
        using var workspace = composition.CreateProjectWorkspace();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());

        var publishCount = 0;
        lifecycle.CurrentSession!.ProjectModified += (_, _) => publishCount++;

        var presenter = new AutoImportingPresenter(
            WorksheetName: "WS_SHELL_PASSED",
            Verify: true);

        var wizardController = new FtImportWizardController(
            new StubProfileStore(profile),
            () => new StubDialogs(clipboard) { FilesToPick = Directory.GetFiles(dataDir) },
            presenter,
            () => lifecycle.CurrentSession,
            () => lifecycle.Project);

        var shell = composition.CreateMainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            ftImportWizard: wizardController);

        await shell.ImportFtDatalogCommand.ExecuteAsync(null);

        Assert.Equal(1, publishCount);
        Assert.True(shell.HasOperationStatusText);
        Assert.Contains("WS_SHELL_PASSED", shell.OperationStatusText);
        Assert.Contains("Verification Passed", shell.OperationStatusText);
        Assert.Contains("0 discrepancies", shell.OperationStatusText);

        // Verification disabled retains existing behavior (no Verification Passed summary after close).
        var presenterDisabled = new AutoImportingPresenter(
            WorksheetName: "WS_SHELL_OFF",
            Verify: false);
        var wizardDisabled = new FtImportWizardController(
            new StubProfileStore(profile),
            () => new StubDialogs(clipboard) { FilesToPick = Directory.GetFiles(dataDir) },
            presenterDisabled,
            () => lifecycle.CurrentSession,
            () => lifecycle.Project);
        var shellDisabled = composition.CreateMainWindowShellViewModel(
            lifecycle,
            composition.CreateGraphSetup(new FakeGraphSetupDialogs(), new FakeGraphWindowPresenter()),
            composition.CreateDescriptiveStatistics(new FakeAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            composition.CreateCapabilityAnalysis(new FakeCapabilityAnalysisSetupDialogs(), new FakeAnalysisResultPresenter()),
            ftImportWizard: wizardDisabled);

        await shellDisabled.ImportFtDatalogCommand.ExecuteAsync(null);
        Assert.Equal(2, publishCount);
        Assert.False(shellDisabled.HasOperationStatusText);
        Assert.Equal(string.Empty, shellDisabled.OperationStatusText);
    }

    [Fact]
    public void Formatter_SanitizesAbsolutePathsAndStackTraces_InDiagnosticsAndErrors()
    {
        var result = new FtImportVerificationResult(
            Status: FtImportVerificationStatus.Failed,
            FailureKind: FtImportVerificationFailureKind.SourceIntegrityFailed,
            IsComplete: false,
            CheckedSourceFileCount: 1,
            Metrics: new FtImportVerificationMetrics(0, 0, 0, 0, 0, 0, 0, TimeSpan.Zero),
            TotalMismatchCount: 0,
            RepresentativeMismatches: [],
            SourceParsingErrors: [@"Parse failed on \\corp-nas\share\secret\lotA_part1.csv" + "\n   at YAT.Parser.Parse()"],
            SourceIntegrityErrors: [@"Modified file C:\Users\operator\Desktop\private\lotA_part1.csv"],
            Limitations: FtImportVerificationResult.StandardLimitations,
            SummaryMessage: "Failed");

        var diagnostics = new[]
        {
            new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.WorksheetCreationFailed,
                @"Cannot read D:\FabData\SensitiveLot\lotA_part1.csv" + "\r\n   at System.IO.File.OpenRead()",
                @"D:\FabData\SensitiveLot\lotA_part1.csv")
        };

        var report = FtImportVerificationReportFormatter.BuildClipboardReport("WS_PRIVACY", result, diagnostics);
        Assert.DoesNotContain(@"D:\FabData\SensitiveLot", report);
        Assert.DoesNotContain(@"C:\Users\operator\Desktop\private", report);
        Assert.DoesNotContain(@"\\corp-nas\share\secret", report);
        Assert.DoesNotContain("System.IO.File.OpenRead", report);
        Assert.DoesNotContain("YAT.Parser.Parse", report);
        Assert.Contains("lotA_part1.csv", report);
    }

    [Fact]
    public async Task WizardViewModel_MonotonicProgress_PreventsStalePhaseAndCountRegression_And100PercentIsNotCommitted()
    {
        var (dataDir, profile) = CreateSampleDataset("monotonic");
        var clipboard = new RecordingClipboard();
        var (workspace, session, _) = await CreateSessionAsync("sess_mono", clipboard);
        using var _ = workspace;

        using var vm = new FtImportWizardViewModel(new StubProfileStore(profile), new StubDialogs(clipboard) { FilesToPick = Directory.GetFiles(dataDir) }, session, []);
        await vm.InitializeAsync(Token);
        await vm.AddFilesCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);

        vm.GetType().GetProperty(nameof(FtImportWizardViewModel.IsImporting))!.SetValue(vm, true);
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "f.csv", 100, 100, 0, VerifiedRowCount: 60, CheckedMeasurementValueCount: 120));

        // Stale StreamingSource callback must not regress phase or counts.
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.StreamingSource, 1, 1, "old.csv", 50, 50, 0));
        Assert.True(vm.IsVerifyingPhase);
        Assert.Equal(60, vm.VerifiedRowCount);

        // Stale lower VerifiedRowCount must not regress progress bar.
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "f.csv", 100, 100, 0, VerifiedRowCount: 30, CheckedMeasurementValueCount: 60));
        Assert.Equal(60, vm.VerifiedRowCount);

        // 100% comparison progress is not presented as committed.
        vm.ApplyProgressSnapshot(new FtImportProgress(FtImportProgressPhase.Verifying, 1, 1, "f.csv", 100, 100, 0, VerifiedRowCount: 100, CheckedMeasurementValueCount: 200));
        Assert.Null(vm.CommittedResult);
        Assert.Equal("Verifying imported data...", vm.ProgressPhaseText);
    }

    private (string DataDir, ImportProfile Profile) CreateSampleDataset(string name)
    {
        var dir = Path.Combine(_tempDir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "E320BD-262.20261123111219.LOTA_TQB01RXAA1_F1_1_20261122171516_20261123110911.csv"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n1,01,1,1.25\n2,01,2,1.30\n",
            new UTF8Encoding(false));

        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = $"Profile_{name}",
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

        return (dir, profile);
    }

    private async Task<(IDisposable Workspace, MainWindowSession Session, MainWindowViewModel Project)> CreateSessionAsync(
        string name,
        RecordingClipboard clipboard)
    {
        var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, name));
        var workspace = composition.CreateProjectWorkspace();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        return (workspace, lifecycle.CurrentSession!, lifecycle.Project!);
    }

    private sealed class RecordingClipboard : IClipboardTextReader, IClipboardTextWriter
    {
        public string? LastWrittenText { get; private set; }
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult(LastWrittenText);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastWrittenText = text;
            return Task.CompletedTask;
        }
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }

    private sealed class StubDialogs(RecordingClipboard clipboard) : IFtImportWizardDialogs
    {
        public IReadOnlyList<string> FilesToPick { get; init; } = [];
        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) => Task.FromResult(FilesToPick);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => clipboard.ReadTextAsync();
        public Task WriteClipboardTextAsync(string text) => clipboard.WriteTextAsync(text);
    }

    private sealed class AutoImportingPresenter(string WorksheetName, bool Verify) : IFtImportWizardPresenter
    {
        public async Task<FtStreamingImportResult?> ShowAsync(FtImportWizardViewModel viewModel)
        {
            await viewModel.InitializeAsync(CancellationToken.None);
            await viewModel.AddFilesCommand.ExecuteAsync(null);
            await viewModel.NextCommand.ExecuteAsync(null);
            viewModel.SelectAllItemsCommand.Execute(null);
            await viewModel.NextCommand.ExecuteAsync(null);
            viewModel.WorksheetName = WorksheetName;
            viewModel.VerifyImportedData = Verify;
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
