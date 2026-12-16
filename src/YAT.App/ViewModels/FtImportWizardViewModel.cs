using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.Abstractions.ImportProfiles;
using YAT.Application.Abstractions.Settings;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.app.Composition;
using YAT.app.FtImport;

namespace YAT.app.ViewModels;

public enum FtImportWizardStep
{
    ProfileAndFiles = 0,
    TestItems = 1,
    Import = 2
}

public sealed partial class FtWizardFileItem : ObservableObject
{
    private readonly Action<Guid, bool> _onSelectionChanged;
    private bool _suppressCallback;

    public FtWizardFileItem(
        FtDiscoveredFile file,
        bool isSelected,
        Action<Guid, bool> onSelectionChanged)
    {
        File = file;
        _isSelected = isSelected;
        _onSelectionChanged = onSelectionChanged;
    }

    public FtDiscoveredFile File { get; }

    public Guid FileId => File.Id;

    public string FileName => File.FileName;

    public string SourcePath => File.SourcePath;

    public bool IsIdentified => File.IsIdentified;

    public bool HasLogicalCollision => File.HasLogicalCollision;

    public string TestStage => File.Match?.TestStage ?? "—";

    public string RoleDisplay => File.Match is null
        ? "Unidentified"
        : File.Match.TestRole switch
        {
            FtTestRole.Original => "Original",
            FtTestRole.Retest => "Retest",
            _ => "Unknown"
        };

    public string RoundDisplay => File.Match?.RetestRound is { } round ? $"R{round}" : "—";

    public string PartDisplay => File.Match?.FilePart is { } part ? $"Part {part}" : "—";

    public string? DiagnosticMessage => File.IdentificationDiagnostic?.Message;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (_suppressCallback)
        {
            return;
        }

        _onSelectionChanged(FileId, value);
    }

    internal void SetSelectedSilently(bool value)
    {
        _suppressCallback = true;
        try
        {
            IsSelected = value;
        }
        finally
        {
            _suppressCallback = false;
        }
    }
}

public sealed partial class FtWizardLotGroupItem : ObservableObject
{
    private readonly Action<string, bool> _onLotSelectionChanged;
    private bool _suppressCallback;

    public FtWizardLotGroupItem(
        string lotId,
        bool? selectionState,
        IEnumerable<FtWizardFileItem> files,
        Action<string, bool> onLotSelectionChanged)
    {
        LotId = lotId;
        _selectionState = selectionState;
        _onLotSelectionChanged = onLotSelectionChanged;
        Files = new ObservableCollection<FtWizardFileItem>(files);
    }

    public string LotId { get; }

    public ObservableCollection<FtWizardFileItem> Files { get; }

    public string FileCountText => Files.Count == 1 ? "1 file" : $"{Files.Count} files";

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool? _selectionState;

    partial void OnSelectionStateChanged(bool? value)
    {
        if (_suppressCallback)
        {
            return;
        }

        _onLotSelectionChanged(LotId, value == true);
    }

    internal void SetSelectionStateSilently(bool? state)
    {
        _suppressCallback = true;
        try
        {
            SelectionState = state;
        }
        finally
        {
            _suppressCallback = false;
        }
    }
}

public sealed record FtTestItemDisplay(
    string OriginalHeader,
    string? ExternalHeader,
    string FinalHeader,
    ExternalHeaderPreviewStatus Status,
    string TooltipText);

public sealed record FtExcludedLotDisplayItem(
    string LotId,
    string TestStage,
    FtImportFailurePhase Phase,
    string TriggerFileName,
    IReadOnlyList<string> AffectedFileNames,
    int? SourceRowNumber,
    string? ColumnHeader,
    FtImportDiagnosticCode ErrorCode,
    string Reason)
{
    public string HeaderText =>
        string.IsNullOrWhiteSpace(TestStage)
            ? $"Lot {LotId} [{Phase}]"
            : $"Lot {LotId} ({TestStage}) [{Phase}]";

    public string DetailText
    {
        get
        {
            var rowText = SourceRowNumber is { } row ? $", row {row}" : string.Empty;
            var colText = !string.IsNullOrWhiteSpace(ColumnHeader) ? $", col '{ColumnHeader}'" : string.Empty;
            var filesText = AffectedFileNames.Count > 0 ? string.Join(", ", AffectedFileNames) : TriggerFileName;
            return $"{ErrorCode} | Trigger: {TriggerFileName}{rowText}{colText} | Files ({AffectedFileNames.Count}): {filesText} | {Reason}";
        }
    }
}

public sealed partial class FtImportWizardViewModel : ViewModelBase, IDisposable
{
    private readonly IImportProfileStore _profileStore;
    private readonly IFtImportWizardDialogs _dialogs;
    private readonly MainWindowSession _session;
    private readonly IReadOnlyList<string> _existingWorksheetNames;
    private readonly IForceLotIdPatternStore? _forcePatternStore;
    private readonly FtFileDiscoveryService _discoveryService;
    private readonly FtSchemaPreparationService _schemaService;
    private readonly ExternalHeaderTableParser _externalHeaderParser = new();
    private readonly IExcelWorkbookWriter? _diagnosticWorkbookWriter;
    private readonly Func<string?>? _activeProjectFilePathProvider;

    private readonly List<string> _explicitFilePaths = [];
    private readonly List<string> _folderPaths = [];
    private readonly HashSet<string> _normalizedExplicitPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _normalizedFolderPaths = new(StringComparer.OrdinalIgnoreCase);

    private FtImportSelectionModel? _fileSelectionModel;
    private FtImportPlanResult? _currentPlanResult;
    private FtUnionSchema? _unionSchema;
    private FtTestItemSelectionModel? _testItemSelectionModel;
    private FtPreparedImportPlanResult? _preparedPlanResult;
    private ExternalHeaderMappingSpec? _externalHeaderSpec;
    private IReadOnlyList<FtExcludedLotSummary> _earlyExcludedLots = Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
    private IReadOnlyList<FtExcludedLotSummary> _lateExcludedLots = Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
    private FtStreamingImportResult? _lastImportResult;
    private readonly Dictionary<string, FtTestItemDisplay> _displayItemByOriginal = new(StringComparer.Ordinal);
    private HashSet<string>? _protectedColumnNames;

    private CancellationTokenSource? _backgroundCts;
    private CancellationTokenSource? _externalHeaderCts;
    private CancellationTokenSource? _forcePatternDebounceCts;
    private CancellationTokenSource? _importCts;
    private Task _currentDiscoveryTask = Task.CompletedTask;
    private long _discoveryGeneration;
    private long _scanGeneration;
    private long _externalHeaderGeneration;
    private bool _suppressStageCallback;
    private bool _suppressProfileCallback;
    private bool _suppressForcePatternCallback;
    private FtImportProgressPhase _currentProgressPhase;
    private bool _disposed;

    internal Task CurrentDiscoveryTask => _currentDiscoveryTask;

