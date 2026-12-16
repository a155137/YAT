using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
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

public sealed class FtImportRecoveryWizardTests : IDisposable
{
    private readonly string _tempDir;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtImportRecoveryWizardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e06c-tests", Guid.NewGuid().ToString("N"));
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

    private static ImportProfile CreateProfile(string name = "FT_E06C_Profile") => new()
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
    public async Task RecoveryMode_DefaultsOff_DoesNotPersist_AndInvalidatesDownstream()
    {
        var p1 = CreateProfile("Profile_A");
        var p2 = CreateProfile("Profile_B");
        var dataDir = Path.Combine(_tempDir, "defaults");
        WritePlain("defaults", NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0");

        var lifecycle = await StartLifecycleAsync();

        using var vm1 = new FtImportWizardViewModel(
            new StubProfileStore(p1, p2),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vm1.InitializeAsync(Token);

        Assert.False(vm1.ExcludeAffectedLots);
        Assert.Equal(FtImportRecoveryMode.Strict, vm1.RecoveryMode);

        await vm1.AddFolderFromPathAsync(dataDir);
        await vm1.NextCommand.ExecuteAsync(null);
        Assert.True(vm1.IsStep2);
        Assert.Equal(1, vm1.TotalUnionCount);

        // Navigating back and toggling ExcludeAffectedLots invalidates Step 2 schema state.
        vm1.BackCommand.Execute(null);
        Assert.True(vm1.IsStep1);
        vm1.ExcludeAffectedLots = true;
        Assert.Equal(FtImportRecoveryMode.ExcludeAffectedLot, vm1.RecoveryMode);
        Assert.Equal(0, vm1.TotalUnionCount);
        Assert.False(vm1.HasStep2Diagnostics);

        // Switching profile does not reset or persist ExcludeAffectedLots, and a fresh wizard always starts OFF.
        vm1.SelectedProfile = p2;
        Assert.True(vm1.ExcludeAffectedLots);

        using var vm2 = new FtImportWizardViewModel(
            new StubProfileStore(p1, p2),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vm2.InitializeAsync(Token);
        Assert.False(vm2.ExcludeAffectedLots);
        Assert.Equal(FtImportRecoveryMode.Strict, vm2.RecoveryMode);
    }

    [Fact]
    public async Task Step2_EarlyExclusion_StrictFails_RecoveryExcludesLotAndBlocksWhenAllExcluded()
    {
        var profile = CreateProfile();
        var dataDir = Path.Combine(_tempDir, "early-step2");
        WritePlain("early-step2", NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M_GOOD",
            "U1,01,1,1.25,2.50");
        WritePlain("early-step2", NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M_BAD_ONLY",
            "U2,01,1,9.99");
        WriteCorruptZip("early-step2", NameOf("LOT02", "F1", 2, ".Reg.zip"));

        var lifecycle = await StartLifecycleAsync();

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vm.InitializeAsync(Token);
        await vm.AddFolderFromPathAsync(dataDir);

        // Strict mode fails Step 2 scan.
        await vm.NextCommand.ExecuteAsync(null);
        Assert.True(vm.IsStep2);
        Assert.False(vm.CanGoNext);
        Assert.Equal(0, vm.TotalUnionCount);

        // Back -> Enable Recovery Mode -> Step 2 succeeds with LOT02 excluded and only LOT01 measurements available.
        vm.BackCommand.Execute(null);
        vm.ExcludeAffectedLots = true;
        await vm.NextCommand.ExecuteAsync(null);
        Assert.True(vm.IsStep2);
        Assert.Equal(1, vm.Step2EligibleLotCount);
        Assert.Equal(1, vm.Step2ExcludedLotCount);
        var excluded = Assert.Single(vm.Step2ExcludedLots);
        Assert.Equal("LOT02", excluded.LotId);
        Assert.Equal(2, excluded.AffectedFileNames.Count);
        Assert.DoesNotContain(_tempDir, excluded.Reason, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(2, vm.TotalUnionCount); // M1, M_GOOD only (M_BAD_ONLY from LOT02 is excluded)
        vm.SelectAllItemsCommand.Execute(null);
        Assert.True(vm.CanGoNext);

        // All-Lots-excluded blocks progression to Step 3.
        var allBadDir = Path.Combine(_tempDir, "early-all-bad");
        WriteCorruptZip("early-all-bad", NameOf("LOT99", "F1", 1, ".Reg.zip"));

        using var vmAllBad = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vmAllBad.InitializeAsync(Token);
        vmAllBad.ExcludeAffectedLots = true;
        await vmAllBad.AddFolderFromPathAsync(allBadDir);
        await vmAllBad.NextCommand.ExecuteAsync(null);
        Assert.True(vmAllBad.IsStep2);
        Assert.Equal(0, vmAllBad.Step2EligibleLotCount);
        Assert.Equal(1, vmAllBad.Step2ExcludedLotCount);
        Assert.False(vmAllBad.CanGoNext);
    }

    [Fact]
    public async Task Step3_MixedEarlyAndLateExclusions_ExclusiveColumns_VerificationScope_AndWizardControllerPublication()
    {
        var profile = CreateProfile();
        var dataDir = Path.Combine(_tempDir, "mixed-recovery");

        // LOT01: fails early in Step 2 (corrupt zip)
        WriteCorruptZip("mixed-recovery", NameOf("LOT01", "F1", 1, ".Reg.zip"));

        // LOT02: passes Step 2, fails late in Step 3 (row 3 invalid numeric) and has exclusive column M_EXCL
        WritePlain("mixed-recovery", NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M_EXCL",
            "U1,01,1,10.0,99.0",
            "U2,01,1,BAD_SECRET_VALUE,88.0");

        // LOT03: succeeds completely
        WritePlain("mixed-recovery", NameOf("LOT03", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,20.0",
            "U4,01,2,21.0");

        var lifecycle = await StartLifecycleAsync();
        var project = lifecycle.Project!;

        FtImportWizardViewModel? capturedVm = null;
        var closeRequested = false;

        var presenter = new StubPresenter(async vm =>
        {
            capturedVm = vm;
            vm.RequestClose += _ => closeRequested = true;
            await vm.InitializeAsync(Token);
            vm.ExcludeAffectedLots = true;
            await vm.AddFolderFromPathAsync(dataDir);
            await vm.NextCommand.ExecuteAsync(null);
            Assert.True(vm.IsStep2);
            Assert.Equal(2, vm.Step2EligibleLotCount); // LOT02 + LOT03
            Assert.Equal(1, vm.Step2ExcludedLotCount); // LOT01

            vm.SelectAllItemsCommand.Execute(null);
            await vm.NextCommand.ExecuteAsync(null);
            Assert.True(vm.IsStep3);

            vm.WorksheetName = "WS_MixedRecovery";
            vm.VerifyImportedData = true;
            await vm.StartImportCommand.ExecuteAsync(null);

            // Wizard stays open on SucceededWithExcludedLots so user can review excluded details.
            Assert.False(closeRequested);
            Assert.NotNull(vm.CommittedResult);
            return vm.CommittedResult;
        });

        var controller = new FtImportWizardController(
            new StubProfileStore(profile),
            () => new StubWizardDialogs(),
            presenter,
            () => lifecycle.CurrentSession,
            () => lifecycle.Project);

        var published = await controller.OpenAsync();
        Assert.NotNull(published);
        Assert.True(published!.IsSuccess);
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, published.EffectiveOutcomeStatus);
        Assert.Equal(2, project.Worksheets.Count);
        Assert.Equal("WS_MixedRecovery", project.SelectedWorksheet!.Name);

        Assert.NotNull(capturedVm);
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, capturedVm!.LastImportOutcomeStatus);
        Assert.Equal(1, capturedVm.ImportedLotCount);
        Assert.Equal(2, capturedVm.ExcludedLotCount);
        Assert.Equal(2, capturedVm.Step3ExcludedLots.Count); // LOT01 (early) + LOT02 (late), no duplicates
        Assert.Contains(capturedVm.Step3ExcludedLots, l => l.LotId == "LOT01" && l.Phase == FtImportFailurePhase.StructureScan);
        Assert.Contains(capturedVm.Step3ExcludedLots, l => l.LotId == "LOT02" && l.Phase == FtImportFailurePhase.Streaming && l.SourceRowNumber == 3);
        Assert.All(capturedVm.Step3ExcludedLots, l =>
        {
            Assert.DoesNotContain(_tempDir, l.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BAD_SECRET_VALUE", l.Reason, StringComparison.Ordinal);
        });

        Assert.True(capturedVm.HasExclusiveColumnsWarning);
        Assert.Equal(["M_EXCL"], capturedVm.ColumnsExclusiveToExcludedLots.ToArray());
        Assert.True(capturedVm.HasVerificationExcludedLotsScopeNote);
        Assert.Contains("applies only to imported data", capturedVm.VerificationExcludedLotsScopeNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Step3_FailedAndCancelledAndRetry_PreservesExclusionsOnFailureAndClearsStaleOnRetry()
    {
        var profile = CreateProfile();
        var dataDir = Path.Combine(_tempDir, "fail-retry-cancel");

        // LOT01: excluded early
        WriteCorruptZip("fail-retry-cancel", NameOf("LOT01", "F1", 1, ".Reg.zip"));
        // LOT02: fails late
        var lot2Path = WritePlain("fail-retry-cancel", NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,BAD_NUM");

        var lifecycle = await StartLifecycleAsync();

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vm.InitializeAsync(Token);
        vm.ExcludeAffectedLots = true;
        await vm.AddFolderFromPathAsync(dataDir);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.WorksheetName = "WS_Retry";

        // 1. All remaining Lots fail late -> Failed, preserves both early LOT01 and late LOT02 exclusions.
        await vm.StartImportCommand.ExecuteAsync(null);
        Assert.Null(vm.CommittedResult);
        Assert.Equal(FtImportOutcomeStatus.Failed, vm.LastImportOutcomeStatus);
        Assert.Equal(2, vm.ExcludedLotCount);
        Assert.Equal(2, vm.Step3ExcludedLots.Count);
        Assert.Contains(vm.Step3Diagnostics, d => d.Code == FtImportDiagnosticCode.AllLotsExcluded);

        // 2. Fix LOT02 on disk, go back & rescan, then retry -> stale failure diagnostics cleared and succeeds!
        File.WriteAllText(lot2Path, "UNIT_ID,SOFT_BIN,SITE_NUM,M1\nU1,01,1,12.5\n", new UTF8Encoding(false));
        vm.BackCommand.Execute(null);
        await vm.RescanSchemaCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);

        Assert.Empty(vm.Step3Diagnostics);
        Assert.Null(vm.LastImportOutcomeStatus);

        await vm.StartImportCommand.ExecuteAsync(null);
        Assert.NotNull(vm.CommittedResult);
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, vm.LastImportOutcomeStatus);
        Assert.Equal(1, vm.ImportedLotCount);
        Assert.Equal(1, vm.ExcludedLotCount);
        Assert.DoesNotContain(vm.Step3Diagnostics, d => d.Code == FtImportDiagnosticCode.AllLotsExcluded);

        // 3. Cancellation on a fresh attempt sets Cancelled outcome and preserves early exclusions without committing.
        using var vmCancel = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vmCancel.InitializeAsync(Token);
        vmCancel.ExcludeAffectedLots = true;
        await vmCancel.AddFolderFromPathAsync(dataDir);
        await vmCancel.NextCommand.ExecuteAsync(null);
        vmCancel.SelectAllItemsCommand.Execute(null);
        await vmCancel.NextCommand.ExecuteAsync(null);
        vmCancel.WorksheetName = "WS_CancelRec";

        var cancelTask = vmCancel.StartImportCommand.ExecuteAsync(null);
        vmCancel.CancelImportCommand.Execute(null);
        await cancelTask;

        Assert.Null(vmCancel.CommittedResult);
        Assert.Equal(FtImportOutcomeStatus.Cancelled, vmCancel.LastImportOutcomeStatus);
        Assert.Equal(1, vmCancel.ExcludedLotCount);
        Assert.Single(vmCancel.Step3ExcludedLots);
    }

    [Fact]
    public async Task ForceImportWithRecoveryMode_ExcludesFailedLotAndImportsValidLotAsOriginal()
    {
        var profile = CreateProfile();
        var dataDir = Path.Combine(_tempDir, "force-recovery-ui");
        WritePlain("force-recovery-ui", "damaged_LOT_A_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.5",
            "U2,05,1,2.5");
        WritePlain("force-recovery-ui", "damaged_LOT_B_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,BAD_VAL");

        var lifecycle = await StartLifecycleAsync();

        using var vm = new FtImportWizardViewModel(
            new StubProfileStore(profile),
            new StubWizardDialogs(),
            lifecycle.CurrentSession!,
            []);
        await vm.InitializeAsync(Token);
        vm.ForceImport = true;
        vm.ForceLotIdPattern = @"LOT_[A-Z]";
        vm.ExcludeAffectedLots = true;

        await vm.AddFolderFromPathAsync(dataDir);
        await vm.NextCommand.ExecuteAsync(null);
        vm.SelectAllItemsCommand.Execute(null);
        await vm.NextCommand.ExecuteAsync(null);
        vm.WorksheetName = "WS_ForceRec";
        await vm.StartImportCommand.ExecuteAsync(null);

        Assert.NotNull(vm.CommittedResult);
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, vm.LastImportOutcomeStatus);
        Assert.Equal(2, vm.CommittedResult!.TotalRetainedRowCount);
        var excluded = Assert.Single(vm.Step3ExcludedLots);
        Assert.Equal("LOT_B", excluded.LotId);
    }

    [Fact(Explicit = true)]
    public void RecoveryWizardUi_CapturesLightAndDarkScreenshots_AllSteps()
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

                var artifactDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ft-e06c"));
                Directory.CreateDirectory(artifactDir);

                var dataDir = Path.Combine(_tempDir, "ui-shots");
                WriteCorruptZip("ui-shots", NameOf("LOT01", "F1", 1, ".Reg.zip"));
                WritePlain("ui-shots", NameOf("LOT02", "F1", 1),
                    "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,M_EXCL_ONLY",
                    "U1,01,1,1.25,9.99",
                    "U2,01,1,BAD_VAL,8.88");
                WritePlain("ui-shots", NameOf("LOT03", "F1", 1),
                    "UNIT_ID,SOFT_BIN,SITE_NUM,VDD",
                    "U3,01,1,1.30");

                var profile = CreateProfile();
                var lifecycleTask = StartLifecycleAsync();
                RunAndPump(lifecycleTask);
                var lifecycle = lifecycleTask.GetAwaiter().GetResult();

                var vm = new FtImportWizardViewModel(
                    new StubProfileStore(profile),
                    new StubWizardDialogs(),
                    lifecycle.CurrentSession!,
                    []);
                var window = new FtImportWizardWindow(vm);
                window.Show();
                Pump();

                RunAndPump(vm.InitializeAsync(Token));
                vm.ExcludeAffectedLots = true;
                RunAndPump(vm.AddFolderFromPathAsync(dataDir));
                Pump();

                // Step 1 screenshot (Light)
                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Light;
                Pump();
                Capture(window, Path.Combine(artifactDir, "step1-recovery-light.png"));

                // Step 2 screenshot (Light)
                RunAndPump(vm.NextCommand.ExecuteAsync(null));
                vm.SelectAllItemsCommand.Execute(null);
                Pump();
                Capture(window, Path.Combine(artifactDir, "step2-early-exclusion-light.png"));

                // Step 3 SucceededWithExcludedLots screenshot (Light & Dark)
                RunAndPump(vm.NextCommand.ExecuteAsync(null));
                vm.WorksheetName = "WS_RecoveryShots";
                vm.VerifyImportedData = true;
                RunAndPump(vm.StartImportCommand.ExecuteAsync(null));
                Pump();
                Assert.True(vm.HasImportOutcomeBanner);
                Assert.True(vm.HasExclusiveColumnsWarning);
                Assert.True(vm.HasVerificationExcludedLotsScopeNote);

                Capture(window, Path.Combine(artifactDir, "step3-recovered-outcome-light.png"));
                AvaloniaApplication.Current!.RequestedThemeVariant = ThemeVariant.Dark;
                Pump();
                Capture(window, Path.Combine(artifactDir, "step3-recovered-outcome-dark.png"));

                window.Close();
                Pump();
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
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(50);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window window, string outputPath)
    {
        window.UpdateLayout();
        Pump();
        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height)));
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
