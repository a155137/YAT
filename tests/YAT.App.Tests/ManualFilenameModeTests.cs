using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.FtImport;
using YAT.app.ImportProfiles;
using YAT.app.ViewModels;
using YAT.app.Views;
using YAT.Infrastructure.ImportProfiles;

namespace YAT.App.Tests;

[Collection(AvaloniaDispatcherCollection.Name)]
public sealed class ManualFilenameModeTests
{
    private static ImportProfileBuilderViewModel CreateNewBuilderVm() =>
        new(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));

    internal static string CreateSamplePackageJson(bool includeExamples = true) => CreateValidAiPackageJson(includeExamples);

    private static string CreateValidAiPackageJson(bool includeExamples = true)
    {
        var examplesJson = includeExamples
            ? """
              ,
              "examples": [
                {
                  "fileName": "LOT1_FT1_P1.csv",
                  "expectedLotId": "LOT1",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "original",
                  "expectedRetestRound": null,
                  "expectedFilePart": 1
                },
                {
                  "fileName": "LOT1_FT1_R2_P1.csv",
                  "expectedLotId": "LOT1",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "retest",
                  "expectedRetestRound": 2,
                  "expectedFilePart": 1
                }
              ]
              """
            : string.Empty;

        return $$"""
            ```json
            {
              "packageType": "yat.manual_filename_rules",
              "packageVersion": 1,
              "acceptedExtensions": [".csv"],
              "manualRules": [
                {
                  "id": "orig-1",
                  "name": "Standard Original",
                  "role": "original",
                  "pattern": "(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\\d+)(?:_P(?<file_part>\\d+))?\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "none",
                  "ignoreCase": false
                },
                {
                  "id": "rt-1",
                  "name": "Numbered Retest",
                  "role": "retest",
                  "pattern": "(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\\d+)_R(?<retest_round>\\d+)(?:_P(?<file_part>\\d+))?\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "numbered",
                  "ignoreCase": false
                }
              ],
              "retestStageMappings": [
                {
                  "kind": "exact",
                  "retestStage": "RT",
                  "canonicalStage": "FT1"
                }
              ]{{examplesJson}}
            }
            ```
            """;
    }

    [Fact]
    public void DefaultAutoMode_PreservesExistingWorkflowAndV1V2Compatibility()
    {
        using var vm = CreateNewBuilderVm();
        Assert.True(vm.IsAutoModeSelected);
        Assert.False(vm.IsManualModeSelected);
        Assert.True(vm.IsOriginalSampleRequired);
        Assert.Equal(ImportProfile.SchemaVersionV1, vm.SchemaVersion);

        // Step 1 requires sample file in Auto Mode for new profile.
        vm.ProfileName = "Auto Profile";
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);

        // Existing V1 profile loads into Auto Mode without migrating to V3.
        var existingV1 = vm.BuildProfile() with { Name = "Legacy V1", SchemaVersion = ImportProfile.SchemaVersionV1 };
        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, existingV1));
        Assert.True(editVm.IsAutoModeSelected);
        Assert.Equal(ImportProfile.SchemaVersionV1, editVm.BuildProfile().SchemaVersion);
    }

    [Fact]
    public void ManualMode_AllowsAuthoringWithoutSampleFile_WhileFullSaveStillValidatesDataStructure()
    {
        using var vm = CreateNewBuilderVm();
        vm.ProfileName = "No-Sample Manual Profile";
        vm.IsManualModeSelected = true;

        Assert.False(vm.IsOriginalSampleRequired);
        Assert.Equal(ImportProfile.SchemaVersionV3, vm.SchemaVersion);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);

        // Add manual rule without any sample file.
        vm.ManualMode.AddOriginalRuleCommand.Execute(null);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);

        // Full profile save still validates StructureRules (e.g. invalid empty delimiter rejected).
        vm.CustomDelimiter = string.Empty;
        vm.DelimiterPreset = DelimiterPreset.Custom;
        Assert.False(vm.Validate().IsValid);
    }

    [Fact]
    public async Task AiPackageWorkflow_PreviewApplyCancelRejectInvalidAndPreserveUnrelatedSettings()
    {
        using var vm = CreateNewBuilderVm();
        vm.ProfileName = "Preserved Profile Name";
        vm.GoodBins.Clear();
        vm.GoodBins.Add("01");
        vm.GoodBins.Add("02");
        vm.IsManualModeSelected = true;

        // 1. Invalid package is rejected without mutating draft.
        await vm.ManualMode.PreviewPastedAiPackageAsync("{ broken json");
        Assert.True(vm.ManualMode.HasPendingPreview);
        Assert.False(vm.ManualMode.CanApplyPendingPackage);
        Assert.Empty(vm.ManualMode.Rules);
        vm.ManualMode.CancelAiPackagePreviewCommand.Execute(null);
        Assert.False(vm.ManualMode.HasPendingPreview);

        // 2. Failed expected-result assertion blocks apply.
        var badExpectedJson = CreateValidAiPackageJson(includeExamples: true)
            .Replace("\"expectedLotId\": \"LOT1\"", "\"expectedLotId\": \"WRONG_LOT\"", StringComparison.Ordinal);
        await vm.ManualMode.PreviewPastedAiPackageAsync(badExpectedJson);
        Assert.True(vm.ManualMode.HasPendingPreview);
        Assert.False(vm.ManualMode.CanApplyPendingPackage);
        vm.ManualMode.CancelAiPackagePreviewCommand.Execute(null);

        // 3. Package without examples explicitly warns semantic correctness is not verified, still allows apply + independent testing.
        await vm.ManualMode.PreviewPastedAiPackageAsync(CreateValidAiPackageJson(includeExamples: false));
        Assert.True(vm.ManualMode.HasPendingPreview);
        Assert.True(vm.ManualMode.CanApplyPendingPackage);
        Assert.Contains("not verified", vm.ManualMode.PendingPreview!.VerificationStatusText, StringComparison.OrdinalIgnoreCase);

        // Cancel preserves previous empty draft.
        vm.ManualMode.CancelAiPackagePreviewCommand.Execute(null);
        Assert.Empty(vm.ManualMode.Rules);

        // 4. Valid package with examples -> preview -> apply replaces filename settings only, preserving GoodBins & ProfileName!
        await vm.ManualMode.PreviewPastedAiPackageAsync(CreateValidAiPackageJson(includeExamples: true));
        Assert.True(vm.ManualMode.CanApplyPendingPackage);
        vm.ManualMode.ConfirmApplyAiPackageCommand.Execute(null);

        Assert.False(vm.ManualMode.HasPendingPreview);
        Assert.Equal(2, vm.ManualMode.Rules.Count);
        Assert.Equal("Preserved Profile Name", vm.ProfileName);
        Assert.Equal(["01", "02"], vm.GoodBins);
        Assert.Equal(2, vm.ManualMode.BatchInputItems.Count);
        Assert.Equal(2, vm.ManualMode.BatchResults.Count);
        Assert.False(vm.Preview.HasSampleFile); // Never touched datalog preview.
    }

    [Fact]
    public async Task ManualRuleCrud_ModeSwitching_WizardNavigation_ValidationInvalidation_AndV3RoundTrip()
    {
        using var vm = CreateNewBuilderVm();
        vm.ProfileName = "Manual V3 RoundTrip";
        vm.IsManualModeSelected = true;

        vm.ManualMode.AddOriginalRuleCommand.Execute(null);
        vm.ManualMode.AddRetestRuleCommand.Execute(null);
        vm.ManualMode.AddStageMappingCommand.Execute(null);
        Assert.Equal(2, vm.ManualMode.Rules.Count);
        Assert.Single(vm.ManualMode.StageMappings);

        // Paste filenames and validate without reading datalog contents.
        vm.ManualMode.BatchPasteText = "LOT1_FT1.csv\nLOT1_FT1_R1.csv\nBAD_FILE.csv";
        vm.ManualMode.AddBatchLinesCommand.Execute(null);
        await vm.ManualMode.ValidateBatchAsync();
        Assert.Equal(3, vm.ManualMode.BatchResults.Count);
        Assert.Equal(BatchFilenameOutcome.Matched, vm.ManualMode.BatchResults[0].Outcome);
        Assert.Equal(BatchFilenameOutcome.Unmatched, vm.ManualMode.BatchResults[2].Outcome);

        // Editing a rule invalidates stale validation results.
        vm.ManualMode.Rules[0].Name = "Edited Original";
        Assert.Empty(vm.ManualMode.BatchResults);
        Assert.Null(vm.ManualMode.LastBatchResult);

        // Mode switching preserves rules in memory; Wizard Back/Next preserves draft.
        vm.IsAutoModeSelected = true;
        Assert.Equal(FilenameRuleMode.Structured, vm.FilenameMode);
        Assert.Equal(2, vm.ManualMode.Rules.Count);
        vm.IsManualModeSelected = true;
        Assert.Equal(FilenameRuleMode.ManualRegex, vm.FilenameMode);

        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
        vm.BackCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);

        // Save V3 round-trip and reload into Edit Mode.
        var built = vm.BuildProfile();
        Assert.Equal(ImportProfile.SchemaVersionV3, built.SchemaVersion);
        Assert.Equal(FilenameRuleMode.ManualRegex, built.FilenameRules.Mode);
        Assert.Equal(2, built.FilenameRules.ManualRules!.Count);

        var bytes = ImportProfileJsonSerializer.Serialize(built);
        var reloaded = ImportProfileJsonSerializer.Deserialize(bytes);

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, reloaded));
        Assert.True(editVm.IsManualRegexMode);
        Assert.Equal(ImportProfile.SchemaVersionV3, editVm.SchemaVersion);
        Assert.Equal(2, editVm.ManualMode.Rules.Count);
        Assert.Equal("Edited Original", editVm.ManualMode.Rules[0].Name);

        // Correction report privacy notice updates before copying and report includes filenames & rule context when enabled.
        Assert.Contains("current rule context", editVm.ManualMode.ReportPrivacySummaryText, StringComparison.OrdinalIgnoreCase);
        editVm.ManualMode.IncludeRulesContextInReport = false;
        Assert.Contains("no rules", editVm.ManualMode.ReportPrivacySummaryText, StringComparison.OrdinalIgnoreCase);
        editVm.ManualMode.IncludeRulesContextInReport = true;

        await editVm.ManualMode.ValidateBatchAsync();
        editVm.ManualMode.AddBatchFileNames(["BAD_FILE.csv"]);
        await editVm.ManualMode.ValidateBatchAsync();
        var report = editVm.ManualMode.BuildCorrectionReport();
        Assert.Contains("BAD_FILE.csv", report, StringComparison.Ordinal);
        Assert.Contains("Edited Original", report, StringComparison.Ordinal);
    }
}

