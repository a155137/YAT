using System.IO.Compression;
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
using YAT.Application.ImportProfiles;
using YAT.app.Clipboard;
using YAT.app.Composition;
using YAT.app.FtImport;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class FtImportWizardRedesignTests : IDisposable
{
    private readonly string _tempDir;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtImportWizardRedesignTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ui05-tests", Guid.NewGuid().ToString("N"));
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

    private sealed class StubProfileStore(params ImportProfile[] profiles) : IImportProfileStore
    {
        public ImportProfileStoreSnapshot Enumerate() => new(profiles, []);
        public ImportProfile? Load(Guid id) => profiles.FirstOrDefault(p => p.Id == id);
        public void Create(ImportProfile profile) { }
        public void Update(ImportProfile profile) { }
        public void Delete(Guid id) { }
    }

    private static ImportProfile CreateProfile(string name = "FT_UI05_RegProfile") => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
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
        BinRules = new BinRuleSet
        {
            GoodBins = ["01"],
            NonRetestFailBins = ["99"]
        },
        MissingValueRules = new MissingValueRuleSet
        {
            Markers = ["", "N/A"],
            Policy = MissingValuePolicy.UseMissing
        }
    };

    private async Task<ProjectLifecycleController> StartLifecycleAsync()
    {
        var composition = new CompositionRoot(TimeProvider.System, Path.Combine(_tempDir, "proj-" + Guid.NewGuid().ToString("N")));
        var workspace = composition.CreateProjectWorkspace();
        var clipboard = new StubClipboard();
        var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubLifecycleDialogs());
        Assert.True(await lifecycle.StartAsync());
        return lifecycle;
    }

    private string WritePlain(string folder, string fileName, params string[] lines)
    {
        var dir = Path.Combine(_tempDir, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllLines(path, lines, Encoding.UTF8);
        return path;
    }

    private string WriteCorruptZip(string folder, string fileName)
    {
        var dir = Path.Combine(_tempDir, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, [0x50, 0x4B, 0x03, 0x04, 0xFF, 0x00, 0x00]);
        return path;
    }

    private static string NameOf(string lot, string stage, int part, string ext = ".csv") =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stage}_{part}_20261122171516_20261123110911{ext}";

    [Fact]
    public async Task PolicySummariesReflectDefaultsAndUpdatesWithoutExternalSideEffects()
    {
        var lifecycle = await StartLifecycleAsync();
        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(CreateProfile()),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);

        await vm.InitializeAsync(Token);

        Assert.True(vm.IgnoreFilenameCase);
        Assert.False(vm.ForceImport);
        Assert.False(vm.ExcludeAffectedLots);
        Assert.True(vm.VerifyImportedData);
        Assert.Equal("Ignore Case: ON · Standard Mode", vm.FilenameRecognitionSummaryText);
        Assert.Equal("Strict (Rollback on Error)", vm.RecoveryPolicySummaryText);
        Assert.Equal("Disabled", vm.ExternalHeaderPolicySummaryText);

        vm.IgnoreFilenameCase = false;
        vm.ForceImport = true;
        Assert.Equal("Ignore Case: OFF · Force Mode", vm.FilenameRecognitionSummaryText);

        vm.ExcludeAffectedLots = true;
        Assert.Equal("Recovery: Exclude Affected Lots", vm.RecoveryPolicySummaryText);

        vm.ExternalHeaderMode = ExternalHeaderMappingMode.Replace;
        Assert.Equal("Replace (No Mapping)", vm.ExternalHeaderPolicySummaryText);
    }

    [Fact]
    public async Task AllItemsSelectsEligibleMeasurementsOutsideSearchInCanonicalOrderWithoutDuplicates()
    {
        var dir = Path.Combine(_tempDir, "all-items");
        WritePlain("all-items", NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDSAT,VTH,IOFF",
            "U1,01,1,1.20,18.5,0.71,2.1");

        var lifecycle = await StartLifecycleAsync();
        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(CreateProfile()),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);

        await vm.InitializeAsync(Token);
        await vm.AddFolderFromPathAsync(dir);
        await vm.NextCommand.ExecuteAsync(null);

        Assert.True(vm.IsStep2);

        // Filter available search so only VTH is visible in the UI list
        vm.AvailableSearchText = "VTH";
        Assert.Single(vm.FilteredAvailableDisplayItems);

        // All Items must select ALL 4 eligible measurements (VDD, IDSAT, VTH, IOFF),
        // excluding UNIT_ID, SOFT_BIN, SITE_NUM, IGNORED_COL, and preserving canonical order.
        vm.SelectAllItemsCommand.Execute(null);

        Assert.Equal(4, vm.SelectedCount);
        Assert.Equal(0, vm.AvailableCount);
        Assert.Equal(["VDD", "IDSAT", "VTH", "IOFF"], vm.FilteredSelectedDisplayItems.Select(x => x.OriginalHeader).ToArray());

        // Clear Selection resets back cleanly
        vm.ClearAllItemsCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(4, vm.AvailableCount);
    }

    [Fact(Explicit = true)]
    public void FtImportWizardWindow_CapturesRedesignScreenshots_LightAndDark()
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
                var dir = Path.Combine(FindRepoRoot(), "artifacts", "ui-05");
                Directory.CreateDirectory(dir);

                try
                {
                    var dataDir = Path.Combine(_tempDir, "shots");
                    WriteCorruptZip("shots", NameOf("LOT02", "F1", 1, ".Reg.zip"));
                    WritePlain("shots", NameOf("LOT01", "F1", 1),
                        "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,VTH,M_EXCL",
                        "U1,01,1,1.25,0.71,9.99",
                        "U2,01,1,BAD_VAL,0.72,8.88");
                    WritePlain("shots", NameOf("LOT03", "F1", 1),
                        "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,VTH",
                        "U3,01,1,1.30,0.70");

                    var lifecycleTask = StartLifecycleAsync();
                    RunAndPump(lifecycleTask);
                    var lifecycle = lifecycleTask.GetAwaiter().GetResult();

                    var vm = new FtImportWizardViewModel(
                        new StubProfileStore(CreateProfile()),
                        new StubWizardDialogs(),
                        lifecycle.CurrentSession!,
                        []);
                    var window = new FtImportWizardWindow(vm);
                    window.Show();
                    Pump();

                    RunAndPump(vm.InitializeAsync(Token));
                    RunAndPump(vm.AddFolderFromPathAsync(dataDir));
                    Pump();

                    // Verify collapsible groups start collapsed
                    Assert.False(FindControl<Control>(window, "FilenameRecognitionGroupContent")!.IsVisible);
                    Assert.False(FindControl<Control>(window, "RecoveryPolicyGroupContent")!.IsVisible);
                    Assert.False(FindControl<Control>(window, "ExternalHeaderGroupContent")!.IsVisible);

                    // 1. Step 1 Default Collapsed (Light)
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    Pump();
                    Capture(window, Path.Combine(dir, "01-step1-default-collapsed-light.png"));

                    // 2. Step 1 Force + Recovery enabled while groups remain collapsed (Dark)
                    vm.ForceImport = true;
                    vm.ExcludeAffectedLots = true;
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    Pump();
                    Assert.True(FindControl<Control>(window, "ForceImportPinnedWarningBanner")!.IsVisible);
                    Assert.True(FindControl<Control>(window, "RecoveryPinnedWarningBanner")!.IsVisible);
                    Capture(window, Path.Combine(dir, "02-step1-force-recovery-collapsed-dark.png"));

                    // Reset Force for clean standard Step 2/3 recovery flow and wait for rescan to finish
                    vm.ForceImport = false;
                    while (vm.IsBusy)
                    {
                        Pump();
                        Thread.Sleep(15);
                    }
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    RunAndPump(vm.NextCommand.ExecuteAsync(null));
                    Pump();

                    // 3. Step 2 All Items + Early Exclusion (Light)
                    Assert.True(vm.IsStep2);
                    Assert.NotNull(FindControl<Button>(window, "AllItemsButton"));
                    vm.SelectAllItemsCommand.Execute(null);
                    Pump();
                    Capture(window, Path.Combine(dir, "03-step2-all-items-exclusion-light.png"));

                    // 4. Step 3 Pre-import Verification Option (Light)
                    RunAndPump(vm.NextCommand.ExecuteAsync(null));
                    Assert.True(vm.IsStep3);
                    vm.WorksheetName = "WS_UI05_Shots";
                    Pump();
                    Capture(window, Path.Combine(dir, "04-step3-preimport-verification-light.png"));

                    // 5. Step 3 Partial Success (Light)
                    RunAndPump(vm.StartImportCommand.ExecuteAsync(null));
                    Pump();
                    Capture(window, Path.Combine(dir, "05-step3-partial-success-light.png"));

                    window.Close();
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

    private static T? FindControl<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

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

    private static void Capture(Window window, string path)
    {
        var pixelSize = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height)));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
    }
}
