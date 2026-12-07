using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.app.ImportProfiles;

namespace YAT.app.ViewModels;

public enum DelimiterPreset
{
    Comma,
    Tab,
    Semicolon,
    Custom
}

public enum ProfileBuilderStep
{
    SampleFile = 0,
    FilenameIdentification = 1,
    DataStructure = 2,
    ColumnMapping = 3,
    BinRulesAndValidation = 4
}

public enum FilenameAssignmentRole
{
    LotId,
    TestStage,
    RetestRole,
    RetestRound,
    FilePart
}

public enum SampleBinCategory
{
    RetestEligible,
    Good,
    NonRetestFail
}

public sealed partial class ObservedSampleBinItem : ObservableObject
{
    public ObservedSampleBinItem(string bin, long rowCount, SampleBinCategory category)
    {
        Bin = bin;
        RowCount = rowCount;
        Category = category;
    }

    public string Bin { get; }
    public long RowCount { get; }
    public SampleBinCategory Category { get; }
    public string CategoryLabel => Category switch
    {
        SampleBinCategory.Good => "Good",
        SampleBinCategory.NonRetestFail => "Non-Retest Fail",
        _ => "Retest Eligible"
    };

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public sealed record WizardStepSummaryItem(
    ProfileBuilderStep Step,
    string Title,
    bool IsValid,
    string StatusText);

public sealed record FilenameSegmentChip(
    int SegmentIndex,
    int Position,
    string Text,
    string? RetestText,
    string AssignedRolesBadge,
    bool HasAssignedRoles);

public sealed record FilenameLiveIdentificationCard(
    bool HasSample,
    string FileName,
    bool IsSuccess,
    string? LotId,
    string? TestStage,
    string? Role,
    string? RetestRound,
    string? FilePart,
    string StatusText)
{
    public static FilenameLiveIdentificationCard Empty(string placeholder) =>
        new(false, placeholder, false, null, null, null, null, null, placeholder);
}

// ViewModel for the Visual FT Import Profile Builder (FT-02.2 / FT-02.3 / UX-02 / UX-03).
// Operates strictly on an isolated draft; uses ImportProfileValidator as the sole validation authority.
public sealed partial class ImportProfileBuilderViewModel : ObservableObject, IDisposable
{
    private static readonly string[] CompoundArchiveSuffixes = [".zip", ".gz", ".bz2", ".xz"];
    private static readonly char[] InvalidExtensionChars = ['/', '\\', '*', '?', ':', '<', '>', '|'];

    private readonly ImportProfileValidator _validator = new();
    private readonly FilenameRuleMatcher _filenameMatcher = new();
    private readonly Stack<CompositeFieldDraft> _splitUndoStack = new();
    private ProfileBuilderStep _maxReachedStep;
    private bool _suppressAutoRefresh;

    public ImportProfileBuilderViewModel(
        ImportProfileEditorRequest request,
        Func<Guid>? newId = null,
        DatalogSamplePreviewService? previewService = null,
        Action<Action>? previewUiDispatch = null,
        TimeSpan? previewDebounce = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        Mode = request.Mode;
        if (request.Mode == ImportProfileEditorMode.Edit && request.ExistingProfile is null)
        {
            throw new ArgumentException("Edit mode requires an ExistingProfile.", nameof(request));
        }

        ProfileId = request.Mode == ImportProfileEditorMode.Edit
            ? request.ExistingProfile!.Id
            : (newId?.Invoke() ?? Guid.NewGuid());
        SchemaVersion = request.ExistingProfile?.SchemaVersion ?? ImportProfile.CurrentSchemaVersion;

        AddExtensionCommand = new RelayCommand(AddExtension);
        RemoveExtensionCommand = new RelayCommand<string>(RemoveExtension);
        AddIgnoredColumnCommand = new RelayCommand(AddIgnoredColumn);
        RemoveIgnoredColumnCommand = new RelayCommand<ColumnSelectorDraft>(RemoveIgnoredColumn);
        AddCompositeFieldCommand = new RelayCommand(AddCompositeField);
        RemoveCompositeFieldCommand = new RelayCommand<CompositeFieldDraft>(RemoveCompositeField);
        AddGoodBinCommand = new RelayCommand(AddGoodBin);
        RemoveGoodBinCommand = new RelayCommand<string>(RemoveGoodBin);
        AddNonRetestFailBinCommand = new RelayCommand(AddNonRetestFailBin);
        RemoveNonRetestFailBinCommand = new RelayCommand<string>(RemoveNonRetestFailBin);
        AddMissingMarkerCommand = new RelayCommand(AddMissingMarker);
        AddPresetMissingMarkerCommand = new RelayCommand<string>(AddPresetMissingMarker);
        RemoveMissingMarkerCommand = new RelayCommand<string>(RemoveMissingMarker);
        BackCommand = new RelayCommand(GoBack, () => CanGoBack);
        NextCommand = new RelayCommand(GoNext, () => CanGoNext);
        GoToStepCommand = new RelayCommand<ProfileBuilderStep>(GoToStep, IsStepAccessible);
        ClearOriginalSampleCommand = new RelayCommand(ClearOriginalSampleFile);
        ClearRetestSampleCommand = new RelayCommand(ClearRetestSampleFile);
        AssignSegmentToSelectedRoleCommand = new RelayCommand<FilenameSegmentChip>(AssignSegmentToSelectedRole);
        ApplySuggestedFilenameRulesCommand = new RelayCommand(ApplySuggestedFilenameRules, () => HasSuggestedFilenameRules);
        ClearOptionalRowRoleCommand = new RelayCommand<PreviewRowRole>(ClearOptionalRowRole);
        SplitSelectedPhysicalColumnCommand = new RelayCommand(SplitSelectedPhysicalColumn);
        UndoLastSplitCommand = new RelayCommand(UndoLastSplit, () => CanUndoSplit);
        AssignBinPreviewColumnCommand = new RelayCommand<PreviewColumnHeaderModel>(col =>
        {
            if (col is not null) Preview!.AssignColumnRole(col, PreviewColumnAction.SetAsBin);
        });
        AssignSitePreviewColumnCommand = new RelayCommand<PreviewColumnHeaderModel>(col =>
        {
            if (col is not null) Preview!.AssignColumnRole(col, PreviewColumnAction.SetAsSite);
        });
        ToggleIgnorePreviewColumnCommand = new RelayCommand<PreviewColumnHeaderModel>(col =>
        {
            if (col is null) return;
            Preview!.AssignColumnRole(col, col.AssignedRole == PreviewColumnRole.Ignored
                ? PreviewColumnAction.RemoveFromIgnored
                : PreviewColumnAction.AddToIgnored);
        });
        ClearSiteColumnCommand = new RelayCommand(() => SiteColumn.IsEnabled = false);
        ClassifyObservedBinAsGoodCommand = new RelayCommand<ObservedSampleBinItem>(b =>
        {
            if (b is not null) SetBinCategory(b.Bin, SampleBinCategory.Good);
        });
        ClassifyObservedBinAsNonRetestFailCommand = new RelayCommand<ObservedSampleBinItem>(b =>
        {
            if (b is not null) SetBinCategory(b.Bin, SampleBinCategory.NonRetestFail);
        });
        ClassifyObservedBinAsRetestEligibleCommand = new RelayCommand<ObservedSampleBinItem>(b =>
        {
            if (b is not null) SetBinCategory(b.Bin, SampleBinCategory.RetestEligible);
        });
        BatchClassifySelectedBinsAsGoodCommand = new RelayCommand(() => BatchClassifySelectedBins(SampleBinCategory.Good));
        BatchClassifySelectedBinsAsNonRetestFailCommand = new RelayCommand(() => BatchClassifySelectedBins(SampleBinCategory.NonRetestFail));
        BatchClassifySelectedBinsAsRetestEligibleCommand = new RelayCommand(() => BatchClassifySelectedBins(SampleBinCategory.RetestEligible));

        _maxReachedStep = Mode == ImportProfileEditorMode.Edit
            ? ProfileBuilderStep.BinRulesAndValidation
            : ProfileBuilderStep.SampleFile;

        ManualMode = new ManualFilenameModeViewModel(this);

        if (request.ExistingProfile is { } existing)
        {
            LoadFromProfile(existing);
        }
        else
        {
            InitializeNewDraft();
        }

        Preview = new ImportProfileSamplePreviewViewModel(this, previewService, previewUiDispatch, previewDebounce);
        Preview.PropertyChanged += OnPreviewPropertyChanged;
        VisualMapping = new VisualFilenameMappingViewModel(this);
        ManualMode.RefreshSummary();
        SubscribeDraftChanges();
        RefreshFilenameIdentificationPreview();
        RefreshObservedSampleBins();
        RefreshStepSummaries(null, ProfileBuilderStep.BinRulesAndValidation, includeAllSteps: false);
    }

    public ImportProfileSamplePreviewViewModel Preview { get; }

    public VisualFilenameMappingViewModel VisualMapping { get; }

    public ManualFilenameModeViewModel ManualMode { get; }

    public ImportProfileEditorMode Mode { get; }

    public string WindowTitle => Mode == ImportProfileEditorMode.Edit
        ? "Edit FT Import Profile"
        : "New FT Import Profile";

    public Guid ProfileId { get; }