public sealed class ManualFilenameModeUiTests
{
    private static readonly Lazy<SingleThreadUiRunner> UiRunner = new(() => new SingleThreadUiRunner());

    private sealed class SingleThreadUiRunner
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(Action Action, TaskCompletionSource Done)> _queue = new();

        public SingleThreadUiRunner()
        {
            var thread = new Thread(() =>
            {
                if (Avalonia.Application.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                foreach (var (action, done) in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        action();
                        done.SetResult();
                    }
                    catch (Exception ex)
                    {
                        done.SetException(ex);
                    }
                }
            })
            {
                IsBackground = true
            };

            if (OperatingSystem.IsWindows())
            {
                thread.SetApartmentState(ApartmentState.STA);
            }

            thread.Start();
        }

        public void Run(Action action)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add((action, tcs));
            tcs.Task.GetAwaiter().GetResult();
        }
    }

    [Fact(Explicit = true)]
    public void CapturesManualModeUiScreenshots()
    {
        var shotDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ft-e03e"));
        Directory.CreateDirectory(shotDir);

        UiRunner.Value.Run(() =>
        {
            using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
            vm.ProfileName = "OSAT Manual Profile";

            var window = new ImportProfileBuilderWindow(vm)
            {
                Width = 980,
                Height = 720,
                Position = new PixelPoint(-20000, -20000),
                ShowInTaskbar = false
            };

            void WaitWithPump(Task task)
            {
                while (!task.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                task.GetAwaiter().GetResult();
            }

            void CaptureStep(string fileName)
            {
                Dispatcher.UIThread.RunJobs();
                window.Measure(new Size(980, 720));
                window.Arrange(new Rect(0, 0, 980, 720));
                window.UpdateLayout();
                using var rtb = new RenderTargetBitmap(new PixelSize(980, 720), new Vector(96, 96));
                rtb.Render(window);
                using var fs = File.Create(Path.Combine(shotDir, fileName));
                rtb.Save(fs, new PngBitmapEncoderOptions());
            }

            window.Show();
            try
            {
                // 1. Step 1 mode selection
                vm.IsManualModeSelected = true;
                CaptureStep("01-step1-mode-selection.png");

                // 2. Step 2 default AI-first layout
                vm.CurrentStep = ProfileBuilderStep.FilenameIdentification;
                CaptureStep("02-step2-ai-first-default.png");

                // 3. Paste AI Rules preview
                WaitWithPump(vm.ManualMode.PreviewPastedAiPackageAsync(ManualFilenameModeTests.CreateSamplePackageJson(includeExamples: true)));
                CaptureStep("03-step2-ai-preview.png");

                // 4. Apply + Expanded Advanced Rule Settings
                vm.ManualMode.ConfirmApplyAiPackageCommand.Execute(null);
                vm.ManualMode.IsAdvancedSettingsExpanded = true;
                CaptureStep("04-step2-advanced-expanded.png");

                // 5. Successful validation
                vm.ManualMode.IsAdvancedSettingsExpanded = false;
                WaitWithPump(vm.ManualMode.ValidateBatchAsync());
                CaptureStep("05-step2-validation-success.png");

                // 6. Validation errors and correction-report action
                vm.ManualMode.AddBatchFileNames(["UNMATCHED_LOT9.csv"]);
                WaitWithPump(vm.ManualMode.ValidateBatchAsync());
                _ = vm.ManualMode.BuildCorrectionReport();
                CaptureStep("06-step2-validation-errors-report.png");
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(File.Exists(Path.Combine(shotDir, "01-step1-mode-selection.png")));
        Assert.True(File.Exists(Path.Combine(shotDir, "06-step2-validation-errors-report.png")));
    }

    [Fact(Explicit = true)]
    public void ApplyAiPackage_AfterBatchInputListRealized_DoesNotCrashOnVirtualizingPanelRecycle()
    {
        const string reproPackageJson = """
            ```json
            {
              "packageType": "yat.manual_filename_rules",
              "packageVersion": 1,
              "acceptedExtensions": [".Reg"],
              "manualRules": [
                {
                  "id": "orig-reg",
                  "name": "Original Reg",
                  "role": "original",
                  "pattern": "\\d{4}_(?<lot_id>[A-Za-z0-9]{4}\\.\\d{2}-\\d{4})_(?<test_stage>F\\d+)_(?<file_part>\\d+)\\.Reg",
                  "isEnabled": true,
                  "retestSemantics": "none",
                  "ignoreCase": false
                },
                {
                  "id": "rt-reg",
                  "name": "Retest Reg",
                  "role": "retest",
                  "pattern": "\\d{4}_(?<lot_id>[A-Za-z0-9]{4}\\.\\d{2}-\\d{4})_R(?<retest_round>\\d+)_(?<file_part>\\d+)\\.Reg",
                  "isEnabled": true,
                  "retestSemantics": "numbered",
                  "fixedTestStage": "F1",
                  "ignoreCase": false
                }
              ],
              "retestStageMappings": [],
              "examples": [
                {
                  "fileName": "0110_AAAA.01-0051_F1_1.Reg",
                  "expectedLotId": "AAAA.01-0051",
                  "expectedTestStage": "F1",
                  "expectedRetestRole": "original",
                  "expectedRetestRound": null,
                  "expectedFilePart": 1
                },
                {
                  "fileName": "0110_AAAA.01-0051_F1_2.Reg",
                  "expectedLotId": "AAAA.01-0051",
                  "expectedTestStage": "F1",
                  "expectedRetestRole": "original",
                  "expectedRetestRound": null,
                  "expectedFilePart": 2
                },
                {
                  "fileName": "0110_AAAA.01-0051_R1_1.Reg",
                  "expectedLotId": "AAAA.01-0051",
                  "expectedTestStage": "F1",
                  "expectedRetestRole": "retest",
                  "expectedRetestRound": 1,
                  "expectedFilePart": 1
                }
              ]
            }
            ```
            """;

        UiRunner.Value.Run(() =>
        {
            using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
            vm.ProfileName = "Repro Apply Crash";
            vm.IsManualModeSelected = true;
            vm.CurrentStep = ProfileBuilderStep.FilenameIdentification;

            var window = new ImportProfileBuilderWindow(vm)
            {
                Width = 980,
                Height = 720,
                Position = new PixelPoint(-20000, -20000),
                ShowInTaskbar = false
            };

            void PumpLayout()
            {
                Dispatcher.UIThread.RunJobs();
                window.Measure(new Size(980, 720));
                window.Arrange(new Rect(0, 0, 980, 720));
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }

            void WaitWithPump(Task task)
            {
                while (!task.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                task.GetAwaiter().GetResult();
            }

            window.Show();
            try
            {
                // 1. Populate initial Batch Validation Inputs & run validation + layout pass to realize ListBox containers.
                vm.ManualMode.AddBatchFileNames(
                [
                    "0110_AAAA.01-0051_F1_1.Reg",
                    "0110_AAAA.01-0051_F1_2.Reg",
                    "0110_AAAA.01-0051_R1_1.Reg"
                ]);
                vm.ManualMode.AddOriginalRuleCommand.Execute(null);
                WaitWithPump(vm.ManualMode.ValidateBatchAsync());
                PumpLayout();

                var inputList = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window)
                    .OfType<ListBox>()
                    .First(lb => lb.Name == "ManualBatchInputListBox");
                Assert.NotNull(inputList.ContainerFromIndex(0));

                // 2. Preview & Apply AI Rule Package, then pump layout to trigger VirtualizingStackPanel container recycling.
                WaitWithPump(vm.ManualMode.PreviewPastedAiPackageAsync(reproPackageJson));
                Assert.True(vm.ManualMode.CanApplyPendingPackage);
                vm.ManualMode.ConfirmApplyAiPackageCommand.Execute(null);
                PumpLayout();

                // 3. Verify applied Rules, Batch Inputs, Batch Results, Stage Mappings, and extracted fields.
                Assert.Equal(2, vm.ManualMode.Rules.Count);
                Assert.Empty(vm.ManualMode.StageMappings);
                Assert.Equal(3, vm.ManualMode.BatchInputItems.Count);
                Assert.Equal(3, vm.ManualMode.BatchResults.Count);
                Assert.All(vm.ManualMode.BatchResults, r => Assert.Equal(BatchFilenameOutcome.Matched, r.Outcome));
                Assert.Equal("AAAA.01-0051", vm.ManualMode.BatchResults[0].LotId);
                Assert.Equal("F1", vm.ManualMode.BatchResults[2].TestStage);
                Assert.Equal("1", vm.ManualMode.BatchResults[2].RetestRound);

                // 4. Repeat Preview / Apply to confirm repeated recycling remains safe.
                WaitWithPump(vm.ManualMode.PreviewPastedAiPackageAsync(reproPackageJson));
                Assert.True(vm.ManualMode.CanApplyPendingPackage);
                vm.ManualMode.ConfirmApplyAiPackageCommand.Execute(null);
                PumpLayout();
                Assert.Equal(3, vm.ManualMode.BatchResults.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private sealed class StubWizardProfileStore(params ImportProfile[] profiles) : IImportProfileStore
    {
        public ImportProfileStoreSnapshot Enumerate() => new(profiles, []);
        public ImportProfile? Load(Guid id) => profiles.FirstOrDefault(p => p.Id == id);
        public void Create(ImportProfile profile) { }
        public void Update(ImportProfile profile) { }
        public void Delete(Guid id) { }
    }

    private sealed class StubWizardDialogs : IFtImportWizardDialogs
    {
        public Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> PickDatalogFolderAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExternalHeaderCsvAsync() => Task.FromResult<string?>(null);
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
    }

    private sealed class StubWizardClipboard : YAT.app.Clipboard.IClipboardTextReader, YAT.app.Clipboard.IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubWizardLifecycleDialogs : YAT.app.Lifecycle.IProjectLifecycleDialogs
    {
        public Task<YAT.app.Lifecycle.SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(YAT.app.Lifecycle.SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string destinationPath) => Task.FromResult(true);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }

    [Fact(Explicit = true)]
    public void CapturesStep1UnidentifiedVisibilityScreenshots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e03f-ui", Guid.NewGuid().ToString("N"));
        var zeroDir = Path.Combine(tempRoot, "zero");
        var nonzeroDir = Path.Combine(tempRoot, "nonzero");
        Directory.CreateDirectory(zeroDir);
        Directory.CreateDirectory(nonzeroDir);

        File.WriteAllText(Path.Combine(zeroDir, "01_LOT1_F1_1.csv"), "UNIT_ID,SOFT_BIN,SITE_NUM,M1\n1,01,0,1.0\n");
        File.WriteAllText(Path.Combine(nonzeroDir, "01_LOT1_F1_1.csv"), "UNIT_ID,SOFT_BIN,SITE_NUM,M1\n1,01,0,1.0\n");
        File.WriteAllText(Path.Combine(nonzeroDir, "UNMATCHED_EXTRA.csv"), "UNIT_ID,SOFT_BIN,SITE_NUM,M1\n2,01,0,2.0\n");

        var outDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "ft-e03f"));
        Directory.CreateDirectory(outDir);

        try
        {
            UiRunner.Value.Run(() =>
            {
                var pkgParsed = new ManualAiRulePackageParser().Parse("""
                    {
                      "packageType": "yat.manual_filename_rules",
                      "packageVersion": 1,
                      "acceptedExtensions": [".csv"],
                      "manualRules": [
                        {
                          "id": "orig",
                          "name": "Orig",
                          "role": "original",
                          "pattern": "\\d{2}_(?<lot_id>LOT\\d+)_(?<test_stage>F\\d+)_(?<file_part>\\d+)\\.csv",
                          "isEnabled": true,
                          "retestSemantics": "none",
                          "ignoreCase": false
                        }
                      ]
                    }
                    """);
                Assert.True(pkgParsed.IsSuccess);

                var baseProfile = pkgParsed.Package!.ToValidationProfile();
                var profile = baseProfile with
                {
                    Name = "FT-E03F Step1 Visibility Profile",
                    StructureRules = new DatalogStructureRuleSet
                    {
                        Delimiter = ",",
                        HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                        DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                        BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
                        SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" }
                    },
                    BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["99"] },
                    MissingValueRules = new MissingValueRuleSet { Markers = [""], Policy = MissingValuePolicy.UseMissing }
                };

                var composition = new YAT.app.Composition.CompositionRoot(TimeProvider.System, Path.Combine(tempRoot, "projects"));
                using var workspace = composition.CreateProjectWorkspace();
                var clipboard = new StubWizardClipboard();
                var lifecycle = composition.CreateProjectLifecycle(workspace, clipboard, clipboard, new StubWizardLifecycleDialogs());

                void WaitWithPump(Task task)
                {
                    while (!task.IsCompleted)
                    {
                        Dispatcher.UIThread.RunJobs();
                        Thread.Sleep(15);
                    }
                    task.GetAwaiter().GetResult();
                    Dispatcher.UIThread.RunJobs();
                }

                WaitWithPump(lifecycle.StartAsync());

                using var vm = new FtImportWizardViewModel(
                    new StubWizardProfileStore(profile),
                    new StubWizardDialogs(),
                    lifecycle.CurrentSession!,
                    ["Sheet1"]);

                var window = new FtImportWizardWindow(vm)
                {
                    Width = 980,
                    Height = 720,
                    Position = new PixelPoint(-20000, -20000),
                    ShowInTaskbar = false
                };

                void PumpLayout()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.Measure(new Size(980, 720));
                    window.Arrange(new Rect(0, 0, 980, 720));
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }

                try
                {
                    window.Show();
                    WaitWithPump(vm.InitializeAsync());

                    WaitWithPump(vm.AddFolderFromPathAsync(zeroDir));
                    WaitWithPump(vm.CurrentDiscoveryTask);
                    PumpLayout();
                    Assert.Equal(0, vm.UnidentifiedFileCount);
                    Assert.DoesNotContain(vm.Step1Diagnostics, d => d.Message.Contains("will NOT be imported", StringComparison.Ordinal));
                    using (var rtb = new RenderTargetBitmap(new PixelSize(980, 720), new Vector(96, 96)))
                    {
                        rtb.Render(window);
#pragma warning disable CS0618
                        rtb.Save(Path.Combine(outDir, "step1_unidentified_zero.png"));
#pragma warning restore CS0618
                    }

                    vm.ClearSourcesCommand.Execute(null);
                    WaitWithPump(vm.AddFolderFromPathAsync(nonzeroDir));
                    WaitWithPump(vm.CurrentDiscoveryTask);
                    PumpLayout();
                    Assert.Equal(1, vm.UnidentifiedFileCount);
                    Assert.Contains(vm.Step1Diagnostics, d => d.Message.Contains("will NOT be imported", StringComparison.Ordinal));
                    using (var rtb = new RenderTargetBitmap(new PixelSize(980, 720), new Vector(96, 96)))
                    {
                        rtb.Render(window);
#pragma warning disable CS0618
                        rtb.Save(Path.Combine(outDir, "step1_unidentified_nonzero.png"));
#pragma warning restore CS0618
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
