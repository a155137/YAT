using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Export;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.Export;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class FtImportDiagnosticReportWorkflowTests : IDisposable
{
    private readonly string _tempDir;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtImportDiagnosticReportWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e05d-tests", Guid.NewGuid().ToString("N"));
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
        public bool ThrowOnWrite { get; set; }
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult(Text);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated clipboard unavailable.");
            }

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
        public string? ClipboardWrittenText { get; private set; }
        public bool ThrowOnClipboardWrite { get; set; }
        public string? PickedExcelPath { get; set; }
        public bool OverwriteConfirmed { get; set; } = true;
        public bool ThrowOnOpenFile { get; set; }
        public List<string> OpenedFiles { get; } = [];
        public int ShowDiagnosticReportCount { get; private set; }
        public FtImportDiagnosticReportViewModel? LastReportViewModel { get; private set; }

        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);

        public Task WriteClipboardTextAsync(string text)
        {
            if (ThrowOnClipboardWrite)
            {
                throw new InvalidOperationException("Clipboard locked.");
            }

            ClipboardWrittenText = text;
            return Task.CompletedTask;
        }

        public Task<string?> PickDiagnosticExcelSavePathAsync(string suggestedFileName) => Task.FromResult(PickedExcelPath);
        public Task<bool> ConfirmDiagnosticExcelOverwriteAsync(string destinationPath) => Task.FromResult(OverwriteConfirmed);
        public void OpenDiagnosticExcelFile(string path)
        {
            OpenedFiles.Add(path);
            if (ThrowOnOpenFile)
            {
                throw new InvalidOperationException("No Excel association.");
            }
        }

        public Task ShowDiagnosticReportAsync(FtImportDiagnosticReportViewModel viewModel)
        {
            ShowDiagnosticReportCount++;
            LastReportViewModel = viewModel;
            return Task.CompletedTask;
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

    private static ImportProfile CreateProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E05D_Profile",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv", ".Reg.zip", ".zip"],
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
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["99"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };

    private static string NameOf(string lot, string stageSeg, int part, string ext = ".csv") =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stageSeg}_{part}_20261122171516_20261123110911{ext}";

    private string WritePlain(string subDir, string fileName, params string[] lines)
    {
        var dir = Path.Combine(_tempDir, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        return path;
    }

    private string WriteCorruptZip(string subDir, string fileName)
    {
        var dir = Path.Combine(_tempDir, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, [0x50, 0x4B, 0x03, 0x04, 0xFF, 0x00, 0xDE, 0xAD]);
        return path;
    }

    private async Task<ProjectLifecycleController> StartLifecycleAsync()
    {
        var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj-" + Guid.NewGuid().ToString("N")));
        var workspace = composition.CreateProjectWorkspace();
        var clipboard = new StubClipboard();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        return lifecycle;
    }

    [Fact]
    public async Task CleanSuccess_AutoCloses_AndReportUnavailableWithoutDiagnostics()
    {
        var profile = CreateProfile();
        var dir = Path.Combine(_tempDir, "clean");
        WritePlain("clean", NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.25");

        var lifecycle = await StartLifecycleAsync();
        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        var closeRequested = false;
        vm.RequestClose += _ => closeRequested = true;

        await vm.InitializeAsync(Token);
        await vm.AddFolderFromPathAsync(dir);
        Assert.False(vm.HasDiagnosticReport);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.WorksheetName = "WS_Clean";
        await vm.StartImportCommand.ExecuteAsync(null);

        Assert.True(closeRequested);
        Assert.NotNull(vm.CommittedResult);
        Assert.False(vm.HasDiagnosticReport);

        var directReport = vm.BuildDiagnosticReport();
        Assert.Equal(FtImportDiagnosticReportState.Succeeded, directReport.Summary.State);
        Assert.Equal(1, directReport.Summary.CommittedRowCount);
    }

    [Fact]
    public async Task PreImport_UnidentifiedFiles_And_EarlyExclusions_ReportAvailableBeforeImport()
    {
        var profile = CreateProfile();
        var dir = Path.Combine(_tempDir, "pre-import");
        WritePlain("pre-import", "unidentified_file.csv", "A,B\n1,2");
        WritePlain("pre-import", NameOf("LOT01", "F1", 1), "UNIT_ID,SOFT_BIN,SITE_NUM,M1", "U1,01,1,1.0");
        WriteCorruptZip("pre-import", NameOf("LOT02", "F1", 1, ".Reg.zip"));

        var lifecycle = await StartLifecycleAsync();
        var dialogs = new StubWizardDialogs();
        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            dialogs,
            lifecycle.CurrentSession!,
            []);

        await vm.InitializeAsync(Token);
        await vm.AddFolderFromPathAsync(dir);

        // Step 1: unidentified file makes diagnostic report available as PreImport.
        Assert.True(vm.HasDiagnosticReport);
        var step1Report = vm.BuildDiagnosticReport();
        Assert.Equal(FtImportDiagnosticReportState.PreImport, step1Report.Summary.State);
        Assert.Null(step1Report.Summary.CommittedRowCount);
        Assert.Equal(1, step1Report.Summary.UnidentifiedFileCount);
        Assert.Contains(step1Report.Diagnostics, d => d.FileName == "unidentified_file.csv");

        // Step 2 with Recovery Mode: early exclusion appears in report.
        vm.ExcludeAffectedLots = true;
        await vm.NextCommand.ExecuteAsync(null);
        Assert.True(vm.HasDiagnosticReport);
        var step2Report = vm.BuildDiagnosticReport();
        Assert.Equal(FtImportDiagnosticReportState.PreImport, step2Report.Summary.State);
        Assert.Single(step2Report.ExcludedLots);
        Assert.Equal("LOT02", step2Report.ExcludedLots[0].LotId);
    }

    [Fact]
    public async Task DiagnosticReportExport_ValidatesXlsxPackage_FormulaSafety_DestinationProtection_AndAutoOpen()
    {
        var report = FtImportDiagnosticReportBuilder.Build(new FtImportDiagnosticReportInput(
            GeneratedAtUtc: new DateTimeOffset(2026, 12, 16, 15, 30, 0, TimeSpan.Zero),
            ProfileName: "UAT_Profile",
            IsForceImport: false,
            IgnoreFilenameCase: true,
            RecoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            VerificationEnabled: true,
            TargetWorksheetName: "WS_UAT",
            SelectedLotCount: 3,
            SelectedFileCount: 6,
            UnidentifiedFileCount: 1,
            UnidentifiedFileNames: ["=SUM(A1,B2).csv"],
            OutcomeStatus: FtImportOutcomeStatus.SucceededWithExcludedLots,
            ImportResult: null,
            VerificationResult: null,
            Step1Diagnostics: [],
            Step2Diagnostics: [],
            Step3Diagnostics: [],
            EarlyExcludedLots: [],
            LateExcludedLots:
            [
                new FtExcludedLotSummary(
                    "=SUM(A1:A2)",
                    "F1",
                    FtImportFailurePhase.Streaming,
                    "0110_AAAA.01-0052_R1_1.Reg.zip",
                    ["0110_AAAA.01-0052_F1_1.Reg.zip", "0110_AAAA.01-0052_R1_1.Reg.zip"],
                    75480,
                    null,
                    FtImportDiagnosticCode.RecordTooLarge,
                    @"Record at C:\Secret\lot.Reg exceeded limit.")
            ],
            ColumnsExclusiveToExcludedLots: ["M_EXCL"]));

        var lifecycle = await StartLifecycleAsync();
        var dialogs = new StubWizardDialogs();
        var activeProjectPath = Path.Combine(_tempDir, "active.yat");
        File.WriteAllText(activeProjectPath, "placeholder");

        using var reportVm = new FtImportDiagnosticReportViewModel(
            report,
            dialogs,
            new OpenXmlWorksheetExcelWriter(),
            () => activeProjectPath,
            lifecycle.CurrentSession!.WorkingDatabaseFilePath);

        // 1. Destination protection blocks active project, sidecars, and .duckdb/.yat files.
        Assert.False(await reportVm.ExportToPathAsync(activeProjectPath));
        Assert.False(await reportVm.ExportToPathAsync(activeProjectPath + ".wal"));
        Assert.False(await reportVm.ExportToPathAsync(lifecycle.CurrentSession!.WorkingDatabaseFilePath!));
        Assert.False(await reportVm.ExportToPathAsync(Path.Combine(_tempDir, "bad.duckdb")));

        // 2. Valid XLSX export: OpenXmlValidator + exact 3 sheets + native numeric cells + literal formula-like strings + auto-open once.
        var xlsxPath = Path.Combine(_tempDir, "diag_report.xlsx");
        Assert.True(await reportVm.ExportToPathAsync(xlsxPath));
        Assert.True(File.Exists(xlsxPath));
        Assert.Single(dialogs.OpenedFiles);
        Assert.Equal(xlsxPath, dialogs.OpenedFiles[0]);

        using (var doc = SpreadsheetDocument.Open(xlsxPath, isEditable: false))
        {
            var validator = new OpenXmlValidator();
            var valErrors = validator.Validate(doc, Token).ToList();
            Assert.Empty(valErrors);

            var sheets = doc.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().ToList();
            Assert.Equal(["Summary", "Excluded Lots", "Diagnostics"], sheets.Select(s => s.Name?.Value).ToArray());

            // Check Excluded Lots sheet: row 2 has literal "=SUM(A1:A2)" (not formula) and native numeric 75480.
            var exclPart = (WorksheetPart)doc.WorkbookPart.GetPartById(sheets[1].Id!);
            var exclRows = exclPart.Worksheet!.Descendants<Row>().ToList();
            var dataRow = exclRows[1];
            var cellA = dataRow.Elements<Cell>().First(c => c.CellReference == "A2");
            var cellE = dataRow.Elements<Cell>().First(c => c.CellReference == "E2");
            var cellJ = dataRow.Elements<Cell>().First(c => c.CellReference == "J2");
            Assert.Equal(CellValues.InlineString, cellA.DataType!.Value);
            Assert.Equal("=SUM(A1:A2)", cellA.InnerText);
            Assert.Null(cellA.CellFormula);
            Assert.Equal(CellValues.Number, cellE.DataType!.Value);
            Assert.Equal("75480", cellE.CellValue!.Text);
            Assert.DoesNotContain(@"C:\Secret", cellJ.InnerText, StringComparison.OrdinalIgnoreCase);

            // Check Diagnostics sheet: formula-like filename is literal InlineString.
            var diagPart = (WorksheetPart)doc.WorkbookPart.GetPartById(sheets[2].Id!);
            var diagRows = diagPart.Worksheet!.Descendants<Row>().ToList();
            var diagCellD = diagRows[1].Elements<Cell>().First(c => c.CellReference == "D2");
            Assert.Equal(CellValues.InlineString, diagCellD.DataType!.Value);
            Assert.Equal("=SUM(A1,B2).csv", diagCellD.InnerText);
            Assert.Null(diagCellD.CellFormula);
        }

        // 3. Open failure preserves export success and sets WarningMessage.
        dialogs.ThrowOnOpenFile = true;
        var xlsxPath2 = Path.Combine(_tempDir, "diag_report_open_fail.xlsx");
        Assert.True(await reportVm.ExportToPathAsync(xlsxPath2));
        Assert.True(File.Exists(xlsxPath2));
        Assert.NotEmpty(reportVm.WarningMessage);

        // 4. Clipboard failure does not throw or corrupt state.
        dialogs.ThrowOnClipboardWrite = true;
        await reportVm.CopyReportCommand.ExecuteAsync(null);
        Assert.NotEmpty(reportVm.WarningMessage);
    }

    [Fact]
    public async Task WizardController_ReportInspectionAndExport_PublishesWorksheetExactlyOnce()
    {
        var profile = CreateProfile();
        var dir = Path.Combine(_tempDir, "publish-once");
        WritePlain("publish-once", NameOf("LOT01", "F1", 1), "UNIT_ID,SOFT_BIN,SITE_NUM,M1", "U1,01,1,10.0");
        WritePlain("publish-once", NameOf("LOT02", "F1", 1), "UNIT_ID,SOFT_BIN,SITE_NUM,M1", "U2,01,1,BAD");

        var lifecycle = await StartLifecycleAsync();
        var project = lifecycle.Project!;
        var dialogs = new StubWizardDialogs
        {
            PickedExcelPath = Path.Combine(_tempDir, "controller_diag.xlsx")
        };

        var presenter = new StubPresenter(async vm =>
        {
            await vm.InitializeAsync(Token);
            vm.ExcludeAffectedLots = true;
            await vm.AddFolderFromPathAsync(dir);
            await vm.NextCommand.ExecuteAsync(null);
            vm.SelectAllItemsCommand.Execute(null);
            await vm.NextCommand.ExecuteAsync(null);
            vm.WorksheetName = "WS_DiagOnce";
            await vm.StartImportCommand.ExecuteAsync(null);

            Assert.True(vm.HasDiagnosticReport);
            await vm.ViewDiagnosticReportCommand.ExecuteAsync(null);
            Assert.Equal(1, dialogs.ShowDiagnosticReportCount);
            Assert.NotNull(dialogs.LastReportViewModel);

            await dialogs.LastReportViewModel!.CopyReportCommand.ExecuteAsync(null);
            Assert.Contains("Succeeded with excluded lots", dialogs.ClipboardWrittenText!);

            await dialogs.LastReportViewModel!.ExportToExcelCommand.ExecuteAsync(null);
            Assert.True(File.Exists(dialogs.PickedExcelPath));
            return vm.CommittedResult;
        });

        var controller = new FtImportWizardController(
            new StubProfileStore(profile),
            () => dialogs,
            presenter,
            () => lifecycle.CurrentSession,
            () => lifecycle.Project);

        var published = await controller.OpenAsync();
        Assert.NotNull(published);
        Assert.Equal(2, project.Worksheets.Count);
        Assert.Equal("WS_DiagOnce", project.SelectedWorksheet!.Name);
    }

    [Fact]
    public async Task StrictModeRecordTooLargeAt75480_And_ExportCancellation_And_NoProjectModified()
    {
        var profile = CreateProfile();
        var dir = Path.Combine(_tempDir, "strict-75480-diag");
        WritePlain("strict-75480-diag", NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0",
            "U2,01,1,SECRET_RAW_VAL");

        var lifecycle = await StartLifecycleAsync();
        var projectModifiedCount = 0;
        lifecycle.CurrentSession!.ProjectModified += (_, _) => projectModifiedCount++;

        var dialogs = new StubWizardDialogs();
        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            dialogs,
            lifecycle.CurrentSession!,
            []);
        await vm.InitializeAsync(Token);
        await vm.AddFolderFromPathAsync(dir);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.WorksheetName = "WS_StrictFail";

        // Strict Mode fails (0 committed rows, 0 ProjectModified).
        await vm.StartImportCommand.ExecuteAsync(null);
        Assert.Null(vm.CommittedResult);
        Assert.True(vm.HasDiagnosticReport);
        Assert.Equal(0, projectModifiedCount);

        var report = vm.BuildDiagnosticReport();
        Assert.Equal(FtImportDiagnosticReportState.Failed, report.Summary.State);
        Assert.Equal(0, report.Summary.CommittedRowCount);
        Assert.Empty(report.ExcludedLots); // Strict failure is NOT misrepresented as recovery exclusion
        Assert.All(report.Diagnostics, d => Assert.DoesNotContain("SECRET_RAW_VAL", d.Description, StringComparison.Ordinal));

        // Pre-cancelled export preserves existing destination file and does NOT auto-open.
        var existingDest = Path.Combine(_tempDir, "existing_keep.xlsx");
        File.WriteAllText(existingDest, "ORIGINAL_CONTENT");
        using var reportVm = new FtImportDiagnosticReportViewModel(
            report,
            dialogs,
            new CancellingWorkbookWriter());
        Assert.False(await reportVm.ExportToPathAsync(existingDest));
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(existingDest));
        Assert.Empty(dialogs.OpenedFiles);
        Assert.Equal(0, projectModifiedCount);
    }

    private sealed class CancellingWorkbookWriter : IExcelWorkbookWriter
    {
        public ExcelExportResult WriteWorkbook(
            string destinationPath,
            IWorksheetExportReadSession readSession,
            IProgress<ExcelExportProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException("Simulated export cancellation.");
    }

    [Fact(Explicit = true)]
    public void DiagnosticReportViewer_CapturesLightAndDarkScreenshots_AndGeneratesUatXlsxSamples()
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

                var artifactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ft-e05d"));
                Directory.CreateDirectory(artifactDir);

                var report = FtImportDiagnosticReportBuilder.Build(new FtImportDiagnosticReportInput(
                    GeneratedAtUtc: new DateTimeOffset(2026, 12, 16, 15, 30, 0, TimeSpan.Zero),
                    ProfileName: "FT_E06C_UAT_RegZip_Profile",
                    IsForceImport: false,
                    IgnoreFilenameCase: true,
                    RecoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
                    VerificationEnabled: true,
                    TargetWorksheetName: "FT_F1_Recovered",
                    SelectedLotCount: 3,
                    SelectedFileCount: 6,
                    UnidentifiedFileCount: 1,
                    UnidentifiedFileNames: ["README_note.txt"],
                    OutcomeStatus: FtImportOutcomeStatus.SucceededWithExcludedLots,
                    ImportResult: null,
                    VerificationResult: null,
                    Step1Diagnostics:
                    [
                        new FtImportDiagnostic(FtImportDiagnosticSeverity.Warning, FtImportDiagnosticCode.FilenameMatchFailed, "1 unidentified file(s) excluded from import.")
                    ],
                    Step2Diagnostics: [],
                    Step3Diagnostics:
                    [
                        new FtImportDiagnostic(FtImportDiagnosticSeverity.Warning, FtImportDiagnosticCode.LotExcludedDuringRecovery, "Lot 'AAAA.01-0052' (F1) excluded at row 75480: RecordTooLarge.")
                    ],
                    EarlyExcludedLots: [],
                    LateExcludedLots:
                    [
                        new FtExcludedLotSummary(
                            "AAAA.01-0052",
                            "F1",
                            FtImportFailurePhase.Streaming,
                            "0110_AAAA.01-0052_R1_1.Reg.zip",
                            ["0110_AAAA.01-0052_F1_1.Reg.zip", "0110_AAAA.01-0052_R1_1.Reg.zip"],
                            75480,
                            null,
                            FtImportDiagnosticCode.RecordTooLarge,
                            "A single datalog record exceeded the maximum allowed length of 4194304 characters.")
                    ],
                    ColumnsExclusiveToExcludedLots: []));

                var dialogs = new StubWizardDialogs();
                using var vm = new FtImportDiagnosticReportViewModel(report, dialogs);
                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
                var win = new FtImportDiagnosticReportWindow(vm);
                win.Show();
                Pump();

                vm.SelectedTabIndex = 0;
                Pump();
                Capture(win, Path.Combine(artifactDir, "report-summary-light.png"));

                vm.SelectedTabIndex = 1;
                Pump();
                Capture(win, Path.Combine(artifactDir, "report-excluded-lots-light.png"));

                vm.SelectedTabIndex = 2;
                Pump();
                Capture(win, Path.Combine(artifactDir, "report-diagnostics-light.png"));

                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Dark;
                vm.SelectedTabIndex = 1;
                Pump();
                Capture(win, Path.Combine(artifactDir, "report-excluded-lots-dark.png"));

                win.Close();
                Pump();

                // Generate sample diagnostic XLSX for PO manual UAT
                var sampleXlsx = Path.Combine(artifactDir, "Sample_FT_Diagnostic_Report_DatasetB_Recovery.xlsx");
                var exportTask = vm.ExportToPathAsync(sampleXlsx);
                RunAndPump(exportTask);
                Assert.True(exportTask.GetAwaiter().GetResult());
                Assert.True(File.Exists(sampleXlsx));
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
            throw new Exception("STA UI test failed.", failure);
        }
    }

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
    }

    private static void Pump()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(25);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window window, string outputPath)
    {
        window.UpdateLayout();
        Pump();
        var size = new PixelSize(Math.Max(1, (int)window.Width), Math.Max(1, (int)window.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(outputPath);
#pragma warning restore CS0618
    }

    private sealed class StubPresenter(Func<FtImportWizardViewModel, Task<FtStreamingImportResult?>> handler) : IFtImportWizardPresenter
    {
        public Task<FtStreamingImportResult?> ShowAsync(FtImportWizardViewModel viewModel) => handler(viewModel);
    }
}