    public string ProfileIdText => ProfileId.ToString("D");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchemaVersionText))]
    public partial int SchemaVersion { get; set; } = ImportProfile.CurrentSchemaVersion;

    public string SchemaVersionText => $"v{SchemaVersion}";

    public string ValidationScopeNote =>
        "Configuration validation checks rule consistency. Sample validation inspects a bounded sample only (not a full-file guarantee).";

    public string MissingPolicyNote =>
        "The selected policy applies to missing measurement cells in present columns. Measurement columns absent from a source file are always filled with numeric 0.";

    public bool IsEditMode => Mode == ImportProfileEditorMode.Edit;

    public bool IsOriginalSampleRequired => Mode == ImportProfileEditorMode.Create && !IsManualRegexMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1SampleFile))]
    [NotifyPropertyChangedFor(nameof(IsStep2Filename))]
    [NotifyPropertyChangedFor(nameof(IsStep3DataStructure))]
    [NotifyPropertyChangedFor(nameof(IsStep4ColumnMapping))]
    [NotifyPropertyChangedFor(nameof(IsStep5BinValidation))]
    [NotifyPropertyChangedFor(nameof(CurrentStepNumber))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial ProfileBuilderStep CurrentStep { get; set; } = ProfileBuilderStep.SampleFile;

    public bool IsStep1SampleFile => CurrentStep == ProfileBuilderStep.SampleFile;
    public bool IsStep2Filename => CurrentStep == ProfileBuilderStep.FilenameIdentification;
    public bool IsStep3DataStructure => CurrentStep == ProfileBuilderStep.DataStructure;
    public bool IsStep4ColumnMapping => CurrentStep == ProfileBuilderStep.ColumnMapping;
    public bool IsStep5BinValidation => CurrentStep == ProfileBuilderStep.BinRulesAndValidation;
    public int CurrentStepNumber => (int)CurrentStep + 1;
    public bool CanGoBack => CurrentStep > ProfileBuilderStep.SampleFile;
    public bool CanGoNext => CurrentStep < ProfileBuilderStep.BinRulesAndValidation;
    public bool CanSave => CurrentStep == ProfileBuilderStep.BinRulesAndValidation || IsEditMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOriginalSampleFile))]
    [NotifyPropertyChangedFor(nameof(OriginalSampleFileName))]
    public partial string? OriginalSampleFilePath { get; private set; }

    public bool HasOriginalSampleFile => !string.IsNullOrWhiteSpace(OriginalSampleFilePath);

    public string OriginalSampleFileName => string.IsNullOrWhiteSpace(OriginalSampleFilePath)
        ? "No original sample selected"
        : Path.GetFileName(OriginalSampleFilePath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRetestSampleFile))]
    [NotifyPropertyChangedFor(nameof(RetestSampleFileName))]
    public partial string? RetestSampleFilePath { get; private set; }

    public bool HasRetestSampleFile => !string.IsNullOrWhiteSpace(RetestSampleFilePath);

    public string RetestSampleFileName => string.IsNullOrWhiteSpace(RetestSampleFilePath)
        ? "No retest sample selected (optional)"
        : Path.GetFileName(RetestSampleFilePath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExtensionInputError))]
    public partial string? ExtensionInputError { get; private set; }

    public bool HasExtensionInputError => !string.IsNullOrWhiteSpace(ExtensionInputError);

    public ImportProfile? SavedProfile { get; private set; }

    // ---- 1. General ----

    [ObservableProperty]
    public partial string ProfileName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewExtensionText { get; set; } = string.Empty;

    public ObservableCollection<string> AcceptedExtensions { get; } = [];

    // ---- 2. Filename Rules ----

    [ObservableProperty]
    public partial bool IsManualSettingsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStructuredMode))]
    [NotifyPropertyChangedFor(nameof(IsRegexMode))]
    [NotifyPropertyChangedFor(nameof(IsManualRegexMode))]
    [NotifyPropertyChangedFor(nameof(IsAutoModeSelected))]
    [NotifyPropertyChangedFor(nameof(IsManualModeSelected))]
    [NotifyPropertyChangedFor(nameof(IsOriginalSampleRequired))]
    [NotifyPropertyChangedFor(nameof(SchemaVersionText))]
    public partial FilenameRuleMode FilenameMode { get; set; } = FilenameRuleMode.Structured;

    public bool IsStructuredMode => FilenameMode == FilenameRuleMode.Structured;

    public bool IsRegexMode => FilenameMode == FilenameRuleMode.Regex;

    public bool IsManualRegexMode => FilenameMode == FilenameRuleMode.ManualRegex;

    public bool IsAutoModeSelected
    {
        get => FilenameMode != FilenameRuleMode.ManualRegex;
        set
        {
            if (value && FilenameMode == FilenameRuleMode.ManualRegex)
            {
                FilenameMode = FilenameRuleMode.Structured;
            }
            else if (!value && FilenameMode != FilenameRuleMode.ManualRegex)
            {
                FilenameMode = FilenameRuleMode.ManualRegex;
            }
        }
    }

    public bool IsManualModeSelected
    {
        get => FilenameMode == FilenameRuleMode.ManualRegex;
        set => IsAutoModeSelected = !value;
    }

    partial void OnFilenameModeChanged(FilenameRuleMode value)
    {
        if (value == FilenameRuleMode.ManualRegex)
        {
            SchemaVersion = Math.Max(SchemaVersion, ImportProfile.SchemaVersionV3);
        }
        else if (Mode == ImportProfileEditorMode.Create)
        {
            SchemaVersion = FilenameRulesRequiresV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1;
        }

        ManualMode?.CancelPendingPreview();
        ManualMode?.CancelBatchValidation();
        ManualMode?.RefreshSummary();
        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
    }

    public void NotifyManualRulesChanged()
    {
        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
    }

    // Each character in this string is a segment delimiter (e.g. "_" or "._").
    [ObservableProperty]
    public partial string SegmentDelimitersText { get; set; } = "_";

    public FilenameFieldDraft LotIdField { get; } = new("Lot ID", isRequired: true);

    public FilenameFieldDraft TestStageField { get; } = new("Test Stage", isRequired: true);

    public FilenameFieldDraft RetestRoleField { get; } = new("Retest Role Field (Optional)", isRequired: false);

    [ObservableProperty]
    public partial string OriginalToken { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RetestMarker { get; set; } = string.Empty;

    public FilenameFieldDraft RetestRoundField { get; } = new("Retest Round Field (Optional)", isRequired: false);

    public FilenameFieldDraft FilePartField { get; } = new("File Part / Sequence (Optional)", isRequired: false);

    [ObservableProperty]
    public partial string AdvancedRegexPattern { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasV2Capabilities))]
    [NotifyPropertyChangedFor(nameof(ManualV2SummaryText))]
    public partial bool? AllowUnnumberedRegexRetest { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasV2Capabilities))]
    [NotifyPropertyChangedFor(nameof(ManualV2SummaryText))]
    public partial IReadOnlyList<FilenameStageMapping>? RetestStageMappings { get; set; }

    public bool HasV2Capabilities =>
        AllowUnnumberedRegexRetest == true
        || (RetestStageMappings is { Count: > 0 });

    public string ManualV2SummaryText
    {
        get
        {
            if (!HasV2Capabilities)
            {
                return string.Empty;
            }

            var parts = new List<string>(2);
            if (AllowUnnumberedRegexRetest == true)
            {
                parts.Add($"Unnumbered Regex Retest (Marker: '{RetestMarker}')");
            }

            if (RetestStageMappings is { Count: > 0 } maps)
            {
                parts.Add("Stage Mappings: " + string.Join(", ", maps.Select(m => $"{m.Kind} {m.RetestStage}->{m.CanonicalStage}")));
            }

            return $"Schema v{SchemaVersion} capabilities preserved: " + string.Join(" | ", parts);
        }
    }

    // ---- 3. Datalog Structure ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustomDelimiter))]
    public partial DelimiterPreset DelimiterPreset { get; set; } = DelimiterPreset.Comma;

    [ObservableProperty]
    public partial string CustomDelimiter { get; set; } = string.Empty;

    public bool ShowCustomDelimiter => DelimiterPreset == DelimiterPreset.Custom;

    public RowIdentifierDraft HeaderRow { get; } = new("Header Row (Required)", isRequired: true);

    public RowIdentifierDraft DataStartRow { get; } = new("Data Start Row (Required)", isRequired: true);

    public RowIdentifierDraft UnitRow { get; } = new("Unit Row (Optional)", isRequired: false);

    public RowIdentifierDraft TargetRow { get; } = new("Target Row (Optional)", isRequired: false);

    public RowIdentifierDraft LslRow { get; } = new("LSL Row (Optional)", isRequired: false);

    public RowIdentifierDraft UslRow { get; } = new("USL Row (Optional)", isRequired: false);

    // ---- 4. Column & Composite Rules ----

    public ColumnSelectorDraft BinColumn { get; } = new("Bin Column (Required)", isRequired: true);

    public ColumnSelectorDraft SiteColumn { get; } = new("Site Column (Optional)", isRequired: false);

    public ObservableCollection<ColumnSelectorDraft> IgnoredColumns { get; } = [];

    public ObservableCollection<CompositeFieldDraft> CompositeFields { get; } = [];

    // ---- 5. Bin & Missing Rules ----

    [ObservableProperty]
    public partial string NewGoodBinText { get; set; } = string.Empty;

    public ObservableCollection<string> GoodBins { get; } = [];

    [ObservableProperty]
    public partial string NewNonRetestFailBinText { get; set; } = string.Empty;

    public ObservableCollection<string> NonRetestFailBins { get; } = [];

    // Explicit checkbox so the blank ("") missing marker is never silently discarded by list editing.
    [ObservableProperty]
    public partial bool IncludeBlankMissingMarker { get; set; } = true;

    [ObservableProperty]
    public partial string NewMissingMarkerText { get; set; } = string.Empty;

    public ObservableCollection<string> CustomMissingMarkers { get; } = [];

    [ObservableProperty]
    public partial MissingValuePolicy MissingPolicy { get; set; } = MissingValuePolicy.UseMissing;

    // ---- Validation State ----

    public ObservableCollection<ImportProfileValidationError> ValidationErrors { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationErrors))]
    public partial string? ValidationSummary { get; private set; }

    [ObservableProperty]
    public partial string? GeneralErrors { get; private set; }

    [ObservableProperty]
    public partial string? FilenameErrors { get; private set; }

    [ObservableProperty]
    public partial string? StructureErrors { get; private set; }

    [ObservableProperty]
    public partial string? ColumnsErrors { get; private set; }

    [ObservableProperty]
    public partial string? BinMissingErrors { get; private set; }

    public bool HasValidationErrors => ValidationErrors.Count > 0;

    // ---- Commands ----

    public IRelayCommand AddExtensionCommand { get; }
    public IRelayCommand<string> RemoveExtensionCommand { get; }
    public IRelayCommand AddIgnoredColumnCommand { get; }
    public IRelayCommand<ColumnSelectorDraft> RemoveIgnoredColumnCommand { get; }
    public IRelayCommand AddCompositeFieldCommand { get; }
    public IRelayCommand<CompositeFieldDraft> RemoveCompositeFieldCommand { get; }
    public IRelayCommand AddGoodBinCommand { get; }
    public IRelayCommand<string> RemoveGoodBinCommand { get; }
    public IRelayCommand AddNonRetestFailBinCommand { get; }
    public IRelayCommand<string> RemoveNonRetestFailBinCommand { get; }
    public IRelayCommand AddMissingMarkerCommand { get; }
    public IRelayCommand<string> AddPresetMissingMarkerCommand { get; }
    public IRelayCommand<string> RemoveMissingMarkerCommand { get; }
    public IRelayCommand BackCommand { get; }
    public IRelayCommand NextCommand { get; }
    public IRelayCommand<ProfileBuilderStep> GoToStepCommand { get; }
    public IRelayCommand ClearOriginalSampleCommand { get; }
    public IRelayCommand ClearRetestSampleCommand { get; }
    public IRelayCommand<FilenameSegmentChip> AssignSegmentToSelectedRoleCommand { get; }
    public IRelayCommand ApplySuggestedFilenameRulesCommand { get; }
    public IRelayCommand<PreviewRowRole> ClearOptionalRowRoleCommand { get; }
    public IRelayCommand SplitSelectedPhysicalColumnCommand { get; }
    public IRelayCommand UndoLastSplitCommand { get; }
    public IRelayCommand<PreviewColumnHeaderModel> AssignBinPreviewColumnCommand { get; }
    public IRelayCommand<PreviewColumnHeaderModel> AssignSitePreviewColumnCommand { get; }
    public IRelayCommand<PreviewColumnHeaderModel> ToggleIgnorePreviewColumnCommand { get; }
    public IRelayCommand ClearSiteColumnCommand { get; }
    public IRelayCommand<ObservedSampleBinItem> ClassifyObservedBinAsGoodCommand { get; }
    public IRelayCommand<ObservedSampleBinItem> ClassifyObservedBinAsNonRetestFailCommand { get; }
    public IRelayCommand<ObservedSampleBinItem> ClassifyObservedBinAsRetestEligibleCommand { get; }
    public IRelayCommand BatchClassifySelectedBinsAsGoodCommand { get; }
    public IRelayCommand BatchClassifySelectedBinsAsNonRetestFailCommand { get; }
    public IRelayCommand BatchClassifySelectedBinsAsRetestEligibleCommand { get; }

    public ObservableCollection<ObservedSampleBinItem> ObservedSampleBins { get; } = [];
    public ObservableCollection<WizardStepSummaryItem> StepSummaries { get; } = [];

    [ObservableProperty]
    public partial string ConfigurationStatusText { get; private set; } = "Not validated yet";

    public bool HasObservedSampleBins => ObservedSampleBins.Count > 0;

    public string ObservedBinsNote =>
        "Bounded sample only — additional Bin values may exist in full files. All unclassified Bins remain Retest Eligible.";

    public string SampleValidationStatusText
    {
        get
        {
            if (!HasOriginalSampleFile)
            {
                return "Not Tested (no original sample loaded)";
            }

            if (Preview!.IsLoading)
            {
                return "Checking bounded sample...";
            }

            if (Preview.HasOpenError)
            {
                return $"Sample Error: {Preview.OpenError}";
            }

            if (Preview.IsStructureResolved && Preview.IsMeasurementValidationSuccess)
            {
                return Preview.MeasurementValidationText;
            }

            return !string.IsNullOrWhiteSpace(Preview.MeasurementValidationText)
                ? Preview.MeasurementValidationText
                : (!string.IsNullOrWhiteSpace(Preview.StructureDiagnosticsText)
                    ? Preview.StructureDiagnosticsText!
                    : Preview.StructureStatusText);
        }
    }

    [ObservableProperty]
    public partial PhysicalPreviewColumn? SelectedPhysicalColumn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQuickSplitLiteralSeparator))]
    public partial CompositeSplitMode QuickSplitMode { get; set; } = CompositeSplitMode.Whitespace;

    public bool ShowQuickSplitLiteralSeparator => QuickSplitMode == CompositeSplitMode.Literal;

    [ObservableProperty]
    public partial string QuickSplitLiteralSeparator { get; set; } = "/";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuickSplitStatus))]
    public partial string? QuickSplitStatusText { get; private set; }

    public bool HasQuickSplitStatus => !string.IsNullOrWhiteSpace(QuickSplitStatusText);

    public bool CanUndoSplit => _splitUndoStack.Count > 0;

    public string RowRoleSummaryText =>
        $"Header: {FormatRowRole(HeaderRow)} | Data Start: {FormatRowRole(DataStartRow)}"
        + (TargetRow.IsEnabled ? $" | Target: {FormatRowRole(TargetRow)}" : string.Empty)
        + (UnitRow.IsEnabled ? $" | Unit: {FormatRowRole(UnitRow)}" : string.Empty)
        + (LslRow.IsEnabled ? $" | LSL: {FormatRowRole(LslRow)}" : string.Empty)
        + (UslRow.IsEnabled ? $" | USL: {FormatRowRole(UslRow)}" : string.Empty);

    public string ColumnMappingSummaryText =>
        $"BIN: {FormatColumnSelector(BinColumn)} | SITE: {(SiteColumn.IsEnabled ? FormatColumnSelector(SiteColumn) : "None")} | Ignored: {IgnoredColumns.Count} | Composite Rules: {CompositeFields.Count}";

    public ObservableCollection<FilenameSegmentChip> VisualSegments { get; } = [];

    [ObservableProperty]
    public partial FilenameAssignmentRole SelectedAssignmentRole { get; set; } = FilenameAssignmentRole.LotId;

    [ObservableProperty]
    public partial FilenameLiveIdentificationCard OriginalIdentification { get; private set; } =
        FilenameLiveIdentificationCard.Empty("No original sample selected");

    [ObservableProperty]
    public partial FilenameLiveIdentificationCard RetestIdentification { get; private set; } =
        FilenameLiveIdentificationCard.Empty("No retest sample selected");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestedFilenameRules))]
    public partial string? SuggestedFilenameSummary { get; private set; }

    public bool HasSuggestedFilenameRules => !string.IsNullOrEmpty(SuggestedFilenameSummary);

    private (int LotPos, int StagePos, int StageLen, int RetestPos, string RetestMarker, int? PartPos)? _pendingFilenameSuggestion;

    public bool IsStepAccessible(ProfileBuilderStep step) => IsEditMode || step <= _maxReachedStep;

    public void SetOriginalSampleFile(string? filePath)
    {
        var normalized = string.IsNullOrWhiteSpace(filePath) ? null : filePath.Trim();
        if (string.Equals(OriginalSampleFilePath, normalized, StringComparison.Ordinal))
        {
            return;
        }

        OriginalSampleFilePath = normalized;
        if (normalized is null)
        {
            if (Preview.HasSampleFile)
            {
                Preview.ClearSampleFile();
            }
        }
        else
        {
            SuggestAndAddExtensionFromSample(normalized);
            if (!string.Equals(Preview.SampleFilePath, normalized, StringComparison.Ordinal))
            {
                Preview.SetSampleFile(normalized);
            }
        }

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
    }

    private void OnPreviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ImportProfileSamplePreviewViewModel.LastInspection)
            or nameof(ImportProfileSamplePreviewViewModel.TableRevision)
            or nameof(ImportProfileSamplePreviewViewModel.IsLoading))
        {
            RefreshObservedSampleBins();
            OnPropertyChanged(nameof(SampleValidationStatusText));
        }

        if (e.PropertyName != nameof(ImportProfileSamplePreviewViewModel.SampleFilePath))
        {
            return;
        }

        var previewPath = string.IsNullOrWhiteSpace(Preview.SampleFilePath) ? null : Preview.SampleFilePath.Trim();
        if (string.Equals(OriginalSampleFilePath, previewPath, StringComparison.Ordinal))
        {
            return;
        }

        OriginalSampleFilePath = previewPath;
        if (previewPath is not null)
        {
            SuggestAndAddExtensionFromSample(previewPath);
        }

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
    }

    public void ClearOriginalSampleFile() => SetOriginalSampleFile(null);

    public void SetRetestSampleFile(string? filePath)
    {
        var normalized = string.IsNullOrWhiteSpace(filePath) ? null : filePath.Trim();
        RetestSampleFilePath = normalized;
        if (normalized is not null)
        {
            SuggestAndAddExtensionFromSample(normalized);
        }

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
    }

    public void ClearRetestSampleFile() => SetRetestSampleFile(null);

    public static string? SuggestExtensionFromSample(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var fileName = Path.GetFileName(filePath.Trim());
        if (string.IsNullOrEmpty(fileName))
        {
            return null;
        }

        var outerExt = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(outerExt) || outerExt.Length < 2)
        {
            return null;
        }

        if (CompoundArchiveSuffixes.Any(s => string.Equals(s, outerExt, StringComparison.OrdinalIgnoreCase)))
        {
            var innerStem = fileName[..^outerExt.Length];
            var innerExt = Path.GetExtension(innerStem);
            if (!string.IsNullOrEmpty(innerExt)
                && innerExt.Length is >= 2 and <= 10
                && !innerExt.Skip(1).All(char.IsDigit)
                && innerExt.IndexOfAny(InvalidExtensionChars) < 0)
            {
                return innerExt + outerExt;
            }
        }

        return outerExt;
    }

    private void SuggestAndAddExtensionFromSample(string filePath)
    {
        var suggested = SuggestExtensionFromSample(filePath);
        if (string.IsNullOrWhiteSpace(suggested))
        {
            return;
        }

        if (!AcceptedExtensions.Contains(suggested, StringComparer.OrdinalIgnoreCase))
        {
            AcceptedExtensions.Add(suggested);
        }
    }

    public ImportProfile BuildProfile()
    {
        var delimiters = SegmentDelimitersText
            .Distinct()
            .ToArray();

        var missingMarkers = new List<string>();
        if (IncludeBlankMissingMarker)
        {
            missingMarkers.Add(string.Empty);
        }

        foreach (var marker in CustomMissingMarkers)
        {
            if (marker.Length > 0 && !missingMarkers.Contains(marker, StringComparer.Ordinal))
            {
                missingMarkers.Add(marker);
            }
        }

        var isManual = FilenameMode == FilenameRuleMode.ManualRegex;
        var resolvedSchema = isManual
            ? Math.Max(SchemaVersion, ImportProfile.SchemaVersionV3)
            : Math.Max(SchemaVersion, FilenameRulesRequiresV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1);

        return new ImportProfile
        {
            Id = ProfileId,
            Name = ProfileName,
            SchemaVersion = resolvedSchema,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = AcceptedExtensions.ToArray(),
                Mode = FilenameMode,
                SegmentDelimiters = delimiters,
                LotId = LotIdField.ToModel() ?? new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = TestStageField.ToModel() ?? new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule
                {
                    RoleField = RetestRoleField.ToModel(),
                    OriginalToken = string.IsNullOrEmpty(OriginalToken) ? null : OriginalToken,
                    RetestMarker = string.IsNullOrEmpty(RetestMarker) ? null : RetestMarker,
                    RetestRoundField = RetestRoundField.ToModel(),
                    AllowUnnumberedRegexRetest = AllowUnnumberedRegexRetest
                },
                FilePart = FilePartField.ToModel(),
                AdvancedRegexPattern = string.IsNullOrWhiteSpace(AdvancedRegexPattern) ? null : AdvancedRegexPattern,
                RetestStageMappings = isManual ? ManualMode.BuildStageMappings() : RetestStageMappings,
                ManualRules = isManual ? ManualMode.BuildManualRules() : null
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ResolveDelimiter(),
                CompositeFields = CompositeFields.Select(c => c.ToModel()).ToArray(),
                HeaderRow = HeaderRow.ToModel()!,
                UnitRow = UnitRow.ToModel(),
                TargetRow = TargetRow.ToModel(),
                LslRow = LslRow.ToModel(),
                UslRow = UslRow.ToModel(),
                DataStartRow = DataStartRow.ToModel()!,
                BinColumn = BinColumn.ToModel()!,
                SiteColumn = SiteColumn.ToModel(),
                IgnoredColumns = IgnoredColumns.Select(c => c.ToModel()!).ToArray()
            },
            BinRules = new BinRuleSet
            {
                GoodBins = GoodBins.ToArray(),
                NonRetestFailBins = NonRetestFailBins.ToArray()
            },
            MissingValueRules = new MissingValueRuleSet
            {
                Markers = missingMarkers,
                Policy = MissingPolicy
            }
        };
    }

    public ImportProfileValidationResult Validate() =>
        ValidateUpToStep(ProfileBuilderStep.BinRulesAndValidation);

    public ImportProfileValidationResult ValidateUpToStep(ProfileBuilderStep step)
    {
        var profile = BuildProfile();
        var fullResult = _validator.Validate(profile);
        var scoped = new List<ImportProfileValidationError>();

        foreach (var err in fullResult.Errors)
        {
            if (GetStepForError(err) <= step)
            {
                scoped.Add(err);
            }
        }

        if (step >= ProfileBuilderStep.SampleFile && IsOriginalSampleRequired && !HasOriginalSampleFile)
        {
            scoped.Add(new ImportProfileValidationError(
                ImportProfileValidationCode.InvalidIdentity,
                nameof(OriginalSampleFilePath),
                "Original sample file is required for a new profile."));
        }

        if (step == ProfileBuilderStep.FilenameIdentification && fullResult.IsValid)
        {
            ValidateSampleFilenameClassification(profile, OriginalSampleFilePath, FtTestRole.Original, "Original sample", scoped);
            ValidateSampleFilenameClassification(profile, RetestSampleFilePath, FtTestRole.Retest, "Retest sample", scoped);
        }

        var includeAllSteps = step == ProfileBuilderStep.BinRulesAndValidation;
        ApplyValidationErrors(scoped, includeAllSteps: includeAllSteps, maxStep: step);
        return scoped.Count == 0 ? ImportProfileValidationResult.Valid : new ImportProfileValidationResult(scoped);
    }

    private void ValidateSampleFilenameClassification(
        ImportProfile profile,
        string? samplePath,
        FtTestRole expectedRole,
        string label,
        List<ImportProfileValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(samplePath))
        {
            return;
        }

        var match = _filenameMatcher.Match(profile, samplePath);
        if (!match.IsSuccess)
        {
            errors.Add(new ImportProfileValidationError(
                ImportProfileValidationCode.InvalidFilenameRules,
                nameof(ImportProfile.FilenameRules),
                $"{label} filename failed: {match.ErrorMessage}"));
        }
        else if (match.Value!.TestRole != expectedRole)
        {
            errors.Add(new ImportProfileValidationError(
                ImportProfileValidationCode.InvalidFilenameRules,
                nameof(ImportProfile.FilenameRules),
                $"{label} classified as {match.Value.TestRole}, expected {expectedRole}."));
        }
    }

    private static ProfileBuilderStep GetStepForError(ImportProfileValidationError err)
    {
        if (err.Code is ImportProfileValidationCode.InvalidIdentity or ImportProfileValidationCode.UnsupportedSchemaVersion
            || err.Field == nameof(FilenameRuleSet.AcceptedExtensions))
        {
            return ProfileBuilderStep.SampleFile;
        }

        if (err.Code == ImportProfileValidationCode.InvalidFilenameRules)
        {
            return ProfileBuilderStep.FilenameIdentification;
        }

        if (err.Code == ImportProfileValidationCode.ConflictingRowRules
            || (err.Code == ImportProfileValidationCode.InvalidStructureRules
                && !err.Field.StartsWith("CompositeFields", StringComparison.Ordinal)))
        {
            return ProfileBuilderStep.DataStructure;
        }

        if (err.Code is ImportProfileValidationCode.InvalidColumnSelector or ImportProfileValidationCode.ConflictingColumnRules
            || (err.Code == ImportProfileValidationCode.InvalidStructureRules
                && err.Field.StartsWith("CompositeFields", StringComparison.Ordinal)))
        {
            return ProfileBuilderStep.ColumnMapping;
        }

        return ProfileBuilderStep.BinRulesAndValidation;
    }

    private void ApplyValidationErrors(
        IReadOnlyList<ImportProfileValidationError> errors,
        bool includeAllSteps,
        ProfileBuilderStep maxStep)
    {
        ValidationErrors.Clear();
        foreach (var err in errors)
        {
            ValidationErrors.Add(err);
        }

        if (errors.Count == 0)
        {
            ValidationSummary = null;
            GeneralErrors = null;
            FilenameErrors = null;
            StructureErrors = null;
            ColumnsErrors = null;
            BinMissingErrors = null;
        }
        else
        {
            var primaryError = errors.FirstOrDefault(e => GetStepForError(e) == maxStep) ?? errors[0];
            ValidationSummary = $"Configuration has {errors.Count} validation issue(s): {FormatUserFriendlyMessage(primaryError.Message)}";
            GeneralErrors = JoinErrors(errors, e => GetStepForError(e) == ProfileBuilderStep.SampleFile);
            FilenameErrors = includeAllSteps || maxStep >= ProfileBuilderStep.FilenameIdentification
                ? JoinErrors(errors, e => GetStepForError(e) == ProfileBuilderStep.FilenameIdentification)
                : null;
            StructureErrors = includeAllSteps || maxStep >= ProfileBuilderStep.DataStructure
                ? JoinErrors(errors, e => GetStepForError(e) == ProfileBuilderStep.DataStructure)
                : null;
            ColumnsErrors = includeAllSteps || maxStep >= ProfileBuilderStep.ColumnMapping
                ? JoinErrors(errors, e => GetStepForError(e) == ProfileBuilderStep.ColumnMapping)
                : null;
            BinMissingErrors = includeAllSteps || maxStep >= ProfileBuilderStep.BinRulesAndValidation
                ? JoinErrors(errors, e => GetStepForError(e) == ProfileBuilderStep.BinRulesAndValidation)
                : null;
        }

        ConfigurationStatusText = errors.Count == 0
            ? (includeAllSteps ? "Configuration valid (ready to save)." : $"Step {(int)maxStep + 1} valid.")
            : $"Configuration has {errors.Count} issue(s).";
        RefreshStepSummaries(errors, maxStep, includeAllSteps);
        OnPropertyChanged(nameof(HasValidationErrors));
        OnPropertyChanged(nameof(SampleValidationStatusText));
    }

    private void InvalidateValidationResults()
    {
        ConfigurationStatusText = "Not validated yet (settings changed).";
        if (ValidationErrors.Count == 0 && ValidationSummary is null
            && GeneralErrors is null && FilenameErrors is null
            && StructureErrors is null && ColumnsErrors is null && BinMissingErrors is null)
        {
            RefreshStepSummaries(null, CurrentStep, includeAllSteps: false);
            return;
        }

        ValidationErrors.Clear();
        ValidationSummary = null;
        GeneralErrors = null;
        FilenameErrors = null;
        StructureErrors = null;
        ColumnsErrors = null;
        BinMissingErrors = null;
        RefreshStepSummaries(null, CurrentStep, includeAllSteps: false);
        OnPropertyChanged(nameof(HasValidationErrors));
    }

    private void GoBack()
    {
        if (CanGoBack)
        {
            CurrentStep = (ProfileBuilderStep)((int)CurrentStep - 1);
            NotifyWizardNavigationChanged();
        }
    }

    private void GoNext()
    {
        if (!CanGoNext)
        {
            return;
        }

        var check = ValidateUpToStep(CurrentStep);
        if (!check.IsValid)
        {
            return;
        }

        var next = (ProfileBuilderStep)((int)CurrentStep + 1);
        if (next > _maxReachedStep)
        {
            _maxReachedStep = next;
        }

        CurrentStep = next;
        NotifyWizardNavigationChanged();
    }

    private void GoToStep(ProfileBuilderStep target)
    {
        if (!IsStepAccessible(target))
        {
            return;
        }

        CurrentStep = target;
        NotifyWizardNavigationChanged();
    }

    partial void OnCurrentStepChanged(ProfileBuilderStep value)
    {
        NotifyWizardNavigationChanged();
        if (ValidationErrors.Any(e => GetStepForError(e) > value)
            || (value < ProfileBuilderStep.BinRulesAndValidation && ValidationErrors.Count > 0))
        {
            InvalidateValidationResults();
        }
        Preview?.RefreshStepDiagnostics();
        OnPropertyChanged(nameof(SampleValidationStatusText));
    }

    private void NotifyWizardNavigationChanged()
    {
        BackCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        GoToStepCommand.NotifyCanExecuteChanged();
    }

    public bool TrySave()
    {
        var profile = BuildProfile();
        var result = Validate();
        if (!result.IsValid)
        {
            SavedProfile = null;
            return false;
        }

        SavedProfile = profile;
        return true;
    }

    internal void SetInputError(string message)
    {
        ValidationSummary = message;
        SavedProfile = null;
    }

    internal void RunSuppressed(Action action)
    {
        _suppressAutoRefresh = true;
        try
        {
            action();
        }
        finally
        {
            _suppressAutoRefresh = false;
        }
    }

    public void Dispose()
    {
        VisualMapping.Dispose();
        ManualMode.Dispose();
        Preview.PropertyChanged -= OnPreviewPropertyChanged;
        Preview.Dispose();
    }

    private enum DraftChangeImpact
    {
        None,
        ConfigurationOnly,
        FilenameOnly,
        ObservedBinsOnly,
        StructureAndMapping
    }

    private void SubscribeDraftChanges()
    {
        PropertyChanged += OnDraftPropertyChanged;
        AcceptedExtensions.CollectionChanged += (_, _) => ApplyDraftChangeImpact(DraftChangeImpact.FilenameOnly);
        IgnoredColumns.CollectionChanged += OnIgnoredColumnsChanged;
        CompositeFields.CollectionChanged += OnCompositeFieldsChanged;
        GoodBins.CollectionChanged += (_, _) => ApplyDraftChangeImpact(DraftChangeImpact.ObservedBinsOnly);
        NonRetestFailBins.CollectionChanged += (_, _) => ApplyDraftChangeImpact(DraftChangeImpact.ObservedBinsOnly);
        CustomMissingMarkers.CollectionChanged += (_, _) => ApplyDraftChangeImpact(DraftChangeImpact.StructureAndMapping);

        foreach (var child in new INotifyPropertyChanged[]
        {
            LotIdField, TestStageField, RetestRoleField, RetestRoundField, FilePartField,
            HeaderRow, DataStartRow, UnitRow, TargetRow, LslRow, UslRow,
            BinColumn, SiteColumn
        })
        {
            child.PropertyChanged += OnDraftPropertyChanged;
        }

        foreach (var col in IgnoredColumns)
        {
            col.PropertyChanged += OnDraftPropertyChanged;
        }

        foreach (var comp in CompositeFields)
        {
            HookCompositeDraft(comp);
        }
    }

    private void HookCompositeDraft(CompositeFieldDraft comp)
    {
        comp.PropertyChanged += OnDraftPropertyChanged;
        comp.SourceColumn.PropertyChanged += OnDraftPropertyChanged;
        comp.OutputNames.CollectionChanged += OnCompositeOutputNamesChanged;
        foreach (var item in comp.OutputNames)
        {
            item.PropertyChanged += OnDraftPropertyChanged;
        }
    }

    private void OnCompositeOutputNamesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (CompositeOutputNameItem item in e.NewItems)
            {
                item.PropertyChanged += OnDraftPropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (CompositeOutputNameItem item in e.OldItems)
            {
                item.PropertyChanged -= OnDraftPropertyChanged;
            }
        }

        InvalidateValidationResults();
        OnPropertyChanged(nameof(ColumnMappingSummaryText));
        TriggerPreviewRefresh();
    }

    private void OnIgnoredColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (ColumnSelectorDraft col in e.NewItems)
            {
                col.PropertyChanged += OnDraftPropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (ColumnSelectorDraft col in e.OldItems)
            {
                col.PropertyChanged -= OnDraftPropertyChanged;
            }
        }

        InvalidateValidationResults();
        TriggerPreviewRefresh();
    }

    private void OnCompositeFieldsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (CompositeFieldDraft comp in e.NewItems)
            {
                HookCompositeDraft(comp);
            }
        }

        InvalidateValidationResults();
        TriggerPreviewRefresh();
    }

    private void OnDraftPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var impact = ClassifyDraftPropertyChange(sender, e.PropertyName);
        ApplyDraftChangeImpact(impact);
    }

    private static DraftChangeImpact ClassifyDraftPropertyChange(object? sender, string? propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return DraftChangeImpact.StructureAndMapping;
        }

        return sender switch
        {
            ImportProfileBuilderViewModel => propertyName switch
            {
                nameof(ValidationSummary) or nameof(HasValidationErrors)
                    or nameof(GeneralErrors) or nameof(FilenameErrors) or nameof(StructureErrors)
                    or nameof(ColumnsErrors) or nameof(BinMissingErrors)
                    or nameof(CurrentStep) or nameof(IsStep1SampleFile) or nameof(IsStep2Filename)
                    or nameof(IsStep3DataStructure) or nameof(IsStep4ColumnMapping) or nameof(IsStep5BinValidation)
                    or nameof(CurrentStepNumber) or nameof(CanGoBack) or nameof(CanGoNext) or nameof(CanSave)
                    or nameof(OriginalSampleFilePath) or nameof(HasOriginalSampleFile) or nameof(OriginalSampleFileName)
                    or nameof(RetestSampleFilePath) or nameof(HasRetestSampleFile) or nameof(RetestSampleFileName)
                    or nameof(ExtensionInputError) or nameof(HasExtensionInputError)
                    or nameof(SelectedAssignmentRole) or nameof(OriginalIdentification) or nameof(RetestIdentification)
                    or nameof(SuggestedFilenameSummary) or nameof(HasSuggestedFilenameRules)
                    or nameof(SelectedPhysicalColumn) or nameof(QuickSplitMode) or nameof(ShowQuickSplitLiteralSeparator)
                    or nameof(QuickSplitLiteralSeparator) or nameof(QuickSplitStatusText) or nameof(HasQuickSplitStatus)
                    or nameof(CanUndoSplit) or nameof(RowRoleSummaryText) or nameof(ColumnMappingSummaryText)
                    or nameof(ConfigurationStatusText) or nameof(HasObservedSampleBins) or nameof(SampleValidationStatusText)
                    or nameof(NewExtensionText) or nameof(NewGoodBinText) or nameof(NewNonRetestFailBinText)
                    or nameof(NewMissingMarkerText)
                    or nameof(IsStructuredMode) or nameof(IsRegexMode) or nameof(IsManualRegexMode)
                    or nameof(IsAutoModeSelected) or nameof(IsManualModeSelected)
                    or nameof(IsOriginalSampleRequired) or nameof(SchemaVersionText)
                    or nameof(ShowCustomDelimiter)
                    or nameof(IsManualSettingsExpanded) or nameof(SchemaVersion)
                    or nameof(HasV2Capabilities) or nameof(ManualV2SummaryText)
                    => DraftChangeImpact.None,

                nameof(ProfileName) => DraftChangeImpact.ConfigurationOnly,

                nameof(FilenameMode) or nameof(SegmentDelimitersText) or nameof(OriginalToken)
                    or nameof(RetestMarker) or nameof(AdvancedRegexPattern)
                    or nameof(AllowUnnumberedRegexRetest) or nameof(RetestStageMappings)
                    => DraftChangeImpact.FilenameOnly,

                nameof(DelimiterPreset) or nameof(CustomDelimiter)
                    or nameof(IncludeBlankMissingMarker) or nameof(MissingPolicy)
                    => DraftChangeImpact.StructureAndMapping,

                _ => DraftChangeImpact.StructureAndMapping
            },

            FilenameFieldDraft => propertyName switch
            {
                nameof(FilenameFieldDraft.IsEnabled) or nameof(FilenameFieldDraft.Kind)
                    or nameof(FilenameFieldDraft.SegmentPosition) or nameof(FilenameFieldDraft.Marker)
                    or nameof(FilenameFieldDraft.MarkerOccurrence) or nameof(FilenameFieldDraft.StartPosition)
                    or nameof(FilenameFieldDraft.Length) or nameof(FilenameFieldDraft.Pattern)
                    => DraftChangeImpact.FilenameOnly,
                "IsWholeSegmentMode" or "IsSplitMarkerMode" or "IsPositionRangeMode"
                    or "IsRegexCaptureMode" or "Summary"
                    => DraftChangeImpact.None,
                _ => DraftChangeImpact.StructureAndMapping
            },

            RowIdentifierDraft => propertyName switch
            {
                nameof(RowIdentifierDraft.IsEnabled) or nameof(RowIdentifierDraft.Kind)
                    or nameof(RowIdentifierDraft.RowNumber) or nameof(RowIdentifierDraft.Keyword)
                    or nameof(RowIdentifierDraft.SearchAnyColumn) or nameof(RowIdentifierDraft.ColumnPosition)
                    or nameof(RowIdentifierDraft.MatchMode)
                    => DraftChangeImpact.StructureAndMapping,
                "IsFixedRowMode" or "IsKeywordMatchMode" or "Summary"
                    => DraftChangeImpact.None,
                _ => DraftChangeImpact.StructureAndMapping
            },

            ColumnSelectorDraft => propertyName switch
            {
                nameof(ColumnSelectorDraft.IsEnabled) or nameof(ColumnSelectorDraft.Kind)
                    or nameof(ColumnSelectorDraft.HeaderName) or nameof(ColumnSelectorDraft.ColumnPosition)
                    => DraftChangeImpact.StructureAndMapping,
                "IsHeaderMode" or "IsPositionMode" or "Summary"
                    => DraftChangeImpact.None,
                _ => DraftChangeImpact.StructureAndMapping
            },

            CompositeFieldDraft => propertyName switch
            {
                nameof(CompositeFieldDraft.NewOutputName) => DraftChangeImpact.None,
                nameof(CompositeFieldDraft.SplitMode) or nameof(CompositeFieldDraft.Separator)
                    => DraftChangeImpact.StructureAndMapping,
                "IsLiteralSplitMode" or "IsWhitespaceSplitMode" or "ShowLiteralSeparator" or "Summary"
                    => DraftChangeImpact.None,
                _ => DraftChangeImpact.StructureAndMapping
            },

            CompositeOutputNameItem => propertyName switch
            {
                nameof(CompositeOutputNameItem.Name) => DraftChangeImpact.StructureAndMapping,
                _ => DraftChangeImpact.StructureAndMapping
            },

            _ => DraftChangeImpact.StructureAndMapping
        };
    }

    private void ApplyDraftChangeImpact(DraftChangeImpact impact)
    {
        switch (impact)
        {
            case DraftChangeImpact.None:
                return;

            case DraftChangeImpact.ConfigurationOnly:
                InvalidateValidationResults();
                return;

            case DraftChangeImpact.FilenameOnly:
                InvalidateValidationResults();
                RefreshFilenameIdentificationPreview();
                VisualMapping?.NotifyAppliedRuleChanged();
                if (!_suppressAutoRefresh)
                {
                    Preview.RefreshFilenameOnly();
                }
                return;

            case DraftChangeImpact.ObservedBinsOnly:
                InvalidateValidationResults();
                RefreshObservedSampleBins();
                return;

            case DraftChangeImpact.StructureAndMapping:
            default:
                InvalidateValidationResults();
                OnPropertyChanged(nameof(RowRoleSummaryText));
                OnPropertyChanged(nameof(ColumnMappingSummaryText));
                RefreshObservedSampleBins();
                RefreshFilenameIdentificationPreview();
                TriggerPreviewRefresh();
                return;
        }
    }

    private void TriggerPreviewRefresh()
    {
        if (_suppressAutoRefresh)
        {
            return;
        }

        Preview.RequestRefresh(immediate: false);
    }

    private void InitializeNewDraft()
    {
        ProfileName = string.Empty;
        AcceptedExtensions.Add(".csv");

        FilenameMode = FilenameRuleMode.Structured;
        SegmentDelimitersText = "_";
        LotIdField.Kind = FilenameFieldKind.WholeSegment;
        LotIdField.SegmentPosition = 1;
        TestStageField.Kind = FilenameFieldKind.WholeSegment;
        TestStageField.SegmentPosition = 2;
        RetestRoleField.IsEnabled = false;
        OriginalToken = string.Empty;
        RetestMarker = "R";
        RetestRoundField.IsEnabled = false;
        FilePartField.IsEnabled = false;
        AdvancedRegexPattern = string.Empty;
        AllowUnnumberedRegexRetest = null;
        RetestStageMappings = null;
        ManualMode.ResetDefaults();

        DelimiterPreset = DelimiterPreset.Comma;
        HeaderRow.Kind = RowMatchKind.FixedRowIndex;
        HeaderRow.RowNumber = 1;
        DataStartRow.Kind = RowMatchKind.FixedRowIndex;
        DataStartRow.RowNumber = 2;
        UnitRow.IsEnabled = false;
        TargetRow.IsEnabled = false;
        LslRow.IsEnabled = false;
        UslRow.IsEnabled = false;

        BinColumn.Kind = ColumnSelectorKind.HeaderName;
        BinColumn.HeaderName = "BIN";
        SiteColumn.IsEnabled = false;

        GoodBins.Add("1");
        IncludeBlankMissingMarker = true;
        MissingPolicy = MissingValuePolicy.UseMissing;
    }

    private void LoadFromProfile(ImportProfile profile)
    {
        ProfileName = profile.Name;
        AcceptedExtensions.Clear();
        foreach (var ext in profile.FilenameRules.AcceptedExtensions)
        {
            AcceptedExtensions.Add(ext);
        }

        FilenameMode = profile.FilenameRules.Mode;
        SegmentDelimitersText = new string(profile.FilenameRules.SegmentDelimiters.ToArray());
        LotIdField.LoadFrom(profile.FilenameRules.LotId);
        TestStageField.LoadFrom(profile.FilenameRules.TestStage);
        RetestRoleField.LoadFrom(profile.FilenameRules.Retest.RoleField);
        OriginalToken = profile.FilenameRules.Retest.OriginalToken ?? string.Empty;
        RetestMarker = profile.FilenameRules.Retest.RetestMarker ?? string.Empty;
        RetestRoundField.LoadFrom(profile.FilenameRules.Retest.RetestRoundField);
        FilePartField.LoadFrom(profile.FilenameRules.FilePart);
        AdvancedRegexPattern = profile.FilenameRules.AdvancedRegexPattern ?? string.Empty;
        AllowUnnumberedRegexRetest = profile.FilenameRules.Retest.AllowUnnumberedRegexRetest;
        RetestStageMappings = profile.FilenameRules.RetestStageMappings?.ToArray();
        ManualMode.LoadFromRuleSet(profile.FilenameRules);
        SchemaVersion = Math.Max(
            profile.SchemaVersion,
            profile.RequiresSchemaV3()
                ? ImportProfile.SchemaVersionV3
                : (FilenameRulesRequiresV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1));

        LoadDelimiter(profile.StructureRules.Delimiter);
        HeaderRow.LoadFrom(profile.StructureRules.HeaderRow);
        DataStartRow.LoadFrom(profile.StructureRules.DataStartRow);
        UnitRow.LoadFrom(profile.StructureRules.UnitRow);
        TargetRow.LoadFrom(profile.StructureRules.TargetRow);
        LslRow.LoadFrom(profile.StructureRules.LslRow);
        UslRow.LoadFrom(profile.StructureRules.UslRow);

        BinColumn.LoadFrom(profile.StructureRules.BinColumn);
        SiteColumn.LoadFrom(profile.StructureRules.SiteColumn);

        IgnoredColumns.Clear();
        foreach (var ignored in profile.StructureRules.IgnoredColumns)
        {
            var draft = new ColumnSelectorDraft("Ignored Column", isRequired: true);
            draft.LoadFrom(ignored);
            IgnoredColumns.Add(draft);
        }

        CompositeFields.Clear();
        foreach (var composite in profile.StructureRules.CompositeFields)
        {
            var draft = new CompositeFieldDraft();
            draft.LoadFrom(composite);
            CompositeFields.Add(draft);
        }

        GoodBins.Clear();
        foreach (var bin in profile.BinRules.GoodBins)
        {
            GoodBins.Add(bin);
        }

        NonRetestFailBins.Clear();
        foreach (var bin in profile.BinRules.NonRetestFailBins)
        {
            NonRetestFailBins.Add(bin);
        }

        IncludeBlankMissingMarker = profile.MissingValueRules.Markers.Contains(string.Empty, StringComparer.Ordinal);
        CustomMissingMarkers.Clear();
        foreach (var marker in profile.MissingValueRules.Markers)
        {
            if (marker.Length > 0)
            {
                CustomMissingMarkers.Add(marker);
            }
        }

        MissingPolicy = profile.MissingValueRules.Policy;
    }

    private void LoadDelimiter(string delimiter)
    {
        switch (delimiter)
        {
            case ",":
                DelimiterPreset = DelimiterPreset.Comma;
                CustomDelimiter = string.Empty;
                break;
            case "\t":
                DelimiterPreset = DelimiterPreset.Tab;
                CustomDelimiter = string.Empty;
                break;
            case ";":
                DelimiterPreset = DelimiterPreset.Semicolon;
                CustomDelimiter = string.Empty;
                break;
            default:
                DelimiterPreset = DelimiterPreset.Custom;
                CustomDelimiter = delimiter;
                break;
        }
    }

    private string ResolveDelimiter() => DelimiterPreset switch
    {
        DelimiterPreset.Comma => ",",
        DelimiterPreset.Tab => "\t",
        DelimiterPreset.Semicolon => ";",
        _ => CustomDelimiter
    };

    private static string? JoinErrors(
        IReadOnlyList<ImportProfileValidationError> errors,
        Func<ImportProfileValidationError, bool> predicate)
    {
        var matched = errors.Where(predicate).Select(e => FormatUserFriendlyMessage(e.Message)).ToArray();
        return matched.Length == 0 ? null : string.Join(Environment.NewLine, matched);
    }

    internal static string FormatUserFriendlyMessage(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        return message
            .Replace("Retest.RetestRoundField", "Retest Round", StringComparison.Ordinal)
            .Replace("Retest.RoleField", "Retest Role", StringComparison.Ordinal)
            .Replace("HeaderRow", "Header Row", StringComparison.Ordinal)
            .Replace("DataStartRow", "Data Start Row", StringComparison.Ordinal)
            .Replace("UnitRow", "Unit Row", StringComparison.Ordinal)
            .Replace("TargetRow", "Target Row", StringComparison.Ordinal)
            .Replace("LslRow", "LSL Row", StringComparison.Ordinal)
            .Replace("UslRow", "USL Row", StringComparison.Ordinal)
            .Replace("BinColumn", "BIN Column", StringComparison.Ordinal)
            .Replace("SiteColumn", "SITE Column", StringComparison.Ordinal)
            .Replace("IgnoredColumns", "Ignored Columns", StringComparison.Ordinal)
            .Replace("CompositeFields", "Composite Split Rules", StringComparison.Ordinal)
            .Replace("SegmentIndex", "Segment Position", StringComparison.Ordinal)
            .Replace("StartIndex", "Start Position", StringComparison.Ordinal)
            .Replace("MarkerOccurrence", "Marker Occurrence", StringComparison.Ordinal)
            .Replace("LotId", "Lot ID", StringComparison.Ordinal)
            .Replace("TestStage", "Test Stage", StringComparison.Ordinal)
            .Replace("FilePart", "File Part", StringComparison.Ordinal)
            .Replace("AcceptedExtensions", "Accepted Extensions", StringComparison.Ordinal)
            .Replace("AdvancedRegexPattern", "Advanced Regex Pattern", StringComparison.Ordinal);
    }

    private void AddExtension()
    {
        var value = NewExtensionText.Trim();
        if (value.Length == 0)
        {
            ExtensionInputError = "Enter a file extension (for example .Reg or .Reg.zip).";
            return;
        }

        if (!value.StartsWith('.'))
        {
            value = "." + value;
        }

        if (value.Length < 2
            || value.Any(char.IsWhiteSpace)
            || value.IndexOfAny(InvalidExtensionChars) >= 0)
        {
            ExtensionInputError = $"Invalid file extension '{value}'.";
            return;
        }

        if (AcceptedExtensions.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            ExtensionInputError = $"Extension '{value}' is already in the list.";
            return;
        }

        ExtensionInputError = null;
        AcceptedExtensions.Add(value);
        NewExtensionText = string.Empty;
    }

    partial void OnNewExtensionTextChanged(string value)
    {
        if (ExtensionInputError is not null)
        {
            ExtensionInputError = null;
        }
    }

    private void RemoveExtension(string? ext)
    {
        if (ext is not null)
        {
            AcceptedExtensions.Remove(ext);
        }
    }

    private void AddIgnoredColumn()
    {
        IgnoredColumns.Add(new ColumnSelectorDraft("Ignored Column", isRequired: true));
    }

    private void RemoveIgnoredColumn(ColumnSelectorDraft? draft)
    {
        if (draft is not null)
        {
            IgnoredColumns.Remove(draft);
        }
    }

    private void AddCompositeField()
    {
        CompositeFields.Add(new CompositeFieldDraft());
    }

    private void RemoveCompositeField(CompositeFieldDraft? draft)
    {
        if (draft is not null)
        {
            CompositeFields.Remove(draft);
        }
    }

    private void AddGoodBin()
    {
        // Preserve exact string including leading zeros ("1", "01", "001" remain distinct).
        var value = NewGoodBinText;
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!GoodBins.Contains(value, StringComparer.Ordinal))
        {
            GoodBins.Add(value);
        }

        NewGoodBinText = string.Empty;
    }

    private void RemoveGoodBin(string? bin)
    {
        if (bin is not null)
        {
            GoodBins.Remove(bin);
        }
    }

    private void AddNonRetestFailBin()
    {
        var value = NewNonRetestFailBinText;
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!NonRetestFailBins.Contains(value, StringComparer.Ordinal))
        {
            NonRetestFailBins.Add(value);
        }

        NewNonRetestFailBinText = string.Empty;
    }

    private void RemoveNonRetestFailBin(string? bin)
    {
        if (bin is not null)
        {
            NonRetestFailBins.Remove(bin);
        }
    }

    private void AddMissingMarker()
    {
        var value = NewMissingMarkerText;
        if (value.Length == 0)
        {
            IncludeBlankMissingMarker = true;
            return;
        }

        if (!CustomMissingMarkers.Contains(value, StringComparer.Ordinal))
        {
            CustomMissingMarkers.Add(value);
        }

        NewMissingMarkerText = string.Empty;
    }

    private void AddPresetMissingMarker(string? marker)
    {
        if (string.IsNullOrEmpty(marker))
        {
            IncludeBlankMissingMarker = true;
            return;
        }

        if (!CustomMissingMarkers.Contains(marker, StringComparer.Ordinal))
        {
            CustomMissingMarkers.Add(marker);
        }
    }

    public void AssignSegmentToSelectedRole(FilenameSegmentChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        var targetField = SelectedAssignmentRole switch
        {
            FilenameAssignmentRole.LotId => LotIdField,
            FilenameAssignmentRole.TestStage => TestStageField,
            FilenameAssignmentRole.RetestRole => RetestRoleField,
            FilenameAssignmentRole.RetestRound => RetestRoundField,
            FilenameAssignmentRole.FilePart => FilePartField,
            _ => LotIdField
        };

        RunSuppressed(() =>
        {
            if (FilenameMode != FilenameRuleMode.Structured)
            {
                FilenameMode = FilenameRuleMode.Structured;
            }

            if (!targetField.IsEnabled)
            {
                targetField.IsEnabled = true;
            }

            if (targetField.Kind == FilenameFieldKind.RegexCapture)
            {
                targetField.Kind = FilenameFieldKind.WholeSegment;
            }

            targetField.SegmentPosition = chip.Position;
        });

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
        TriggerPreviewRefresh();
    }

    private void ApplySuggestedFilenameRules()
    {
        if (_pendingFilenameSuggestion is not { } s)
        {
            return;
        }

        RunSuppressed(() =>
        {
            FilenameMode = FilenameRuleMode.Structured;
            LotIdField.Kind = FilenameFieldKind.WholeSegment;
            LotIdField.SegmentPosition = s.LotPos;

            if (s.StageLen > 0)
            {
                TestStageField.Kind = FilenameFieldKind.FixedRange;
                TestStageField.SegmentPosition = s.StagePos;
                TestStageField.StartPosition = 1;
                TestStageField.Length = s.StageLen;
            }
            else
            {
                TestStageField.Kind = FilenameFieldKind.WholeSegment;
                TestStageField.SegmentPosition = s.StagePos;
            }

            RetestRoleField.IsEnabled = true;
            RetestRoleField.Kind = FilenameFieldKind.WholeSegment;
            RetestRoleField.SegmentPosition = s.RetestPos;
            RetestMarker = s.RetestMarker;

            RetestRoundField.IsEnabled = true;
            RetestRoundField.Kind = FilenameFieldKind.MarkerAfter;
            RetestRoundField.SegmentPosition = s.RetestPos;
            RetestRoundField.Marker = s.RetestMarker;
            RetestRoundField.MarkerOccurrence = 1;

            if (s.PartPos is { } partPos)
            {
                FilePartField.IsEnabled = true;
                FilePartField.Kind = FilenameFieldKind.WholeSegment;
                FilePartField.SegmentPosition = partPos;
            }
        });

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
        TriggerPreviewRefresh();
    }

    private bool FilenameRulesRequiresV2() =>
        AllowUnnumberedRegexRetest == true
        || (RetestStageMappings is { Count: > 0 });

    internal void ApplyGeneratedFilenameRuleSet(FilenameRuleSet ruleSet, int requiredSchemaVersion = ImportProfile.SchemaVersionV1)
    {
        RunSuppressed(() =>
        {
            foreach (var ext in ruleSet.AcceptedExtensions)
            {
                if (!AcceptedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    AcceptedExtensions.Add(ext);
                }
            }

            FilenameMode = ruleSet.Mode;
            SegmentDelimitersText = new string(ruleSet.SegmentDelimiters.ToArray());
            LotIdField.LoadFrom(ruleSet.LotId);
            TestStageField.LoadFrom(ruleSet.TestStage);
            RetestRoleField.LoadFrom(ruleSet.Retest.RoleField);
            OriginalToken = ruleSet.Retest.OriginalToken ?? string.Empty;
            RetestMarker = ruleSet.Retest.RetestMarker ?? string.Empty;
            RetestRoundField.LoadFrom(ruleSet.Retest.RetestRoundField);
            FilePartField.LoadFrom(ruleSet.FilePart);
            AdvancedRegexPattern = ruleSet.AdvancedRegexPattern ?? string.Empty;
            AllowUnnumberedRegexRetest = ruleSet.Retest.AllowUnnumberedRegexRetest;
            RetestStageMappings = ruleSet.RetestStageMappings?.ToArray();
            SchemaVersion = Math.Max(SchemaVersion, Math.Max(requiredSchemaVersion, ruleSet.RequiresSchemaV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1));
        });

        InvalidateValidationResults();
        RefreshFilenameIdentificationPreview();
        Preview.RefreshFilenameOnly();
    }

    public void RefreshFilenameIdentificationPreview()
    {
        VisualMapping?.SyncSampleFromOwner();
        var profile = BuildProfile();
        var delimiters = profile.FilenameRules.SegmentDelimiters;
        var exts = profile.FilenameRules.AcceptedExtensions;

        FilenameSegmentBreakdown? origBreak = HasOriginalSampleFile
            ? _filenameMatcher.ExtractSegments(OriginalSampleFilePath!, exts, delimiters)
            : null;
        FilenameSegmentBreakdown? retestBreak = HasRetestSampleFile
            ? _filenameMatcher.ExtractSegments(RetestSampleFilePath!, exts, delimiters)
            : null;

        VisualSegments.Clear();
        var primarySegs = origBreak?.Segments ?? retestBreak?.Segments ?? [];
        var retestSegs = retestBreak?.Segments ?? [];
        var maxSegs = Math.Max(primarySegs.Count, retestSegs.Count);

        for (var i = 0; i < maxSegs; i++)
        {
            var pos = i + 1;
            var origText = i < primarySegs.Count ? primarySegs[i] : string.Empty;
            var retestText = i < retestSegs.Count ? retestSegs[i] : null;
            var roles = GetRolesAssignedToSegment(pos);
            var badge = roles.Count == 0 ? string.Empty : string.Join(", ", roles);
            VisualSegments.Add(new FilenameSegmentChip(i, pos, origText, retestText, badge, roles.Count > 0));
        }

        OriginalIdentification = BuildLiveIdentificationCard(profile, OriginalSampleFilePath, FtTestRole.Original, "No original sample selected");
        RetestIdentification = BuildLiveIdentificationCard(profile, RetestSampleFilePath, FtTestRole.Retest, "No retest sample selected");
        UpdatePendingSuggestion(origBreak, retestBreak);
    }

    private List<string> GetRolesAssignedToSegment(int oneBasedPos)
    {
        var roles = new List<string>(5);
        if (FilenameMode != FilenameRuleMode.Structured)
        {
            return roles;
        }

        if (LotIdField.SegmentPosition == oneBasedPos) roles.Add("Lot ID");
        if (TestStageField.SegmentPosition == oneBasedPos) roles.Add("Stage");
        if (RetestRoleField.IsEnabled && RetestRoleField.SegmentPosition == oneBasedPos) roles.Add("Role");
        if (RetestRoundField.IsEnabled && RetestRoundField.SegmentPosition == oneBasedPos) roles.Add("Round");
        if (FilePartField.IsEnabled && FilePartField.SegmentPosition == oneBasedPos) roles.Add("Part");
        return roles;
    }

    private FilenameLiveIdentificationCard BuildLiveIdentificationCard(
        ImportProfile profile,
        string? path,
        FtTestRole expectedRole,
        string emptyPlaceholder)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return FilenameLiveIdentificationCard.Empty(emptyPlaceholder);
        }

        var fileName = Path.GetFileName(path);
        var match = _filenameMatcher.Match(profile, path);
        if (match.IsSuccess && match.Value is { } m)
        {
            var roleMatches = m.TestRole == expectedRole;
            return new FilenameLiveIdentificationCard(
                HasSample: true,
                FileName: m.FileName,
                IsSuccess: roleMatches,
                LotId: m.LotId,
                TestStage: m.TestStage,
                Role: m.TestRole.ToString(),
                RetestRound: m.RetestRound?.ToString() ?? "—",
                FilePart: m.FilePart?.ToString() ?? "—",
                StatusText: roleMatches
                    ? $"Matched ({expectedRole})"
                    : $"Classified as {m.TestRole}, expected {expectedRole}.");
        }

        return new FilenameLiveIdentificationCard(
            HasSample: true,
            FileName: fileName,
            IsSuccess: false,
            LotId: null,
            TestStage: null,
            Role: null,
            RetestRound: null,
            FilePart: null,
            StatusText: match.ErrorMessage ?? "Filename did not match current rules.");
    }

    private void UpdatePendingSuggestion(FilenameSegmentBreakdown? orig, FilenameSegmentBreakdown? retest)
    {
        _pendingFilenameSuggestion = null;
        SuggestedFilenameSummary = null;

        if (orig is null || retest is null || orig.Segments.Count == 0 || orig.Segments.Count != retest.Segments.Count)
        {
            ApplySuggestedFilenameRulesCommand.NotifyCanExecuteChanged();
            return;
        }

        // Look for a segment that differs by a retest marker suffix (e.g., F1 vs F1R1)
        for (var i = 0; i < orig.Segments.Count; i++)
        {
            var o = orig.Segments[i];
            var r = retest.Segments[i];
            if (string.Equals(o, r, StringComparison.Ordinal))
            {
                continue;
            }

            if (r.StartsWith(o, StringComparison.OrdinalIgnoreCase) && r.Length > o.Length && (r[o.Length] == 'R' || r[o.Length] == 'r'))
            {
                var lotPos = i > 0 ? i : 1;
                int? partPos = orig.Segments.Count > i + 1 && int.TryParse(orig.Segments[i + 1], out _) ? i + 2 : null;
                _pendingFilenameSuggestion = (lotPos, i + 1, o.Length, i + 1, "R", partPos);
                var partText = partPos is { } p ? $", File Part = seg {p}" : string.Empty;
                SuggestedFilenameSummary =
                    $"Suggestion: Lot ID = seg {lotPos}, Test Stage = seg {i + 1} (chars 1..{o.Length} '{o}'), Retest Role/Round = seg {i + 1} (marker 'R'){partText}. Click Apply Suggestion to overwrite current filename rules.";
                break;
            }
        }

        ApplySuggestedFilenameRulesCommand.NotifyCanExecuteChanged();
    }

    private void ClearOptionalRowRole(PreviewRowRole role)
    {
        var draft = role switch
        {
            PreviewRowRole.Target => TargetRow,
            PreviewRowRole.Unit => UnitRow,
            PreviewRowRole.Lsl => LslRow,
            PreviewRowRole.Usl => UslRow,
            _ => null
        };
        if (draft is not null && draft.IsEnabled)
        {
            draft.IsEnabled = false;
            OnPropertyChanged(nameof(RowRoleSummaryText));
        }
    }

    public static IReadOnlyList<string> SuggestSplitOutputNames(
        string? rawHeader,
        string? sampleDataCell,
        CompositeSplitMode splitMode,
        string? literalSeparator)
    {
        string[] dataParts = [];
        if (!string.IsNullOrEmpty(sampleDataCell))
        {
            dataParts = splitMode == CompositeSplitMode.Whitespace
                ? sampleDataCell.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                : (!string.IsNullOrEmpty(literalSeparator)
                    ? sampleDataCell.Split(literalSeparator, StringSplitOptions.None)
                    : [sampleDataCell]);
        }

        var targetCount = Math.Max(2, dataParts.Length);
        var headerTokens = string.IsNullOrWhiteSpace(rawHeader)
            ? []
            : (splitMode == CompositeSplitMode.Whitespace
                ? rawHeader.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                : (!string.IsNullOrEmpty(literalSeparator)
                    ? rawHeader.Split(literalSeparator, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToArray()
                    : [rawHeader.Trim()]));

        var outputs = new List<string>(targetCount);
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < targetCount; i++)
        {
            string candidate;
            if (i < headerTokens.Length && !string.IsNullOrWhiteSpace(headerTokens[i]))
            {
                candidate = headerTokens[i];
            }
            else if (i == targetCount - 1 && headerTokens.Length == targetCount - 1)
            {
                candidate = "UNUSED";
            }
            else
            {
                candidate = $"COL_{i + 1}";
            }

            if (!used.Add(candidate))
            {
                candidate = $"{candidate}_{i + 1}";
                used.Add(candidate);
            }

            outputs.Add(candidate);
        }

        return outputs;
    }

    private void SplitSelectedPhysicalColumn()
    {
        if (!Preview.HasCurrentInspection)
        {
            QuickSplitStatusText = "Preview is updating. Wait for preview refresh before splitting.";
            return;
        }

        var target = SelectedPhysicalColumn ?? Preview.PhysicalColumns.FirstOrDefault();
        if (target is null)
        {
            QuickSplitStatusText = "Load a sample file to select a physical column, or use Add Composite Rule below.";
            return;
        }

        if (QuickSplitMode == CompositeSplitMode.Literal && string.IsNullOrEmpty(QuickSplitLiteralSeparator))
        {
            QuickSplitStatusText = "Enter a literal separator before splitting.";
            return;
        }

        // Never silently overwrite an existing composite rule for the same physical column.
        var alreadySplit = CompositeFields.Any(c =>
            (c.SourceColumn.Kind == ColumnSelectorKind.Index && c.SourceColumn.ColumnPosition == target.Position)
            || (c.SourceColumn.Kind == ColumnSelectorKind.HeaderName
                && !string.IsNullOrWhiteSpace(target.RawHeader)
                && string.Equals(c.SourceColumn.HeaderName.Trim(), target.RawHeader.Trim(), StringComparison.Ordinal)));

        if (alreadySplit)
        {
            QuickSplitStatusText = $"Physical column {target.Position} already has a composite rule. Edit or remove it below.";
            return;
        }

        var suggestedNames = SuggestSplitOutputNames(
            target.RawHeader,
            target.SampleDataCell,
            QuickSplitMode,
            QuickSplitLiteralSeparator);

        var draft = new CompositeFieldDraft();
        draft.SourceColumn.Kind = ColumnSelectorKind.Index;
        draft.SourceColumn.ColumnPosition = target.Position;
        draft.SplitMode = QuickSplitMode;
        draft.Separator = QuickSplitMode == CompositeSplitMode.Literal ? QuickSplitLiteralSeparator : string.Empty;
        foreach (var name in suggestedNames)
        {
            draft.OutputNames.Add(new CompositeOutputNameItem(name));
        }

        CompositeFields.Add(draft);
        _splitUndoStack.Push(draft);
        OnPropertyChanged(nameof(CanUndoSplit));
        UndoLastSplitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ColumnMappingSummaryText));
        QuickSplitStatusText = $"Split physical column {target.Position} into {suggestedNames.Count} outputs ({string.Join(", ", suggestedNames)}).";
        Preview.RequestRefresh(immediate: true);
    }

    private void UndoLastSplit()
    {
        while (_splitUndoStack.Count > 0)
        {
            var last = _splitUndoStack.Pop();
            if (CompositeFields.Remove(last))
            {
                QuickSplitStatusText = $"Undid split on physical column {last.SourceColumn.ColumnPosition}.";
                break;
            }
        }

        OnPropertyChanged(nameof(CanUndoSplit));
        UndoLastSplitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ColumnMappingSummaryText));
        Preview.RequestRefresh(immediate: true);
    }

    private static string FormatRowRole(RowIdentifierDraft draft)
    {
        if (!draft.IsEnabled) return "Not set";
        return draft.Kind == RowMatchKind.FixedRowIndex
            ? $"Row {draft.RowNumber}"
            : $"Keyword '{draft.Keyword}'";
    }

    private static string FormatColumnSelector(ColumnSelectorDraft draft)
    {
        if (!draft.IsEnabled) return "None";
        return draft.Kind == ColumnSelectorKind.HeaderName
            ? (string.IsNullOrWhiteSpace(draft.HeaderName) ? "<unset>" : draft.HeaderName)
            : $"Col {draft.ColumnPosition}";
    }

    private void SetBinCategory(string bin, SampleBinCategory category)
    {
        if (string.IsNullOrWhiteSpace(bin))
        {
            return;
        }

        RunSuppressed(() =>
        {
            GoodBins.Remove(bin);
            NonRetestFailBins.Remove(bin);
            if (category == SampleBinCategory.Good && !GoodBins.Contains(bin, StringComparer.Ordinal))
            {
                GoodBins.Add(bin);
            }
            else if (category == SampleBinCategory.NonRetestFail && !NonRetestFailBins.Contains(bin, StringComparer.Ordinal))
            {
                NonRetestFailBins.Add(bin);
            }
        });

        InvalidateValidationResults();
        RefreshObservedSampleBins();
    }

    private void BatchClassifySelectedBins(SampleBinCategory category)
    {
        var selected = ObservedSampleBins.Where(b => b.IsSelected).Select(b => b.Bin).ToArray();
        if (selected.Length == 0)
        {
            return;
        }

        RunSuppressed(() =>
        {
            foreach (var bin in selected)
            {
                GoodBins.Remove(bin);
                NonRetestFailBins.Remove(bin);
                if (category == SampleBinCategory.Good && !GoodBins.Contains(bin, StringComparer.Ordinal))
                {
                    GoodBins.Add(bin);
                }
                else if (category == SampleBinCategory.NonRetestFail && !NonRetestFailBins.Contains(bin, StringComparer.Ordinal))
                {
                    NonRetestFailBins.Add(bin);
                }
            }
        });

        InvalidateValidationResults();
        RefreshObservedSampleBins();
    }

    public void RefreshObservedSampleBins()
    {
        var previouslySelected = ObservedSampleBins
            .Where(b => b.IsSelected)
            .Select(b => b.Bin)
            .ToHashSet(StringComparer.Ordinal);

        ObservedSampleBins.Clear();
        if (Preview is null)
        {
            OnPropertyChanged(nameof(HasObservedSampleBins));
            return;
        }

        foreach (var obs in Preview.ObservedBins)
        {
            var cat = GoodBins.Contains(obs.Bin, StringComparer.Ordinal)
                ? SampleBinCategory.Good
                : (NonRetestFailBins.Contains(obs.Bin, StringComparer.Ordinal)
                    ? SampleBinCategory.NonRetestFail
                    : SampleBinCategory.RetestEligible);

            var item = new ObservedSampleBinItem(obs.Bin, obs.RowCount, cat)
            {
                IsSelected = previouslySelected.Contains(obs.Bin)
            };
            ObservedSampleBins.Add(item);
        }

        OnPropertyChanged(nameof(HasObservedSampleBins));
    }

    private void RefreshStepSummaries(
        IReadOnlyList<ImportProfileValidationError>? errors,
        ProfileBuilderStep maxStep,
        bool includeAllSteps)
    {
        StepSummaries.Clear();
        (ProfileBuilderStep Step, string Title)[] steps =
        [
            (ProfileBuilderStep.SampleFile, "1. Sample File"),
            (ProfileBuilderStep.FilenameIdentification, "2. Filename"),
            (ProfileBuilderStep.DataStructure, "3. Structure"),
            (ProfileBuilderStep.ColumnMapping, "4. Columns"),
            (ProfileBuilderStep.BinRulesAndValidation, "5. Bin & Missing")
        ];

        foreach (var (step, title) in steps)
        {
            if (errors is null)
            {
                var summary = step switch
                {
                    ProfileBuilderStep.SampleFile => $"{ProfileName} ({AcceptedExtensions.Count} ext)",
                    ProfileBuilderStep.FilenameIdentification => $"{FilenameMode}",
                    ProfileBuilderStep.DataStructure => RowRoleSummaryText,
                    ProfileBuilderStep.ColumnMapping => ColumnMappingSummaryText,
                    _ => $"Good: {GoodBins.Count}, Non-Retest Fail: {NonRetestFailBins.Count}, Missing: {MissingPolicy}"
                };
                StepSummaries.Add(new WizardStepSummaryItem(step, title, true, summary));
            }
            else
            {
                var stepErrs = errors.Where(e => GetStepForError(e) == step).ToArray();
                if (stepErrs.Length > 0)
                {
                    StepSummaries.Add(new WizardStepSummaryItem(step, title, false, stepErrs[0].Message));
                }
                else if (includeAllSteps || step <= maxStep)
                {
                    StepSummaries.Add(new WizardStepSummaryItem(step, title, true, "Valid"));
                }
                else
                {
                    StepSummaries.Add(new WizardStepSummaryItem(step, title, true, "Pending"));
                }
            }
        }
    }

    private void RemoveMissingMarker(string? marker)
    {
        if (marker is not null)
        {
            CustomMissingMarkers.Remove(marker);
        }
    }
}
