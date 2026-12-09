using System.Text;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;

namespace YAT.App.Tests;

public sealed class FtCaseInsensitiveImportWorkflowTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "YAT_FtCaseWorkflowTests_" + Guid.NewGuid().ToString("N"));

    public FtCaseInsensitiveImportWorkflowTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WizardAndImport_MixedCaseLotsAndStages_AlignRetentionAndVerification()
    {
        var dataDir = Path.Combine(_tempDir, "data");
        Directory.CreateDirectory(dataDir);

        // Original sorts first ("01_lotA_ft1_1.csv" -> canonical LotId="lotA", Stage="ft1").
        // Retest ("02_LOTA_rt_r1.csv") has uppercase LOTA and lowercase rt (mapped RT->FT1).
        var fOrig = Path.Combine(dataDir, "01_lotA_ft1_1.csv");
        var fRetest = Path.Combine(dataDir, "02_LOTA_rt_r1.csv");
        await File.WriteAllTextAsync(fOrig, "BIN,SITE,Vth_V\n1,1,0.45\n5,2,0.72\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fRetest, "BIN,SITE,Vth_V\n1,2,0.46\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "MixedCaseWorkflowProfile",
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 3 },
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 3, Marker = "R" }
                },
                RetestStageMappings =
                [
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT1" }
                ]
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                CompositeFields = [],
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE" },
                IgnoredColumns = []
            },
            BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = [] },
            MissingValueRules = new MissingValueRuleSet { Markers = [""], Policy = MissingValuePolicy.UseMissing }
        };

        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var ps = await workspace.CreateTemporaryProjectAsync(TestContext.Current.CancellationToken);
        var projId = ps.ProjectId!.Value;

        var discoverySvc = new FtFileDiscoveryService();
        // 1. Option ON (default): both files group under LotId="lotA" and Stage="ft1"; Fail row in Original filtered out
        var discOn = discoverySvc.DiscoverFiles(profile, [fOrig, fRetest], TestContext.Current.CancellationToken, ignoreFilenameCase: true);
        Assert.Single(discOn.LotGroups);
        Assert.Equal("lotA", discOn.LotGroups[0].LotId);

        var selOn = new FtImportSelectionModel(discOn);
        var planOn = selOn.BuildImportPlan();
        Assert.True(planOn.IsValid);

        var prepSvc = new FtSchemaPreparationService();
        var scanOn = prepSvc.ScanUnionSchema(planOn.Plan!, TestContext.Current.CancellationToken);
        var prepOn = prepSvc.PrepareImportPlan(scanOn.UnionSchema!, ["Vth_V"], TestContext.Current.CancellationToken);
        Assert.True(prepOn.IsValid);

        var importSvc = new FtStreamingImportService();
        var resOn = await importSvc.ImportAsync(
            ps.AtomicWorksheetCreator!,
            projId,
            "MixedCase_ON",
            prepOn.Plan!,
            cancellationToken: TestContext.Current.CancellationToken,
            verifyImportedData: true);

        Assert.True(resOn.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, resOn.VerificationResult?.Status);
        Assert.Equal(3, resOn.TotalProcessedRowCount);
        Assert.Equal(2, resOn.TotalRetainedRowCount);
        Assert.Equal(1, resOn.TotalFilteredRowCount);

        // 2. Option OFF: 02_LOTA_rt_r1.csv has lowercase r1 (no "R" marker), so it is classified as Original under lot LOTA / stage rt
        var discOff = discoverySvc.DiscoverFiles(profile, [fOrig, fRetest], TestContext.Current.CancellationToken, ignoreFilenameCase: false);
        Assert.Equal(2, discOff.LotGroups.Count);

        var selOff = new FtImportSelectionModel(discOff);
        selOff.SelectOnlyStage("ft1");
        var planOff = selOff.BuildImportPlan();
        var scanOff = prepSvc.ScanUnionSchema(planOff.Plan!, TestContext.Current.CancellationToken);
        var prepOff = prepSvc.PrepareImportPlan(scanOff.UnionSchema!, ["Vth_V"], TestContext.Current.CancellationToken);
        var resOff = await importSvc.ImportAsync(
            ps.AtomicWorksheetCreator!,
            projId,
            "MixedCase_OFF",
            prepOff.Plan!,
            cancellationToken: TestContext.Current.CancellationToken,
            verifyImportedData: true);

        Assert.True(resOff.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, resOff.VerificationResult?.Status);
        Assert.Equal(2, resOff.TotalProcessedRowCount);
        Assert.Equal(2, resOff.TotalRetainedRowCount);
        Assert.Equal(0, resOff.TotalFilteredRowCount);
    }

    [Fact]
    public async Task WizardViewModel_IgnoreFilenameCase_DefaultsOnAndRescansOnToggle()
    {
        var dataDir = Path.Combine(_tempDir, "vm_data");
        Directory.CreateDirectory(dataDir);
        var f1 = Path.Combine(dataDir, "lot1_ft1.csv");
        await File.WriteAllTextAsync(f1, "BIN,Vth_V\n1,0.5\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "VmCaseProfile",
            SchemaVersion = 3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "orig",
                        Name = "Orig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                CompositeFields = [],
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
                IgnoredColumns = []
            },
            BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = [] },
            MissingValueRules = new MissingValueRuleSet { Markers = [""], Policy = MissingValuePolicy.UseMissing }
        };

        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "vm_comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new RecordingClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(clip, [f1]),
            lifecycle.CurrentSession!,
            []);

        await vm.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.True(vm.IgnoreFilenameCase);

        await vm.AddFilesCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.IdentifiedFileCount == 1);
        Assert.Equal(1, vm.IdentifiedFileCount);
        Assert.Equal(0, vm.UnidentifiedFileCount);

        // Toggle OFF -> invalidates & rescans -> per-rule IgnoreCase=false rejects "lot1_ft1.csv"
        vm.IgnoreFilenameCase = false;
        await WaitUntilAsync(() => !vm.IsBusy && vm.UnidentifiedFileCount == 1);
        Assert.Equal(0, vm.IdentifiedFileCount);
        Assert.Equal(1, vm.UnidentifiedFileCount);

        // Toggle back ON -> invalidates stale unidentified state & rescans -> "lot1_ft1.csv" is identified again
        vm.IgnoreFilenameCase = true;
        await WaitUntilAsync(() => !vm.IsBusy && vm.IdentifiedFileCount == 1);
        Assert.Equal(1, vm.IdentifiedFileCount);
        Assert.Equal(0, vm.UnidentifiedFileCount);
    }

    [Fact]
    public async Task WizardAndImport_MixedCaseOrigR1R2_ExactRetainedRowsCanonicalLotIdAndCollisionRejection()
    {
        var dataDir = Path.Combine(_tempDir, "orig_r1_r2");
        Directory.CreateDirectory(dataDir);

        // Deterministic filename order puts 01_lotZ_ft1_1.csv first -> canonical LotId="lotZ", Stage="ft1".
        var fOrig = Path.Combine(dataDir, "01_lotZ_ft1_1.csv");
        var fR1 = Path.Combine(dataDir, "02_LOTz_rt_r1.csv");
        var fR2 = Path.Combine(dataDir, "03_LotZ_Ft1_R2.csv");
        var fCollide = Path.Combine(dataDir, "04_LOTZ_FT1_R2.csv");

        await File.WriteAllTextAsync(fOrig, "BIN,SITE,Vth_V\n1,1,0.41\n2,2,0.42\n5,1,0.91\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fR1, "BIN,SITE,Vth_V\n1,2,0.43\n5,1,0.92\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fR2, "BIN,SITE,Vth_V\n1,1,0.44\n5,2,0.93\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fCollide, "BIN,SITE,Vth_V\n1,1,0.45\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "MixedCaseOrigR1R2",
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 3 },
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 3, Marker = "R" }
                },
                RetestStageMappings =
                [
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT1" }
                ]
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                CompositeFields = [],
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE" },
                IgnoredColumns = []
            },
            BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = ["2"] },
            MissingValueRules = new MissingValueRuleSet { Markers = [""], Policy = MissingValuePolicy.UseMissing }
        };

        var discoverySvc = new FtFileDiscoveryService();

        // 1. Collision rejection: 04_LOTZ_FT1_R2.csv collides with 03_LotZ_Ft1_R2.csv under IgnoreFilenameCase=true
        var collisionDisc = discoverySvc.DiscoverFiles(profile, [fR2, fCollide, fR1, fOrig], TestContext.Current.CancellationToken, ignoreFilenameCase: true);
        Assert.Single(collisionDisc.Collisions);
        Assert.Contains(collisionDisc.Files, f => f.FileName == "03_LotZ_Ft1_R2.csv" && f.HasLogicalCollision);
        Assert.Contains(collisionDisc.Files, f => f.FileName == "04_LOTZ_FT1_R2.csv" && f.HasLogicalCollision);
        var collisionPlan = new FtImportSelectionModel(collisionDisc).BuildImportPlan();
        Assert.False(collisionPlan.IsValid);

        // 2. Valid mixed-case Orig + R1 + R2 import via MainWindowSession + DuckDB readback
        var disc = discoverySvc.DiscoverFiles(profile, [fR2, fR1, fOrig], TestContext.Current.CancellationToken, ignoreFilenameCase: true);
        Assert.Empty(disc.Collisions);
        Assert.Single(disc.LotGroups);
        Assert.Equal("lotZ", disc.LotGroups[0].LotId);
        Assert.Single(disc.LotGroups[0].Stages);
        Assert.Equal("ft1", disc.LotGroups[0].Stages[0].TestStage);

        var planRes = new FtImportSelectionModel(disc).BuildImportPlan();
        Assert.True(planRes.IsValid);

        var prepSvc = new FtSchemaPreparationService();
        var scan = prepSvc.ScanUnionSchema(planRes.Plan!, TestContext.Current.CancellationToken);
        var prep = prepSvc.PrepareImportPlan(scan.UnionSchema!, ["Vth_V"], TestContext.Current.CancellationToken);
        Assert.True(prep.IsValid);

        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "r1r2_comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new RecordingClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        var session = lifecycle.CurrentSession!;

        var importRes = await session.ImportFtDatalogAsync(
            "MixedCase_Orig_R1_R2",
            prep.Plan!,
            cancellationToken: TestContext.Current.CancellationToken,
            verifyImportedData: true);

        Assert.True(importRes.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, importRes.VerificationResult?.Status);
        Assert.Equal(7, importRes.TotalProcessedRowCount);
        Assert.Equal(5, importRes.TotalRetainedRowCount);
        Assert.Equal(2, importRes.TotalFilteredRowCount);

        // Read back actual DuckDB worksheet rows and compare against independently authored expected rows
        var page = await session.LoadWorksheetPageMetadataAsync(importRes.Worksheet!.Id, 0, TestContext.Current.CancellationToken);
        Assert.Equal(5, page.TotalRowCount);
        var window = await session.LoadWorksheetColumnWindowAsync(
            importRes.Worksheet.Id,
            0,
            page.Columns,
            page.TotalRowCount,
            TestContext.Current.CancellationToken);

        int ColIdx(string name) => page.Columns.Select((c, i) => (c.Name, i)).First(x => x.Name == name).i;
        var iLot = ColIdx("Lot_ID");
        var iBin = ColIdx("Bin");
        var iSite = ColIdx("Site");
        var iRole = ColIdx("Test_Role");
        var iVth = ColIdx("Vth_V");

        var lotCol = ((StringRawDataColumn)window.Columns[iLot].Values).Values;
        var binCol = ((StringRawDataColumn)window.Columns[iBin].Values).Values;
        var siteCol = ((StringRawDataColumn)window.Columns[iSite].Values).Values;
        var roleCol = ((StringRawDataColumn)window.Columns[iRole].Values).Values;
        var vthCol = ((NumericRawDataColumn)window.Columns[iVth].Values).Values;

        var actualRows = Enumerable.Range(0, page.RowCount)
            .Select(r => (
                Lot: lotCol[r]!,
                Bin: binCol[r]!,
                Site: siteCol[r]!,
                Role: roleCol[r]!,
                Vth: vthCol[r]!.Value))
            .ToArray();

        var expectedRows = new (string Lot, string Bin, string Site, string Role, double Vth)[]
        {
            ("lotZ", "1", "1", "Original", 0.41),
            ("lotZ", "2", "2", "Original", 0.42),
            ("lotZ", "1", "2", "Retest", 0.43),
            ("lotZ", "1", "1", "Retest", 0.44),
            ("lotZ", "5", "2", "Retest", 0.93)
        };

        Assert.Equal(expectedRows.Length, actualRows.Length);
        for (var i = 0; i < expectedRows.Length; i++)
        {
            Assert.Equal(expectedRows[i].Lot, actualRows[i].Lot);
            Assert.Equal(expectedRows[i].Bin, actualRows[i].Bin);
            Assert.Equal(expectedRows[i].Site, actualRows[i].Site);
            Assert.Equal(expectedRows[i].Role, actualRows[i].Role);
            Assert.Equal(expectedRows[i].Vth, actualRows[i].Vth, 6);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
    {
        var start = Environment.TickCount64;
        while (!predicate())
        {
            if (Environment.TickCount64 - start > timeoutMs)
            {
                throw new TimeoutException("Timed out waiting for condition.");
            }

            await Task.Delay(25);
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

    private sealed class StubWizardDialogs(RecordingClipboard clipboard, IReadOnlyList<string> files) : IFtImportWizardDialogs
    {
        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) => Task.FromResult(files);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => clipboard.ReadTextAsync();
        public Task WriteClipboardTextAsync(string text) => clipboard.WriteTextAsync(text);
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
}
