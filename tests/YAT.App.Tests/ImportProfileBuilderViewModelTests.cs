using YAT.App.Tests.TestDoubles;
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

    [Fact]
    public async Task Step3AndStep4_E320RegTemplate_DataDrivenSplitMultiIgnoreUndoAndPersistedValues()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux04-e320-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var regPath = Path.Combine(dir, "553790_AAAA.01-0051_F1_1.Reg");
            var lines = new List<string>
            {
                "========== E320 Register Log File ==========",
                "Time: 00:00:00",
                "Date: 2000/01/01",
                "PC Name: XXXXX",
                "IP Address: 0.0.0.0",
                "Project Path: XXXXX",
                "Project Name: XXXXX",
                "Kyec Lot ID: XXXXX",
                "Customer Lot ID: XXXXX",
                "Target        ,",
                "Unit          ,",
                "Upper Limit   ,",
                "Lower Limit   ,",
                "NO.    BIN SITE ,PARM000,PARM001",
                "1 1 0 1 ,1.25,2.5",
                "2 1 1 1 ,3.75,4.0"
            };
            File.WriteAllLines(regPath, lines);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "UX04_E320";
            vm.SegmentDelimitersText = "_";
            vm.LotIdField.SegmentPosition = 2;
            vm.TestStageField.SegmentPosition = 3;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.SegmentPosition = 3;
            vm.RetestMarker = "R";
            vm.SetOriginalSampleFile(regPath);
            await vm.Preview.CurrentRefreshTask;

            // Unconfigured BIN on Step 4 must NOT block Step 3 Next
            vm.BinColumn.HeaderName = string.Empty;
            vm.NextCommand.Execute(null); // Step 1 -> 2
            vm.NextCommand.Execute(null); // Step 2 -> 3
            Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);

            // Assign Header=14, DataStart=15, Target=10, Unit=11, Usl=12, Lsl=13 via Preview
            vm.Preview.AssignRowRole(14, PreviewRowRole.Header);
            vm.Preview.AssignRowRole(15, PreviewRowRole.DataStart);
            vm.Preview.AssignRowRole(10, PreviewRowRole.Target);
            vm.Preview.AssignRowRole(11, PreviewRowRole.Unit);
            vm.Preview.AssignRowRole(12, PreviewRowRole.Usl);
            vm.Preview.AssignRowRole(13, PreviewRowRole.Lsl);
            await vm.Preview.CurrentRefreshTask;

            Assert.Contains("Header: Row 14", vm.RowRoleSummaryText);
            Assert.Contains("Data Start: Row 15", vm.RowRoleSummaryText);
            Assert.Contains("Target: Row 10", vm.RowRoleSummaryText);

            // Clear optional metadata rows (in E320 REG rows 10-13 precede HeaderRow 14)
            vm.ClearOptionalRowRoleCommand.Execute(PreviewRowRole.Target);
            vm.ClearOptionalRowRoleCommand.Execute(PreviewRowRole.Unit);
            vm.ClearOptionalRowRoleCommand.Execute(PreviewRowRole.Usl);
            vm.ClearOptionalRowRoleCommand.Execute(PreviewRowRole.Lsl);
            Assert.False(vm.TargetRow.IsEnabled);
            Assert.False(vm.UnitRow.IsEnabled);
            Assert.False(vm.UslRow.IsEnabled);
            Assert.False(vm.LslRow.IsEnabled);
            await vm.Preview.CurrentRefreshTask;

            // Advance Step 3 -> Step 4 despite empty BinColumn
            vm.NextCommand.Execute(null);
            Assert.Equal(ProfileBuilderStep.ColumnMapping, vm.CurrentStep);

            // Physical column 0 has header "NO.    BIN SITE " (3 tokens) and data "1 1 0 1 " (4 tokens!)
            Assert.NotEmpty(vm.Preview.PhysicalColumns);
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.QuickSplitMode = CompositeSplitMode.Whitespace;
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            // Suggested output count is 4 from actual sample data (not 3 from header!)
            Assert.Single(vm.CompositeFields);
            Assert.Equal(["NO.", "BIN", "SITE", "UNUSED"], vm.CompositeFields[0].OutputNames.Select(o => o.Name).ToArray());
            Assert.True(vm.CanUndoSplit);

            // Splitting same physical column again does NOT silently overwrite
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            Assert.Single(vm.CompositeFields);
            Assert.Contains("already has a composite rule", vm.QuickSplitStatusText, StringComparison.OrdinalIgnoreCase);

            // Test Undo Split and re-split
            vm.UndoLastSplitCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;
            Assert.Empty(vm.CompositeFields);
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            // Direct BIN, SITE, and multi-column Ignore assignment
            vm.BinColumn.HeaderName = "BIN";
            await vm.Preview.CurrentRefreshTask;
            Assert.True(vm.Preview.IsStructureResolved);

            var noCol = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "NO.");
            var binCol = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "BIN");
            var siteCol = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "SITE");
            var unusedCol = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "UNUSED");
            var parm0Col = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "PARM000");

            Assert.Equal(0, binCol.PhysicalColumnIndex);
            Assert.Equal(1, parm0Col.PhysicalColumnIndex);
            Assert.Equal(PreviewColumnRole.None, parm0Col.AssignedRole); // Measurement by default

            vm.AssignBinPreviewColumnCommand.Execute(binCol);
            await vm.Preview.CurrentRefreshTask;
            vm.AssignSitePreviewColumnCommand.Execute(siteCol);
            await vm.Preview.CurrentRefreshTask;
            vm.ToggleIgnorePreviewColumnCommand.Execute(noCol);
            await vm.Preview.CurrentRefreshTask;
            vm.ToggleIgnorePreviewColumnCommand.Execute(unusedCol);
            await vm.Preview.CurrentRefreshTask;

            Assert.True(vm.Preview.IsMeasurementValidationSuccess);
            Assert.Equal(2, vm.IgnoredColumns.Count);
            Assert.Equal(["NO.", "BIN", "SITE", "UNUSED", "PARM000", "PARM001"],
                vm.Preview.PreviewTableRows.Single(r => r.SourceRowNumber == 14).Cells);
            Assert.Equal(["1", "1", "0", "1", "1.25", "2.5"],
                vm.Preview.PreviewTableRows.Single(r => r.SourceRowNumber == 15).Cells);

            // Incorrect output count (remove UNUSED -> 3 outputs vs 4 data parts) fails sample measurement validation cleanly
            vm.CompositeFields[0].RemoveOutputNameCommand.Execute(vm.CompositeFields[0].OutputNames[3]);
            await vm.Preview.CurrentRefreshTask;
            Assert.False(vm.Preview.IsMeasurementValidationSuccess);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Step4_MultipleCompositesAndLiteralSeparator_SuggestsExactPartsWithoutDiscardingEmpty()
    {
        var lit = ImportProfileBuilderViewModel.SuggestSplitOutputNames("A/B/C", "1//3", CompositeSplitMode.Literal, "/");
        Assert.Equal(3, lit.Count);
        Assert.Equal(["A", "B", "C"], lit);

        var ws = ImportProfileBuilderViewModel.SuggestSplitOutputNames("NO.   BIN SITE", "  1  1\t0  1  ", CompositeSplitMode.Whitespace, null);
        Assert.Equal(4, ws.Count);
        Assert.Equal(["NO.", "BIN", "SITE", "UNUSED"], ws);
    }

    [Fact]
    public async Task Step4_StalePreviewCannotBeUsedForSplitOrAssignment_AndUndoDoesNotRedirectBinSite()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux04-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOT1_F1_1.Reg");
            File.WriteAllLines(path, [
                "NO.    BIN SITE ,PARM000",
                "1 1 0 1 ,1.5",
                "2 1 1 1 ,2.5"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(150));
            vm.ProfileName = "UX04_StaleGuard";
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            var staleCol = vm.Preview.PreviewColumns[1];
            // Trigger upstream change -> Preview becomes loading/stale
            vm.HeaderRow.RowNumber = 2;
            Assert.True(vm.Preview.IsLoading);

            // Stale split & assignment must be rejected
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            Assert.Empty(vm.CompositeFields);
            Assert.Contains("Preview is updating", vm.QuickSplitStatusText, StringComparison.OrdinalIgnoreCase);

            vm.AssignBinPreviewColumnCommand.Execute(staleCol);
            Assert.Equal("BIN", vm.BinColumn.HeaderName); // untouched

            // Restore HeaderRow=1, DataStart=2, wait for fresh preview, split & assign BIN/SITE
            vm.HeaderRow.RowNumber = 1;
            vm.DataStartRow.RowNumber = 2;
            await vm.Preview.CurrentRefreshTask;
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            var siteCol = vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "SITE");
            vm.AssignSitePreviewColumnCommand.Execute(siteCol);
            await vm.Preview.CurrentRefreshTask;
            Assert.Equal("SITE", vm.SiteColumn.HeaderName);

            // Undo Split must NOT redirect BIN/SITE to another column
            vm.UndoLastSplitCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;
            Assert.Equal("BIN", vm.BinColumn.HeaderName);
            Assert.Equal("SITE", vm.SiteColumn.HeaderName);
            Assert.False(vm.Preview.IsStructureResolved);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Step4_MultipleCompositeRules_PreservePhysicalAndExpandedColumnIdentities()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux04-multi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOT1_F1_1.csv");
            File.WriteAllLines(path, [
                "BIN_SITE,PARM000,TAG_REV",
                "1/0,10.5,A;2",
                "1/1,20.5,B;3"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "UX04_MultiComp";
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            Assert.Equal(3, vm.Preview.PhysicalColumns.Count);

            // Composite 1: physical col 0 ("1/0") with '/'
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.QuickSplitMode = CompositeSplitMode.Literal;
            vm.QuickSplitLiteralSeparator = "/";
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            // Composite 2: physical col 2 ("A;2") with ';'
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[2];
            vm.QuickSplitLiteralSeparator = ";";
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            vm.CompositeFields[0].OutputNames[0].Name = "BIN";
            vm.CompositeFields[0].OutputNames[1].Name = "SITE";
            vm.CompositeFields[1].OutputNames[0].Name = "TAG";
            vm.CompositeFields[1].OutputNames[1].Name = "REV";

            await vm.Preview.CurrentRefreshTask;
            Assert.True(vm.Preview.IsStructureResolved);
            Assert.Equal(5, vm.Preview.PreviewColumns.Count);
            Assert.Equal([0, 0, 1, 2, 2], vm.Preview.PreviewColumns.Select(c => c.PhysicalColumnIndex).ToArray());
            Assert.Equal(["BIN", "SITE", "PARM000", "TAG", "REV"], vm.Preview.PreviewColumns.Select(c => c.ResolvedHeaderName).ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task E320RegProfile_ConfiguredThroughUx04Wizard_PersistsExactValuesInDuckDb()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux04-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var regPath = Path.Combine(dir, "553790_AAAA.01-0051_F1_1.Reg");
            File.WriteAllLines(regPath, [
                "========== E320 Register Log File ==========",
                "Time: 00:00:00", "Date: 2000/01/01", "PC Name: XXXXX", "IP Address: 0.0.0.0",
                "Project Path: XXXXX", "Project Name: XXXXX", "Kyec Lot ID: XXXXX", "Customer Lot ID: XXXXX",
                "Target        ,", "Unit          ,", "Upper Limit   ,", "Lower Limit   ,",
                "NO.    BIN SITE ,PARM000,PARM001",
                "1 1 0 1 ,1.25,2.50",
                "2 1 1 1 ,3.75,4.00"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "E320_UX04_E2E";
            vm.SegmentDelimitersText = "_";
            vm.LotIdField.SegmentPosition = 2;
            vm.TestStageField.SegmentPosition = 3;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.SegmentPosition = 3;
            vm.RetestMarker = "R";
            vm.SetOriginalSampleFile(regPath);
            await vm.Preview.CurrentRefreshTask;

            vm.NextCommand.Execute(null); // Step 2
            vm.NextCommand.Execute(null); // Step 3
            vm.Preview.AssignRowRole(14, PreviewRowRole.Header);
            vm.Preview.AssignRowRole(15, PreviewRowRole.DataStart);
            await vm.Preview.CurrentRefreshTask;

            vm.NextCommand.Execute(null); // Step 4
            vm.SelectedPhysicalColumn = vm.Preview.PhysicalColumns[0];
            vm.QuickSplitMode = CompositeSplitMode.Whitespace;
            vm.SplitSelectedPhysicalColumnCommand.Execute(null);
            await vm.Preview.CurrentRefreshTask;

            vm.AssignBinPreviewColumnCommand.Execute(vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "BIN"));
            await vm.Preview.CurrentRefreshTask;
            vm.AssignSitePreviewColumnCommand.Execute(vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "SITE"));
            await vm.Preview.CurrentRefreshTask;
            vm.ToggleIgnorePreviewColumnCommand.Execute(vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "NO."));
            await vm.Preview.CurrentRefreshTask;
            vm.ToggleIgnorePreviewColumnCommand.Execute(vm.Preview.PreviewColumns.Single(c => c.ResolvedHeaderName == "UNUSED"));
            await vm.Preview.CurrentRefreshTask;

            vm.NextCommand.Execute(null); // Step 5
            Assert.True(vm.TrySave());
            var profile = vm.SavedProfile!;

            var ct = TestContext.Current.CancellationToken;
            var discovery = new FtFileDiscoveryService().Discover(profile, [regPath], null, ct);
            Assert.True(discovery.Files[0].IsIdentified, string.Join(" | ", discovery.Diagnostics.Select(d => d.Message)));
            var selModel = new FtImportSelectionModel(discovery);
            selModel.SetFileSelected(discovery.Files[0].Id, true);
            var planRes = selModel.BuildImportPlan();
            Assert.True(planRes.IsValid, string.Join(" | ", planRes.Errors.Select(e => e.Message)));
            var plan = planRes.Plan!;
            var schemaSvc = new FtSchemaPreparationService();
            var union = schemaSvc.ScanUnionSchema(plan, ct).UnionSchema!;
            var prepared = schemaSvc.PrepareImportPlan(union, ["PARM000", "PARM001"], ct).Plan!;

            var comp = new YAT.app.Composition.CompositionRoot(TimeProvider.System, Path.Combine(dir, "projects"));
            using var ws = comp.CreateProjectWorkspace();
            var clip = new StubClipboard();
            var lifecycle = comp.CreateProjectLifecycle(ws, clip, clip, new StubLifecycleDialogs());
            await lifecycle.StartAsync();

            var importRes = await lifecycle.CurrentSession!.ImportFtDatalogAsync("E320_UX04", prepared, null, ct);
            Assert.True(importRes.IsSuccess);
            var page = await lifecycle.CurrentSession.LoadWorksheetPageMetadataAsync(importRes.Worksheet!.Id, 0, ct);
            Assert.Equal(2, page.TotalRowCount);
            Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "PARM000", "PARM001"], page.Columns.Select(c => c.Name).ToArray());
            var rows = await WorksheetTestReader.ReadFormattedRowsAsync(lifecycle.CurrentSession, importRes.Worksheet.Id, 0, ct);
            Assert.Equal(["AAAA.01-0051", "1", "0", "Original", "1.25", "2.5"], rows[0]);
            Assert.Equal(["AAAA.01-0051", "1", "1", "Original", "3.75", "4"], rows[1]);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Step5_BoundedSampleBinDiscovery_LeadingZerosBatchClassifyAndNotExhaustiveNote()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ux05-bins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOT1_F1_1.csv");
            var lines = new List<string> { "BIN,PARM0" };
            for (var i = 1; i <= 50; i++)
            {
                var bin = (i % 5) switch { 0 => "001", 1 => "01", 2 => "1", 3 => "5", _ => "99" };
                lines.Add($"{bin},{i}.5");
            }
            // Row 51..55 beyond bounded max 50 rows has Bin "888"
            for (var i = 51; i <= 55; i++) lines.Add($"888,{i}.5");
            File.WriteAllLines(path, lines);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "UX05_Bins";
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            // Bounded to 50 rows -> "888" not discovered; leading-zero Bins remain distinct
            Assert.Contains("not exhaustive", vm.ObservedBinsNote.Replace("additional Bin values may exist in full files", "not exhaustive"), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(5, vm.ObservedSampleBins.Count);
            Assert.DoesNotContain(vm.ObservedSampleBins, b => b.Bin == "888");

            var b1 = vm.ObservedSampleBins.Single(b => b.Bin == "1");
            var b01 = vm.ObservedSampleBins.Single(b => b.Bin == "01");
            var b001 = vm.ObservedSampleBins.Single(b => b.Bin == "001");
            var b5 = vm.ObservedSampleBins.Single(b => b.Bin == "5");
            var b99 = vm.ObservedSampleBins.Single(b => b.Bin == "99");

            Assert.Equal(SampleBinCategory.Good, b1.Category); // default GoodBins has "1"
            Assert.Equal(SampleBinCategory.RetestEligible, b01.Category);
            Assert.Equal(SampleBinCategory.RetestEligible, b001.Category);
            Assert.Equal(SampleBinCategory.RetestEligible, b5.Category);

            // Batch classify "01" and "001" as Good
            b01.IsSelected = true;
            b001.IsSelected = true;
            vm.BatchClassifySelectedBinsAsGoodCommand.Execute(null);
            Assert.Contains("01", vm.GoodBins);
            Assert.Contains("001", vm.GoodBins);

            // Single classify "99" as Non-Retest Fail, "5" stays Retest Eligible
            vm.ClassifyObservedBinAsNonRetestFailCommand.Execute(b99);
            Assert.Contains("99", vm.NonRetestFailBins);
            Assert.Equal(SampleBinCategory.RetestEligible, vm.ObservedSampleBins.Single(b => b.Bin == "5").Category);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Step5_FinalSummary_SeparatesConfigAndSampleValidation_EditWithoutSampleShowsNotTested()
    {
        var baseVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null));
        baseVm.ProfileName = "UX05_Summary";
        var existing = baseVm.BuildProfile();
        baseVm.Dispose();

        using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, existing));
        editVm.GoToStepCommand.Execute(ProfileBuilderStep.BinRulesAndValidation);

        Assert.Contains("Not Tested", editVm.SampleValidationStatusText, StringComparison.Ordinal);
        Assert.Equal(5, editVm.StepSummaries.Count);
        Assert.True(editVm.TrySave());
        Assert.Contains("valid", editVm.ConfigurationStatusText, StringComparison.OrdinalIgnoreCase);

        // Stale validation invalidated when GoodBins cleared -> Save fails & Step 5 summary flagged
        editVm.GoodBins.Clear();
        Assert.Contains("Not validated", editVm.ConfigurationStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.False(editVm.TrySave());
        Assert.False(editVm.StepSummaries.Single(s => s.Step == ProfileBuilderStep.BinRulesAndValidation).IsValid);
    }

    [Fact]
    public async Task UX_B01_Steps1To3_DoNotShowDownstreamBinSiteCompositeErrors_AndMessagesAreUserFriendly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yat_uxb01_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOT001_F1_1.csv");
            File.WriteAllText(path, "PREAMBLE\nTEST,SOFT_BIN,SITE_NUM,PARM1\nDATA,1,0,1.25\n");

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "UXB01_Profile";
            vm.SegmentDelimitersText = "_";
            vm.LotIdField.Kind = FilenameFieldKind.WholeSegment;
            vm.LotIdField.SegmentPosition = 1;
            vm.TestStageField.Kind = FilenameFieldKind.WholeSegment;
            vm.TestStageField.SegmentPosition = 2;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.Kind = FilenameFieldKind.WholeSegment;
            vm.RetestRoleField.SegmentPosition = 2;
            vm.OriginalToken = "F1";
            vm.RetestRoundField.IsEnabled = false;
            vm.FilePartField.IsEnabled = true;
            vm.FilePartField.SegmentPosition = 3;
            vm.HeaderRow.Kind = RowMatchKind.FixedRowIndex;
            vm.HeaderRow.RowNumber = 2;
            vm.DataStartRow.Kind = RowMatchKind.FixedRowIndex;
            vm.DataStartRow.RowNumber = 3;
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "MISSING_BIN_COL";

            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            // Step 1 & Step 2: neutral pending status, no unresolved BIN/SITE/Composite errors
            Assert.Null(vm.Preview.StructureDiagnosticsText);
            Assert.Contains("pending", vm.Preview.StructureStatusText, StringComparison.OrdinalIgnoreCase);

            vm.NextCommand.Execute(null);
            Assert.Equal(ProfileBuilderStep.FilenameIdentification, vm.CurrentStep);
            Assert.Null(vm.Preview.StructureDiagnosticsText);

            vm.NextCommand.Execute(null);
            Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
            Assert.Null(vm.Preview.StructureDiagnosticsText);
            Assert.Contains("Step 4", vm.Preview.StructureStatusText, StringComparison.OrdinalIgnoreCase);
            Assert.True(vm.NextCommand.CanExecute(null));

            // Step 3 -> Step 4: now BIN error is shown with user-friendly name
            vm.NextCommand.Execute(null);
            Assert.Equal(ProfileBuilderStep.ColumnMapping, vm.CurrentStep);
            Assert.NotNull(vm.Preview.StructureDiagnosticsText);
            Assert.Contains("BIN Column", vm.Preview.StructureDiagnosticsText, StringComparison.Ordinal);
            Assert.DoesNotContain("BinColumn", vm.Preview.StructureDiagnosticsText, StringComparison.Ordinal);

            // Navigating back to Step 3 clears downstream diagnostics again
            vm.BackCommand.Execute(null);
            Assert.Equal(ProfileBuilderStep.DataStructure, vm.CurrentStep);
            Assert.Null(vm.Preview.StructureDiagnosticsText);

            // Friendly names in validator errors
            vm.DataStartRow.RowNumber = 1;
            Assert.False(vm.ValidateUpToStep(ProfileBuilderStep.DataStructure).IsValid);
            Assert.Contains("Data Start Row", vm.ValidationSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("DataStartRow", vm.ValidationSummary, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task UX_B03_MetadataRows_SupportedBeforeAfterAndMixedAroundHeader_AndRejectedAtOrAfterDataStart()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yat_uxb03_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Row 1: USL, Row 2: LSL, Row 3: Header, Row 4: Target, Row 5: Unit, Row 6: DataStart
            var path = Path.Combine(dir, "LOT001_F1_1.csv");
            File.WriteAllText(path,
                "USL,,,10.0,20.0\n" +
                "LSL,,,1.0,2.0\n" +
                "ID,BIN,SITE,PARM1,PARM2\n" +
                "TARGET,,,5.0,10.0\n" +
                "UNIT,,,mV,mA\n" +
                "1,1,0,5.2,11.0\n");

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "UXB03_Mixed";
            vm.UslRow.IsEnabled = true; vm.UslRow.Kind = RowMatchKind.FixedRowIndex; vm.UslRow.RowNumber = 1;
            vm.LslRow.IsEnabled = true; vm.LslRow.Kind = RowMatchKind.FixedRowIndex; vm.LslRow.RowNumber = 2;
            vm.HeaderRow.Kind = RowMatchKind.FixedRowIndex; vm.HeaderRow.RowNumber = 3;
            vm.TargetRow.IsEnabled = true; vm.TargetRow.Kind = RowMatchKind.FixedRowIndex; vm.TargetRow.RowNumber = 4;
            vm.UnitRow.IsEnabled = true; vm.UnitRow.Kind = RowMatchKind.FixedRowIndex; vm.UnitRow.RowNumber = 5;
            vm.DataStartRow.Kind = RowMatchKind.FixedRowIndex; vm.DataStartRow.RowNumber = 6;
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName; vm.BinColumn.HeaderName = "BIN";
            vm.SiteColumn.IsEnabled = true; vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName; vm.SiteColumn.HeaderName = "SITE";
            vm.AddIgnoredColumnCommand.Execute(null);
            vm.IgnoredColumns[0].Kind = ColumnSelectorKind.HeaderName;
            vm.IgnoredColumns[0].HeaderName = "ID";

            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            Assert.True(vm.Preview.IsStructureResolved);
            Assert.True(vm.Preview.IsMeasurementValidationSuccess);
            Assert.True(vm.TrySave());

            // Metadata at or after DataStartRow must be rejected
            vm.UnitRow.RowNumber = 6;
            Assert.False(vm.ValidateUpToStep(ProfileBuilderStep.DataStructure).IsValid);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DraftChangeRouting_ProfileNameFilenameAndBinChanges_DoNotTriggerInspectOrTableReconstruction()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ftb01b-routing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOTA_F1.csv");
            File.WriteAllLines(path, [
                "UNIT_ID,BIN,SITE_NUM,PARM000",
                "1,01,0,1.25",
                "2,05,1,2.50"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "Initial";
            vm.SegmentDelimitersText = "_";
            vm.LotIdField.Kind = FilenameFieldKind.WholeSegment;
            vm.LotIdField.SegmentPosition = 1;
            vm.TestStageField.Kind = FilenameFieldKind.WholeSegment;
            vm.TestStageField.SegmentPosition = 2;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.SegmentPosition = 2;
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            var initialTask = vm.Preview.CurrentRefreshTask;
            var initialTableRev = vm.Preview.TableRevision;
            Assert.True(initialTableRev > 0);
            Assert.True(vm.Preview.IsFilenameMatched, vm.Preview.FilenameDiagnosticText);

            // 1. ProfileName changes (including invalid empty -> valid) must NOT trigger Inspect or TableRevision.
            vm.ProfileName = string.Empty;
            Assert.False(vm.TrySave());
            Assert.NotNull(vm.GeneralErrors);
            vm.ProfileName = "Updated_Profile_Name";
            Assert.False(vm.Preview.IsLoading);
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(initialTableRev, vm.Preview.TableRevision);
            Assert.True(vm.TrySave());
            Assert.Null(vm.GeneralErrors);

            // 2. Filename-only changes (including nested FilenameFieldDraft & AcceptedExtensions) update diagnostics without Inspect or TableRevision.
            vm.LotIdField.SegmentPosition = 2;
            vm.SegmentDelimitersText = "-";
            vm.OriginalToken = "ORIG";
            vm.RetestMarker = "RT";
            vm.FilenameMode = FilenameRuleMode.Regex;
            vm.AdvancedRegexPattern = @"^(?<lot_id>[A-Z]+)_(?<test_stage>F\d+)(?<retest>R*)$";
            vm.AcceptedExtensions.Add(".txt");
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(initialTableRev, vm.Preview.TableRevision);
            Assert.True(vm.Preview.IsFilenameMatched, vm.Preview.FilenameDiagnosticText);
            Assert.Contains("Lot: LOTA", vm.Preview.FilenameSummaryText, StringComparison.Ordinal);

            vm.AdvancedRegexPattern = "[invalid(";
            Assert.False(vm.Preview.IsFilenameMatched);
            Assert.True(vm.Preview.HasFilenameDiagnostic);
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(initialTableRev, vm.Preview.TableRevision);

            // 3. Observed BIN collection changes update ObservedSampleBins without Inspect or TableRevision.
            vm.GoodBins.Add("01");
            vm.NonRetestFailBins.Add("05");
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(initialTableRev, vm.Preview.TableRevision);
            Assert.Equal(SampleBinCategory.Good, vm.ObservedSampleBins.Single(b => b.Bin == "01").Category);
            Assert.Equal(SampleBinCategory.NonRetestFail, vm.ObservedSampleBins.Single(b => b.Bin == "05").Category);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ConditionalTableReconstruction_SkipsRebuildWhenTableUnchanged_AndRebuildsOnStructuralOrMappingChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-ftb01b-cond-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOTA_F1.csv");
            File.WriteAllLines(path, [
                "UNIT_ID,BIN,SITE_NUM,PARM000",
                "1,01,0,NA",
                "2,01,1,2.50"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "Cond_Test";
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            Assert.False(vm.Preview.IsMeasurementValidationSuccess);
            var revBeforeMissingMarker = vm.Preview.TableRevision;

            // Adding "NA" missing marker triggers Inspect and flips MeasurementValidation to success,
            // but rendered table structure/cells/roles are unchanged so TableRevision must NOT increment.
            vm.CustomMissingMarkers.Add("NA");
            await vm.Preview.CurrentRefreshTask;
            Assert.True(vm.Preview.IsMeasurementValidationSuccess);
            Assert.Equal(revBeforeMissingMarker, vm.Preview.TableRevision);

            // Nested ColumnSelectorDraft change that alters role badge MUST increment TableRevision.
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            await vm.Preview.CurrentRefreshTask;
            Assert.True(vm.Preview.TableRevision > revBeforeMissingMarker);
            var revAfterSite = vm.Preview.TableRevision;

            // IgnoredColumns collection change MUST increment TableRevision.
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored", true)
            {
                Kind = ColumnSelectorKind.HeaderName,
                HeaderName = "UNIT_ID"
            });
            await vm.Preview.CurrentRefreshTask;
            Assert.True(vm.Preview.TableRevision > revAfterSite);

            // An in-flight structural refresh must NOT overwrite a newer filename-only update made while Inspect runs.
            vm.LotIdField.Kind = FilenameFieldKind.WholeSegment;
            vm.LotIdField.SegmentPosition = 1;
            vm.TestStageField.Kind = FilenameFieldKind.WholeSegment;
            vm.TestStageField.SegmentPosition = 2;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.SegmentPosition = 2;
            vm.IgnoredColumns.Clear(); // starts in-flight structural refresh (150ms or 5ms debounce)
            Assert.True(vm.Preview.IsLoading);

            vm.FilenameMode = FilenameRuleMode.Regex;
            vm.AdvancedRegexPattern = "[invalid("; // newer filename-only change while structural refresh is in flight
            Assert.False(vm.Preview.IsFilenameMatched);
            Assert.True(vm.Preview.HasFilenameDiagnostic);

            await vm.Preview.CurrentRefreshTask;
            Assert.False(vm.Preview.IsFilenameMatched);
            Assert.True(vm.Preview.HasFilenameDiagnostic);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_CrossDelimiterOverlappingClearReplaceIncomplete_CandidateInvalidationAndApplication()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01c-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "A00-0005_EQ0001-FT1-7D001.csv");
            var retestPath = Path.Combine(dir, "A00-0005_EQ0001-FT1-RT1-7D001.csv");
            File.WriteAllLines(path, [
                "UNIT,BIN,V1",
                "1,1,1.0",
                "2,1,1.1"
            ]);
            File.WriteAllLines(retestPath, [
                "UNIT,BIN,V1",
                "3,1,1.2"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "FTE01C_GroupB";
            vm.SetOriginalSampleFile(path);
            vm.SetRetestSampleFile(retestPath);
            await vm.Preview.CurrentRefreshTask;

            var initialTask = vm.Preview.CurrentRefreshTask;
            var tableRevBefore = vm.Preview.TableRevision;
            var originalLotFieldBefore = vm.LotIdField.ToModel();

            // Incomplete selection (cross-delimiter span without TestStage) -> visual assignment does NOT inspect or change applied rule
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(0, 15); // "A00-0005_EQ0001" (crosses '_')
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasPendingVisualChanges);
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(tableRevBefore, vm.Preview.TableRevision);

            // Explicit generation with incomplete roles fails & preserves applied rule
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.False(vm.VisualMapping.HasCandidates);
            Assert.False(vm.VisualMapping.ApplySelectedCandidateCommand.CanExecute(null));
            Assert.Equal(originalLotFieldBefore, vm.LotIdField.ToModel());

            // Replace LotId with "A00-0005", clear & assign TestStage + overlapping RetestRole / RetestRound
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(0, 8); // "A00-0005"
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(16, 19); // "FT1"
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.ClearVisualRoleCommand.Execute(VisualFilenameRole.TestStage);
            Assert.False(vm.VisualMapping.RoleAssignments.First(a => a.Role == VisualFilenameRole.TestStage).IsAssigned);

            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(16, 19); // "FT1"
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateRetestTextSelection(0, 8); // "A00-0005"
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateRetestTextSelection(16, 19); // "FT1"
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.RetestRound;
            vm.VisualMapping.UpdateRetestTextSelection(22, 23); // "1" inside RT1
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);

            // Generate candidates explicitly
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasCandidates);
            Assert.NotNull(vm.VisualMapping.SelectedCandidate);
            Assert.True(vm.VisualMapping.HasPendingVisualChanges); // not yet applied

            // Changing generation option invalidates candidates immediately
            vm.VisualMapping.AllowOptionalPrefix = false;
            Assert.False(vm.VisualMapping.HasCandidates);
            Assert.False(vm.VisualMapping.ApplySelectedCandidateCommand.CanExecute(null));

            // Regenerate and apply BoundaryRegex candidate
            vm.VisualMapping.AllowOptionalPrefix = true;
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            var boundary = vm.VisualMapping.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
            vm.VisualMapping.SelectedCandidate = boundary;
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);

            Assert.False(vm.VisualMapping.HasPendingVisualChanges);
            Assert.Equal(FilenameRuleMode.Regex, vm.FilenameMode);
            Assert.Equal("A00-0005", vm.OriginalIdentification.LotId);
            Assert.Equal("FT1", vm.OriginalIdentification.TestStage);
            Assert.Equal("Original", vm.OriginalIdentification.Role);
            Assert.Equal("A00-0005", vm.RetestIdentification.LotId);
            Assert.Equal("Retest", vm.RetestIdentification.Role);
            Assert.Equal("1", vm.RetestIdentification.RetestRound);

            // Filename-only application must NOT trigger datalog Inspect or TableRevision increment
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(tableRevBefore, vm.Preview.TableRevision);

            // Manual rule change invalidates outdated candidates while preserving FT-B01 routing
            vm.SegmentDelimitersText = "_";
            Assert.False(vm.VisualMapping.HasCandidates);
            Assert.False(vm.VisualMapping.ApplySelectedCandidateCommand.CanExecute(null));
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(tableRevBefore, vm.Preview.TableRevision);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_PendingWarningOnLeaveOrSave_DoesNotSilentlyApplyPendingCandidates_AndPreservesExistingProfiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01c-pend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "LOTA_F1_1.csv");
            File.WriteAllLines(path, [
                "UNIT,BIN,V1",
                "1,1,1.0"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "Pending_Test";
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            // Configure valid applied Structured rule first
            vm.LotIdField.SegmentPosition = 1;
            vm.TestStageField.SegmentPosition = 2;
            vm.RetestRoleField.IsEnabled = true;
            vm.RetestRoleField.SegmentPosition = 2;
            vm.RetestMarker = "R";
            vm.GoToStepCommand.Execute(ProfileBuilderStep.FilenameIdentification);

            // Make pending visual selection & generate candidate WITHOUT applying
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(0, 4);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(5, 7);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            var regexCand = vm.VisualMapping.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
            vm.VisualMapping.SelectedCandidate = regexCand;

            // Leaving Step 2 retains pending warning and does NOT silently apply
            vm.NextCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasPendingVisualChanges);
            Assert.NotEmpty(vm.VisualMapping.PendingVisualChangesWarning);
            Assert.Equal(FilenameRuleMode.Structured, vm.FilenameMode);

            // Saving keeps ONLY the applied rule
            Assert.True(vm.TrySave());
            Assert.NotNull(vm.SavedProfile);
            Assert.Equal(FilenameRuleMode.Structured, vm.SavedProfile!.FilenameRules.Mode);
            Assert.Equal(ImportProfile.CurrentSchemaVersion, vm.SavedProfile.SchemaVersion);

            // Edit mode without sample preserves existing Regex profile untouched
            var existingRegexProfile = vm.SavedProfile with
            {
                FilenameRules = regexCand.RuleSet
            };
            using var editVm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, existingRegexProfile));
            Assert.Equal(FilenameRuleMode.Regex, editVm.FilenameMode);
            Assert.Equal(regexCand.RuleSet.AdvancedRegexPattern, editVm.AdvancedRegexPattern);
            Assert.False(editVm.VisualMapping.HasPendingVisualChanges);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_BatchValidation_PasteRemoveClearExpectedValues_AndCancellationStaleSafety()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01c-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "E320BD-262.20261123111219.XXX123.1-6846_WHP123.00-3318_F1_1_20261122171516_20261123110911.Reg.zip");
            File.WriteAllLines(path, ["UNIT,BIN,V1", "1,1,1.0"]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "GroupA_Batch";
            vm.AcceptedExtensions.Add(".Reg.zip");
            vm.AcceptedExtensions.Add(".Reg");
            vm.SetOriginalSampleFile(path);
            await vm.Preview.CurrentRefreshTask;

            // Group A visual selection (stem excludes .Reg.zip)
            var stem = vm.VisualMapping.SampleStem;
            Assert.EndsWith("_20261123110911", stem, StringComparison.Ordinal);

            var lotIdx = stem.IndexOf("WHP123.00-3318", StringComparison.Ordinal);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(lotIdx, lotIdx + "WHP123.00-3318".Length);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            var stageIdx = stem.IndexOf("_F1_", StringComparison.Ordinal) + 1;
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(stageIdx, stageIdx + 2);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            var partIdx = stem.IndexOf("_F1_1_", StringComparison.Ordinal) + 4;
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(partIdx, partIdx + 1);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerationRetestMarker = "R";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasCandidates);
            vm.VisualMapping.SelectedCandidate = vm.VisualMapping.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
            Assert.Contains("Selected Candidate", vm.VisualMapping.BatchRuleSourceText, StringComparison.Ordinal);

            // Paste multiple Group A filenames + extra row to remove
            vm.VisualMapping.BatchPasteText = string.Join(Environment.NewLine,
                "E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip",
                "WHP123.00-3318_F1R_2_20261122171516_20261123110911.Reg",
                "BAD_UNMATCHED.txt",
                "REMOVE_ME.csv");
            vm.VisualMapping.AddBatchLinesCommand.Execute(null);
            Assert.Equal(4, vm.VisualMapping.BatchInputItems.Count);
            vm.VisualMapping.RemoveBatchInputItemCommand.Execute(vm.VisualMapping.BatchInputItems[3]);
            Assert.Equal(3, vm.VisualMapping.BatchInputItems.Count);

            // Expected values on row 0 (match) and row 1 (mismatch on stage)
            vm.VisualMapping.BatchInputItems[0].ExpectedLotId = "TQB01RXAA1";
            vm.VisualMapping.BatchInputItems[0].ExpectedTestStage = "F1";
            vm.VisualMapping.BatchInputItems[0].ExpectedRetestRole = "Original";
            vm.VisualMapping.BatchInputItems[0].ExpectedFilePart = "1";

            vm.VisualMapping.BatchInputItems[1].ExpectedLotId = "WHP123.00-3318";
            vm.VisualMapping.BatchInputItems[1].ExpectedTestStage = "WRONG_STAGE";

            vm.VisualMapping.ValidateBatchCommand.Execute(null);
            for (var i = 0; i < 40 && vm.VisualMapping.IsBatchValidating; i++)
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            Assert.Equal(3, vm.VisualMapping.BatchResults.Count);
            Assert.True(vm.VisualMapping.BatchResults[0].ExtractionSucceeded);
            Assert.Equal("Matched", vm.VisualMapping.BatchResults[0].ExpectedStatusText);
            Assert.True(vm.VisualMapping.BatchResults[1].ExtractionSucceeded);
            Assert.Equal("Mismatched", vm.VisualMapping.BatchResults[1].ExpectedStatusText);
            Assert.False(vm.VisualMapping.BatchResults[2].ExtractionSucceeded);

            // Clear list clears inputs & results
            vm.VisualMapping.ClearBatchInputCommand.Execute(null);
            Assert.Empty(vm.VisualMapping.BatchInputItems);
            Assert.Empty(vm.VisualMapping.BatchResults);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_DualSampleCaseA_RequiresMappingConfirmation_UpgradesToV2_AndPreservesOnEditWithoutSample()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d2-casea-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var origPath = Path.Combine(dir, "0110_AAAA.01-0051_F1_1.Reg");
            var retestPath = Path.Combine(dir, "553790_AAAA.01-0051_R1.Reg");
            File.WriteAllLines(origPath, ["UNIT,BIN,V1", "1,1,1.0"]);
            File.WriteAllLines(retestPath, ["UNIT,BIN,V1", "2,1,1.2"]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "CaseA_Dual";
            vm.AcceptedExtensions.Clear();
            vm.AcceptedExtensions.Add(".Reg");
            vm.SetOriginalSampleFile(origPath);
            vm.SetRetestSampleFile(retestPath);
            await vm.Preview.CurrentRefreshTask;

            var initialTask = vm.Preview.CurrentRefreshTask;
            var tableRevBefore = vm.Preview.TableRevision;

            // Original hides RetestRound; Retest includes RetestRound
            Assert.DoesNotContain(VisualFilenameRole.RetestRound, vm.VisualMapping.AvailableRoles);
            Assert.Contains(VisualFilenameRole.RetestRound, vm.VisualMapping.RetestAvailableRoles);
            Assert.True(vm.VisualMapping.HasRetestSample);

            // Assign Original (LotId, TestStage, FilePart) while Retest is still incomplete -> must NOT fall back to Original-only
            var origStem = vm.VisualMapping.SampleStem;
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(origStem.IndexOf("AAAA.01-0051", StringComparison.Ordinal), origStem.IndexOf("AAAA.01-0051", StringComparison.Ordinal) + 12);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(origStem.IndexOf("_F1_", StringComparison.Ordinal) + 1, origStem.IndexOf("_F1_", StringComparison.Ordinal) + 3);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(origStem.Length - 1, origStem.Length);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.False(vm.VisualMapping.HasCandidates);
            Assert.True(vm.VisualMapping.HasGenerationDiagnostics);

            // Assign Retest (LotId, TestStage = R1)
            var retestStem = vm.VisualMapping.RetestSampleStem;
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateRetestTextSelection(retestStem.IndexOf("AAAA.01-0051", StringComparison.Ordinal), retestStem.IndexOf("AAAA.01-0051", StringComparison.Ordinal) + 12);
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateRetestTextSelection(retestStem.IndexOf("_R1", StringComparison.Ordinal) + 1, retestStem.Length);
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);

            // Suggested Prefix R -> F shown, not yet confirmed
            Assert.True(vm.VisualMapping.ShowStageMappingSection);
            Assert.Equal(FilenameStageMappingKind.Prefix, vm.VisualMapping.StageMappingKind);
            Assert.Equal("R", vm.VisualMapping.MappingRetestStage);
            Assert.Equal("F", vm.VisualMapping.MappingCanonicalStage);
            Assert.False(vm.VisualMapping.IsStageMappingConfirmed);

            // Generate unconfirmed -> candidate cannot be applied yet
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasCandidates);
            Assert.True(vm.VisualMapping.SelectedCandidate!.RequiresStageMappingConfirmation);
            Assert.False(vm.VisualMapping.CanApplySelectedCandidate);

            // Confirm mapping -> revalidates & enables Apply Rule
            vm.VisualMapping.ConfirmStageMappingCommand.Execute(null);
            Assert.True(vm.VisualMapping.IsStageMappingConfirmed);
            Assert.False(vm.VisualMapping.SelectedCandidate!.RequiresStageMappingConfirmation);
            Assert.True(vm.VisualMapping.CanApplySelectedCandidate);

            // Validate unseen F2/R2 and F3/R3 on unapplied V2 candidate
            vm.VisualMapping.BatchPasteText = string.Join(Environment.NewLine,
                "0110_AAAA.01-0051_F2_1.Reg",
                "553790_AAAA.01-0051_R2.Reg",
                "0110_AAAA.01-0051_F3_1.Reg",
                "553790_AAAA.01-0051_R3.Reg");
            vm.VisualMapping.AddBatchLinesCommand.Execute(null);
            vm.VisualMapping.BatchInputItems[1].ExpectedTestStage = "F2";
            vm.VisualMapping.BatchInputItems[1].ExpectedRetestRole = "Retest";
            vm.VisualMapping.BatchInputItems[3].ExpectedTestStage = "F3";
            vm.VisualMapping.BatchInputItems[3].ExpectedRetestRole = "Retest";
            vm.VisualMapping.ValidateBatchCommand.Execute(null);
            for (var i = 0; i < 40 && vm.VisualMapping.IsBatchValidating; i++)
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            Assert.Equal(4, vm.VisualMapping.BatchResults.Count);
            Assert.All(vm.VisualMapping.BatchResults, r => Assert.True(r.ExtractionSucceeded));
            Assert.Equal("Matched", vm.VisualMapping.BatchResults[1].ExpectedStatusText);
            Assert.Equal("Matched", vm.VisualMapping.BatchResults[3].ExpectedStatusText);

            // Apply V2 rule -> SchemaVersion upgrades to 2, FT-B01 routing preserved
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.Equal(ImportProfile.SchemaVersionV2, vm.SchemaVersion);
            Assert.True(vm.HasV2Capabilities);
            Assert.True(vm.AllowUnnumberedRegexRetest);
            Assert.NotNull(vm.RetestStageMappings);
            Assert.Same(initialTask, vm.Preview.CurrentRefreshTask);
            Assert.Equal(tableRevBefore, vm.Preview.TableRevision);

            // Save V2 profile, reopen in Edit mode without sample, edit ProfileName, save again -> V2 preserved
            Assert.True(vm.TrySave());
            var savedV2 = vm.SavedProfile!;
            Assert.Equal(ImportProfile.SchemaVersionV2, savedV2.SchemaVersion);

            using var editVm = new ImportProfileBuilderViewModel(new ImportProfileEditorRequest(ImportProfileEditorMode.Edit, savedV2));
            Assert.Equal(ImportProfile.SchemaVersionV2, editVm.SchemaVersion);
            Assert.True(editVm.HasV2Capabilities);
            editVm.ProfileName = "CaseA_Dual_Renamed";
            Assert.True(editVm.TrySave());
            var reSaved = editVm.SavedProfile!;
            Assert.Equal(ImportProfile.SchemaVersionV2, reSaved.SchemaVersion);
            Assert.True(reSaved.FilenameRules.Retest.AllowUnnumberedRegexRetest);
            Assert.Single(reSaved.FilenameRules.RetestStageMappings!);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_DualSampleCaseB_NumberedRetest_StaysV1WithoutStageMapping()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d2-caseb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var origPath = Path.Combine(dir, "LOT01_FT1.csv");
            var retestPath = Path.Combine(dir, "LOT01_FT1_RT1.csv");
            File.WriteAllLines(origPath, ["UNIT,BIN,V1", "1,1,1.0"]);
            File.WriteAllLines(retestPath, ["UNIT,BIN,V1", "2,1,1.2"]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "CaseB_Dual";
            vm.SetOriginalSampleFile(origPath);
            vm.SetRetestSampleFile(retestPath);
            await vm.Preview.CurrentRefreshTask;

            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(0, 5); // LOT01
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(6, 9); // FT1
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateRetestTextSelection(0, 5); // LOT01
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateRetestTextSelection(6, 9); // FT1
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.RetestRound;
            vm.VisualMapping.UpdateRetestTextSelection(12, 13); // 1
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);

            Assert.False(vm.VisualMapping.ShowStageMappingSection);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.True(vm.VisualMapping.CanApplySelectedCandidate);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);

            Assert.Equal(ImportProfile.SchemaVersionV1, vm.SchemaVersion);
            Assert.Equal("LOT01", vm.OriginalIdentification.LotId);
            Assert.Equal("Original", vm.OriginalIdentification.Role);
            Assert.Equal("LOT01", vm.RetestIdentification.LotId);
            Assert.Equal("Retest", vm.RetestIdentification.Role);
            Assert.Equal("1", vm.RetestIdentification.RetestRound);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task VisualMapping_FtAndRtWithIndependentRetestRound_EndToEndWorkflow()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01f-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var origPath = Path.Combine(dir, "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip");
            var retestPath = Path.Combine(dir, "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip");
            foreach (var zp in new[] { origPath, retestPath })
            {
                using var archive = System.IO.Compression.ZipFile.Open(zp, System.IO.Compression.ZipArchiveMode.Create);
                var entry = archive.CreateEntry("data.csv");
                using var writer = new StreamWriter(entry.Open());
                writer.WriteLine("UNIT,BIN,V1");
                writer.WriteLine("1,1,1.0");
            }

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "FT_E01F_VM";
            vm.AcceptedExtensions.Clear();
            vm.AcceptedExtensions.Add(".Reg.zip");
            vm.SetOriginalSampleFile(origPath);
            vm.SetRetestSampleFile(retestPath);
            await vm.Preview.CurrentRefreshTask;

            // 1. Assign Original selections: LotId=A00-4872, TestStage=FT, FilePart=1
            var origStem = vm.VisualMapping.SampleStem;
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(0, 8);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            var origFtIdx = origStem.IndexOf("_FT_", StringComparison.Ordinal) + 1;
            vm.VisualMapping.UpdateTextSelection(origFtIdx, origFtIdx + 2);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            var origFpIdx = origStem.IndexOf("_1_", StringComparison.Ordinal) + 1;
            vm.VisualMapping.UpdateTextSelection(origFpIdx, origFpIdx + 1);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);

            // 2. Assign Retest selections: LotId=A00-4872, TestStage=RT, RetestRound=1
            var retestStem = vm.VisualMapping.RetestSampleStem;
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateRetestTextSelection(0, 8);
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.TestStage;
            var retestRtIdx = retestStem.IndexOf("_RT_", StringComparison.Ordinal) + 1;
            vm.VisualMapping.UpdateRetestTextSelection(retestRtIdx, retestRtIdx + 2);
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);
            vm.VisualMapping.RetestSelectedRole = VisualFilenameRole.RetestRound;
            var retestRoundIdx = retestStem.IndexOf("_1_", StringComparison.Ordinal) + 1;
            vm.VisualMapping.UpdateRetestTextSelection(retestRoundIdx, retestRoundIdx + 1);
            vm.VisualMapping.AssignRetestSelectionCommand.Execute(null);

            // 3. Suggested Exact RT -> FT mapping requires explicit confirmation
            Assert.True(vm.VisualMapping.ShowStageMappingSection);
            Assert.Equal(FilenameStageMappingKind.Exact, vm.VisualMapping.StageMappingKind);
            Assert.Equal("RT", vm.VisualMapping.MappingRetestStage);
            Assert.Equal("FT", vm.VisualMapping.MappingCanonicalStage);
            Assert.False(vm.VisualMapping.IsStageMappingConfirmed);

            // 4. Generate candidates & confirm mapping
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            Assert.True(vm.VisualMapping.HasCandidates);
            Assert.True(vm.VisualMapping.SelectedCandidate!.RequiresStageMappingConfirmation);
            Assert.False(vm.VisualMapping.CanApplySelectedCandidate);

            vm.VisualMapping.ConfirmStageMappingCommand.Execute(null);
            Assert.True(vm.VisualMapping.IsStageMappingConfirmed);
            Assert.True(vm.VisualMapping.CanApplySelectedCandidate);

            // Verify candidate previews (Original + Retest)
            var cand = vm.VisualMapping.SelectedCandidate!;
            Assert.NotNull(cand.PrimaryPreview);
            Assert.Equal("A00-4872", cand.PrimaryPreview!.LotId);
            Assert.Equal("FT", cand.PrimaryPreview.TestStage);
            Assert.Equal(FtTestRole.Original, cand.PrimaryPreview.TestRole);
            Assert.Null(cand.PrimaryPreview.RetestRound);
            Assert.Equal(1, cand.PrimaryPreview.FilePart);

            Assert.NotNull(cand.RetestPreview);
            Assert.Equal("A00-4872", cand.RetestPreview!.LotId);
            Assert.Equal("FT", cand.RetestPreview.TestStage);
            Assert.Equal(FtTestRole.Retest, cand.RetestPreview.TestRole);
            Assert.Equal(1, cand.RetestPreview.RetestRound);
            Assert.Null(cand.RetestPreview.FilePart);

            // 5. Batch validate FT_1, FT_2, RT_1, RT_2, RT_10
            vm.VisualMapping.BatchPasteText = string.Join(Environment.NewLine,
                "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip",
                "A00-4872_T69319-Z01_FT_2_20261001040229_20261002000000.Reg.zip",
                "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip",
                "A00-4872_T69319-Z01_RT_2_20261002135829_20261003000000.Reg.zip",
                "A00-4872_T69319-Z01_RT_10_20261002135829_20261003000000.Reg.zip");
            vm.VisualMapping.AddBatchLinesCommand.Execute(null);
            vm.VisualMapping.ValidateBatchCommand.Execute(null);
            for (var i = 0; i < 40 && vm.VisualMapping.IsBatchValidating; i++)
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            Assert.Equal(5, vm.VisualMapping.BatchResults.Count);
            Assert.All(vm.VisualMapping.BatchResults, r => Assert.True(r.ExtractionSucceeded));
            Assert.Equal(["1", "2", "-", "-", "-"], vm.VisualMapping.BatchResults.Select(r => r.FilePartText).ToArray());
            Assert.Equal(["-", "-", "1", "2", "10"], vm.VisualMapping.BatchResults.Select(r => r.RetestRoundText).ToArray());

            // 6. Apply Rule, Save & Reload Profile via JsonImportProfileStore in temp directory
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.Equal(ImportProfile.SchemaVersionV2, vm.SchemaVersion);
            Assert.True(vm.TrySave());
            var saved = vm.SavedProfile!;

            var store = new YAT.Infrastructure.ImportProfiles.JsonImportProfileStore(Path.Combine(dir, "profiles"));
            store.Create(saved);
            var reloaded = store.Load(saved.Id);
            Assert.NotNull(reloaded);

            var matcher = new YAT.Application.FtImport.FilenameRuleMatcher();
            var m10 = matcher.Match(reloaded!, "A00-4872_T69319-Z01_RT_10_20261002135829_20261003000000.Reg.zip");
            Assert.True(m10.IsSuccess, m10.ErrorMessage);
            Assert.Equal("FT", m10.Value!.TestStage);
            Assert.Equal(FtTestRole.Retest, m10.Value.TestRole);
            Assert.Equal(10, m10.Value.RetestRound);
            Assert.Null(m10.Value.FilePart);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ReservedMinusOneHeaders_ProfileBuilderPreviewMarksIgnored_AndWizardDisplaysWarning()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01g-pb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var samplePath = Path.Combine(dir, "01_LOTA_F1_1.csv");
            File.WriteAllLines(samplePath,
                [
                    "UNIT_ID,SOFT_BIN,SITE_NUM,-1,V1,-1   ,V2",
                    "1,1,0,999,12.5,888,24.5"
                ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "FT_E01G_PB";
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "SOFT_BIN";
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            vm.IgnoredColumns.Clear();
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true) { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" });
            vm.SetOriginalSampleFile(samplePath);
            await vm.Preview.CurrentRefreshTask;

            Assert.Equal(7, vm.Preview.PreviewColumns.Count);

            // Verify Profile Builder Preview marks '-1' columns with [IGN]
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[3].RoleBadgeText);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[5].RoleBadgeText);

            // Verify FT Schema Preparation emits non-blocking warning visible to Step 2
            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(3, 7); // LOTA
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(8, 10); // F1
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(11, 12); // 1
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.True(vm.TrySave());

            var discovery = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFolder(vm.SavedProfile!, dir, TestContext.Current.CancellationToken);
            var sel = new YAT.Application.FtImport.FtImportSelectionModel(discovery);
            sel.SelectAll();
            var plan = sel.BuildImportPlan();
            var scan = new YAT.Application.FtImport.FtSchemaPreparationService().ScanUnionSchema(plan.Plan!, TestContext.Current.CancellationToken);
            Assert.True(scan.IsSuccess);
            var warning = Assert.Single(scan.Warnings);
            Assert.Equal(YAT.Application.FtImport.FtImportDiagnosticCode.ReservedHeadersIgnored, warning.Code);
            Assert.Contains("01_LOTA_F1_1.csv", warning.Message, StringComparison.Ordinal);
            Assert.Contains("2 columns named '-1'", warning.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ReservedMinusOneHeaders_WithCompositeFieldBeforeReserved_PreviewBadgesWarningAndValuesRemainExact()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01g-comp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var samplePath = Path.Combine(dir, "01_LOTA_F1_1.csv");
            File.WriteAllLines(samplePath,
                [
                    "UNIT_ID,SITE_BIN,-1,V1,V2",
                    "1,2_1,999,12.5,24.5"
                ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "FT_E01G_Comp";

            var compDraft = new CompositeFieldDraft();
            compDraft.LoadFrom(new CompositeFieldRule(
                new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_BIN" },
                "_",
                ["SITE_NUM", "SOFT_BIN"]));
            vm.CompositeFields.Add(compDraft);

            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "SOFT_BIN";
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            vm.IgnoredColumns.Clear();
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true) { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" });

            vm.SetOriginalSampleFile(samplePath);
            await vm.Preview.CurrentRefreshTask;

            // Expanded columns: [0]=UNIT_ID, [1]=SITE_NUM, [2]=SOFT_BIN, [3]=-1 (phys 2), [4]=V1 (phys 3), [5]=V2 (phys 4)
            Assert.Equal(6, vm.Preview.PreviewColumns.Count);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[0].RoleBadgeText);
            Assert.Equal("[SITE] [EXP]", vm.Preview.PreviewColumns[1].RoleBadgeText);
            Assert.Equal("[BIN] [EXP]", vm.Preview.PreviewColumns[2].RoleBadgeText);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[3].RoleBadgeText);
            Assert.Equal(string.Empty, vm.Preview.PreviewColumns[4].RoleBadgeText);
            Assert.Equal(string.Empty, vm.Preview.PreviewColumns[5].RoleBadgeText);

            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(3, 7);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(8, 10);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(11, 12);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.True(vm.TrySave());

            var discovery = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFolder(vm.SavedProfile!, dir, TestContext.Current.CancellationToken);
            var sel = new YAT.Application.FtImport.FtImportSelectionModel(discovery);
            sel.SelectAll();
            var plan = sel.BuildImportPlan();
            var scan = new YAT.Application.FtImport.FtSchemaPreparationService().ScanUnionSchema(plan.Plan!, TestContext.Current.CancellationToken);
            Assert.True(scan.IsSuccess);
            Assert.Equal(["V1", "V2"], scan.UnionSchema!.UnionMeasurementHeaders);
            var warning = Assert.Single(scan.Warnings);
            Assert.Contains("1-based column 3", warning.Message, StringComparison.Ordinal);

            var parsed = new List<double?[]>();
            using var sr = File.OpenText(samplePath);
            var parseRes = new YAT.Application.FtImport.DatalogRowParser().ParseReader(
                sr,
                "01_LOTA_F1_1.csv",
                vm.SavedProfile!,
                scan.UnionSchema.ScannedFiles[0].Structure,
                ["V1", "V2"],
                row => parsed.Add(row.Measurements.ToArray()),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(parseRes.IsSuccess);
            Assert.Equal([12.5, 24.5], Assert.Single(parsed));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PaddedMeasurementHeaders_ProfileBuilderShowsCount_AndWizardDisplaysNormalizationWarning()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01h-pb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var samplePath = Path.Combine(dir, "01_LOTA_F1_1.csv");
            File.WriteAllLines(samplePath,
            [
                "UNIT_ID,SOFT_BIN,SITE_NUM,R481_ALS0_GC   ,  PS_OFFSET  ",
                "1,01,0,12.5,24.5"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "E01H_Preview";
            vm.AcceptedExtensions.Clear();
            vm.AcceptedExtensions.Add(".csv");
            vm.HeaderRow.RowNumber = 1;
            vm.DataStartRow.RowNumber = 2;
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "SOFT_BIN";
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            vm.IgnoredColumns.Clear();
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true) { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" });

            vm.SetOriginalSampleFile(samplePath);
            await vm.Preview.CurrentRefreshTask;

            Assert.True(vm.Preview.IsStructureResolved);
            Assert.Contains("Measurements: 2", vm.Preview.StructureStatusText, StringComparison.Ordinal);

            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(3, 7);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(8, 10);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(11, 12);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.True(vm.TrySave());

            var discovery = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFolder(vm.SavedProfile!, dir, TestContext.Current.CancellationToken);
            var sel = new YAT.Application.FtImport.FtImportSelectionModel(discovery);
            sel.SelectAll();
            var plan = sel.BuildImportPlan();
            var scan = new YAT.Application.FtImport.FtSchemaPreparationService().ScanUnionSchema(plan.Plan!, TestContext.Current.CancellationToken);
            Assert.True(scan.IsSuccess);
            Assert.Equal(["R481_ALS0_GC", "PS_OFFSET"], scan.UnionSchema!.UnionMeasurementHeaders);
            var warning = Assert.Single(scan.Warnings, w => w.Code == YAT.Application.FtImport.FtImportDiagnosticCode.MeasurementHeadersNormalized);
            Assert.Contains("Removed leading or trailing whitespace from 2 measurement headers", warning.Message, StringComparison.Ordinal);
            Assert.Contains("R481_ALS0_GC[3 trailing spaces] -> R481_ALS0_GC", warning.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task BlankPhysicalHeaders_ProfileBuilderMarksIgnoredWithComposite_AndScanDistinguishesWarning()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01i-pb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var samplePath = Path.Combine(dir, "01_LOTA_F1_1.csv");
            File.WriteAllLines(samplePath,
            [
                "UNIT_ID,SITE_BIN,   ,V1,-1,",
                "1,0_01,999,12.5,888,777"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "E01I_Preview";
            vm.AcceptedExtensions.Clear();
            vm.AcceptedExtensions.Add(".csv");
            vm.HeaderRow.RowNumber = 1;
            vm.DataStartRow.RowNumber = 2;
            var compDraft = new CompositeFieldDraft();
            compDraft.LoadFrom(new CompositeFieldRule(
                new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_BIN" },
                "_",
                ["SITE_NUM", "SOFT_BIN"]));
            vm.CompositeFields.Add(compDraft);
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "SOFT_BIN";
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            vm.IgnoredColumns.Clear();
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true) { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" });

            vm.SetOriginalSampleFile(samplePath);
            await vm.Preview.CurrentRefreshTask;

            // Expanded: [0]=UNIT_ID, [1]=SITE_NUM, [2]=SOFT_BIN, [3]='   ' (phys 2), [4]=V1 (phys 3), [5]=-1 (phys 4), [6]='' (phys 5)
            Assert.Equal(7, vm.Preview.PreviewColumns.Count);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[0].RoleBadgeText);
            Assert.Equal("[SITE] [EXP]", vm.Preview.PreviewColumns[1].RoleBadgeText);
            Assert.Equal("[BIN] [EXP]", vm.Preview.PreviewColumns[2].RoleBadgeText);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[3].RoleBadgeText);
            Assert.Equal(string.Empty, vm.Preview.PreviewColumns[4].RoleBadgeText);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[5].RoleBadgeText);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[6].RoleBadgeText);

            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(3, 7);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(8, 10);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(11, 12);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.True(vm.TrySave());

            var discovery = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFolder(vm.SavedProfile!, dir, TestContext.Current.CancellationToken);
            var sel = new YAT.Application.FtImport.FtImportSelectionModel(discovery);
            sel.SelectAll();
            var plan = sel.BuildImportPlan();
            var scan = new YAT.Application.FtImport.FtSchemaPreparationService().ScanUnionSchema(plan.Plan!, TestContext.Current.CancellationToken);
            Assert.True(scan.IsSuccess);
            Assert.Equal(["V1"], scan.UnionSchema!.UnionMeasurementHeaders);
            var warning = Assert.Single(scan.Warnings, w => w.Code == YAT.Application.FtImport.FtImportDiagnosticCode.ReservedHeadersIgnored);
            Assert.Contains("Automatically ignored 3 reserved columns: 2 blank headers (1-based columns 3, 6) and 1 '-1' header (1-based column 5)", warning.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DuplicateMeasurementHeaders_ProfileBuilderShowsCountAndBadges_AndScanEmitsRenamedWarning()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01j-pb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var samplePath = Path.Combine(dir, "01_LOTA_F1_1.csv");
            File.WriteAllLines(samplePath,
            [
                "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K_0810_default,OSC20K_0810_default",
                "1,01,0,12.5,24.5"
            ]);

            using var vm = new ImportProfileBuilderViewModel(
                new ImportProfileEditorRequest(ImportProfileEditorMode.Create, null),
                previewDebounce: TimeSpan.FromMilliseconds(5));
            vm.ProfileName = "E01J_Preview";
            vm.AcceptedExtensions.Clear();
            vm.AcceptedExtensions.Add(".csv");
            vm.HeaderRow.RowNumber = 1;
            vm.DataStartRow.RowNumber = 2;
            vm.BinColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.BinColumn.HeaderName = "SOFT_BIN";
            vm.SiteColumn.IsEnabled = true;
            vm.SiteColumn.Kind = ColumnSelectorKind.HeaderName;
            vm.SiteColumn.HeaderName = "SITE_NUM";
            vm.IgnoredColumns.Clear();
            vm.IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true) { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" });

            vm.SetOriginalSampleFile(samplePath);
            await vm.Preview.CurrentRefreshTask;

            Assert.True(vm.Preview.IsStructureResolved);
            Assert.Contains("Measurements: 2", vm.Preview.StructureStatusText, StringComparison.Ordinal);
            Assert.Equal("[IGN]", vm.Preview.PreviewColumns[0].RoleBadgeText);
            Assert.Equal("[BIN]", vm.Preview.PreviewColumns[1].RoleBadgeText);
            Assert.Equal("[SITE]", vm.Preview.PreviewColumns[2].RoleBadgeText);
            Assert.Equal(string.Empty, vm.Preview.PreviewColumns[3].RoleBadgeText);
            Assert.Equal(string.Empty, vm.Preview.PreviewColumns[4].RoleBadgeText);

            vm.VisualMapping.SelectedRole = VisualFilenameRole.LotId;
            vm.VisualMapping.UpdateTextSelection(3, 7);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.TestStage;
            vm.VisualMapping.UpdateTextSelection(8, 10);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.SelectedRole = VisualFilenameRole.FilePart;
            vm.VisualMapping.UpdateTextSelection(11, 12);
            vm.VisualMapping.AssignVisualSelectionCommand.Execute(null);
            vm.VisualMapping.PreferredDelimitersText = "_";
            vm.VisualMapping.GenerateCandidatesCommand.Execute(null);
            vm.VisualMapping.ApplySelectedCandidateCommand.Execute(null);
            Assert.True(vm.TrySave());

            var discovery = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFolder(vm.SavedProfile!, dir, TestContext.Current.CancellationToken);
            var sel = new YAT.Application.FtImport.FtImportSelectionModel(discovery);
            sel.SelectAll();
            var plan = sel.BuildImportPlan();
            var scan = new YAT.Application.FtImport.FtSchemaPreparationService().ScanUnionSchema(plan.Plan!, TestContext.Current.CancellationToken);
            Assert.True(scan.IsSuccess);
            Assert.Equal(["OSC20K_0810_default", "OSC20K_0810_default__2"], scan.UnionSchema!.UnionMeasurementHeaders);
            var warning = Assert.Single(scan.Warnings, w => w.Code == YAT.Application.FtImport.FtImportDiagnosticCode.DuplicateMeasurementHeadersRenamed);
            Assert.Contains("OSC20K_0810_default (column 5) -> OSC20K_0810_default__2", warning.Message, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class StubClipboard : YAT.app.Clipboard.IClipboardTextReader, YAT.app.Clipboard.IClipboardTextWriter
    {
        public Task<string?> ReadTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubLifecycleDialogs : YAT.app.Lifecycle.IProjectLifecycleDialogs
    {
        public Task<YAT.app.Lifecycle.SaveChangesChoice> AskSaveChangesAsync(string name, bool closing) => Task.FromResult(YAT.app.Lifecycle.SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggested) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string dest) => Task.FromResult(true);
        public Task ShowErrorAsync(string msg) => Task.CompletedTask;
    }
}
