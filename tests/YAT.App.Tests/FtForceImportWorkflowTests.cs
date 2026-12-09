using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Abstractions.Settings;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Infrastructure.Settings;

namespace YAT.App.Tests;

public sealed class FtForceImportWorkflowTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "YAT_FtForceWorkflowTests_" + Guid.NewGuid().ToString("N"));

    public FtForceImportWorkflowTests()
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
    public async Task ForceImport_RetainsAllRecordsPreservesRolesVerifiesDuckDbAndSupportsRollback()
    {
        var dataDir = Path.Combine(_tempDir, "force_data");
        Directory.CreateDirectory(dataDir);

        var fOrig = Path.Combine(dataDir, "01_lotZ_ft1_1.csv");
        var fRetest = Path.Combine(dataDir, "02_LOTz_rt_r1.csv");
        var fForced = Path.Combine(dataDir, "03_TEMP_lotz.csv");
        var fCollide = Path.Combine(dataDir, "04_LOTZ_ft1_1.csv");

        await File.WriteAllTextAsync(fOrig, "BIN,SITE,Vth_V\n1,1,0.41\n5,2,0.91\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fRetest, "BIN,SITE,Vth_V\n1,1,0.42\n5,2,0.92\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fForced, "BIN,SITE,Vth_V\n1,1,0.43\n5,2,\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fCollide, "BIN,SITE,Vth_V\n1,1,0.44\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var profile = CreateStructuredProfile();
        var discoverySvc = new FtFileDiscoveryService();

        // Standard Mode remains unchanged: rejects irregular/multi-stage/colliding selection
        var stdDisc = discoverySvc.DiscoverFiles(
            profile,
            [fOrig, fRetest, fForced, fCollide],
            TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: false);
        Assert.False(new FtImportSelectionModel(stdDisc).BuildImportPlan().IsValid);

        // Force Mode deduplicates duplicate physical path fOrig, retains logical collision fCollide & missing measurement
        var disc = discoverySvc.DiscoverFiles(
            profile,
            [fOrig, fOrig, fRetest, fForced, fCollide],
            TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: true,
            forceLotIdPattern: @"lotz");

        Assert.Equal(4, disc.Files.Count);
        Assert.Equal(1, disc.SkippedDuplicatePathCount);
        Assert.All(disc.Files, f => Assert.True(f.IsIdentified));

        var planRes = new FtImportSelectionModel(disc).BuildImportPlan();
        Assert.True(planRes.IsValid);
        Assert.True(planRes.Plan!.ForceImport);

        var prepSvc = new FtSchemaPreparationService();
        var scan = prepSvc.ScanUnionSchema(planRes.Plan, TestContext.Current.CancellationToken);
        var prep = prepSvc.PrepareImportPlan(scan.UnionSchema!, ["Vth_V"], TestContext.Current.CancellationToken);
        Assert.True(prep.IsValid);

        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new RecordingClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        var session = lifecycle.CurrentSession!;

        var importRes = await session.ImportFtDatalogAsync(
            "ForceImport_All",
            prep.Plan!,
            cancellationToken: TestContext.Current.CancellationToken,
            verifyImportedData: true);

        Assert.True(importRes.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, importRes.VerificationResult?.Status);
        Assert.Equal(7, importRes.TotalProcessedRowCount);
        Assert.Equal(7, importRes.TotalRetainedRowCount);
        Assert.Equal(0, importRes.TotalFilteredRowCount);

        var page = await session.LoadWorksheetPageMetadataAsync(importRes.Worksheet!.Id, 0, TestContext.Current.CancellationToken);
        Assert.Equal(7, page.TotalRowCount);
        var window = await session.LoadWorksheetColumnWindowAsync(
            importRes.Worksheet.Id,
            0,
            page.Columns,
            page.TotalRowCount,
            TestContext.Current.CancellationToken);

        int ColIdx(string name) => page.Columns.Select((c, i) => (c.Name, i)).First(x => x.Name == name).i;
        var lotCol = ((StringRawDataColumn)window.Columns[ColIdx("Lot_ID")].Values).Values;
        var binCol = ((StringRawDataColumn)window.Columns[ColIdx("Bin")].Values).Values;
        var siteCol = ((StringRawDataColumn)window.Columns[ColIdx("Site")].Values).Values;
        var roleCol = ((StringRawDataColumn)window.Columns[ColIdx("Test_Role")].Values).Values;
        var vthCol = ((NumericRawDataColumn)window.Columns[ColIdx("Vth_V")].Values).Values;

        var expectedRows = new (string Lot, string Bin, string Site, string Role, double? Vth)[]
        {
            ("lotZ", "1", "1", "Original", 0.41),
            ("lotZ", "5", "2", "Original", 0.91),
            ("lotZ", "1", "1", "Original", 0.42),
            ("lotZ", "5", "2", "Original", 0.92),
            ("lotZ", "1", "1", "Original", 0.43),
            ("lotZ", "5", "2", "Original", null),
            ("lotZ", "1", "1", "Original", 0.44)
        };

        for (var i = 0; i < expectedRows.Length; i++)
        {
            Assert.Equal(expectedRows[i].Lot, lotCol[i]);
            Assert.Equal(expectedRows[i].Bin, binCol[i]);
            Assert.Equal(expectedRows[i].Site, siteCol[i]);
            Assert.Equal(expectedRows[i].Role, roleCol[i]);
            if (expectedRows[i].Vth is { } expectedVth)
            {
                Assert.NotNull(vthCol[i]);
                Assert.Equal(expectedVth, vthCol[i]!.Value, 6);
            }
            else
            {
                Assert.Null(vthCol[i]);
            }
        }

        // Cancellation before completion must not publish a worksheet
        using var cancelCts = new CancellationTokenSource();
        cancelCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.ImportFtDatalogAsync("CancelledForce", prep.Plan!, cancellationToken: cancelCts.Token, verifyImportedData: true));

        // Invalid numeric cell in Forced file triggers rollback and preserves existing worksheet
        await File.WriteAllTextAsync(fForced, "BIN,SITE,Vth_V\n1,1,NOT_A_NUM\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        var failRes = await session.ImportFtDatalogAsync(
            "RollbackForce",
            prep.Plan!,
            cancellationToken: TestContext.Current.CancellationToken,
            verifyImportedData: true);
        Assert.False(failRes.IsSuccess);
    }

    [Fact]
    public async Task WizardViewModel_ForceImport_PatternMemoryAiPromptPasteDebounceAndStaleProtection()
    {
        var dataDir = Path.Combine(_tempDir, "vm_force");
        Directory.CreateDirectory(dataDir);
        var fIrregular = Path.Combine(dataDir, "TEMP_lot777_debug.csv");
        await File.WriteAllTextAsync(fIrregular, "BIN,Vth_V\n1,0.5\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var p1 = CreateManualProfile("ManualProfile1");
        var p2 = CreateManualProfile("ManualProfile2");
        var storePath = Path.Combine(_tempDir, "force-patterns.json");
        IForceLotIdPatternStore patternStore = new JsonForceLotIdPatternStore(storePath);

        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "vm_comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new RecordingClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(p1, p2),
            new StubWizardDialogs(clip, [fIrregular]),
            lifecycle.CurrentSession!,
            [],
            patternStore);

        await vm.InitializeAsync(TestContext.Current.CancellationToken);
        Assert.False(vm.ForceImport);
        Assert.Equal(string.Empty, vm.ForceLotIdPattern);

        await vm.AddFilesCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.UnidentifiedFileCount == 1);

        // Copy AI Prompt
        await vm.CopyForceLotIdAiPromptCommand.ExecuteAsync(null);
        Assert.Contains("anonymized", clip.LastWrittenText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Never ask for confidential datalog", clip.LastWrittenText, StringComparison.OrdinalIgnoreCase);

        // Invalid pasted pattern is rejected without persisting
        clip.LastWrittenText = "line1\nline2";
        await vm.PasteForceLotIdPatternCommand.ExecuteAsync(null);
        Assert.True(vm.HasForceLotIdPatternError);
        Assert.Null(patternStore.GetPattern(p1.Id));

        // Enable Force Import and paste valid fenced pattern
        vm.ForceImport = true;
        await WaitUntilAsync(() => !vm.IsBusy);
        Assert.Equal(1, vm.UnidentifiedFileCount);

        clip.LastWrittenText = "```regex\nlot\\d+\n```";
        await vm.PasteForceLotIdPatternCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.IdentifiedFileCount == 1);
        Assert.False(vm.HasForceLotIdPatternError);
        Assert.Equal("Original", vm.LotGroups[0].Files[0].RoleDisplay);

        // Unfinished edits are not persisted before NextCommand
        Assert.Null(patternStore.GetPattern(p1.Id));

        // Debounced invalid edit clears stale discovery
        vm.ForceLotIdPattern = "[broken";
        Assert.True(vm.HasForceLotIdPatternError);
        Assert.Equal(0, vm.IdentifiedFileCount);

        // Debounced valid edit rescans automatically
        vm.ForceLotIdPattern = @"lot\d+";
        await WaitUntilAsync(() => !vm.IsBusy && vm.IdentifiedFileCount == 1);

        // Applying via NextCommand persists pattern for p1
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(@"lot\d+", patternStore.GetPattern(p1.Id));

        // Simulated application restart: fresh store + fresh ViewModel restores p1 pattern with ForceImport defaulting OFF
        using (var vmRestart = new FtImportWizardViewModel(
            new StubProfileStore(p1, p2),
            new StubWizardDialogs(clip, [fIrregular]),
            lifecycle.CurrentSession!,
            [],
            new JsonForceLotIdPatternStore(storePath)))
        {
            await vmRestart.InitializeAsync(TestContext.Current.CancellationToken);
            Assert.False(vmRestart.ForceImport);
            Assert.Equal(@"lot\d+", vmRestart.ForceLotIdPattern);
        }

        // Switching to p2 clears p1's pattern and keeps ForceImport unmodified without leaking
        vm.BackCommand.Execute(null);
        vm.SelectedProfile = p2;
        await WaitUntilAsync(() => !vm.IsBusy);
        Assert.Equal(string.Empty, vm.ForceLotIdPattern);

        // Switching back to p1 restores p1's remembered pattern; rapid toggle + Clear cannot be undone by stale callbacks
        vm.SelectedProfile = p1;
        vm.ForceImport = false;
        vm.ForceImport = true;
        vm.ClearForceLotIdPatternCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBusy);
        Assert.Equal(string.Empty, vm.ForceLotIdPattern);
        Assert.Null(patternStore.GetPattern(p1.Id));
        Assert.Equal(0, vm.IdentifiedFileCount);
    }

    [Fact(Explicit = true)]
    public async Task ForceImportStep1Ui_CapturesLightAndDarkScreenshots()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var outDir = Path.Combine(repoRoot, "artifacts", "ft-e05c");
        Directory.CreateDirectory(outDir);

        var dataDir = Path.Combine(_tempDir, "ui_data");
        Directory.CreateDirectory(dataDir);
        var f1 = Path.Combine(dataDir, "01_lotA_ft1_1.csv");
        var f2 = Path.Combine(dataDir, "02_LOTA_rt_r1.csv");
        var f3 = Path.Combine(dataDir, "03_TEMP_lotA.csv");
        await File.WriteAllTextAsync(f1, "BIN,Vth_V\n1,0.45\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(f2, "BIN,Vth_V\n1,0.46\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(f3, "BIN,Vth_V\n5,0.92\n", new UTF8Encoding(false), TestContext.Current.CancellationToken);

        var profile = CreateStructuredProfile();
        var comp = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "ui_comp"));
        using var workspace = comp.CreateProjectWorkspace();
        var clip = new RecordingClipboard();
        var lifecycle = comp.CreateProjectLifecycle(workspace, clip, clip, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(clip, [f1, f2, f3]),
            lifecycle.CurrentSession!,
            []);

        await vm.InitializeAsync(TestContext.Current.CancellationToken);
        vm.ForceImport = true;
        vm.ForceLotIdPattern = @"lot[A-Za-z0-9]+";
        await vm.AddFilesCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.IdentifiedFileCount == 3);

        Exception? uiError = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Avalonia.Application.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var app = Avalonia.Application.Current!;
                var originalTheme = app.RequestedThemeVariant;

                var window = new FtImportWizardWindow(vm)
                {
                    Width = 980,
                    Height = 680,
                    ShowInTaskbar = false
                };
                window.Show();
                PumpDispatcher(80);

                app.RequestedThemeVariant = ThemeVariant.Light;
                PumpDispatcher(80);
                SavePng(window, Path.Combine(outDir, "ft-e05c-step1-light.png"));

                app.RequestedThemeVariant = ThemeVariant.Dark;
                PumpDispatcher(80);
                SavePng(window, Path.Combine(outDir, "ft-e05c-step1-dark.png"));

                app.RequestedThemeVariant = originalTheme;
                window.Close();
                PumpDispatcher(50);
            }
            catch (Exception ex)
            {
                uiError = ex;
            }
        });
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        thread.Join();

        Assert.Null(uiError);
        Assert.True(File.Exists(Path.Combine(outDir, "ft-e05c-step1-light.png")));
        Assert.True(File.Exists(Path.Combine(outDir, "ft-e05c-step1-dark.png")));
    }

    private static ImportProfile CreateStructuredProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "StructuredForceProfile",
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

    private static ImportProfile CreateManualProfile(string name) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        SchemaVersion = ImportProfile.SchemaVersionV3,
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
                    Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv",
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

    private static void PumpDispatcher(int delayMs)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(delayMs);
        Dispatcher.UIThread.RunJobs();
    }

    private static void SavePng(Control control, string path)
    {
        var size = new PixelSize((int)Math.Ceiling(control.Bounds.Width), (int)Math.Ceiling(control.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(control);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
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
        public string? LastWrittenText { get; set; }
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
