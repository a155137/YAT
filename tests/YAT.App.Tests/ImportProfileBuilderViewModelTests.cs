using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.ImportProfiles;
using YAT.app.ViewModels;
using YAT.Infrastructure.ImportProfiles;

namespace YAT.App.Tests;

public sealed class ImportProfileBuilderViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _storeDir;
    private readonly JsonImportProfileSerializer _serializer = new();

    public ImportProfileBuilderViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ft02-2-builder-tests", Guid.NewGuid().ToString("N"));
        _storeDir = Path.Combine(_tempDir, "UserData", "ImportProfiles");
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

    private sealed class FakeManagerDialogs : IImportProfileManagerDialogs
    {
        public List<(string Message, string? Detail)> Errors { get; } = [];
        public Task<bool> ConfirmDeleteAsync(ImportProfile profile) => Task.FromResult(true);
        public Task<string?> PickImportFileAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickExportFileAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteExportAsync(string destinationPath) => Task.FromResult(true);
        public Task<ImportDuplicateIdChoice> AskDuplicateIdAsync(ImportProfile importedProfile, ImportProfile existingProfile) =>
            Task.FromResult(ImportDuplicateIdChoice.Cancel);
        public Task ShowErrorAsync(string message, string? detail = null)
        {
            Errors.Add((message, detail));
            return Task.CompletedTask;
        }
    }

    private sealed class DelegateEditor(Func<ImportProfileEditorRequest, ImportProfile?> onEdit) : IImportProfileEditor
    {
        public bool IsAvailable => true;
        public Task<ImportProfile?> EditAsync(ImportProfileEditorRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(onEdit(request));
    }

    private sealed class FailingUpdateStore(IImportProfileStore inner, Exception failure) : IImportProfileStore
    {
        public string? StorageDirectoryPath => inner.StorageDirectoryPath;
        public ImportProfileStoreSnapshot Enumerate() => inner.Enumerate();
        public ImportProfile? Load(Guid id) => inner.Load(id);
        public void Create(ImportProfile profile) => inner.Create(profile);
        public void Update(ImportProfile profile) => throw failure;
        public void Delete(Guid id) => inner.Delete(id);
    }

    [Fact]
    public void CompleteDraftToModelRoundTripPreservesAllRulesIndicesOrderingAndAdvancedSettings()
    {
        var originalId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var original = new ImportProfile
        {
            Id = originalId,
            Name = "RoundTrip_FT",
            SchemaVersion = ImportProfile.CurrentSchemaVersion,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip", ".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_', '.'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 0, Marker = ".", MarkerOccurrence = 2 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.FixedRange, SegmentIndex = 2, StartIndex = 0, Length = 2 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                    OriginalToken = "ORG",
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 2, Marker = "R", MarkerOccurrence = 1 }
                },
                FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 3 },
                AdvancedRegexPattern = "^(?<lot>.+)_(?<stage>F\\d)$"
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = "\t",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, Keyword = "Test_Name", ColumnIndex = 0, MatchMode = KeywordMatchMode.Exact },
                UnitRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, Keyword = "Unit", ColumnIndex = -1, MatchMode = KeywordMatchMode.StartsWith },
                TargetRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 3 },
                LslRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 4 },
                UslRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 5 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 6 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 1 },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
                IgnoredColumns =
                [
                    new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "TIME_STAMP" },
                    new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 4 }
                ],
                CompositeFields =
                [
                    new CompositeFieldRule(
                        new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "TAG" },
                        "/",
                        ["PART_A", "PART_B", "PART_C"])
                ]
            },
            BinRules = new BinRuleSet
            {
                GoodBins = ["1", "01", "001"],
                NonRetestFailBins = ["2", "02"]
            },
            MissingValueRules = new MissingValueRuleSet
            {
                Markers = ["", "N/A", "NULL", "*****"],
                Policy = MissingValuePolicy.ReplaceWithZero
            }
        };

        var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, original));

        // Verify explicit 1-based UI positions
        Assert.Equal(1, vm.LotIdField.SegmentPosition);
        Assert.Equal(2, vm.LotIdField.MarkerOccurrence);
        Assert.Equal(3, vm.TestStageField.SegmentPosition);
        Assert.Equal(1, vm.TestStageField.StartPosition);
        Assert.Equal(2, vm.TestStageField.Length);
        Assert.Equal(4, vm.FilePartField.SegmentPosition);
        Assert.Equal(1, vm.HeaderRow.ColumnPosition);
        Assert.True(vm.UnitRow.SearchAnyColumn);
        Assert.Equal(2, vm.BinColumn.ColumnPosition);
        Assert.Equal(5, vm.IgnoredColumns[1].ColumnPosition);
        Assert.True(vm.IncludeBlankMissingMarker);
        Assert.Equal("^(?<lot>.+)_(?<stage>F\\d)$", vm.AdvancedRegexPattern);

        // Toggle to Regex and back to Structured -> must preserve AdvancedRegexPattern and Structured settings
        vm.FilenameMode = FilenameRuleMode.Regex;
        vm.FilenameMode = FilenameRuleMode.Structured;

        Assert.True(vm.TrySave());
        var roundTripped = vm.SavedProfile!;

        Assert.Equal(original.Id, roundTripped.Id);
        Assert.Equal(original.Name, roundTripped.Name);
        Assert.Equal(original.SchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(original.FilenameRules.AcceptedExtensions, roundTripped.FilenameRules.AcceptedExtensions);
        Assert.Equal(original.FilenameRules.Mode, roundTripped.FilenameRules.Mode);
        Assert.Equal(original.FilenameRules.SegmentDelimiters, roundTripped.FilenameRules.SegmentDelimiters);
        Assert.Equal(original.FilenameRules.LotId, roundTripped.FilenameRules.LotId);
        Assert.Equal(original.FilenameRules.TestStage, roundTripped.FilenameRules.TestStage);
        Assert.Equal(original.FilenameRules.Retest, roundTripped.FilenameRules.Retest);
        Assert.Equal(original.FilenameRules.FilePart, roundTripped.FilenameRules.FilePart);
        Assert.Equal(original.FilenameRules.AdvancedRegexPattern, roundTripped.FilenameRules.AdvancedRegexPattern);

        Assert.Equal(original.StructureRules.Delimiter, roundTripped.StructureRules.Delimiter);
        Assert.Equal(original.StructureRules.HeaderRow, roundTripped.StructureRules.HeaderRow);
        Assert.Equal(original.StructureRules.UnitRow, roundTripped.StructureRules.UnitRow);
        Assert.Equal(original.StructureRules.TargetRow, roundTripped.StructureRules.TargetRow);
        Assert.Equal(original.StructureRules.LslRow, roundTripped.StructureRules.LslRow);
        Assert.Equal(original.StructureRules.UslRow, roundTripped.StructureRules.UslRow);
        Assert.Equal(original.StructureRules.DataStartRow, roundTripped.StructureRules.DataStartRow);
        Assert.Equal(original.StructureRules.BinColumn, roundTripped.StructureRules.BinColumn);
        Assert.Equal(original.StructureRules.SiteColumn, roundTripped.StructureRules.SiteColumn);
        Assert.Equal(original.StructureRules.IgnoredColumns, roundTripped.StructureRules.IgnoredColumns);
        Assert.Single(roundTripped.StructureRules.CompositeFields);
        Assert.Equal(["PART_A", "PART_B", "PART_C"], roundTripped.StructureRules.CompositeFields[0].OutputNames);

        Assert.Equal(["1", "01", "001"], roundTripped.BinRules.GoodBins);
        Assert.Equal(["2", "02"], roundTripped.BinRules.NonRetestFailBins);
        Assert.Equal(["", "N/A", "NULL", "*****"], roundTripped.MissingValueRules.Markers);
        Assert.Equal(MissingValuePolicy.ReplaceWithZero, roundTripped.MissingValueRules.Policy);
    }

    [Fact]
    public void RepresentativeStructuredProfileCanBeConfiguredViaBuilderAndMatchesAllThreeSampleFilenames()
    {
        var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "Representative_Structured_FT";
        vm.SetOriginalSampleFile(@"C:\temp\sample.Reg.zip");
        vm.AcceptedExtensions.Clear();
        vm.NewExtensionText = ".Reg.zip";
        vm.AddExtensionCommand.Execute(null);

        vm.FilenameMode = FilenameRuleMode.Structured;
        vm.SegmentDelimitersText = "_";

        // Lot ID: 1st segment (1-based), after 2nd "."
        vm.LotIdField.Kind = FilenameFieldKind.MarkerAfter;
        vm.LotIdField.SegmentPosition = 1;
        vm.LotIdField.Marker = ".";
        vm.LotIdField.MarkerOccurrence = 2;

        // Test Stage: first 2 characters of 3rd segment (1-based)
        vm.TestStageField.Kind = FilenameFieldKind.FixedRange;
        vm.TestStageField.SegmentPosition = 3;
        vm.TestStageField.StartPosition = 1;
        vm.TestStageField.Length = 2;

        // Retest detection + Retest Round after "R"
        vm.RetestRoleField.IsEnabled = true;
        vm.RetestRoleField.Kind = FilenameFieldKind.WholeSegment;
        vm.RetestRoleField.SegmentPosition = 3;
        vm.RetestMarker = "R";
        vm.RetestRoundField.IsEnabled = true;
        vm.RetestRoundField.Kind = FilenameFieldKind.MarkerAfter;
        vm.RetestRoundField.SegmentPosition = 3;
        vm.RetestRoundField.Marker = "R";
        vm.RetestRoundField.MarkerOccurrence = 1;

        // File Part: 4th segment (1-based)
        vm.FilePartField.IsEnabled = true;
        vm.FilePartField.Kind = FilenameFieldKind.WholeSegment;
        vm.FilePartField.SegmentPosition = 4;

        Assert.True(vm.TrySave());
        var profile = vm.SavedProfile!;

        var matcher = new FilenameRuleMatcher();
        var r1 = matcher.Match(profile, "E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip");
        var r2 = matcher.Match(profile, "E320BD-262.20261124094509.XXX123.1-6846_TQB01RXAA1_F1_2_20261123111608_20261124094143.Reg.zip");
        var r3 = matcher.Match(profile, "E320BD-262.20261124104655.XXX123.1-6846_TQB01RXAA1_F1B45678R1_1_20261124095542_20261124104352.Reg.zip");

        Assert.True(r1.IsSuccess, r1.ErrorMessage);
        Assert.Equal(("XXX123.1-6846", "F1", FtTestRole.Original, (int?)null, (int?)1),
            (r1.Value!.LotId, r1.Value.TestStage, r1.Value.TestRole, r1.Value.RetestRound, r1.Value.FilePart));

        Assert.True(r2.IsSuccess, r2.ErrorMessage);
        Assert.Equal(("XXX123.1-6846", "F1", FtTestRole.Original, (int?)null, (int?)2),
            (r2.Value!.LotId, r2.Value.TestStage, r2.Value.TestRole, r2.Value.RetestRound, r2.Value.FilePart));

        Assert.True(r3.IsSuccess, r3.ErrorMessage);
        Assert.Equal(("XXX123.1-6846", "F1", FtTestRole.Retest, (int?)1, (int?)1),
            (r3.Value!.LotId, r3.Value.TestStage, r3.Value.TestRole, r3.Value.RetestRound, r3.Value.FilePart));
    }

    [Fact]
    public void ValidationPreventsSaveAndSurfacesActionableSectionErrors()
    {
        var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));

        // 1. Blank Profile Name + empty extensions
        vm.ProfileName = "   ";
        vm.AcceptedExtensions.Clear();

        // 2. Invalid filename rule (MarkerAfter with empty marker)
        vm.LotIdField.Kind = FilenameFieldKind.MarkerAfter;
        vm.LotIdField.Marker = "";

        // 3. Invalid structure (DataStartRow <= HeaderRow)
        vm.HeaderRow.RowNumber = 5;
        vm.DataStartRow.RowNumber = 5;

        // 4. Conflicting Bin & Site column + invalid Composite Field (empty output names)
        vm.BinColumn.HeaderName = "BIN";
        vm.SiteColumn.IsEnabled = true;
        vm.SiteColumn.HeaderName = "BIN";
        vm.AddCompositeFieldCommand.Execute(null);
        vm.CompositeFields[0].SourceColumn.HeaderName = "COMP";
        vm.CompositeFields[0].Separator = "";

        // 5. Conflicting Good / Non-Retest Fail Bin + no missing markers
        vm.GoodBins.Clear();
        vm.NewGoodBinText = "01";
        vm.AddGoodBinCommand.Execute(null);
        vm.NewNonRetestFailBinText = "01";
        vm.AddNonRetestFailBinCommand.Execute(null);
        vm.IncludeBlankMissingMarker = false;
        vm.CustomMissingMarkers.Clear();

        Assert.False(vm.TrySave());
        Assert.Null(vm.SavedProfile);
        Assert.True(vm.HasValidationErrors);
        Assert.NotNull(vm.ValidationSummary);
        Assert.NotNull(vm.GeneralErrors);
        Assert.NotNull(vm.FilenameErrors);
        Assert.NotNull(vm.StructureErrors);
        Assert.NotNull(vm.ColumnsErrors);
        Assert.NotNull(vm.BinMissingErrors);
    }

    [Fact]
    public async Task ManagerNewAndEditIntegrationPersistsValidCancelsCleanlyAndPreservesDataOnFailure()
    {
        var store = new JsonImportProfileStore(_storeDir);
        var dialogs = new FakeManagerDialogs();

        // 1. New -> Cancel creates no directory or file
        var cancelEditor = new DelegateEditor(_ => null);
        var cancelVm = new ImportProfileManagerViewModel(store, _serializer, dialogs, cancelEditor);
        Assert.True(cancelVm.NewCommand.CanExecute(null));
        await cancelVm.NewCommand.ExecuteAsync(null);
        Assert.Empty(cancelVm.Profiles);
        Assert.False(Directory.Exists(_storeDir));

        // 2. New -> Save via Builder creates valid Profile and refreshes selection
        var createEditor = new DelegateEditor(req =>
        {
            var bvm = new ImportProfileBuilderViewModel(req);
            bvm.ProfileName = "Created_In_Builder";
            bvm.SetOriginalSampleFile(@"C:\temp\created.csv");
            Assert.True(bvm.TrySave());
            return bvm.SavedProfile;
        });
        var managerVm = new ImportProfileManagerViewModel(store, _serializer, dialogs, createEditor);
        await managerVm.NewCommand.ExecuteAsync(null);
        Assert.Single(managerVm.Profiles);
        var created = managerVm.Selected!;
        Assert.Equal("Created_In_Builder", created.Name);

        // 3. Edit -> Cancel preserves original Profile
        var editCancelManager = new ImportProfileManagerViewModel(store, _serializer, dialogs, cancelEditor);
        await editCancelManager.EditCommand.ExecuteAsync(null);
        Assert.Equal("Created_In_Builder", store.Load(created.Id)!.Name);

        // 4. Edit -> Storage failure preserves original Profile
        var failingStore = new FailingUpdateStore(store, new UnauthorizedAccessException("Read-only folder"));
        var editValidEditor = new DelegateEditor(req =>
        {
            var bvm = new ImportProfileBuilderViewModel(req);
            bvm.ProfileName = "Updated_In_Builder";
            Assert.True(bvm.TrySave());
            return bvm.SavedProfile;
        });
        var failDialogs = new FakeManagerDialogs();
        var failManager = new ImportProfileManagerViewModel(failingStore, _serializer, failDialogs, editValidEditor);
        await failManager.EditCommand.ExecuteAsync(null);
        Assert.Single(failDialogs.Errors);
        Assert.Equal("Created_In_Builder", store.Load(created.Id)!.Name);

        // 5. Edit -> Save preserves Profile identity and refreshes list
        var editManager = new ImportProfileManagerViewModel(store, _serializer, dialogs, editValidEditor);
        await editManager.EditCommand.ExecuteAsync(null);
        Assert.Single(editManager.Profiles);
        Assert.Equal(created.Id, editManager.Selected!.Id);
        Assert.Equal("Updated_In_Builder", editManager.Selected.Name);
        Assert.Equal("Updated_In_Builder", store.Load(created.Id)!.Name);
    }

    [Theory]
    [InlineData(MissingValuePolicy.StopImport)]
    [InlineData(MissingValuePolicy.UseMissing)]
    [InlineData(MissingValuePolicy.ReplaceWithZero)]
    public void BuilderSupportsAllThreeMissingPoliciesAndExplicitBlankMarker(MissingValuePolicy policy)
    {
        var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = $"Policy_{policy}";
        vm.SetOriginalSampleFile(@"C:\temp\policy.csv");
        vm.IncludeBlankMissingMarker = true;
        vm.AddPresetMissingMarkerCommand.Execute("N/A");
        vm.AddPresetMissingMarkerCommand.Execute("*****");
        vm.MissingPolicy = policy;

        Assert.True(vm.TrySave());
        Assert.Equal(policy, vm.SavedProfile!.MissingValueRules.Policy);
        Assert.Equal(["", "N/A", "*****"], vm.SavedProfile.MissingValueRules.Markers);
    }

    [Fact]
    public void WizardStep1_RequiresOriginalSampleForNewProfile_AndDownstreamErrorsDoNotBlockEarlierSteps()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "Wizard_New";

        // Downstream errors on Step 4 & Step 5
        vm.BinColumn.HeaderName = string.Empty;
        vm.GoodBins.Clear();

        // Step 1 blocks Next without OriginalSampleFilePath
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);
        Assert.NotNull(vm.GeneralErrors);

        // Provide transient OriginalSampleFilePath -> Step 1 -> 2 -> 3 succeed despite Step 4/5 errors
        vm.SetOriginalSampleFile(@"C:\temp\553790_AAAA.01-0051_F1_1.Reg");
        Assert.False(vm.HasValidationErrors); // invalidated on change

        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);

        // Step 3 -> 4 succeeds; Step 4 -> 5 blocks because BinColumn.HeaderName is empty
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.ColumnMapping, vm.CurrentStep);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.ColumnMapping, vm.CurrentStep);
        Assert.NotNull(vm.ColumnsErrors);

        // Back preserves settings
        vm.BackCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
        Assert.Equal("Wizard_New", vm.ProfileName);
    }

    [Fact]
    public void Wizard_EditModeAllowsFreeStepJumpingWithoutSample_AndPreservesExistingMissingPolicy()
    {
        var baseProfile = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        baseProfile.ProfileName = "Existing_Profile";
        var existing = baseProfile.BuildProfile() with
        {
            MissingValueRules = new MissingValueRuleSet
            {
                Markers = [""],
                Policy = MissingValuePolicy.ReplaceWithZero
            }
        };
        baseProfile.Dispose();

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, existing));
        Assert.True(editVm.IsEditMode);
        Assert.False(editVm.IsOriginalSampleRequired);
        Assert.Null(editVm.OriginalSampleFilePath);
        Assert.Equal(MissingValuePolicy.ReplaceWithZero, editVm.MissingPolicy);
        Assert.True(editVm.IsStepAccessible(ProfileBuilderStep.BinRulesAndValidation));

        editVm.GoToStepCommand.Execute(ProfileBuilderStep.BinRulesAndValidation);
        Assert.Equal(ProfileBuilderStep.BinRulesAndValidation, editVm.CurrentStep);
        Assert.True(editVm.TrySave());
        Assert.Equal(MissingValuePolicy.ReplaceWithZero, editVm.SavedProfile!.MissingValueRules.Policy);
    }

    [Fact]
    public void WizardStep1_AutoSuggestsSimpleAndCompoundExtensions_RejectsInvalidOrDuplicate_AndKeepsSamplesTransient()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "Transient_Sample_Test";
        Assert.Equal(MissingValuePolicy.UseMissing, vm.MissingPolicy);
        Assert.Contains("numeric 0", vm.MissingPolicyNote, StringComparison.OrdinalIgnoreCase);

        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg.zip");
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R1_1.Reg");

        Assert.Contains(".Reg.zip", vm.AcceptedExtensions);
        Assert.Contains(".Reg", vm.AcceptedExtensions);

        // Invalid extension rejected
        vm.NewExtensionText = "bad*ext";
        vm.AddExtensionCommand.Execute(null);
        Assert.True(vm.HasExtensionInputError);
        Assert.Equal("bad*ext", vm.NewExtensionText);

        // Duplicate extension rejected (case-insensitive)
        vm.NewExtensionText = ".reg";
        vm.AddExtensionCommand.Execute(null);
        Assert.True(vm.HasExtensionInputError);

        // Transient sample paths are not serialized into ImportProfile
        var json = System.Text.Json.JsonSerializer.Serialize(vm.BuildProfile());
        Assert.DoesNotContain(@"C:\samples", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("553790_AAAA", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreateMode_CannotBypassRequiredOriginalSampleThroughSaveOrStepNavigation()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "NoSample_Bypass_Attempt";

        // Cannot jump to Step 5 in Create mode before reaching it
        vm.GoToStepCommand.Execute(ProfileBuilderStep.BinRulesAndValidation);
        Assert.Equal(ProfileBuilderStep.SampleFile, vm.CurrentStep);

        // Cannot bypass via TrySave() either
        Assert.False(vm.TrySave());
        Assert.Null(vm.SavedProfile);
        Assert.NotNull(vm.GeneralErrors);

        // Clearing an already-set Original Sample also blocks Save
        vm.SetOriginalSampleFile(@"C:\samples\sample.csv");
        Assert.True(vm.TrySave());
        vm.ClearOriginalSampleFile();
        Assert.False(vm.TrySave());
        Assert.Null(vm.SavedProfile);
    }

    [Fact]
    public void EditModeWithoutSample_StillRequiresFullProfileValidationOnSave()
    {
        var baseProfile = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        baseProfile.ProfileName = "Editable_Profile";
        var existing = baseProfile.BuildProfile();
        baseProfile.Dispose();

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, existing));
        editVm.GoodBins.Clear(); // invalid BinRules on Step 5

        Assert.False(editVm.TrySave());
        Assert.Null(editVm.SavedProfile);
        Assert.NotNull(editVm.BinMissingErrors);
    }

    [Fact]
    public async Task PreviewSampleSelectionAndClearing_SyncWithStep1OriginalSample_AndInvalidateStaleState()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux02-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var sample1 = Path.Combine(dir, "LOT1_F1_1.Reg");
            File.WriteAllText(sample1, "NO. BIN SITE ,P1\n1 1 0 1 ,1.0\n");

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "Sync_Test";

            // Simulate user selecting a file via the Preview bar -> syncs to Step 1 OriginalSampleFilePath
            vm.Preview.SetSampleFile(sample1);
            await vm.Preview.CurrentRefreshTask;

            Assert.Equal(sample1, vm.OriginalSampleFilePath);
            Assert.Contains(".Reg", vm.AcceptedExtensions);
            Assert.NotEmpty(vm.Preview.PreviewTableRows);

            // Trigger validation error, then clear Original Sample -> clears Preview & invalidates validation
            vm.GoodBins.Clear();
            Assert.False(vm.TrySave());
            Assert.True(vm.HasValidationErrors);

            vm.ClearOriginalSampleFile();
            Assert.Null(vm.Preview.SampleFilePath);
            Assert.Empty(vm.Preview.PreviewTableRows);
            Assert.Empty(vm.Preview.PreviewColumns);
            Assert.False(vm.HasValidationErrors);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Step2VisualFilename_CoversRegSamplesCompoundExtensionsDotsInLotId_AndExplicitSuggestions()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "UX03_Reg";
        vm.SegmentDelimitersText = "_";

        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg");
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R1_1.Reg");

        Assert.Equal(4, vm.VisualSegments.Count);
        Assert.Equal("553790", vm.VisualSegments[0].Text);
        Assert.Equal("AAAA.01-0051", vm.VisualSegments[1].Text);
        Assert.Equal("F1", vm.VisualSegments[2].Text);
        Assert.Equal("F1R1", vm.VisualSegments[2].RetestText);
        Assert.Equal("1", vm.VisualSegments[3].Text);

        // Suggestion must NOT auto-overwrite existing draft rules before user confirmation
        Assert.True(vm.HasSuggestedFilenameRules);
        Assert.Equal(1, vm.LotIdField.SegmentPosition);

        // User confirms suggestion
        vm.ApplySuggestedFilenameRulesCommand.Execute(null);
        Assert.Equal(2, vm.LotIdField.SegmentPosition);
        Assert.True(vm.OriginalIdentification.IsSuccess);
        Assert.Equal("AAAA.01-0051", vm.OriginalIdentification.LotId);
        Assert.Equal("F1", vm.OriginalIdentification.TestStage);
        Assert.Equal("Original", vm.OriginalIdentification.Role);
        Assert.Equal("1", vm.OriginalIdentification.FilePart);

        Assert.True(vm.RetestIdentification.IsSuccess);
        Assert.Equal("AAAA.01-0051", vm.RetestIdentification.LotId);
        Assert.Equal("F1", vm.RetestIdentification.TestStage);
        Assert.Equal("Retest", vm.RetestIdentification.Role);
        Assert.Equal("1", vm.RetestIdentification.RetestRound);
        Assert.Equal("1", vm.RetestIdentification.FilePart);

        // Compound .Reg.zip with RT2 Part 2
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R2_2.Reg.zip");
        Assert.Contains(".Reg.zip", vm.AcceptedExtensions);
        Assert.True(vm.RetestIdentification.IsSuccess);
        Assert.Equal("2", vm.RetestIdentification.RetestRound);
        Assert.Equal("2", vm.RetestIdentification.FilePart);
    }

    [Fact]
    public void Step2VisualFilename_CoversF1B45678R1Convention_SharedSegments_AndAdvancedRulePreservation()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "UX03_SharedSeg";
        vm.SegmentDelimitersText = "_";

        // Configure advanced rules: FixedRange for TestStage and MarkerAfter for RetestRound sharing segment 1
        vm.TestStageField.Kind = FilenameFieldKind.FixedRange;
        vm.TestStageField.StartPosition = 1;
        vm.TestStageField.Length = 2;
        vm.TestStageField.SegmentPosition = 2;

        vm.RetestRoleField.IsEnabled = true;
        vm.RetestRoleField.Kind = FilenameFieldKind.WholeSegment;
        vm.RetestRoleField.SegmentPosition = 1;
        vm.RetestMarker = "R";

        vm.RetestRoundField.IsEnabled = true;
        vm.RetestRoundField.Kind = FilenameFieldKind.MarkerAfter;
        vm.RetestRoundField.Marker = "R";
        vm.RetestRoundField.SegmentPosition = 1;

        vm.LotIdField.Kind = FilenameFieldKind.FixedRange;
        vm.LotIdField.StartPosition = 3;
        vm.LotIdField.Length = 6;
        vm.LotIdField.SegmentPosition = 1;

        vm.SetOriginalSampleFile(@"C:\samples\F1B45678.csv");
        vm.SetRetestSampleFile(@"C:\samples\F1B45678R1.csv");

        // Reassign TestStage to segment 1 via visual click -> preserves FixedRange!
        vm.SelectedAssignmentRole = FilenameAssignmentRole.TestStage;
        vm.AssignSegmentToSelectedRoleCommand.Execute(vm.VisualSegments[0]);

        Assert.Equal(FilenameFieldKind.FixedRange, vm.TestStageField.Kind);
        Assert.Equal(1, vm.TestStageField.SegmentPosition);
        // All 4 roles share segment 1
        Assert.Contains("Lot ID", vm.VisualSegments[0].AssignedRolesBadge);
        Assert.Contains("Stage", vm.VisualSegments[0].AssignedRolesBadge);
        Assert.Contains("Role", vm.VisualSegments[0].AssignedRolesBadge);
        Assert.Contains("Round", vm.VisualSegments[0].AssignedRolesBadge);

        Assert.True(vm.OriginalIdentification.IsSuccess);
        Assert.Equal("B45678", vm.OriginalIdentification.LotId);
        Assert.Equal("F1", vm.OriginalIdentification.TestStage);
        Assert.Equal("Original", vm.OriginalIdentification.Role);

        Assert.True(vm.RetestIdentification.IsSuccess);
        Assert.Equal("B45678", vm.RetestIdentification.LotId);
        Assert.Equal("F1", vm.RetestIdentification.TestStage);
        Assert.Equal("Retest", vm.RetestIdentification.Role);
        Assert.Equal("1", vm.RetestIdentification.RetestRound);
    }

    [Fact]
    public void Step2VisualFilename_SampleClearAndEditWithoutSamples_WorkCleanly()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "UX03_Clear";
        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg");
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R1_1.Reg");
        Assert.NotEmpty(vm.VisualSegments);

        vm.ClearOriginalSampleFile();
        vm.ClearRetestSampleFile();
        Assert.Empty(vm.VisualSegments);
        Assert.False(vm.OriginalIdentification.HasSample);
        Assert.False(vm.RetestIdentification.HasSample);

        // Edit existing profile without samples
        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg");
        var saved = vm.BuildProfile();
        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, saved));
        editVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, editVm.CurrentStep);
        Assert.Empty(editVm.VisualSegments);
        Assert.False(editVm.OriginalIdentification.HasSample);
        Assert.True(editVm.TrySave());
    }

    [Fact]
    public void Step2_MisclassifiedOrInvalidSample_BlocksNext_WhileEditWithoutSampleSucceeds()
    {
        using var vm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        vm.ProfileName = "UX03_RoleCheck";
        vm.SegmentDelimitersText = "_";
        vm.LotIdField.Kind = FilenameFieldKind.WholeSegment;
        vm.LotIdField.SegmentPosition = 2;
        vm.TestStageField.Kind = FilenameFieldKind.FixedRange;
        vm.TestStageField.SegmentPosition = 3;
        vm.TestStageField.StartPosition = 1;
        vm.TestStageField.Length = 2;
        vm.RetestRoleField.IsEnabled = true;
        vm.RetestRoleField.Kind = FilenameFieldKind.WholeSegment;
        vm.RetestRoleField.SegmentPosition = 3;
        vm.RetestMarker = "R";

        // Pass a Retest file as Original -> must be flagged as misclassified and block Next on Step 2
        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R1_1.Reg");
        vm.NextCommand.Execute(null); // Step 1 -> Step 2
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
        Assert.False(vm.OriginalIdentification.IsSuccess);
        Assert.Contains("Original", vm.OriginalIdentification.StatusText, StringComparison.Ordinal);

        vm.NextCommand.Execute(null); // Blocked on Step 2
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
        Assert.NotNull(vm.FilenameErrors);

        // Fix Original, but pass an Original file as Retest -> also flagged and blocked
        vm.SetOriginalSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_1.Reg");
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1_2.Reg");
        Assert.True(vm.OriginalIdentification.IsSuccess);
        Assert.False(vm.RetestIdentification.IsSuccess);
        Assert.Contains("Retest", vm.RetestIdentification.StatusText, StringComparison.Ordinal);

        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
        Assert.NotNull(vm.FilenameErrors);

        // Valid Original + Retest -> advances to Step 3
        vm.SetRetestSampleFile(@"C:\samples\553790_AAAA.01-0051_F1R1_1.Reg");
        Assert.True(vm.RetestIdentification.IsSuccess);
        vm.NextCommand.Execute(null);
        Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
    }

    [Fact]
    public void Step2_StructuredAndRegexProfiles_SurviveSaveAndReopenWithoutUnintendedChanges()
    {
        using var regexVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        regexVm.ProfileName = "UX03_Regex_Survive";
        regexVm.SetOriginalSampleFile(@"C:\samples\LOTX_F1.csv");
        regexVm.FilenameMode = FilenameRuleMode.Regex;
        regexVm.AdvancedRegexPattern = @"^(?<lot>[A-Z0-9]+)_(?<stage>F\d+)$";
        Assert.True(regexVm.TrySave());

        var store = new JsonImportProfileStore(_storeDir);
        store.Create(regexVm.SavedProfile!);
        var reloaded = store.Load(regexVm.SavedProfile!.Id)!;

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, reloaded));
        editVm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);
        Assert.Equal(FilenameRuleMode.Regex, editVm.FilenameMode);
        Assert.Equal(@"^(?<lot>[A-Z0-9]+)_(?<stage>F\d+)$", editVm.AdvancedRegexPattern);
        Assert.True(editVm.TrySave());
        Assert.Equal(FilenameRuleMode.Regex, editVm.SavedProfile!.FilenameRules.Mode);
        Assert.Equal(@"^(?<lot>[A-Z0-9]+)_(?<stage>F\d+)$", editVm.SavedProfile.FilenameRules.AdvancedRegexPattern);
    }
}