    public FtImportWizardViewModel(
        IImportProfileStore profileStore,
        IFtImportWizardDialogs dialogs,
        MainWindowSession session,
        IReadOnlyList<string> existingWorksheetNames,
        IForceLotIdPatternStore? forcePatternStore = null,
        FtFileDiscoveryService? discoveryService = null,
        FtSchemaPreparationService? schemaService = null,
        IExcelWorkbookWriter? diagnosticWorkbookWriter = null,
        Func<string?>? activeProjectFilePathProvider = null)
    {
        ArgumentNullException.ThrowIfNull(profileStore);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(existingWorksheetNames);

        _profileStore = profileStore;
        _dialogs = dialogs;
        _session = session;
        _existingWorksheetNames = existingWorksheetNames;
        _forcePatternStore = forcePatternStore;
        _discoveryService = discoveryService ?? new FtFileDiscoveryService();
        _schemaService = schemaService ?? new FtSchemaPreparationService();
        _diagnosticWorkbookWriter = diagnosticWorkbookWriter;
        _activeProjectFilePathProvider = activeProjectFilePathProvider;

        Step1Diagnostics.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasStep1Diagnostics));
            NotifyDiagnosticReportChanged();
        };
        Step2Diagnostics.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasStep2Diagnostics));
            NotifyDiagnosticReportChanged();
        };
        Step2ExcludedLots.CollectionChanged += (_, _) => NotifyDiagnosticReportChanged();
        Step3Diagnostics.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasStep3Diagnostics));
            NotifyDiagnosticReportChanged();
        };
        Step3ExcludedLots.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasStep3ExcludedLots));
            NotifyDiagnosticReportChanged();
        };
        ColumnsExclusiveToExcludedLots.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasExclusiveColumnsWarning));
            OnPropertyChanged(nameof(ExclusiveColumnsWarningText));
        };
    }

    public event Action<FtStreamingImportResult?>? RequestClose;

    public ObservableCollection<ImportProfile> Profiles { get; } = [];
    public ObservableCollection<string> AvailableStages { get; } = [];
    public ObservableCollection<FtWizardLotGroupItem> LotGroups { get; } = [];
    public ObservableCollection<FtImportDiagnostic> Step1Diagnostics { get; } = [];

    public ObservableCollection<string> FilteredAvailableHeaders { get; } = [];
    public ObservableCollection<string> FilteredSelectedHeaders { get; } = [];
    public ObservableCollection<string> SelectedAvailableHighlights { get; } = [];
    public ObservableCollection<string> SelectedChosenHighlights { get; } = [];
    public ObservableCollection<FtImportDiagnostic> Step2Diagnostics { get; } = [];
    public ObservableCollection<FtExcludedLotDisplayItem> Step2ExcludedLots { get; } = [];

    public ObservableCollection<FtImportDiagnostic> Step3Diagnostics { get; } = [];
    public ObservableCollection<FtExcludedLotDisplayItem> Step3ExcludedLots { get; } = [];
    public ObservableCollection<string> ColumnsExclusiveToExcludedLots { get; } = [];

    public ObservableCollection<ExternalHeaderParseDiagnostic> ExternalHeaderDiagnostics { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnidentifiedFiles))]
    [NotifyPropertyChangedFor(nameof(DiscoverySummaryText))]
    private int _identifiedFileCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnidentifiedFiles))]
    [NotifyPropertyChangedFor(nameof(DiscoverySummaryText))]
    private int _unidentifiedFileCount;

    public bool HasUnidentifiedFiles => UnidentifiedFileCount > 0;

    public string DiscoverySummaryText
    {
        get
        {
            if (IdentifiedFileCount == 0 && UnidentifiedFileCount == 0)
            {
                return "No datalog files discovered.";
            }

            var lotCount = _fileSelectionModel?.Discovery.LotGroups.Count ?? 0;
            return UnidentifiedFileCount == 0
                ? $"Matched: {IdentifiedFileCount} file(s) across {lotCount} lot(s) | Unidentified: 0"
                : $"Matched: {IdentifiedFileCount} file(s) across {lotCount} lot(s) | Unidentified: {UnidentifiedFileCount} (excluded — review 'Unidentified Files')";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExternalHeaderEnabled))]
    [NotifyPropertyChangedFor(nameof(IsExternalHeaderDisabled))]
    [NotifyPropertyChangedFor(nameof(IsExternalHeaderReplace))]
    [NotifyPropertyChangedFor(nameof(IsExternalHeaderCombine))]
    [NotifyPropertyChangedFor(nameof(CanEditExternalHeaderControls))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderSummaryText))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPolicySummaryText))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyCanExecuteChangedFor(nameof(LoadExternalHeaderCsvCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteExternalHeaderCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearExternalHeaderCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private ExternalHeaderMappingMode _externalHeaderMode = ExternalHeaderMappingMode.Disabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderSummaryText))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPolicySummaryText))]
    private string _externalHeaderSourceLabel = "None";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderSummaryText))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPolicySummaryText))]
    private int _externalHeaderLoadedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExternalHeaderError))]
    [NotifyPropertyChangedFor(nameof(HasExternalHeaderContent))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderSummaryText))]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPolicySummaryText))]
    [NotifyPropertyChangedFor(nameof(CanClearExternalHeader))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyCanExecuteChangedFor(nameof(ClearExternalHeaderCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private string? _externalHeaderError;

    [ObservableProperty]
    private bool _isExternalHeaderPreviewExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPreviewSummaryText))]
    private IReadOnlyList<ExternalHeaderPreviewRow> _externalHeaderPreviewItems =
        Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());

    [ObservableProperty]
    private IReadOnlyList<FtTestItemDisplay> _filteredAvailableDisplayItems =
        Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());

    [ObservableProperty]
    private IReadOnlyList<FtTestItemDisplay> _filteredSelectedDisplayItems =
        Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1))]
    [NotifyPropertyChangedFor(nameof(IsStep2))]
    [NotifyPropertyChangedFor(nameof(IsStep3))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(ShowNextButton))]
    [NotifyPropertyChangedFor(nameof(ShowImportButton))]
    [NotifyPropertyChangedFor(nameof(StepTitle))]
    private FtImportWizardStep _currentStep = FtImportWizardStep.ProfileAndFiles;

    [ObservableProperty]
    private ImportProfile? _selectedProfile;

    [ObservableProperty]
    private string? _selectedStage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilenameRecognitionSummaryText))]
    private bool _ignoreFilenameCase = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilenameRecognitionSummaryText))]
    private bool _forceImport;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecoveryMode))]
    [NotifyPropertyChangedFor(nameof(HasStep2RecoverySummary))]
    [NotifyPropertyChangedFor(nameof(SummaryRecoveryModeText))]
    [NotifyPropertyChangedFor(nameof(RecoveryPolicySummaryText))]
    private bool _excludeAffectedLots;

    public string FilenameRecognitionSummaryText =>
        $"Ignore Case: {(IgnoreFilenameCase ? "ON" : "OFF")} · {(ForceImport ? "Force Mode" : "Standard Mode")}";

    public string RecoveryPolicySummaryText =>
        ExcludeAffectedLots ? "Recovery: Exclude Affected Lots" : "Strict (Rollback on Error)";

    public FtImportRecoveryMode RecoveryMode =>
        ExcludeAffectedLots ? FtImportRecoveryMode.ExcludeAffectedLot : FtImportRecoveryMode.Strict;

    public string ExcludeAffectedLotsDescriptionText =>
        "When enabled, any datalog validation or parsing error excludes the entire affected Lot (all Original and Retest files in that Lot) so valid Lots can still be imported.";

    public string SummaryRecoveryModeText =>
        ExcludeAffectedLots ? "Exclude affected lots (Recovery)" : "Strict (abort all on error)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Step2RecoverySummaryText))]
    private int _step2EligibleLotCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStep2RecoverySummary))]
    [NotifyPropertyChangedFor(nameof(HasStep2ExcludedLots))]
    [NotifyPropertyChangedFor(nameof(Step2RecoverySummaryText))]
    private int _step2ExcludedLotCount;

    public bool HasStep2RecoverySummary => ExcludeAffectedLots || Step2ExcludedLotCount > 0;
    public bool HasStep2ExcludedLots => Step2ExcludedLotCount > 0;

    public string Step2RecoverySummaryText =>
        $"Recovery Mode: {SummaryRecoveryModeText} | Eligible Lots: {Step2EligibleLotCount} | Excluded Lots: {Step2ExcludedLotCount}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClearForceLotIdPattern))]
    private string _forceLotIdPattern = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForceLotIdPatternError))]
    private string? _forceLotIdPatternError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForcePatternStatusMessage))]
    private string? _forcePatternStatusMessage;

    public bool HasForceLotIdPatternError => !string.IsNullOrWhiteSpace(ForceLotIdPatternError);

    public bool HasForcePatternStatusMessage => !string.IsNullOrWhiteSpace(ForcePatternStatusMessage);

    public bool CanClearForceLotIdPattern =>
        SelectedProfile is not null
        && (!string.IsNullOrWhiteSpace(ForceLotIdPattern)
            || !string.IsNullOrWhiteSpace(_forcePatternStore?.GetPattern(SelectedProfile.Id)));

    [ObservableProperty]
    private FtWizardLotGroupItem? _selectedLotGroup;

    [ObservableProperty]
    private FtWizardFileItem? _selectedFileItem;

    [ObservableProperty]
    private string _availableSearchText = string.Empty;

    [ObservableProperty]
    private string _selectedSearchText = string.Empty;

    [ObservableProperty]
    private int _availableCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExternalHeaderPreviewSummaryText))]
    private int _selectedCount;

    [ObservableProperty]
    private int _totalUnionCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartImportCommand))]
    private string _worksheetName = string.Empty;

    [ObservableProperty]
    private string? _worksheetNameError;

    [ObservableProperty]
    private string _summaryProfileName = "—";

    [ObservableProperty]
    private string _summaryStage = "—";

    [ObservableProperty]
    private int _summaryLotCount;

    [ObservableProperty]
    private int _summaryFileCount;

    [ObservableProperty]
    private int _summarySelectedMeasurementCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyCanExecuteChangedFor(nameof(AddFilesCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveSelectedSourcesCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSourcesCommand))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    [NotifyCanExecuteChangedFor(nameof(RescanSchemaCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartImportCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditExternalHeaderControls))]
    [NotifyPropertyChangedFor(nameof(CanClearExternalHeader))]
    [NotifyCanExecuteChangedFor(nameof(LoadExternalHeaderCsvCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteExternalHeaderCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearExternalHeaderCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseDialog))]
    [NotifyPropertyChangedFor(nameof(CanEditVerificationOption))]
    [NotifyCanExecuteChangedFor(nameof(CancelImportCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartImportCommand))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyVerificationReportCommand))]
    private bool _isImporting;

    // Default checked per PM FT-E04E acceptance; no persistent profile or global settings.
    internal const bool VerifyImportedDataDefault = true;

    [ObservableProperty]
    private bool _verifyImportedData = VerifyImportedDataDefault;

    public bool CanEditVerificationOption => !IsImporting;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _progressPhaseText = "Ready to import.";

    [ObservableProperty]
    private string _progressFileText = "—";

    [ObservableProperty]
    private long _processedRowCount;

    [ObservableProperty]
    private long _retainedRowCount;

    [ObservableProperty]
    private long _filteredRowCount;

    [ObservableProperty]
    private bool _isVerifyingPhase;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private long _verificationProgressMax = 1;

    [ObservableProperty]
    private long _verificationProgressValue;

    [ObservableProperty]
    private long _verifiedRowCount;

    [ObservableProperty]
    private long _checkedMeasurementValueCount;

    [ObservableProperty]
    private string _verificationProgressText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerificationReport))]
    [NotifyCanExecuteChangedFor(nameof(CopyVerificationReportCommand))]
    private FtImportVerificationResult? _lastVerificationResult;

    [ObservableProperty]
    private string _verificationOutcomeTitle = string.Empty;

    [ObservableProperty]
    private string _verificationMetricsSummary = string.Empty;

    [ObservableProperty]
    private bool _isVerificationErrorHighlight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportOutcomeBanner))]
    [NotifyPropertyChangedFor(nameof(ImportOutcomeTitle))]
    [NotifyPropertyChangedFor(nameof(ImportOutcomeSummaryText))]
    [NotifyPropertyChangedFor(nameof(VerificationExcludedLotsScopeNote))]
    [NotifyPropertyChangedFor(nameof(HasVerificationExcludedLotsScopeNote))]
    private FtImportOutcomeStatus? _lastImportOutcomeStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportOutcomeSummaryText))]
    private int _importedLotCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStep3ExcludedLots))]
    [NotifyPropertyChangedFor(nameof(ImportOutcomeSummaryText))]
    [NotifyPropertyChangedFor(nameof(VerificationExcludedLotsScopeNote))]
    [NotifyPropertyChangedFor(nameof(HasVerificationExcludedLotsScopeNote))]
    private int _excludedLotCount;

    public bool HasImportOutcomeBanner => LastImportOutcomeStatus is not null;
    public bool HasStep3ExcludedLots => Step3ExcludedLots.Count > 0;
    public bool HasExclusiveColumnsWarning => ColumnsExclusiveToExcludedLots.Count > 0;

    public string ExclusiveColumnsWarningText =>
        ColumnsExclusiveToExcludedLots.Count == 0
            ? string.Empty
            : $"Columns supplied exclusively by late-excluded Lot(s) (retained with 0.0 fill values): {string.Join(", ", ColumnsExclusiveToExcludedLots)}";

    public bool HasVerificationExcludedLotsScopeNote =>
        VerifyImportedData
        && LastVerificationResult is { Status: FtImportVerificationStatus.Passed }
        && ExcludedLotCount > 0;

    public string VerificationExcludedLotsScopeNote =>
        HasVerificationExcludedLotsScopeNote
            ? "Verification Passed applies only to imported data from surviving Lot(s); excluded Lot(s) were not imported."
            : string.Empty;

    public string ImportOutcomeTitle => LastImportOutcomeStatus switch
    {
        FtImportOutcomeStatus.Succeeded => "Outcome: Succeeded",
        FtImportOutcomeStatus.SucceededWithExcludedLots => "Outcome: Succeeded With Excluded Lots",
        FtImportOutcomeStatus.Failed => "Outcome: Failed",
        FtImportOutcomeStatus.Cancelled => "Outcome: Cancelled",
        _ => string.Empty
    };

    public string ImportOutcomeSummaryText => LastImportOutcomeStatus switch
    {
        FtImportOutcomeStatus.Succeeded => $"Imported Lots: {ImportedLotCount} | Excluded Lots: 0",
        FtImportOutcomeStatus.SucceededWithExcludedLots => $"Imported Lots: {ImportedLotCount} | Excluded Lots: {ExcludedLotCount}",
        FtImportOutcomeStatus.Failed => $"Imported Lots: 0 | Excluded Lots: {ExcludedLotCount}",
        FtImportOutcomeStatus.Cancelled => $"Imported Lots: 0 | Excluded Lots: {ExcludedLotCount} (Cancelled)",
        _ => string.Empty
    };

    public ObservableCollection<string> VerificationMismatchLines { get; } = [];

    public bool HasVerificationReport =>
        LastVerificationResult is not null && LastVerificationResult.Status != FtImportVerificationStatus.Disabled;

    public bool HasVerificationMismatches => VerificationMismatchLines.Count > 0;

    public string VerificationScopeText => FtImportVerificationReportFormatter.ScopeSummaryText;

    public bool IsStep1 => CurrentStep == FtImportWizardStep.ProfileAndFiles;
    public bool IsStep2 => CurrentStep == FtImportWizardStep.TestItems;
    public bool IsStep3 => CurrentStep == FtImportWizardStep.Import;

    public bool ShowNextButton => CurrentStep is FtImportWizardStep.ProfileAndFiles or FtImportWizardStep.TestItems;
    public bool ShowImportButton => CurrentStep == FtImportWizardStep.Import;
    public bool CanCloseDialog => !IsImporting || CommittedResult is not null;

    public bool CanGoBack => !IsBusy && !IsImporting && CommittedResult is null && CurrentStep != FtImportWizardStep.ProfileAndFiles;

    public bool CanGoNext => CommittedResult is null && CurrentStep switch
    {
        FtImportWizardStep.ProfileAndFiles => !IsBusy
            && _currentPlanResult is { IsValid: true, Plan: not null }
            && (!IsExternalHeaderEnabled || (_externalHeaderSpec is not null && string.IsNullOrEmpty(ExternalHeaderError))),
        FtImportWizardStep.TestItems => !IsBusy && !IsScanning && _preparedPlanResult is { IsValid: true, Plan: not null },
        _ => false
    };

    public bool IsExternalHeaderEnabled => ExternalHeaderMode != ExternalHeaderMappingMode.Disabled;

    public bool IsExternalHeaderDisabled
    {
        get => ExternalHeaderMode == ExternalHeaderMappingMode.Disabled;
        set { if (value) ExternalHeaderMode = ExternalHeaderMappingMode.Disabled; }
    }

    public bool IsExternalHeaderReplace
    {
        get => ExternalHeaderMode == ExternalHeaderMappingMode.Replace;
        set { if (value) ExternalHeaderMode = ExternalHeaderMappingMode.Replace; }
    }

    public bool IsExternalHeaderCombine
    {
        get => ExternalHeaderMode == ExternalHeaderMappingMode.Combine;
        set { if (value) ExternalHeaderMode = ExternalHeaderMappingMode.Combine; }
    }

    public bool HasExternalHeaderError => !string.IsNullOrEmpty(ExternalHeaderError);

    public bool HasExternalHeaderContent =>
        _externalHeaderSpec is not null
        || !string.IsNullOrEmpty(ExternalHeaderError)
        || ExternalHeaderDiagnostics.Count > 0;

    public bool CanEditExternalHeaderControls => !IsBusy && !IsImporting && IsExternalHeaderEnabled;

    public bool CanClearExternalHeader => !IsBusy && !IsImporting && HasExternalHeaderContent;

    public string ExternalHeaderPolicySummaryText
    {
        get
        {
            if (ExternalHeaderMode == ExternalHeaderMappingMode.Disabled)
            {
                return "Disabled";
            }

            if (!string.IsNullOrEmpty(ExternalHeaderError))
            {
                return $"{ExternalHeaderMode} (Error)";
            }

            return _externalHeaderSpec is null
                ? $"{ExternalHeaderMode} (No Mapping)"
                : $"{ExternalHeaderMode} ({ExternalHeaderLoadedCount})";
        }
    }

    public string ExternalHeaderSummaryText
    {
        get
        {
            if (ExternalHeaderMode == ExternalHeaderMappingMode.Disabled)
            {
                return _externalHeaderSpec is null
                    ? "Disabled (uses original datalog measurement names)."
                    : $"Disabled (loaded mapping retained: {ExternalHeaderLoadedCount} from {ExternalHeaderSourceLabel}).";
            }

            if (!string.IsNullOrEmpty(ExternalHeaderError))
            {
                return $"Invalid mapping ({ExternalHeaderSourceLabel}): {ExternalHeaderError}";
            }

            if (_externalHeaderSpec is null)
            {
                return $"{ExternalHeaderMode} mode enabled — load a CSV file or paste TSV header text.";
            }

            return $"{ExternalHeaderMode}: {ExternalHeaderLoadedCount} mapping(s) loaded from {ExternalHeaderSourceLabel}.";
        }
    }

    public string ExternalHeaderPreviewSummaryText
    {
        get
        {
            var rows = ExternalHeaderPreviewItems;
            var mapped = 0;
            var preserved = 0;
            var unmapped = 0;
            var conflicts = 0;
            for (var i = 0; i < rows.Count; i++)
            {
                switch (rows[i].Status)
                {
                    case ExternalHeaderPreviewStatus.Mapped:
                        mapped++;
                        break;
                    case ExternalHeaderPreviewStatus.PreservedEmptyNewHeader:
                    case ExternalHeaderPreviewStatus.PreservedIdentical:
                        preserved++;
                        break;
                    case ExternalHeaderPreviewStatus.Unmapped:
                        unmapped++;
                        break;
                    case ExternalHeaderPreviewStatus.Conflict:
                        conflicts++;
                        break;
                }
            }

            var blockingMappingErrors = 0;
            if (_preparedPlanResult is { IsValid: false, Errors: { } planErrors })
            {
                for (var i = 0; i < planErrors.Count; i++)
                {
                    if (planErrors[i].Code is FtImportDiagnosticCode.ExternalHeaderMappingInvalid
                        or FtImportDiagnosticCode.ReservedColumnNameConflict
                        or FtImportDiagnosticCode.DuplicateFinalColumnName)
                    {
                        blockingMappingErrors++;
                    }
                }
            }

            var effectiveConflicts = Math.Max(conflicts, blockingMappingErrors);
            var warnings = Step2Diagnostics.Count(d => d.Severity == FtImportDiagnosticSeverity.Warning);
            if (!IsExternalHeaderEnabled)
            {
                return $"External Header Preview (Disabled) — Selected: {SelectedCount}";
            }

            return $"External Header Preview ({ExternalHeaderMode}) — Selected: {rows.Count}, Mapped: {mapped}, Preserved: {preserved}, Unmapped: {unmapped}, Warnings: {warnings}, Conflicts: {effectiveConflicts}";
        }
    }

    public string StepTitle => CurrentStep switch
    {
        FtImportWizardStep.ProfileAndFiles => "Step 1 of 3 — Select Profile & Datalog Files",
        FtImportWizardStep.TestItems => "Step 2 of 3 — Select Test Items",
        FtImportWizardStep.Import => "Step 3 of 3 — Confirm & Import",
        _ => "FT Datalog Import"
    };

    public FtStreamingImportResult? CommittedResult { get; private set; }

    public bool HasStep1Diagnostics => Step1Diagnostics.Count > 0;
    public bool HasStep2Diagnostics => Step2Diagnostics.Count > 0;
    public bool HasStep3Diagnostics => Step3Diagnostics.Count > 0;
    public bool HasSources => _explicitFilePaths.Count > 0 || _folderPaths.Count > 0;

    public bool HasDiagnosticReport =>
        Step1Diagnostics.Count > 0
        || UnidentifiedFileCount > 0
        || Step2Diagnostics.Count > 0
        || Step2ExcludedLotCount > 0
        || Step3Diagnostics.Count > 0
        || Step3ExcludedLots.Count > 0
        || LastImportOutcomeStatus is FtImportOutcomeStatus.Failed
            or FtImportOutcomeStatus.Cancelled
            or FtImportOutcomeStatus.SucceededWithExcludedLots;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        StatusMessage = "Loading import profiles...";
        try
        {
            var result = await Task.Run(() => _profileStore.Enumerate(), cancellationToken);
            Profiles.Clear();
            Step1Diagnostics.Clear();

            foreach (var profile in result.Profiles)
            {
                Profiles.Add(profile);
            }

            foreach (var issue in result.Issues)
            {
                Step1Diagnostics.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Warning,
                    FtImportDiagnosticCode.InvalidProfile,
                    $"{issue.FileName}: {issue.Detail}"));
            }

            OnPropertyChanged(nameof(HasStep1Diagnostics));

            _suppressProfileCallback = true;
            try
            {
                SelectedProfile = Profiles.FirstOrDefault();
            }
            finally
            {
                _suppressProfileCallback = false;
            }

            RestoreRememberedForcePattern(SelectedProfile);

            StatusMessage = Profiles.Count == 0
                ? "No import profiles found. Create one in File > FT Profile Manager..."
                : "Select files or a folder to discover FT datalogs.";
        }
        finally
        {
            IsBusy = false;
            NotifyStepStateChanged();
        }
    }

    partial void OnSelectedProfileChanged(ImportProfile? value)
    {
        if (_suppressProfileCallback)
        {
            return;
        }

        CancelForcePatternDebounce();
        RestoreRememberedForcePattern(value);
        InvalidateDownstreamFromStep1();
        if (value is not null && HasSources)
        {
            _ = RunDiscoveryAsync();
        }
        else
        {
            CancelBackgroundOperations();
            _discoveryGeneration++;
            IsBusy = false;
            ClearDiscoveryPresentation();
        }
    }

    private void RestoreRememberedForcePattern(ImportProfile? profile)
    {
        var remembered = profile is not null ? _forcePatternStore?.GetPattern(profile.Id) : null;
        _suppressForcePatternCallback = true;
        try
        {
            ForceLotIdPattern = remembered ?? string.Empty;
            ForceLotIdPatternError = null;
            ForcePatternStatusMessage = remembered is not null
                ? "Restored remembered Force Lot ID pattern for this profile."
                : null;
        }
        finally
        {
            _suppressForcePatternCallback = false;
        }

        OnPropertyChanged(nameof(CanClearForceLotIdPattern));
        ClearForceLotIdPatternCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedStageChanged(string? value)
    {
        if (_suppressStageCallback || _fileSelectionModel is null)
        {
            return;
        }

        InvalidateDownstreamFromStep2();
        if (!string.IsNullOrWhiteSpace(value))
        {
            _fileSelectionModel.SelectOnlyStage(value);
            SyncSelectionPresentation();
            RebuildFilePlan();
        }
    }

    partial void OnIgnoreFilenameCaseChanged(bool value)
    {
        InvalidateDownstreamFromStep1();
        if (SelectedProfile is not null && HasSources)
        {
            _ = RunDiscoveryAsync();
        }
        else
        {
            CancelBackgroundOperations();
            _discoveryGeneration++;
            IsBusy = false;
            ClearDiscoveryPresentation();
        }
    }

    partial void OnExcludeAffectedLotsChanged(bool value)
    {
        InvalidateDownstreamFromStep2();
        StatusMessage = value
            ? "Recovery mode enabled: affected Lots will be excluded on source errors."
            : "Strict mode enabled: any source error aborts the entire import.";
    }

    partial void OnForceImportChanged(bool value)
    {
        CancelForcePatternDebounce();
        InvalidateDownstreamFromStep1();

        if (value && !FilenameRuleMatcher.ValidateForceLotIdPattern(ForceLotIdPattern, out var patternError))
        {
            ForceLotIdPatternError = patternError;
            CancelBackgroundOperations();
            _discoveryGeneration++;
            IsBusy = false;
            ClearDiscoveryPresentation();
            return;
        }

        ForceLotIdPatternError = null;
        if (SelectedProfile is not null && HasSources)
        {
            _ = RunDiscoveryAsync();
        }
        else
        {
            CancelBackgroundOperations();
            _discoveryGeneration++;
            IsBusy = false;
            ClearDiscoveryPresentation();
        }
    }

    partial void OnForceLotIdPatternChanged(string value)
    {
        ClearForceLotIdPatternCommand.NotifyCanExecuteChanged();
        if (_suppressForcePatternCallback)
        {
            return;
        }

        CancelForcePatternDebounce();
        ForcePatternStatusMessage = null;
        InvalidateDownstreamFromStep1();

        if (!FilenameRuleMatcher.ValidateForceLotIdPattern(value, out var patternError))
        {
            ForceLotIdPatternError = patternError;
            if (ForceImport)
            {
                CancelBackgroundOperations();
                _discoveryGeneration++;
                IsBusy = false;
                ClearDiscoveryPresentation();
            }

            return;
        }

        ForceLotIdPatternError = null;
        if (ForceImport && SelectedProfile is not null && HasSources)
        {
            _ = DebounceForcePatternDiscoveryAsync();
        }
    }

    private async Task DebounceForcePatternDiscoveryAsync()
    {
        var cts = new CancellationTokenSource();
        _forcePatternDebounceCts = cts;
        try
        {
            await Task.Delay(250, cts.Token);
            if (!cts.Token.IsCancellationRequested && !_disposed && ForceImport && SelectedProfile is not null && HasSources)
            {
                await RunDiscoveryAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer edit or cancellation.
        }
        finally
        {
            if (ReferenceEquals(_forcePatternDebounceCts, cts))
            {
                _forcePatternDebounceCts = null;
            }

            cts.Dispose();
        }
    }

    private void CancelForcePatternDebounce()
    {
        if (_forcePatternDebounceCts is not null)
        {
            _forcePatternDebounceCts.Cancel();
            _forcePatternDebounceCts = null;
        }
    }

    [RelayCommand]
    private async Task CopyForceLotIdAiPromptAsync()
    {
        var prompt = BuildForceLotIdAiPrompt();
        await _dialogs.WriteClipboardTextAsync(prompt);
        ForcePatternStatusMessage = "Copied AI Prompt for Force Lot ID extraction.";
    }

    [RelayCommand]
    private async Task PasteForceLotIdPatternAsync()
    {
        var raw = await _dialogs.ReadClipboardTextAsync();
        if (!FilenameRuleMatcher.TryParsePastedForceLotIdPattern(raw, out var parsed, out var error))
        {
            ForceLotIdPatternError = error ?? "Pasted text is not a valid Force Lot ID regex pattern.";
            ForcePatternStatusMessage = null;
            return;
        }

        ForceLotIdPatternError = null;
        CancelForcePatternDebounce();
        _suppressForcePatternCallback = true;
        try
        {
            ForceLotIdPattern = parsed!;
        }
        finally
        {
            _suppressForcePatternCallback = false;
        }

        OnPropertyChanged(nameof(CanClearForceLotIdPattern));
        ClearForceLotIdPatternCommand.NotifyCanExecuteChanged();
        ForcePatternStatusMessage = "Validated and pasted Force Lot ID pattern.";
        InvalidateDownstreamFromStep1();
        if (ForceImport && SelectedProfile is not null && HasSources)
        {
            await RunDiscoveryAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearForceLotIdPattern))]
    private void ClearForceLotIdPattern()
    {
        CancelForcePatternDebounce();
        if (SelectedProfile is { } profile)
        {
            _forcePatternStore?.SavePattern(profile.Id, null);
        }

        _suppressForcePatternCallback = true;
        try
        {
            ForceLotIdPattern = string.Empty;
        }
        finally
        {
            _suppressForcePatternCallback = false;
        }

        ForceLotIdPatternError = null;
        ForcePatternStatusMessage = "Cleared Force Lot ID pattern.";
        OnPropertyChanged(nameof(CanClearForceLotIdPattern));
        ClearForceLotIdPatternCommand.NotifyCanExecuteChanged();
        InvalidateDownstreamFromStep1();
        if (ForceImport && SelectedProfile is not null && HasSources)
        {
            _ = RunDiscoveryAsync();
        }
        else
        {
            CancelBackgroundOperations();
            _discoveryGeneration++;
            IsBusy = false;
            ClearDiscoveryPresentation();
        }
    }

    public static string BuildForceLotIdAiPrompt() =>
        """
        You are helping a semiconductor engineer extract ONLY the Lot ID from datalog filenames.
        Assume the user has NO knowledge of regular expressions (regex).

        Instructions:
        1. Ask the user to paste 3 to 10 representative anonymized datalog filenames (extensions included) along with the exact expected Lot ID for each filename. Never ask for confidential datalog file contents or full local folder paths.
        2. Ask simple, plain-language clarification questions only if needed (e.g., whether a prefix/suffix should be excluded, or whether Lot IDs vary in length).
        3. Respond in the same language the user uses.
        4. Generate ONE standalone regular expression (searched against the filename stem without the extension) that matches ONLY the Lot ID:
           - Exclude prefixes, test stages (e.g., FT1, RT), retest markers/rounds (e.g., R1, R2), file parts, and file extensions.
           - Consider word/delimiter boundaries, partial matches, ambiguity, and ensure it never matches an empty string.
           - Do NOT wrap it in a JSON rule package.
        5. Validate your regex against every example the user provided and show the extracted Lot ID for each filename.
        6. Output the final regex inside a single fenced code block (```regex ... ```) so the user can copy and paste it directly into YAT.
        """;

    partial void OnAvailableSearchTextChanged(string value) => RefreshTestItemLists();

    partial void OnSelectedSearchTextChanged(string value) => RefreshTestItemLists();

    partial void OnWorksheetNameChanged(string value)
    {
        ValidateWorksheetName();
        StartImportCommand.NotifyCanExecuteChanged();
    }

    partial void OnExternalHeaderModeChanged(ExternalHeaderMappingMode value)
    {
        // Changing mapping settings alone must NOT trigger another datalog scan.
        // Invalidate outdated prepared plan and rebuild against existing _unionSchema if present.
        _preparedPlanResult = null;
        if (_unionSchema is not null && _testItemSelectionModel is not null)
        {
            RebuildDisplayItems();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
        else
        {
            ExternalHeaderPreviewItems = Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());
            OnPropertyChanged(nameof(ExternalHeaderPreviewSummaryText));
            NotifyStepStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditExternalHeaderControls))]
    private async Task LoadExternalHeaderCsvAsync()
    {
        var path = await _dialogs.PickExternalHeaderCsvAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await LoadExternalHeaderCsvFromPathAsync(path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditExternalHeaderControls))]
    private async Task PasteExternalHeaderAsync()
    {
        var text = await _dialogs.ReadClipboardTextAsync();
        await ApplyExternalHeaderTsvAsync(text);
    }

    [RelayCommand(CanExecute = nameof(CanClearExternalHeader))]
    private void ClearExternalHeader()
    {
        CancelExternalHeaderOperations();
        _externalHeaderGeneration++;
        _externalHeaderSpec = null;
        ExternalHeaderSourceLabel = "None";
        ExternalHeaderLoadedCount = 0;
        ExternalHeaderError = null;
        ExternalHeaderDiagnostics.Clear();
        OnPropertyChanged(nameof(HasExternalHeaderContent));
        ClearExternalHeaderCommand.NotifyCanExecuteChanged();

        _preparedPlanResult = null;
        if (_unionSchema is not null && _testItemSelectionModel is not null)
        {
            RebuildDisplayItems();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
        else
        {
            ExternalHeaderPreviewItems = Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());
            OnPropertyChanged(nameof(ExternalHeaderPreviewSummaryText));
            NotifyStepStateChanged();
        }
    }

    internal async Task LoadExternalHeaderCsvFromPathAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        CancelExternalHeaderOperations();
        var generation = ++_externalHeaderGeneration;
        var cts = new CancellationTokenSource();
        _externalHeaderCts = cts;
        var fileName = Path.GetFileName(path);

        try
        {
            var parseResult = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                using var stream = File.OpenRead(path);
                return _externalHeaderParser.ParseCsv(stream, fileName);
            }, cts.Token);

            if (_disposed || generation != _externalHeaderGeneration || cts.IsCancellationRequested)
            {
                return;
            }

            ApplyExternalHeaderParseResult(parseResult, fileName);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer load, paste, clear, or disposal.
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _externalHeaderGeneration)
            {
                return;
            }

            ApplyExternalHeaderLoadFailure(fileName, "FileAccessError", $"Failed to read '{fileName}': {ex.Message}");
        }
    }

    internal async Task ApplyExternalHeaderTsvAsync(string? text)
    {
        CancelExternalHeaderOperations();
        var generation = ++_externalHeaderGeneration;
        var cts = new CancellationTokenSource();
        _externalHeaderCts = cts;
        const string label = "Clipboard (TSV)";

        if (string.IsNullOrWhiteSpace(text))
        {
            ApplyExternalHeaderLoadFailure(label, "EmptyClipboard", "Clipboard does not contain TSV header text.");
            return;
        }

        try
        {
            var parseResult = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                return _externalHeaderParser.ParseTsv(text, label);
            }, cts.Token);

            if (_disposed || generation != _externalHeaderGeneration || cts.IsCancellationRequested)
            {
                return;
            }

            ApplyExternalHeaderParseResult(parseResult, label);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer load, paste, clear, or disposal.
        }
    }

    private void ApplyExternalHeaderParseResult(ExternalHeaderParseResult result, string sourceLabel)
    {
        ExternalHeaderDiagnostics.Clear();
        if (!result.IsSuccess || result.Spec is null)
        {
            var firstError = result.Diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? "Failed to parse external header mapping.";
            foreach (var diag in result.Diagnostics)
            {
                ExternalHeaderDiagnostics.Add(diag);
            }

            // Never silently continue with an older mapping when replacement fails.
            _externalHeaderSpec = null;
            ExternalHeaderLoadedCount = 0;
            ExternalHeaderSourceLabel = sourceLabel;
            ExternalHeaderError = firstError;
        }
        else
        {
            _externalHeaderSpec = result.Spec;
            ExternalHeaderSourceLabel = sourceLabel;
            ExternalHeaderLoadedCount = result.Spec.Entries.Count;
            ExternalHeaderError = null;
        }

        OnPropertyChanged(nameof(HasExternalHeaderContent));
        ClearExternalHeaderCommand.NotifyCanExecuteChanged();

        _preparedPlanResult = null;
        if (_unionSchema is not null && _testItemSelectionModel is not null)
        {
            RebuildDisplayItems();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
        else
        {
            NotifyStepStateChanged();
        }
    }

    private void ApplyExternalHeaderLoadFailure(string sourceLabel, string code, string message)
    {
        ExternalHeaderDiagnostics.Clear();
        ExternalHeaderDiagnostics.Add(new ExternalHeaderParseDiagnostic(true, code, message));
        _externalHeaderSpec = null;
        ExternalHeaderLoadedCount = 0;
        ExternalHeaderSourceLabel = sourceLabel;
        ExternalHeaderError = message;
        OnPropertyChanged(nameof(HasExternalHeaderContent));
        ClearExternalHeaderCommand.NotifyCanExecuteChanged();
        _preparedPlanResult = null;
        if (_unionSchema is not null && _testItemSelectionModel is not null)
        {
            RebuildDisplayItems();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
        else
        {
            NotifyStepStateChanged();
        }
    }

    private ExternalHeaderMappingOptions BuildExternalHeaderOptions() =>
        ExternalHeaderMode == ExternalHeaderMappingMode.Disabled
            ? ExternalHeaderMappingOptions.Disabled
            : new ExternalHeaderMappingOptions(ExternalHeaderMode, _externalHeaderSpec);

    [RelayCommand(CanExecute = nameof(CanEditStep1Sources))]
    private async Task AddFilesAsync()
    {
        var files = await _dialogs.PickDatalogFilesAsync(SelectedProfile?.FilenameRules.AcceptedExtensions);
        if (files.Count > 0)
        {
            await AddFilesFromPathsAsync(files);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditStep1Sources))]
    private async Task AddFolderAsync()
    {
        var folder = await _dialogs.PickDatalogFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            await AddFolderFromPathAsync(folder);
        }
    }

    private bool CanEditStep1Sources() => !IsBusy && !IsImporting;

    public async Task AddFilesFromPathsAsync(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        var added = false;
        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var full = Path.GetFullPath(path);
            if (_normalizedExplicitPaths.Add(full))
            {
                _explicitFilePaths.Add(full);
                added = true;
            }
        }

        if (added)
        {
            OnPropertyChanged(nameof(HasSources));
            InvalidateDownstreamFromStep1();
            await RunDiscoveryAsync();
        }
    }

    public async Task AddFolderFromPathAsync(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        var full = Path.GetFullPath(folderPath);
        if (_normalizedFolderPaths.Add(full))
        {
            _folderPaths.Add(full);
            OnPropertyChanged(nameof(HasSources));
            InvalidateDownstreamFromStep1();
            await RunDiscoveryAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveSelectedSources))]
    private async Task RemoveSelectedSourcesAsync()
    {
        var removed = false;
        if (SelectedFileItem is not null)
        {
            var full = Path.GetFullPath(SelectedFileItem.SourcePath);
            if (_normalizedExplicitPaths.Remove(full))
            {
                _explicitFilePaths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                removed = true;
            }
            else if (SelectedFileItem.File.IsFromFolder)
            {
                var dir = Path.GetDirectoryName(full);
                if (dir is not null && _normalizedFolderPaths.Remove(dir))
                {
                    _folderPaths.RemoveAll(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
                    removed = true;
                }
            }
        }
        else if (SelectedLotGroup is not null)
        {
            foreach (var file in SelectedLotGroup.Files)
            {
                var full = Path.GetFullPath(file.SourcePath);
                if (_normalizedExplicitPaths.Remove(full))
                {
                    _explicitFilePaths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                    removed = true;
                }
                else if (file.File.IsFromFolder)
                {
                    var dir = Path.GetDirectoryName(full);
                    if (dir is not null && _normalizedFolderPaths.Remove(dir))
                    {
                        _folderPaths.RemoveAll(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase));
                        removed = true;
                    }
                }
            }
        }

        if (removed)
        {
            OnPropertyChanged(nameof(HasSources));
            InvalidateDownstreamFromStep1();
            if (HasSources)
            {
                await RunDiscoveryAsync();
            }
            else
            {
                ClearDiscoveryPresentation();
            }
        }
    }

    private bool CanRemoveSelectedSources() => !IsBusy && !IsImporting && (SelectedFileItem is not null || SelectedLotGroup is not null);

    [RelayCommand(CanExecute = nameof(CanClearSources))]
    private void ClearSources()
    {
        CancelBackgroundOperations();
        _discoveryGeneration++;
        _explicitFilePaths.Clear();
        _folderPaths.Clear();
        _normalizedExplicitPaths.Clear();
        _normalizedFolderPaths.Clear();
        OnPropertyChanged(nameof(HasSources));
        InvalidateDownstreamFromStep1();
        ClearDiscoveryPresentation();
        StatusMessage = "Source selection cleared.";
    }

    private bool CanClearSources() => !IsBusy && !IsImporting && HasSources;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        CancelBackgroundOperations();
        if (CurrentStep == FtImportWizardStep.Import)
        {
            CurrentStep = FtImportWizardStep.TestItems;
            Step3Diagnostics.Clear();
            OnPropertyChanged(nameof(HasStep3Diagnostics));
            StatusMessage = "Adjust selected Test Items or return to Step 1.";
        }
        else if (CurrentStep == FtImportWizardStep.TestItems)
        {
            CurrentStep = FtImportWizardStep.ProfileAndFiles;
            StatusMessage = "Adjust profile or file selection.";
        }

        NotifyStepStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        if (CurrentStep == FtImportWizardStep.ProfileAndFiles)
        {
            if (_currentPlanResult is not { IsValid: true, Plan: not null })
            {
                return;
            }

            if (ForceImport && SelectedProfile is { } activeProfile
                && !string.IsNullOrWhiteSpace(ForceLotIdPattern)
                && FilenameRuleMatcher.ValidateForceLotIdPattern(ForceLotIdPattern, out _))
            {
                _forcePatternStore?.SavePattern(activeProfile.Id, ForceLotIdPattern.Trim());
                OnPropertyChanged(nameof(CanClearForceLotIdPattern));
                ClearForceLotIdPatternCommand.NotifyCanExecuteChanged();
            }

            CurrentStep = FtImportWizardStep.TestItems;
            NotifyStepStateChanged();

            if (_unionSchema is null)
            {
                await RunSchemaScanAsync(_currentPlanResult.Plan);
            }
        }
        else if (CurrentStep == FtImportWizardStep.TestItems)
        {
            if (_preparedPlanResult is not { IsValid: true, Plan: { } prepared })
            {
                return;
            }

            SummaryProfileName = prepared.ProfileSnapshot.Name;
            SummaryStage = prepared.ImportPlan.TestStage;
            SummaryLotCount = prepared.ImportPlan.Lots.Count;
            SummaryFileCount = prepared.Sources.Count;
            SummarySelectedMeasurementCount = prepared.SelectedMeasurementHeaders.Count;

            if (string.IsNullOrWhiteSpace(WorksheetName))
            {
                WorksheetName = SuggestDefaultWorksheetName(prepared.ImportPlan.TestStage);
            }

            ValidateWorksheetName();
            ResetStep3State("Ready to import.");

            CurrentStep = FtImportWizardStep.Import;
            NotifyStepStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRescanSchema))]
    private async Task RescanSchemaAsync()
    {
        if (_currentPlanResult is { IsValid: true, Plan: not null })
        {
            InvalidateDownstreamFromStep2();
            await RunSchemaScanAsync(_currentPlanResult.Plan);
        }
    }

    private bool CanRescanSchema() => !IsBusy && !IsImporting && _currentPlanResult is { IsValid: true, Plan: not null };

    [RelayCommand(CanExecute = nameof(CanAddSelectedItems))]
    private void AddSelectedItems()
    {
        if (_testItemSelectionModel is null || SelectedAvailableHighlights.Count == 0)
        {
            return;
        }

        var toAdd = SelectedAvailableHighlights.Where(h => !_testItemSelectionModel.IsSelected(h)).ToArray();
        if (toAdd.Length > 0)
        {
            _testItemSelectionModel.AddRange(toAdd);
            SelectedAvailableHighlights.Clear();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
    }

    private bool CanAddSelectedItems() => !IsBusy && !IsScanning && _testItemSelectionModel is not null && SelectedAvailableHighlights.Count > 0;

    [RelayCommand(CanExecute = nameof(CanRemoveSelectedItems))]
    private void RemoveSelectedItems()
    {
        if (_testItemSelectionModel is null || SelectedChosenHighlights.Count == 0)
        {
            return;
        }

        var toRemove = SelectedChosenHighlights.Where(h => _testItemSelectionModel.IsSelected(h)).ToArray();
        if (toRemove.Length > 0)
        {
            _testItemSelectionModel.RemoveRange(toRemove);
            SelectedChosenHighlights.Clear();
            RebuildPreparedPlan();
            RefreshTestItemLists();
        }
    }

    private bool CanRemoveSelectedItems() => !IsBusy && !IsScanning && _testItemSelectionModel is not null && SelectedChosenHighlights.Count > 0;

    [RelayCommand(CanExecute = nameof(CanSelectAllItems))]
    private void SelectAllItems()
    {
        if (_testItemSelectionModel is null)
        {
            return;
        }

        _testItemSelectionModel.SelectAll();
        SelectedAvailableHighlights.Clear();
        RebuildPreparedPlan();
        RefreshTestItemLists();
    }

    private bool CanSelectAllItems() => !IsBusy && !IsScanning && _testItemSelectionModel is not null && _testItemSelectionModel.AvailableCount > _testItemSelectionModel.SelectedCount;

    [RelayCommand(CanExecute = nameof(CanClearAllItems))]
    private void ClearAllItems()
    {
        if (_testItemSelectionModel is null)
        {
            return;
        }

        _testItemSelectionModel.ClearAll();
        SelectedChosenHighlights.Clear();
        RebuildPreparedPlan();
        RefreshTestItemLists();
    }

    private bool CanClearAllItems() => !IsBusy && !IsScanning && _testItemSelectionModel is not null && _testItemSelectionModel.SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanStartImport))]
    private async Task StartImportAsync()
    {
        if (IsImporting || CommittedResult is not null || _preparedPlanResult is not { IsValid: true, Plan: { } prepared })
        {
            return;
        }

        ValidateWorksheetName();
        if (!string.IsNullOrEmpty(WorksheetNameError))
        {
            return;
        }

        IsImporting = true;
        IsBusy = true;
        ResetStep3State("Starting import...", seedEarlyExclusions: true);
        ProgressFileText = $"0 of {prepared.Sources.Count}";

        _importCts?.Dispose();
        _importCts = new CancellationTokenSource();
        var token = _importCts.Token;

        // Asynchronous Progress<T> posts updates to the UI synchronization context; never re-enter DB/session here.
        // Guard against late callbacks arriving after completion, cancellation, or Wizard disposal.
        var progress = new Progress<FtImportProgress>(p => ApplyProgressSnapshot(p));

        try
        {
            var result = await _session.ImportFtDatalogAsync(
                WorksheetName.Trim(),
                prepared,
                progress,
                token,
                VerifyImportedData,
                RecoveryMode);

            ApplyVerificationReport(result.VerificationResult);
            _lastImportResult = result;
            _lateExcludedLots = result.ExcludedLots ?? Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
            var mergedExcluded = MergeExcludedLots(_earlyExcludedLots, result.ExcludedLots);
            PopulateStep3RecoveryDetails(mergedExcluded, result.ColumnsExclusiveToExcludedLots);

            if (result.IsSuccess && result.Worksheet is not null)
            {
                var hasExcluded = mergedExcluded.Length > 0;
                var outcomeStatus = hasExcluded
                    ? FtImportOutcomeStatus.SucceededWithExcludedLots
                    : FtImportOutcomeStatus.Succeeded;
                var effectiveResult = hasExcluded
                    ? result with
                    {
                        OutcomeStatus = outcomeStatus,
                        ExcludedLots = Array.AsReadOnly(mergedExcluded)
                    }
                    : result;

                CommittedResult = effectiveResult;
                _lastImportResult = effectiveResult;
                LastImportOutcomeStatus = outcomeStatus;
                ImportedLotCount = Math.Max(0, prepared.ImportPlan.Lots.Count - (result.ExcludedLots?.Count ?? 0));
                ExcludedLotCount = mergedExcluded.Length;

                foreach (var diag in effectiveResult.AllDiagnostics)
                {
                    Step3Diagnostics.Add(diag);
                }

                OnPropertyChanged(nameof(HasStep3Diagnostics));
                ProgressPhaseText = hasExcluded
                    ? $"Import committed with excluded lots ({ImportedLotCount} imported, {ExcludedLotCount} excluded)."
                    : "Import committed.";

                if (VerifyImportedData && effectiveResult.VerificationResult is { Status: FtImportVerificationStatus.Passed } ver)
                {
                    StatusMessage = hasExcluded
                        ? $"Imported and verified {effectiveResult.TotalRetainedRowCount:N0} rows across {ImportedLotCount} Lot(s) into '{effectiveResult.Worksheet!.Name}' ({ver.Metrics.Duration.TotalSeconds:F2}s, 0 discrepancies). Excluded {ExcludedLotCount} Lot(s)."
                        : $"Imported and verified {effectiveResult.TotalRetainedRowCount:N0} rows into '{effectiveResult.Worksheet!.Name}' ({ver.Metrics.Duration.TotalSeconds:F2}s, 0 discrepancies).";
                }
                else
                {
                    StatusMessage = hasExcluded
                        ? $"Imported {effectiveResult.TotalRetainedRowCount:N0} rows across {ImportedLotCount} Lot(s) into '{effectiveResult.Worksheet!.Name}'. Excluded {ExcludedLotCount} Lot(s)."
                        : $"Imported {effectiveResult.TotalRetainedRowCount:N0} rows into '{effectiveResult.Worksheet!.Name}'.";
                }

                IsImporting = false;
                IsBusy = false;
                NotifyStepStateChanged();
                OnPropertyChanged(nameof(CommittedResult));
                OnPropertyChanged(nameof(CanCloseDialog));
                var hasActionableDiagnostics = hasExcluded
                    || effectiveResult.AllDiagnostics.Count > 0
                    || Step1Diagnostics.Count > 0
                    || Step2Diagnostics.Count > 0;
                if (!hasActionableDiagnostics)
                {
                    RequestClose?.Invoke(effectiveResult);
                }

                return;
            }

            LastImportOutcomeStatus = FtImportOutcomeStatus.Failed;
            ImportedLotCount = 0;
            ExcludedLotCount = mergedExcluded.Length;

            foreach (var diag in result.AllDiagnostics)
            {
                Step3Diagnostics.Add(diag);
            }

            OnPropertyChanged(nameof(HasStep3Diagnostics));
            ProgressPhaseText = result.VerificationResult switch
            {
                { Status: FtImportVerificationStatus.Mismatch } => "Verification mismatch detected. Transaction rolled back; no Worksheet was created.",
                { Status: FtImportVerificationStatus.Failed, FailureKind: FtImportVerificationFailureKind.SourceIntegrityFailed } =>
                    "Source integrity check failed. Transaction rolled back; no Worksheet was created.",
                { Status: FtImportVerificationStatus.Failed } => "Verification failed. Transaction rolled back; no Worksheet was created.",
                _ => "Import failed. No Worksheet was created."
            };
            StatusMessage = result.Errors.FirstOrDefault()?.Message ?? "Import failed.";
        }
        catch (OperationCanceledException) when (CommittedResult is null)
        {
            LastImportOutcomeStatus = FtImportOutcomeStatus.Cancelled;
            ImportedLotCount = 0;
            ExcludedLotCount = _earlyExcludedLots.Count;
            ApplyCancelledVerificationReportIfRelevant();
            ProgressPhaseText = VerifyImportedData && IsVerifyingPhase
                ? "Verification cancelled. Transaction rolled back; no Worksheet was created."
                : "Import cancelled. No Worksheet was created.";
            StatusMessage = VerifyImportedData && IsVerifyingPhase
                ? "Verification was cancelled before commit; transaction rolled back."
                : "Import was cancelled before commit.";
        }
        catch (ProjectStorageException ex) when (CommittedResult is null)
        {
            LastImportOutcomeStatus = FtImportOutcomeStatus.Failed;
            ImportedLotCount = 0;
            ExcludedLotCount = _earlyExcludedLots.Count;
            // Do NOT claim rollback succeeded when storage/rollback itself failed or the database became faulted.
            Step3Diagnostics.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.WorksheetCreationFailed,
                ex.Message));
            OnPropertyChanged(nameof(HasStep3Diagnostics));
            ProgressPhaseText = "Import failed; database rollback or cleanup could not be confirmed.";
            StatusMessage = ex.Message;
        }
        catch (Exception ex) when (CommittedResult is null)
        {
            LastImportOutcomeStatus = FtImportOutcomeStatus.Failed;
            ImportedLotCount = 0;
            ExcludedLotCount = _earlyExcludedLots.Count;
            Step3Diagnostics.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.WorksheetCreationFailed,
                ex.Message));
            OnPropertyChanged(nameof(HasStep3Diagnostics));
            ProgressPhaseText = "Import failed. Rollback status could not be confirmed.";
            StatusMessage = ex.Message;
        }
        finally
        {
            IsVerifyingPhase = false;
            IsProgressIndeterminate = true;
            _importCts?.Dispose();
            _importCts = null;
            IsImporting = false;
            IsBusy = false;
            NotifyStepStateChanged();
        }
    }

    private bool CanStartImport() =>
        !IsBusy
        && !IsImporting
        && CommittedResult is null
        && CurrentStep == FtImportWizardStep.Import
        && _preparedPlanResult is { IsValid: true, Plan: not null }
        && string.IsNullOrEmpty(WorksheetNameError)
        && !string.IsNullOrWhiteSpace(WorksheetName);

    [RelayCommand(CanExecute = nameof(CanCancelImport))]
    private void CancelImport()
    {
        _importCts?.Cancel();
        ProgressPhaseText = IsVerifyingPhase ? "Cancelling verification..." : "Cancelling import...";
    }

    private bool CanCancelImport() => IsImporting && _importCts is not null;

    [RelayCommand(CanExecute = nameof(CanCopyVerificationReport))]
    private async Task CopyVerificationReportAsync()
    {
        if (LastVerificationResult is not { } result || result.Status == FtImportVerificationStatus.Disabled)
        {
            return;
        }

        var report = FtImportVerificationReportFormatter.BuildClipboardReport(
            WorksheetName.Trim(),
            result,
            Step3Diagnostics);
        await _dialogs.WriteClipboardTextAsync(report);
        StatusMessage = "Verification report copied to clipboard.";
    }

    private bool CanCopyVerificationReport() => !IsImporting && HasVerificationReport;

    [RelayCommand(CanExecute = nameof(CanViewDiagnosticReport))]
    private async Task ViewDiagnosticReportAsync()
    {
        if (!CanViewDiagnosticReport())
        {
            return;
        }

        var report = BuildDiagnosticReport();
        using var reportVm = new FtImportDiagnosticReportViewModel(
            report,
            _dialogs,
            _diagnosticWorkbookWriter,
            _activeProjectFilePathProvider,
            _session.WorkingDatabaseFilePath);
        await _dialogs.ShowDiagnosticReportAsync(reportVm);
    }

    private bool CanViewDiagnosticReport() => !IsImporting && HasDiagnosticReport;

    public FtImportDiagnosticReport BuildDiagnosticReport()
    {
        var plan = _currentPlanResult?.Plan;
        var selectedLotCount = plan?.Lots.Count ?? _unionSchema?.ImportPlan.Lots.Count ?? LotGroups.Count(g => g.LotId != "Unidentified Files");
        var selectedFileCount = plan?.OrderedFiles.Count ?? _unionSchema?.ScannedFiles.Count ?? 0;
        var unidentifiedNames = _fileSelectionModel?.Discovery.Files
            .Where(f => !f.IsIdentified)
            .Select(f => f.FileName)
            .ToArray() ?? Array.Empty<string>();

        var input = new FtImportDiagnosticReportInput(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            ProfileName: SelectedProfile?.Name ?? SummaryProfileName,
            IsForceImport: ForceImport,
            IgnoreFilenameCase: IgnoreFilenameCase,
            RecoveryMode: RecoveryMode,
            VerificationEnabled: VerifyImportedData,
            TargetWorksheetName: string.IsNullOrWhiteSpace(WorksheetName) ? null : WorksheetName.Trim(),
            SelectedLotCount: selectedLotCount,
            SelectedFileCount: selectedFileCount,
            UnidentifiedFileCount: UnidentifiedFileCount,
            UnidentifiedFileNames: Array.AsReadOnly(unidentifiedNames),
            OutcomeStatus: LastImportOutcomeStatus,
            ImportResult: _lastImportResult,
            VerificationResult: LastVerificationResult,
            Step1Diagnostics: Step1Diagnostics.ToArray(),
            Step2Diagnostics: Step2Diagnostics.ToArray(),
            Step3Diagnostics: Step3Diagnostics.ToArray(),
            EarlyExcludedLots: _earlyExcludedLots,
            LateExcludedLots: _lateExcludedLots,
            ColumnsExclusiveToExcludedLots: ColumnsExclusiveToExcludedLots.ToArray(),
            AttemptedProcessedRowCount: LastImportOutcomeStatus is FtImportOutcomeStatus.Failed or FtImportOutcomeStatus.Cancelled
                ? ProcessedRowCount
                : null,
            AttemptedRetainedRowCount: LastImportOutcomeStatus is FtImportOutcomeStatus.Failed or FtImportOutcomeStatus.Cancelled
                ? RetainedRowCount
                : null);

        return FtImportDiagnosticReportBuilder.Build(input);
    }

    internal void ApplyProgressSnapshot(FtImportProgress p)
    {
        if (_disposed || !IsImporting || CommittedResult is not null)
        {
            return;
        }

        // Guard against out-of-order/stale Progress<T> callbacks regressing phase or row counters.
        if (p.Phase < _currentProgressPhase)
        {
            return;
        }

        if (p.Phase == _currentProgressPhase)
        {
            if (p.Phase == FtImportProgressPhase.Verifying && p.VerifiedRowCount < VerifiedRowCount)
            {
                return;
            }

            if (p.Phase != FtImportProgressPhase.Verifying && p.ProcessedRowCount < ProcessedRowCount)
            {
                return;
            }
        }

        _currentProgressPhase = p.Phase;
        IsVerifyingPhase = p.Phase == FtImportProgressPhase.Verifying;
        ProgressPhaseText = p.Phase switch
        {
            FtImportProgressPhase.Validating => "Validating source files...",
            FtImportProgressPhase.StreamingSource => "Streaming datalog rows...",
            FtImportProgressPhase.Verifying => "Verifying imported data...",
            FtImportProgressPhase.Committing => "Committing worksheet transaction...",
            FtImportProgressPhase.Completed => "Import committed.",
            _ => ProgressPhaseText
        };
        ProgressFileText = p.TotalFileCount > 0 && !string.IsNullOrEmpty(p.CurrentFileName)
            ? $"File {p.CurrentFileIndex} of {p.TotalFileCount}: {p.CurrentFileName}"
            : $"{p.CurrentFileIndex} of {p.TotalFileCount}";
        ProcessedRowCount = p.ProcessedRowCount;
        RetainedRowCount = p.RetainedRowCount;
        FilteredRowCount = p.FilteredRowCount;
        VerifiedRowCount = p.VerifiedRowCount;
        CheckedMeasurementValueCount = p.CheckedMeasurementValueCount;

        if (p.Phase == FtImportProgressPhase.Verifying)
        {
            if (p.RetainedRowCount > 0)
            {
                IsProgressIndeterminate = false;
                VerificationProgressMax = p.RetainedRowCount;
                VerificationProgressValue = Math.Clamp(p.VerifiedRowCount, 0, p.RetainedRowCount);
                VerificationProgressText =
                    $"Checked Files: {p.CurrentFileIndex}/{p.TotalFileCount} | " +
                    $"Verified Rows: {p.VerifiedRowCount:N0} / {p.RetainedRowCount:N0} | " +
                    $"Checked Measurements: {p.CheckedMeasurementValueCount:N0}";
            }
            else
            {
                IsProgressIndeterminate = true;
                VerificationProgressText =
                    $"Checked Files: {p.CurrentFileIndex}/{p.TotalFileCount} | " +
                    $"Verified Rows: {p.VerifiedRowCount:N0} | " +
                    $"Checked Measurements: {p.CheckedMeasurementValueCount:N0}";
            }
        }
        else
        {
            IsProgressIndeterminate = true;
        }
    }

    private void ResetStep3State(string phaseText, bool seedEarlyExclusions = true)
    {
        Step3Diagnostics.Clear();
        OnPropertyChanged(nameof(HasStep3Diagnostics));
        LastVerificationResult = null;
        _lastImportResult = null;
        _lateExcludedLots = Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
        LastImportOutcomeStatus = null;
        ImportedLotCount = 0;
        var seeded = seedEarlyExclusions ? _earlyExcludedLots : Array.Empty<FtExcludedLotSummary>();
        ExcludedLotCount = seeded.Count;
        PopulateStep3RecoveryDetails(seeded, null);
        _currentProgressPhase = FtImportProgressPhase.Validating;
        VerificationOutcomeTitle = string.Empty;
        VerificationMetricsSummary = string.Empty;
        IsVerificationErrorHighlight = false;
        VerificationMismatchLines.Clear();
        OnPropertyChanged(nameof(HasVerificationMismatches));
        ProgressPhaseText = phaseText;
        ProgressFileText = "—";
        ProcessedRowCount = 0;
        RetainedRowCount = 0;
        FilteredRowCount = 0;
        VerifiedRowCount = 0;
        CheckedMeasurementValueCount = 0;
        VerificationProgressText = string.Empty;
        IsVerifyingPhase = false;
        IsProgressIndeterminate = true;
        VerificationProgressMax = 1;
        VerificationProgressValue = 0;
    }

    private FtExcludedLotSummary[] MergeExcludedLots(
        IReadOnlyList<FtExcludedLotSummary> early,
        IReadOnlyList<FtExcludedLotSummary>? late)
    {
        var comparer = IgnoreFilenameCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<(string LotId, string TestStage)>(new LotStageKeyComparer(comparer));
        var merged = new List<FtExcludedLotSummary>(early.Count + (late?.Count ?? 0));

        for (var i = 0; i < early.Count; i++)
        {
            var item = early[i];
            if (seen.Add((item.LotId, item.TestStage ?? string.Empty)))
            {
                merged.Add(item);
            }
        }

        if (late is not null)
        {
            for (var i = 0; i < late.Count; i++)
            {
                var item = late[i];
                if (seen.Add((item.LotId, item.TestStage ?? string.Empty)))
                {
                    merged.Add(item);
                }
            }
        }

        return merged.ToArray();
    }

    private void PopulateStep3RecoveryDetails(
        IReadOnlyList<FtExcludedLotSummary> excludedLots,
        IReadOnlyList<string>? exclusiveColumns)
    {
        Step3ExcludedLots.Clear();
        for (var i = 0; i < excludedLots.Count; i++)
        {
            Step3ExcludedLots.Add(ToDisplayItem(excludedLots[i]));
        }

        ColumnsExclusiveToExcludedLots.Clear();
        if (exclusiveColumns is not null)
        {
            for (var i = 0; i < exclusiveColumns.Count; i++)
            {
                ColumnsExclusiveToExcludedLots.Add(exclusiveColumns[i]);
            }
        }
    }

    private static FtExcludedLotDisplayItem ToDisplayItem(FtExcludedLotSummary s) => new(
        s.LotId,
        s.TestStage,
        s.Phase,
        s.TriggerFileName,
        s.AffectedFileNames,
        s.SourceRowNumber,
        s.ColumnHeader,
        s.ErrorCode,
        s.Reason);

    private sealed class LotStageKeyComparer(StringComparer comparer)
        : IEqualityComparer<(string LotId, string TestStage)>
    {
        public bool Equals((string LotId, string TestStage) x, (string LotId, string TestStage) y) =>
            comparer.Equals(x.LotId, y.LotId) && comparer.Equals(x.TestStage, y.TestStage);

        public int GetHashCode((string LotId, string TestStage) obj) =>
            HashCode.Combine(comparer.GetHashCode(obj.LotId), comparer.GetHashCode(obj.TestStage));
    }

    private void ApplyVerificationReport(FtImportVerificationResult? result)
    {
        VerificationMismatchLines.Clear();
        LastVerificationResult = result;

        if (result is null || result.Status == FtImportVerificationStatus.Disabled)
        {
            VerificationOutcomeTitle = string.Empty;
            VerificationMetricsSummary = string.Empty;
            IsVerificationErrorHighlight = false;
            OnPropertyChanged(nameof(HasVerificationMismatches));
            return;
        }

        VerificationOutcomeTitle = FtImportVerificationReportFormatter.GetOutcomeTitle(result);
        VerificationMetricsSummary = FtImportVerificationReportFormatter.FormatMetricsSummary(result);
        IsVerificationErrorHighlight = result.Status is FtImportVerificationStatus.Mismatch or FtImportVerificationStatus.Failed;

        foreach (var mismatch in result.RepresentativeMismatches)
        {
            VerificationMismatchLines.Add(FtImportVerificationReportFormatter.FormatMismatchLine(mismatch));
        }

        OnPropertyChanged(nameof(HasVerificationMismatches));
    }

    private void ApplyCancelledVerificationReportIfRelevant()
    {
        if (!VerifyImportedData || !IsVerifyingPhase)
        {
            return;
        }

        var cancelled = new FtImportVerificationResult(
            Status: FtImportVerificationStatus.Cancelled,
            FailureKind: FtImportVerificationFailureKind.Cancelled,
            IsComplete: false,
            CheckedSourceFileCount: 0,
            Metrics: new FtImportVerificationMetrics(
                ProcessedRowCount,
                RetainedRowCount,
                VerifiedRowCount,
                VerifiedRowCount,
                0,
                CheckedMeasurementValueCount,
                0,
                TimeSpan.Zero),
            TotalMismatchCount: 0,
            RepresentativeMismatches: Array.AsReadOnly(Array.Empty<FtImportVerificationMismatch>()),
            SourceParsingErrors: Array.AsReadOnly(Array.Empty<string>()),
            SourceIntegrityErrors: Array.AsReadOnly(Array.Empty<string>()),
            Limitations: FtImportVerificationResult.StandardLimitations,
            SummaryMessage: "Verification was cancelled before commit.");
        ApplyVerificationReport(cancelled);
    }

    public void NotifySelectionHighlightsChanged()
    {
        AddSelectedItemsCommand.NotifyCanExecuteChanged();
        RemoveSelectedItemsCommand.NotifyCanExecuteChanged();
    }

    public void NotifyStep1SelectionHighlightChanged()
    {
        RemoveSelectedSourcesCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelBackgroundOperations();
        CancelExternalHeaderOperations();
        _importCts?.Cancel();
        _importCts?.Dispose();
        _importCts = null;
    }

    private Task RunDiscoveryAsync()
    {
        var task = RunDiscoveryCoreAsync();
        _currentDiscoveryTask = task;
        return task;
    }

    private async Task RunDiscoveryCoreAsync()
    {
        if (SelectedProfile is not { } profile || !HasSources)
        {
            return;
        }

        CancelBackgroundOperations();
        var generation = ++_discoveryGeneration;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _backgroundCts = cts;
        var explicitCopy = _explicitFilePaths.ToArray();
        var folderCopy = _folderPaths.ToArray();
        var ignoreFilenameCase = IgnoreFilenameCase;
        var forceImport = ForceImport;
        var forceLotIdPattern = forceImport ? ForceLotIdPattern : null;

        IsBusy = true;
        StatusMessage = "Discovering datalog files...";
        NotifyStepStateChanged();

        try
        {
            var discovery = await Task.Run(() =>
            {
                var mergedExplicit = explicitCopy.ToList();
                var primaryFolder = folderCopy.Length > 0 ? folderCopy[0] : null;
                for (var i = 1; i < folderCopy.Length; i++)
                {
                    if (Directory.Exists(folderCopy[i]))
                    {
                        mergedExplicit.AddRange(Directory.EnumerateFiles(folderCopy[i], "*", SearchOption.TopDirectoryOnly));
                    }
                }

                return _discoveryService.Discover(profile, mergedExplicit, primaryFolder, token, ignoreFilenameCase, forceImport, forceLotIdPattern);
            }, token);

            if (generation != _discoveryGeneration || token.IsCancellationRequested)
            {
                return;
            }

            _fileSelectionModel = new FtImportSelectionModel(discovery);
            IdentifiedFileCount = discovery.Files.Count(f => f.IsIdentified);
            UnidentifiedFileCount = discovery.Files.Count(f => !f.IsIdentified);

            var stages = discovery.Files
                .Where(f => f.IsIdentified && f.Match is not null)
                .Select(f => f.Match!.TestStage)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

            _suppressStageCallback = true;
            try
            {
                AvailableStages.Clear();
                foreach (var stage in stages)
                {
                    AvailableStages.Add(stage);
                }

                if (stages.Length == 1)
                {
                    SelectedStage = stages[0];
                    if (!forceImport)
                    {
                        _fileSelectionModel.SelectOnlyStage(stages[0]);
                    }
                }
                else
                {
                    SelectedStage = null;
                }
            }
            finally
            {
                _suppressStageCallback = false;
            }

            PopulateLotGroups(discovery);
            RebuildFilePlan();

            StatusMessage = discovery.Files.Count == 0
                ? "No supported datalog files were found."
                : UnidentifiedFileCount == 0
                    ? $"Discovered {discovery.Files.Count} file(s) across {discovery.LotGroups.Count} lot(s)."
                    : $"Discovered {discovery.Files.Count} file(s) across {discovery.LotGroups.Count} lot(s) ({UnidentifiedFileCount} unidentified, excluded from import).";
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer discovery or user navigation.
        }
        finally
        {
            if (generation == _discoveryGeneration)
            {
                IsBusy = false;
                NotifyStepStateChanged();
            }
        }
    }

    private async Task RunSchemaScanAsync(FtImportPlan plan)
    {
        CancelBackgroundOperations();
        var generation = ++_scanGeneration;
        var cts = new CancellationTokenSource();
        _backgroundCts = cts;

        IsBusy = true;
        IsScanning = true;
        Step2Diagnostics.Clear();
        OnPropertyChanged(nameof(HasStep2Diagnostics));
        StatusMessage = $"Scanning structure of {plan.OrderedFiles.Count} selected source file(s)...";
        NotifyStepStateChanged();

        try
        {
            var scanResult = await Task.Run(
                () => _schemaService.ScanUnionSchema(plan, RecoveryMode, cts.Token),
                cts.Token);

            if (generation != _scanGeneration || cts.IsCancellationRequested)
            {
                return;
            }

            foreach (var diag in scanResult.AllDiagnostics)
            {
                Step2Diagnostics.Add(diag);
            }

            OnPropertyChanged(nameof(HasStep2Diagnostics));

            var earlyExcluded = scanResult.ExcludedLots ?? Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
            _earlyExcludedLots = earlyExcluded;
            Step2ExcludedLots.Clear();
            for (var i = 0; i < earlyExcluded.Count; i++)
            {
                Step2ExcludedLots.Add(ToDisplayItem(earlyExcluded[i]));
            }

            Step2ExcludedLotCount = earlyExcluded.Count;

            if (!scanResult.IsSuccess || scanResult.UnionSchema is null)
            {
                Step2EligibleLotCount = 0;
                _unionSchema = null;
                _testItemSelectionModel = null;
                _preparedPlanResult = null;
                RefreshTestItemLists();
                StatusMessage = scanResult.Errors.FirstOrDefault()?.Message ?? "Structure scan failed.";
                return;
            }

            Step2EligibleLotCount = scanResult.UnionSchema.ImportPlan.Lots.Count;
            _unionSchema = scanResult.UnionSchema;
            _protectedColumnNames = ExternalHeaderMappingResolver.BuildProtectedColumnNameSet(
                _unionSchema.ProfileSnapshot,
                _unionSchema.ScannedFiles);
            _testItemSelectionModel = new FtTestItemSelectionModel(_unionSchema, selectAllByDefault: false);
            RebuildDisplayItems();
            RebuildPreparedPlan();
            RefreshTestItemLists();
            StatusMessage = earlyExcluded.Count > 0
                ? $"Found {_unionSchema.UnionMeasurementHeaders.Count} measurement header(s) across {Step2EligibleLotCount} eligible Lot(s) ({earlyExcluded.Count} Lot(s) excluded during scan)."
                : $"Found {_unionSchema.UnionMeasurementHeaders.Count} measurement header(s) across {_unionSchema.ScannedFiles.Count} source file(s).";
        }
        catch (OperationCanceledException)
        {
            // Superseded or navigated back.
        }
        finally
        {
            if (generation == _scanGeneration)
            {
                IsScanning = false;
                IsBusy = false;
                NotifyStepStateChanged();
            }
        }
    }

    private void PopulateLotGroups(FtFileDiscoveryResult discovery)
    {
        LotGroups.Clear();
        if (_fileSelectionModel is null)
        {
            return;
        }

        foreach (var lot in discovery.LotGroups)
        {
            var files = lot.GetAllFiles()
                .Select(f => new FtWizardFileItem(f, _fileSelectionModel.IsFileSelected(f.Id), OnFileItemSelectionChanged))
                .ToArray();
            var state = ToThreeState(_fileSelectionModel.GetLotSelectionState(lot.LotId));
            LotGroups.Add(new FtWizardLotGroupItem(lot.LotId, state, files, OnLotItemSelectionChanged));
        }

        var unidentified = discovery.Files.Where(f => !f.IsIdentified).ToArray();
        if (unidentified.Length > 0)
        {
            var unidItems = unidentified
                .Select(f => new FtWizardFileItem(f, _fileSelectionModel.IsFileSelected(f.Id), OnFileItemSelectionChanged))
                .ToArray();
            LotGroups.Add(new FtWizardLotGroupItem("Unidentified Files", false, unidItems, (_, _) => { }));
        }
    }

    private void OnFileItemSelectionChanged(Guid fileId, bool isSelected)
    {
        if (_fileSelectionModel is null)
        {
            return;
        }

        InvalidateDownstreamFromStep2();
        _fileSelectionModel.SetFileSelected(fileId, isSelected);
        SyncSelectionPresentation();
        RebuildFilePlan();
    }

    private void OnLotItemSelectionChanged(string lotId, bool isSelected)
    {
        if (_fileSelectionModel is null)
        {
            return;
        }

        InvalidateDownstreamFromStep2();
        _fileSelectionModel.SetLotSelected(lotId, isSelected);
        SyncSelectionPresentation();
        RebuildFilePlan();
    }

    private void SyncSelectionPresentation()
    {
        if (_fileSelectionModel is null)
        {
            return;
        }

        foreach (var group in LotGroups)
        {
            if (group.LotId == "Unidentified Files")
            {
                continue;
            }

            group.SetSelectionStateSilently(ToThreeState(_fileSelectionModel.GetLotSelectionState(group.LotId)));
            foreach (var item in group.Files)
            {
                item.SetSelectedSilently(_fileSelectionModel.IsFileSelected(item.FileId));
            }
        }
    }

    private void RebuildFilePlan()
    {
        Step1Diagnostics.Clear();
        if (_fileSelectionModel is null)
        {
            _currentPlanResult = null;
            OnPropertyChanged(nameof(HasStep1Diagnostics));
            NotifyStepStateChanged();
            return;
        }

        foreach (var diag in _fileSelectionModel.Discovery.Diagnostics)
        {
            Step1Diagnostics.Add(diag);
        }

        _currentPlanResult = _fileSelectionModel.BuildImportPlan();
        foreach (var diag in _currentPlanResult.AllDiagnostics)
        {
            Step1Diagnostics.Add(diag);
        }

        var unidentifiedCount = _fileSelectionModel.Discovery.Files.Count(f => !f.IsIdentified);
        if (unidentifiedCount > 0)
        {
            Step1Diagnostics.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Warning,
                FtImportDiagnosticCode.FilenameMatchFailed,
                $"{unidentifiedCount} unidentified file(s) will NOT be imported. Expand 'Unidentified Files' above to review excluded filenames."));
        }

        OnPropertyChanged(nameof(HasStep1Diagnostics));
        NotifyStepStateChanged();
    }

    private void RebuildDisplayItems()
    {
        _displayItemByOriginal.Clear();
        if (_unionSchema is null)
        {
            return;
        }

        var protectedSet = _protectedColumnNames
            ?? ExternalHeaderMappingResolver.BuildProtectedColumnNameSet(_unionSchema.ProfileSnapshot, _unionSchema.ScannedFiles);
        var resolved = ExternalHeaderMappingResolver.ResolveDisplayItems(
            _unionSchema.UnionMeasurementHeaders,
            protectedSet,
            BuildExternalHeaderOptions());

        for (var i = 0; i < resolved.Count; i++)
        {
            var r = resolved[i];
            var tooltip = $"Original: {r.OriginalHeader}\nExternal: {r.ExternalHeader ?? "—"}\nFinal: {r.FinalHeader}";
            _displayItemByOriginal[r.OriginalHeader] = new FtTestItemDisplay(
                r.OriginalHeader,
                r.ExternalHeader,
                r.FinalHeader,
                r.Status,
                tooltip);
        }
    }

    private FtTestItemDisplay GetDisplayItem(string originalHeader) =>
        _displayItemByOriginal.TryGetValue(originalHeader, out var item)
            ? item
            : new FtTestItemDisplay(
                originalHeader,
                null,
                originalHeader,
                ExternalHeaderPreviewStatus.Unmapped,
                $"Original: {originalHeader}\nExternal: —\nFinal: {originalHeader}");

    private static bool MatchesDisplaySearch(FtTestItemDisplay item, string filter)
    {
        if (filter.Length == 0)
        {
            return true;
        }

        return item.OriginalHeader.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(item.ExternalHeader) && item.ExternalHeader.Contains(filter, StringComparison.OrdinalIgnoreCase))
            || item.FinalHeader.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildPreparedPlan()
    {
        if (_unionSchema is null || _testItemSelectionModel is null)
        {
            _preparedPlanResult = null;
            ExternalHeaderPreviewItems = Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());
            OnPropertyChanged(nameof(ExternalHeaderPreviewSummaryText));
            NotifyStepStateChanged();
            return;
        }

        _preparedPlanResult = _schemaService.PrepareImportPlan(_testItemSelectionModel, BuildExternalHeaderOptions());
        Step2Diagnostics.Clear();
        foreach (var diag in _preparedPlanResult.AllDiagnostics)
        {
            Step2Diagnostics.Add(diag);
        }

        ExternalHeaderPreviewItems = _preparedPlanResult.HeaderMappings
            ?? Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());

        OnPropertyChanged(nameof(HasStep2Diagnostics));
        OnPropertyChanged(nameof(ExternalHeaderPreviewSummaryText));
        NotifyStepStateChanged();
    }

    private void RefreshTestItemLists()
    {
        FilteredAvailableHeaders.Clear();
        FilteredSelectedHeaders.Clear();

        if (_testItemSelectionModel is null)
        {
            FilteredAvailableDisplayItems = Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());
            FilteredSelectedDisplayItems = Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());
            AvailableCount = 0;
            SelectedCount = 0;
            TotalUnionCount = 0;
            NotifyTestItemCommands();
            return;
        }

        var unselected = _testItemSelectionModel.GetUnselectedHeaders();
        var selected = _testItemSelectionModel.GetSelectedHeaders();

        TotalUnionCount = _testItemSelectionModel.AvailableCount;
        AvailableCount = unselected.Count;
        SelectedCount = selected.Count;

        var availFilter = AvailableSearchText?.Trim() ?? string.Empty;
        var availDisplay = new List<FtTestItemDisplay>(unselected.Count);
        foreach (var h in unselected)
        {
            var item = GetDisplayItem(h);
            if (MatchesDisplaySearch(item, availFilter))
            {
                FilteredAvailableHeaders.Add(h);
                availDisplay.Add(item);
            }
        }

        var selFilter = SelectedSearchText?.Trim() ?? string.Empty;
        var selDisplay = new List<FtTestItemDisplay>(selected.Count);
        foreach (var h in selected)
        {
            var item = GetDisplayItem(h);
            if (MatchesDisplaySearch(item, selFilter))
            {
                FilteredSelectedHeaders.Add(h);
                selDisplay.Add(item);
            }
        }

        FilteredAvailableDisplayItems = Array.AsReadOnly(availDisplay.ToArray());
        FilteredSelectedDisplayItems = Array.AsReadOnly(selDisplay.ToArray());
        NotifyTestItemCommands();
    }

    private void ValidateWorksheetName()
    {
        var trimmed = WorksheetName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            WorksheetNameError = "Worksheet name must not be empty.";
            return;
        }

        if (_existingWorksheetNames.Any(n => string.Equals(n, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            WorksheetNameError = $"A worksheet named '{trimmed}' already exists in this project.";
            return;
        }

        WorksheetNameError = null;
    }

    private string SuggestDefaultWorksheetName(string testStage)
    {
        var baseName = string.IsNullOrWhiteSpace(testStage) ? "FT_Import" : $"FT_{testStage.Trim()}";
        if (!_existingWorksheetNames.Any(n => string.Equals(n, baseName, StringComparison.OrdinalIgnoreCase)))
        {
            return baseName;
        }

        var suffix = 2;
        while (_existingWorksheetNames.Any(n => string.Equals(n, $"{baseName}_{suffix}", StringComparison.OrdinalIgnoreCase)))
        {
            suffix++;
        }

        return $"{baseName}_{suffix}";
    }

    private void ClearDiscoveryPresentation()
    {
        _fileSelectionModel = null;
        _currentPlanResult = null;
        _suppressStageCallback = true;
        try
        {
            AvailableStages.Clear();
            SelectedStage = null;
        }
        finally
        {
            _suppressStageCallback = false;
        }

        IdentifiedFileCount = 0;
        UnidentifiedFileCount = 0;
        LotGroups.Clear();
        Step1Diagnostics.Clear();
        OnPropertyChanged(nameof(DiscoverySummaryText));
        OnPropertyChanged(nameof(HasStep1Diagnostics));
        NotifyStepStateChanged();
    }

    private void InvalidateDownstreamFromStep1()
    {
        _currentPlanResult = null;
        InvalidateDownstreamFromStep2();
    }

    private void InvalidateDownstreamFromStep2()
    {
        _scanGeneration++;
        _unionSchema = null;
        _earlyExcludedLots = Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>());
        Step2ExcludedLots.Clear();
        Step2EligibleLotCount = 0;
        Step2ExcludedLotCount = 0;
        _protectedColumnNames = null;
        _displayItemByOriginal.Clear();
        _testItemSelectionModel = null;
        _preparedPlanResult = null;
        FilteredAvailableHeaders.Clear();
        FilteredSelectedHeaders.Clear();
        FilteredAvailableDisplayItems = Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());
        FilteredSelectedDisplayItems = Array.AsReadOnly(Array.Empty<FtTestItemDisplay>());
        SelectedAvailableHighlights.Clear();
        SelectedChosenHighlights.Clear();
        Step2Diagnostics.Clear();
        OnPropertyChanged(nameof(HasStep2Diagnostics));
        ResetStep3State("Ready to import.", seedEarlyExclusions: false);
        ExternalHeaderPreviewItems = Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>());
        OnPropertyChanged(nameof(ExternalHeaderPreviewSummaryText));
        AvailableCount = 0;
        SelectedCount = 0;
        TotalUnionCount = 0;
        NotifyTestItemCommands();
        NotifyStepStateChanged();
    }

    private void CancelBackgroundOperations()
    {
        CancelForcePatternDebounce();
        if (_backgroundCts is not null)
        {
            _backgroundCts.Cancel();
            _backgroundCts.Dispose();
            _backgroundCts = null;
        }
    }

    private void CancelExternalHeaderOperations()
    {
        if (_externalHeaderCts is not null)
        {
            _externalHeaderCts.Cancel();
            _externalHeaderCts.Dispose();
            _externalHeaderCts = null;
        }
    }

    private void NotifyTestItemCommands()
    {
        AddSelectedItemsCommand.NotifyCanExecuteChanged();
        RemoveSelectedItemsCommand.NotifyCanExecuteChanged();
        SelectAllItemsCommand.NotifyCanExecuteChanged();
        ClearAllItemsCommand.NotifyCanExecuteChanged();
    }

    private void NotifyStepStateChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
        BackCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        RescanSchemaCommand.NotifyCanExecuteChanged();
        StartImportCommand.NotifyCanExecuteChanged();
        CancelImportCommand.NotifyCanExecuteChanged();
        NotifyDiagnosticReportChanged();
    }

    private void NotifyDiagnosticReportChanged()
    {
        OnPropertyChanged(nameof(HasDiagnosticReport));
        ViewDiagnosticReportCommand.NotifyCanExecuteChanged();
    }

    private static bool? ToThreeState(FtSelectionState state) => state switch
    {
        FtSelectionState.Selected => true,
        FtSelectionState.PartiallySelected => null,
        _ => false
    };
}
