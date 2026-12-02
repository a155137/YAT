using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Application.Queries;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class FtImportWizardExternalHeaderTests : IDisposable
{
    private readonly string _tempDir;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtImportWizardExternalHeaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e02b2-tests", Guid.NewGuid().ToString("N"));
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
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }

    private sealed class StubWizardDialogs : IFtImportWizardDialogs
    {
        public IReadOnlyList<string> FilesToReturn { get; set; } = [];
        public string? FolderToReturn { get; set; }
        public string? CsvToReturn { get; set; }
        public string? ClipboardToReturn { get; set; }

        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) =>
            Task.FromResult(FilesToReturn);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult(FolderToReturn);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult(CsvToReturn);
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult(ClipboardToReturn);
    }

    private sealed class StubProfileStore(params ImportProfile[] profiles) : IImportProfileStore
    {
        public ImportProfileStoreSnapshot Enumerate() => new(profiles, []);
        public ImportProfile? Load(Guid id) => profiles.FirstOrDefault(p => p.Id == id);
        public void Create(ImportProfile profile) { }
        public void Update(ImportProfile profile) { }
        public void Delete(Guid id) { }
    }

    private static ImportProfile CreateProfile(IReadOnlyList<CompositeFieldRule>? compositeFields = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "OSAT_FT_E02B2",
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
            CompositeFields = compositeFields ?? [],
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["05"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };

    private static string NameOf(string lot, string stageSeg, int part = 1) =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stageSeg}_{part}_20261122171516_20261123110911.csv";

    private string WriteCsv(string name, params string[] lines)
    {
        var dir = Path.Combine(_tempDir, "data");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        return path;
    }

    private (CompositionRoot Composition, ProjectWorkspace Workspace, MainWindowSession Session, StubClipboard Clipboard, StubWizardDialogs Dialogs, FtImportWizardViewModel ViewModel) CreateSessionAndVm(
        params ImportProfile[] profiles)
    {
        var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "projects"));
        var workspace = composition.CreateProjectWorkspace();
        var clipboard = new StubClipboard();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
        lifecycle.StartAsync().GetAwaiter().GetResult();

        var session = lifecycle.CurrentSession!;
        var dialogs = new StubWizardDialogs();
        var vm = new FtImportWizardViewModel(
            new StubProfileStore(profiles),
            dialogs,
            session,
            []);
        vm.InitializeAsync(Token).GetAwaiter().GetResult();
        return (composition, workspace, session, clipboard, dialogs, vm);
    }

    private static void WaitForDiscovery(FtImportWizardViewModel vm) =>
        vm.CurrentDiscoveryTask.GetAwaiter().GetResult();

    // --- ViewModel & State Management Tests ---

    [Fact]
    public async Task Step1_DefaultDisabledMode_AndCsvAndTsvAndClearAndInvalidReplacement()
    {
        var profile = CreateProfile();
        var f1 = WriteCsv(NameOf("LOT1", "F1"), "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002", "U1,01,0,1.1,2.2");
        var (_, workspace, _, _, dialogs, vm) = CreateSessionAndVm(profile);
        using var _ = workspace;
        using var __ = vm;

        // Default Disabled
        Assert.Equal(ExternalHeaderMappingMode.Disabled, vm.ExternalHeaderMode);
        Assert.False(vm.IsExternalHeaderEnabled);
        Assert.False(vm.CanEditExternalHeaderControls);
        Assert.False(vm.IsExternalHeaderPreviewExpanded);

        await vm.AddFilesFromPathsAsync([f1]);
        WaitForDiscovery(vm);
        Assert.True(vm.CanGoNext);

        // Enable Replace without spec -> blocks Next
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        Assert.True(vm.CanEditExternalHeaderControls);
        Assert.False(vm.CanGoNext);

        // Load valid CSV
        var mapCsv = WriteCsv("header_map.csv", "Dark Current,Leakage", "PARM001,PARM002");
        dialogs.CsvToReturn = mapCsv;
        await vm.LoadExternalHeaderCsvCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.ExternalHeaderLoadedCount);
        Assert.Equal("header_map.csv", vm.ExternalHeaderSourceLabel);
        Assert.Null(vm.ExternalHeaderError);
        Assert.True(vm.CanGoNext);

        // Failed replacement (malformed CSV) must NOT silently keep older mapping!
        var badCsv = WriteCsv("bad_map.csv", "\"unterminated,b", "PARM001,PARM002");
        dialogs.CsvToReturn = badCsv;
        await vm.LoadExternalHeaderCsvCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.ExternalHeaderLoadedCount);
        Assert.NotNull(vm.ExternalHeaderError);
        Assert.False(vm.CanGoNext);

        // Direct TSV clipboard paste (preserves trailing/internal empty fields)
        dialogs.ClipboardToReturn = "DC_Tsv\t\t\r\nPARM001\tPARM002\t\r\n";
        await vm.PasteExternalHeaderCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.ExternalHeaderLoadedCount);
        Assert.Equal("Clipboard (TSV)", vm.ExternalHeaderSourceLabel);
        Assert.Null(vm.ExternalHeaderError);
        Assert.True(vm.CanGoNext);

        // Empty clipboard clears prior mapping and blocks Next
        dialogs.ClipboardToReturn = "   ";
        await vm.PasteExternalHeaderCommand.ExecuteAsync(null);
        Assert.Equal(0, vm.ExternalHeaderLoadedCount);
        Assert.NotNull(vm.ExternalHeaderError);
        Assert.False(vm.CanGoNext);

        // Oversized input rejected
        await vm.ApplyExternalHeaderTsvAsync(new string('A', ExternalHeaderTableParser.DefaultMaxInputChars + 1));
        Assert.NotNull(vm.ExternalHeaderError);
        Assert.False(vm.CanGoNext);

        // Clear removes error/content; switching back to Disabled allows Next
        vm.ClearExternalHeaderCommand.Execute(null);
        Assert.False(vm.HasExternalHeaderContent);
        Assert.Null(vm.ExternalHeaderError);
        Assert.False(vm.CanGoNext); // still Replace with no spec

        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Disabled;
        Assert.True(vm.CanGoNext);
    }

    [Fact]
    public async Task Step2_ModeSwitchAndSelectionAndConflictsAndWarnings_DoNotRescanDatalogs()
    {
        var profile = CreateProfile();
        var f1 = WriteCsv(NameOf("LOT1", "F1"), "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM003", "U1,01,0,1.1,2.2,3.3");
        var (_, workspace, _, _, dialogs, vm) = CreateSessionAndVm(profile);
        using var _ = workspace;
        using var __ = vm;

        await vm.AddFilesFromPathsAsync([f1]);
        WaitForDiscovery(vm);

        // Load mapping with extra entry PARM999 + conflict-capable mapping
        dialogs.ClipboardToReturn = "Dark Current\t\tExtraVal\nPARM001\tPARM002\tPARM999\n";
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        await vm.PasteExternalHeaderCommand.ExecuteAsync(null);

        // Go to Step 2 (triggers initial scan)
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(FtImportWizardStep.TestItems, vm.CurrentStep);

        // Delete datalog file on disk now: if mode switching or selection triggered a rescan, it would fail!
        File.Delete(f1);

        vm.SelectAllItemsCommand.Execute(null);
        Assert.Equal(3, vm.ExternalHeaderPreviewItems.Count);
        Assert.Equal(ExternalHeaderPreviewStatus.Mapped, vm.ExternalHeaderPreviewItems[0].Status);
        Assert.Equal("Dark Current", vm.ExternalHeaderPreviewItems[0].FinalHeader);
        Assert.Equal(ExternalHeaderPreviewStatus.PreservedEmptyNewHeader, vm.ExternalHeaderPreviewItems[1].Status);
        Assert.Equal(ExternalHeaderPreviewStatus.Unmapped, vm.ExternalHeaderPreviewItems[2].Status);

        // Unused warning does NOT block Next!
        Assert.Contains(vm.Step2Diagnostics, d => d.Code == FtImportDiagnosticCode.ExternalHeaderUnused);
        Assert.True(vm.CanGoNext);

        // Switch Replace -> Combine without rescanning
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Combine;
        Assert.Equal("PARM001_Dark Current", vm.ExternalHeaderPreviewItems[0].FinalHeader);
        Assert.True(vm.CanGoNext);

        // Apply duplicate final name conflict -> blocks Next and flags Conflict rows
        await vm.ApplyExternalHeaderTsvAsync("Same\tSame\nPARM001\tPARM002\n");
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        Assert.False(vm.CanGoNext);
        Assert.Equal(2, vm.ExternalHeaderPreviewItems.Count(r => r.Status == ExternalHeaderPreviewStatus.Conflict));

        // Apply reserved-name conflict -> blocks Next
        await vm.ApplyExternalHeaderTsvAsync("Bin\nPARM001\n");
        Assert.False(vm.CanGoNext);
        Assert.Contains(vm.ExternalHeaderPreviewItems, r => r.Status == ExternalHeaderPreviewStatus.Conflict);

        // Changing profile invalidates downstream
        var profile2 = CreateProfile();
        vm.Profiles.Add(profile2);
        vm.SelectedProfile = profile2;
        Assert.Empty(vm.ExternalHeaderPreviewItems);
    }

    [Fact]
    public async Task Uat03_Through_Uat07_DisplayNamesSearchSelectionAndConflictRecovery()
    {
        var profile = CreateProfile();
        var f1 = WriteCsv(NameOf("LOT1", "F1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,NO.,MARK,Reg300,Reg352,PARM_A,PARM_B",
            "U1,01,0,1,0,1.1,2.2,3.3,4.4");
        var (_, workspace, _, _, _, vm) = CreateSessionAndVm(profile);
        using var _ = workspace;
        using var __ = vm;

        await vm.AddFilesFromPathsAsync([f1]);
        WaitForDiscovery(vm);

        // Complete external header with BIN/SITE/MARK/NO., Reg352->lot_ID, Reg300->Dark Current, and duplicate display name (PARM_A/PARM_B -> SameDisp)
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        await vm.ApplyExternalHeaderTsvAsync(
            "Idx\tBinCol\tSiteCol\tMarkCol\tDark Current\tlot_ID\tSameDisp\tSameDisp\n" +
            "NO.\tBIN\tSITE\tMARK\tReg300\tReg352\tPARM_A\tPARM_B\n");
        Assert.True(vm.CanGoNext);

        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(FtImportWizardStep.TestItems, vm.CurrentStep);

        // UAT-03: NO. & MARK preserved; UAT-07: Available list displays resolved final names & permits duplicate display names before selection
        Assert.Equal(
            ["NO.", "MARK", "Dark Current", "lot_ID", "SameDisp", "SameDisp"],
            vm.FilteredAvailableDisplayItems.Select(d => d.FinalHeader).ToArray());

        // Tooltip shows Original, External, Final
        var reg300Disp = vm.FilteredAvailableDisplayItems.Single(d => d.OriginalHeader == "Reg300");
        Assert.Contains("Original: Reg300", reg300Disp.TooltipText);
        Assert.Contains("External: Dark Current", reg300Disp.TooltipText);
        Assert.Contains("Final: Dark Current", reg300Disp.TooltipText);

        // Search by Original, External, and Final names
        vm.AvailableSearchText = "Reg300";
        Assert.Single(vm.FilteredAvailableDisplayItems);
        Assert.Equal("Dark Current", vm.FilteredAvailableDisplayItems[0].FinalHeader);

        vm.AvailableSearchText = "Dark Current";
        Assert.Single(vm.FilteredAvailableDisplayItems);
        Assert.Equal("Reg300", vm.FilteredAvailableDisplayItems[0].OriginalHeader);

        // Switch to Combine -> search by Final name "Reg300_Dark Current"
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Combine;
        vm.AvailableSearchText = "Reg300_Dark";
        Assert.Single(vm.FilteredAvailableDisplayItems);
        Assert.Equal("Reg300_Dark Current", vm.FilteredAvailableDisplayItems[0].FinalHeader);

        // Switch back to Replace, clear search, and select Reg300 + NO. + MARK + PARM_A (leaving Reg352 & PARM_B unselected)
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        vm.AvailableSearchText = string.Empty;
        vm.SelectedAvailableHighlights.Add("NO.");
        vm.SelectedAvailableHighlights.Add("MARK");
        vm.SelectedAvailableHighlights.Add("Reg300");
        vm.SelectedAvailableHighlights.Add("PARM_A");
        vm.AddSelectedItemsCommand.Execute(null);

        // UAT-04: Unselected Reg352->lot_ID and PARM_B->SameDisp do NOT block import!
        Assert.True(vm.CanGoNext);
        Assert.Equal(
            ["NO.", "MARK", "Dark Current", "SameDisp"],
            vm.FilteredSelectedDisplayItems.Select(d => d.FinalHeader).ToArray());

        // Search in Selected list by Original name
        vm.SelectedSearchText = "Reg300";
        Assert.Single(vm.FilteredSelectedDisplayItems);
        Assert.Equal("Dark Current", vm.FilteredSelectedDisplayItems[0].FinalHeader);
        vm.SelectedSearchText = string.Empty;

        // Switching mode preserves selections and original union ordering
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Combine;
        Assert.Equal(
            ["NO.", "MARK", "Reg300_Dark Current", "PARM_A_SameDisp"],
            vm.FilteredSelectedDisplayItems.Select(d => d.FinalHeader).ToArray());
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;

        // Selecting Reg352 in Replace mode immediately triggers blocking conflict & consistent summary (UAT-06)
        vm.SelectedAvailableHighlights.Add("Reg352");
        vm.AddSelectedItemsCommand.Execute(null);
        Assert.False(vm.CanGoNext);
        Assert.Contains("Conflicts: 1", vm.ExternalHeaderPreviewSummaryText);

        // Removing Reg352 clears blocking error and restores navigation
        vm.SelectedChosenHighlights.Add("Reg352");
        vm.RemoveSelectedItemsCommand.Execute(null);
        Assert.True(vm.CanGoNext);
        Assert.Contains("Conflicts: 0", vm.ExternalHeaderPreviewSummaryText);

        // Selecting PARM_B (same displayed name "SameDisp" as PARM_A) triggers duplicate final-name conflict
        vm.SelectedAvailableHighlights.Add("PARM_B");
        vm.AddSelectedItemsCommand.Execute(null);
        Assert.False(vm.CanGoNext);
        Assert.Contains("Conflicts: 2", vm.ExternalHeaderPreviewSummaryText);

        // Removing only PARM_B by original identity leaves PARM_A intact and restores navigation
        vm.SelectedChosenHighlights.Add("PARM_B");
        vm.RemoveSelectedItemsCommand.Execute(null);
        Assert.True(vm.CanGoNext);
        Assert.Equal(["NO.", "MARK", "Reg300", "PARM_A"], vm.FilteredSelectedHeaders);
    }

    // --- End-to-End Cases A-H (including DuckDB Worksheet, Query, Graph/Export usability) ---

    [Fact]
    public async Task EndToEnd_WizardCases_A_Through_H_ProduceExactWorksheetsAndUsableData()
    {
        var profile = CreateProfile(compositeFields:
        [
            new CompositeFieldRule(
                new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "COMP" },
                "|",
                ["COMP_A", "COMP_B"])
        ]);

        var f1 = WriteCsv(NameOf("LOT1", "F1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM003,COMP",
            "U1,01,0,1.5,2.5,3.5,4.5|5.5",
            "U2,09,1,9.0,9.0,9.0,9.0|9.0"); // Bin 09 (not in GoodBins/NonRetestFailBins) filtered out because F1R1 exists
        var f2 = WriteCsv(NameOf("LOT1", "F1R1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM003,COMP",
            "U2,01,1,6.5,7.5,8.5,9.5|10.5");
        var f3 = WriteCsv(NameOf("LOT2", "F1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM003,COMP",
            "U3,01,0,11.5,13.5,14.5|15.5"); // PARM002 absent -> zero-fill 0.0

        var (_, workspace, session, clipboard, _, vm) = CreateSessionAndVm(profile);
        using var _ = workspace;
        using var __ = vm;

        // Case B + D + E + F + G: Replace mode with composite header, empty new header, unmapped, multi-lot zero-fill, original+retest
        await vm.AddFilesFromPathsAsync([f1, f2, f3]);
        WaitForDiscovery(vm);
        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        await vm.ApplyExternalHeaderTsvAsync("Dark Current\t\tCompRenamed\nPARM001\tPARM002\tCOMP_A\n");
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.WorksheetName = "E2E_Replace";
        await vm.StartImportCommand.ExecuteAsync(null);

        Assert.NotNull(vm.CommittedResult);
        Assert.True(vm.CommittedResult!.IsSuccess);
        Assert.Equal(
            ["Lot_ID", "Bin", "Site", "Test_Role", "Dark Current", "PARM002", "PARM003", "CompRenamed", "COMP_B"],
            vm.CommittedResult.Columns.Select(c => c.Name).ToArray());

        // Verify numeric data via MainWindowSession & TSV Export usability
        var wsId = vm.CommittedResult.Worksheet!.Id;
        var pageMeta = await session.LoadWorksheetPageMetadataAsync(wsId, 0, Token);
        Assert.Equal(3, pageMeta.TotalRowCount);
        var colIds = vm.CommittedResult.Columns.Select(c => c.Id).ToArray();
        var window = await session.LoadWorksheetColumnWindowAsync(wsId, 0, colIds, Token);
        var parm2 = Assert.IsType<NumericRawDataColumn>(window.Columns[5].Values);
        Assert.Equal(0.0, parm2.Values[2]); // Lot2 missing PARM002 zero-filled

        await session.CopyColumnsToClipboardAsync(wsId, colIds, Token);
        Assert.NotNull(clipboard.Text);
        Assert.Contains("Dark Current\tPARM002\tPARM003\tCompRenamed\tCOMP_B", clipboard.Text);

        // Case C: Combine mode E2E
        var (_, wsCombine, _, _, _, vmCombine) = CreateSessionAndVm(profile);
        using var _c1 = wsCombine;
        using var _c2 = vmCombine;
        await vmCombine.AddFilesFromPathsAsync([f1]);
        WaitForDiscovery(vmCombine);
        vmCombine.ExternalHeaderMode = ExternalHeaderMappingMode.Combine;
        await vmCombine.ApplyExternalHeaderTsvAsync("Dark Current\nPARM001\n");
        await vmCombine.NextCommand.ExecuteAsync(null);
        vmCombine.SelectAllItemsCommand.Execute(null);
        await vmCombine.NextCommand.ExecuteAsync(null);
        vmCombine.WorksheetName = "E2E_Combine";
        await vmCombine.StartImportCommand.ExecuteAsync(null);
        Assert.True(vmCombine.CommittedResult!.IsSuccess);
        Assert.Equal("PARM001_Dark Current", vmCombine.CommittedResult.Columns[4].Name);
    }

    // --- Explicit UI + Light/Dark Screenshot Capture ---

    [Fact(Explicit = true)]
    public void UiWorkflow_CapturesLightAndDarkScreenshots_AllRequiredStates()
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
                var outDir = @"C:\Users\Y X\.gemini\antigravity\brain\f6cf2311-535e-478e-b4a7-2b9711a5ba8f";

                var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "projects"));
                using var workspace = composition.CreateProjectWorkspace();
                var clipboard = new StubClipboard();
                var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
                RunAndPump(lifecycle.StartAsync());

                var profile = CreateProfile();
                var f1 = WriteCsv(NameOf("LOT001", "F1"),
                    "UNIT_ID,SOFT_BIN,SITE_NUM,Reg300,Reg352,ALS_DARK,VTH_CORE",
                    "1,01,0,1.2,0.8,0.5,0.75");

                var vm = new FtImportWizardViewModel(
                    new StubProfileStore(profile),
                    new StubWizardDialogs(),
                    lifecycle.CurrentSession!,
                    []);

                var win = new FtImportWizardWindow(vm)
                {
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Position = new PixelPoint(-20000, -20000)
                };
                win.Show();
                PumpDispatcher(120);

                RunAndPump(vm.AddFilesFromPathsAsync([f1]));
                RunAndPump(vm.CurrentDiscoveryTask);
                PumpDispatcher(60);

                void SaveThemes(string baseName)
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    PumpDispatcher(60);
                    CaptureWindow(win, Path.Combine(outDir, $"{baseName}_light.png"));

                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    PumpDispatcher(60);
                    CaptureWindow(win, Path.Combine(outDir, $"{baseName}_dark.png"));
                }

                // Navigate to Step 2 with Replace mapping (including Reg352 -> lot_ID unselected)
                vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
                RunAndPump(vm.ApplyExternalHeaderTsvAsync("Dark Current\tlot_ID\tDark Ambient\nReg300\tReg352\tALS_DARK\n"));
                RunAndPump(vm.NextCommand.ExecuteAsync(null));
                PumpDispatcher(60);

                // 1. Replace-mode item names
                SaveThemes("ft_e02d_replace");

                // 2. Combine-mode item names
                vm.ExternalHeaderMode = ExternalHeaderMappingMode.Combine;
                PumpDispatcher(40);
                SaveThemes("ft_e02d_combine");

                // 3. Search by original identity ("Reg300")
                vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
                vm.AvailableSearchText = "Reg300";
                PumpDispatcher(40);
                SaveThemes("ft_e02d_search_orig");
                vm.AvailableSearchText = string.Empty;

                // 4. Selected items with resolved names (Reg300 + ALS_DARK selected; Reg352 unselected -> valid!)
                vm.SelectedAvailableHighlights.Add("Reg300");
                vm.SelectedAvailableHighlights.Add("ALS_DARK");
                vm.AddSelectedItemsCommand.Execute(null);
                PumpDispatcher(40);
                Assert.True(vm.CanGoNext);
                SaveThemes("ft_e02d_selected");

                // 5. Genuine selected-output conflict (select Reg352 -> lot_ID)
                vm.SelectedAvailableHighlights.Add("Reg352");
                vm.AddSelectedItemsCommand.Execute(null);
                vm.IsExternalHeaderPreviewExpanded = true;
                PumpDispatcher(40);
                Assert.False(vm.CanGoNext);
                SaveThemes("ft_e02d_conflict");

                // 6. Conflict cleared after deselection
                vm.SelectedChosenHighlights.Add("Reg352");
                vm.RemoveSelectedItemsCommand.Execute(null);
                PumpDispatcher(40);
                Assert.True(vm.CanGoNext);
                SaveThemes("ft_e02d_cleared");

                win.Close();
                vm.Dispose();
                app.RequestedThemeVariant = originalTheme;
                PumpDispatcher(40);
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
            throw new Exception($"FT-E02B-2 UI screenshot test failed: {failure}", failure);
        }
    }

    // --- Explicit Wide-Preview UI Performance Probe ---

    [Fact(Explicit = true)]
    public async Task Benchmark_WizardWidePreview_500_1000_5000()
    {
        var profile = CreateProfile();
        foreach (var count in new[] { 500, 1000, 5000 })
        {
            var origHeaders = Enumerable.Range(0, count).Select(i => $"PARM_{i:D4}").ToArray();
            var newHeaders = Enumerable.Range(0, count).Select(i => $"Ext_{i:D4}").ToArray();
            var datalog = WriteCsv(NameOf("LOT1", $"F{count}"),
                "UNIT_ID,SOFT_BIN,SITE_NUM," + string.Join(",", origHeaders),
                "U1,01,0," + string.Join(",", Enumerable.Repeat("1.0", count)));
            var tsv = string.Join("\t", newHeaders) + "\n" + string.Join("\t", origHeaders) + "\n";

            var (_, workspace, _, _, _, vm) = CreateSessionAndVm(profile);
            using var _ = workspace;
            using var __ = vm;

            await vm.AddFilesFromPathsAsync([datalog]);
            await vm.CurrentDiscoveryTask;
            await vm.NextCommand.ExecuteAsync(null);

            // Warm-up
            vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
            await vm.ApplyExternalHeaderTsvAsync(tsv);
            vm.SelectAllItemsCommand.Execute(null);
            vm.AvailableSearchText = "Ext_0250";
            vm.AvailableSearchText = string.Empty;
            vm.ClearAllItemsCommand.Execute(null);

            const int reps = 3;
            var initMs = new double[reps];
            var searchMs = new double[reps];
            var addRemoveMs = new double[reps];
            var selectAllMs = new double[reps];
            var modeSwitchMs = new double[reps];

            var allocBefore = GC.GetTotalAllocatedBytes(precise: false);
            for (var r = 0; r < reps; r++)
            {
                var sw = Stopwatch.StartNew();
                await vm.ApplyExternalHeaderTsvAsync(tsv);
                sw.Stop();
                initMs[r] = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                vm.AvailableSearchText = "Ext_0250";
                vm.AvailableSearchText = string.Empty;
                sw.Stop();
                searchMs[r] = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                vm.SelectedAvailableHighlights.Add("PARM_0000");
                vm.AddSelectedItemsCommand.Execute(null);
                vm.SelectedChosenHighlights.Add("PARM_0000");
                vm.RemoveSelectedItemsCommand.Execute(null);
                sw.Stop();
                addRemoveMs[r] = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                vm.SelectAllItemsCommand.Execute(null);
                sw.Stop();
                selectAllMs[r] = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                vm.ExternalHeaderMode = r % 2 == 0 ? ExternalHeaderMappingMode.Combine : ExternalHeaderMappingMode.Replace;
                sw.Stop();
                modeSwitchMs[r] = sw.Elapsed.TotalMilliseconds;

                vm.ClearAllItemsCommand.Execute(null);
            }
            var allocAfter = GC.GetTotalAllocatedBytes(precise: false);

            static double Med(double[] arr) => arr.OrderBy(x => x).ElementAt(arr.Length / 2);
            Console.WriteLine(
                $"Count={count} (median of {reps}): InitDisplay={Med(initMs):F2}ms, Search={Med(searchMs):F2}ms, " +
                $"Add+Remove={Med(addRemoveMs):F2}ms, SelectAll+Preview={Med(selectAllMs):F2}ms, " +
                $"ModeSwitch={Med(modeSwitchMs):F2}ms, TotalAlloc({reps}x)={(allocAfter - allocBefore) / 1024.0:F1}KB");
        }
    }

    private static void RunAndPump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for async UI task.");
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
}
