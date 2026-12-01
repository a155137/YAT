using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.app.ViewModels;

public sealed partial class VisualFilenameMappingViewModel : ObservableObject, IDisposable
{
    private static readonly string[] CompoundArchiveSuffixes = [".zip", ".gz"];
    private static readonly VisualFilenameRole[] OriginalRoles =
    [
        VisualFilenameRole.LotId,
        VisualFilenameRole.TestStage,
        VisualFilenameRole.FilePart
    ];
    private static readonly VisualFilenameRole[] RetestRoles =
    [
        VisualFilenameRole.LotId,
        VisualFilenameRole.TestStage,
        VisualFilenameRole.RetestRound,
        VisualFilenameRole.FilePart
    ];
    private static readonly FilenameStageMappingKind[] MappingKinds =
    [
        FilenameStageMappingKind.Prefix,
        FilenameStageMappingKind.Exact
    ];

    private readonly ImportProfileBuilderViewModel _owner;
    private readonly FilenameRuleCandidateGenerator _generator = new();
    private readonly FilenameBatchValidationService _batchValidator = new();
    private readonly Dictionary<VisualFilenameRole, VisualRoleSelection> _selections = new();
    private readonly Dictionary<VisualFilenameRole, VisualRoleSelection> _retestSelections = new();

    private CancellationTokenSource? _batchCts;
    private long _generationVersion;
    private long _batchRunVersion;
    private string _appliedSignature = string.Empty;
    private bool _isApplyingCandidate;
    private bool _suppressMappingReset;

    public VisualFilenameMappingViewModel(ImportProfileBuilderViewModel owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));

        AssignVisualSelectionCommand = new RelayCommand(AssignCurrentSelectionToRole, () => CanAssignVisualSelection);
        ClearVisualRoleCommand = new RelayCommand<VisualFilenameRole>(ClearRoleSelection);
        ClearAllVisualSelectionsCommand = new RelayCommand(ClearAllSelections, () => _selections.Count > 0);

        AssignRetestSelectionCommand = new RelayCommand(AssignCurrentRetestSelectionToRole, () => CanAssignRetestSelection);
        ClearRetestRoleCommand = new RelayCommand<VisualFilenameRole>(ClearRetestRoleSelection);
        ClearAllRetestSelectionsCommand = new RelayCommand(ClearAllRetestSelections, () => _retestSelections.Count > 0);

        ConfirmStageMappingCommand = new RelayCommand(ConfirmStageMapping, () => CanConfirmStageMapping);

        GenerateCandidatesCommand = new RelayCommand(GenerateCandidates, () => HasSampleStem);
        ApplySelectedCandidateCommand = new RelayCommand(ApplySelectedCandidate, () => CanApplySelectedCandidate);
        AddBatchLinesCommand = new RelayCommand(AddBatchLines, () => !string.IsNullOrWhiteSpace(BatchPasteText));
        RemoveBatchInputItemCommand = new RelayCommand<BatchValidationInputRow>(RemoveBatchInputItem);
        ClearBatchInputCommand = new RelayCommand(ClearBatchInput, () => BatchInputItems.Count > 0 || BatchResults.Count > 0);
        ValidateBatchCommand = new RelayCommand(StartBatchValidation, () => CanValidateBatch);
        CancelBatchValidationCommand = new RelayCommand(CancelBatchValidation, () => IsBatchValidating);

        RoleAssignments = new ObservableCollection<VisualRoleAssignmentDisplay>(
            OriginalRoles.Select(r => new VisualRoleAssignmentDisplay(r, null, false)));
        RetestRoleAssignments = new ObservableCollection<VisualRoleAssignmentDisplay>(
            RetestRoles.Select(r => new VisualRoleAssignmentDisplay(r, null, false)));

        SyncSampleFromOwner();
    }

    public IReadOnlyList<VisualFilenameRole> AvailableRoles => OriginalRoles;

    public IReadOnlyList<VisualFilenameRole> RetestAvailableRoles => RetestRoles;

    public IReadOnlyList<FilenameStageMappingKind> AvailableMappingKinds => MappingKinds;

    public ObservableCollection<VisualRoleAssignmentDisplay> RoleAssignments { get; }

    public ObservableCollection<VisualRoleAssignmentDisplay> RetestRoleAssignments { get; }

    public ObservableCollection<FilenameRuleCandidate> Candidates { get; } = [];

    public ObservableCollection<BatchValidationInputRow> BatchInputItems { get; } = [];

    public ObservableCollection<BatchValidationResultRow> BatchResults { get; } = [];

    public IRelayCommand AssignVisualSelectionCommand { get; }
    public IRelayCommand<VisualFilenameRole> ClearVisualRoleCommand { get; }
    public IRelayCommand ClearAllVisualSelectionsCommand { get; }

    public IRelayCommand AssignRetestSelectionCommand { get; }
    public IRelayCommand<VisualFilenameRole> ClearRetestRoleCommand { get; }
    public IRelayCommand ClearAllRetestSelectionsCommand { get; }

    public IRelayCommand ConfirmStageMappingCommand { get; }

    public IRelayCommand GenerateCandidatesCommand { get; }
    public IRelayCommand ApplySelectedCandidateCommand { get; }
    public IRelayCommand AddBatchLinesCommand { get; }
    public IRelayCommand<BatchValidationInputRow> RemoveBatchInputItemCommand { get; }
    public IRelayCommand ClearBatchInputCommand { get; }
    public IRelayCommand ValidateBatchCommand { get; }
    public IRelayCommand CancelBatchValidationCommand { get; }

    // ---- Original Sample ----

    [ObservableProperty]
    private string _sampleFileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSampleStem))]
    private string _sampleStem = string.Empty;

    [ObservableProperty]
    private string _sampleExtension = string.Empty;

    public bool HasSampleStem => !string.IsNullOrEmpty(SampleStem);

    [ObservableProperty]
    private VisualFilenameRole _selectedRole = VisualFilenameRole.LotId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAssignVisualSelection))]
    [NotifyPropertyChangedFor(nameof(CurrentTextSelectionPreview))]
    private int _selectionStart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAssignVisualSelection))]
    [NotifyPropertyChangedFor(nameof(CurrentTextSelectionPreview))]
    private int _selectionLength;

    public bool CanAssignVisualSelection => HasSampleStem && SelectionLength > 0 && SelectionStart >= 0 && SelectionStart + SelectionLength <= SampleStem.Length;

    public string CurrentTextSelectionPreview
    {
        get
        {
            if (!CanAssignVisualSelection)
            {
                return "Highlight characters in the filename stem above, then click Assign.";
            }

            var slice = SampleStem.Substring(SelectionStart, SelectionLength);
            return $"Selected [{SelectionStart}..{SelectionStart + SelectionLength}]: \"{slice}\"";
        }
    }

    // ---- Retest Sample (Optional) ----

    [ObservableProperty]
    private string _retestSampleFileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRetestSample))]
    [NotifyPropertyChangedFor(nameof(ShowStageMappingSection))]
    private string _retestSampleStem = string.Empty;

    [ObservableProperty]
    private string _retestSampleExtension = string.Empty;

    public bool HasRetestSample => !string.IsNullOrEmpty(RetestSampleStem);

    [ObservableProperty]
    private VisualFilenameRole _retestSelectedRole = VisualFilenameRole.LotId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAssignRetestSelection))]
    [NotifyPropertyChangedFor(nameof(CurrentRetestSelectionPreview))]
    private int _retestSelectionStart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAssignRetestSelection))]
    [NotifyPropertyChangedFor(nameof(CurrentRetestSelectionPreview))]
    private int _retestSelectionLength;

    public bool CanAssignRetestSelection => HasRetestSample && RetestSelectionLength > 0 && RetestSelectionStart >= 0 && RetestSelectionStart + RetestSelectionLength <= RetestSampleStem.Length;

    public string CurrentRetestSelectionPreview
    {
        get
        {
            if (!CanAssignRetestSelection)
            {
                return "Highlight characters in the Retest stem above, then click Assign.";
            }

            var slice = RetestSampleStem.Substring(RetestSelectionStart, RetestSelectionLength);
            return $"Selected [{RetestSelectionStart}..{RetestSelectionStart + RetestSelectionLength}]: \"{slice}\"";
        }
    }

    // ---- TestStage Mapping ----

    public bool ShowStageMappingSection =>
        HasRetestSample
        && _selections.TryGetValue(VisualFilenameRole.TestStage, out var orig)
        && _retestSelections.TryGetValue(VisualFilenameRole.TestStage, out var retest)
        && !string.Equals(orig.SelectedText, retest.SelectedText, StringComparison.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageMappingExamplesText))]
    [NotifyPropertyChangedFor(nameof(CanConfirmStageMapping))]
    private FilenameStageMappingKind _stageMappingKind = FilenameStageMappingKind.Prefix;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageMappingExamplesText))]
    [NotifyPropertyChangedFor(nameof(CanConfirmStageMapping))]
    private string _mappingRetestStage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageMappingExamplesText))]
    [NotifyPropertyChangedFor(nameof(CanConfirmStageMapping))]
    private string _mappingCanonicalStage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageMappingStatusText))]
    private bool _isStageMappingConfirmed;

    public bool CanConfirmStageMapping =>
        ShowStageMappingSection
        && !string.IsNullOrWhiteSpace(MappingRetestStage)
        && !string.IsNullOrWhiteSpace(MappingCanonicalStage)
        && !string.Equals(MappingRetestStage.Trim(), MappingCanonicalStage.Trim(), StringComparison.Ordinal);

    public string StageMappingStatusText => !ShowStageMappingSection
        ? string.Empty
        : (IsStageMappingConfirmed
            ? $"Confirmed: {StageMappingKind} '{MappingRetestStage.Trim()}' -> '{MappingCanonicalStage.Trim()}'"
            : "Suggested mapping requires confirmation before applying a V2 rule.");

    public string StageMappingExamplesText
    {
        get
        {
            if (!ShowStageMappingSection || string.IsNullOrWhiteSpace(MappingRetestStage) || string.IsNullOrWhiteSpace(MappingCanonicalStage))
            {
                return string.Empty;
            }

            var src = MappingRetestStage.Trim();
            var dst = MappingCanonicalStage.Trim();
            if (StageMappingKind == FilenameStageMappingKind.Prefix)
            {
                return $"Examples: {src}1 -> {dst}1, {src}2 -> {dst}2, {src}3 -> {dst}3";
            }

            return $"Example: {src} -> {dst}";
        }
    }

    // ---- Generation Options & Candidates ----

    [ObservableProperty]
    private string _preferredDelimitersText = "_.-";

    [ObservableProperty]
    private bool _allowOptionalPrefix = true;

    [ObservableProperty]
    private bool _allowOptionalRetestSegment = true;

    [ObservableProperty]
    private string _generationOriginalToken = string.Empty;

    [ObservableProperty]
    private string _generationRetestMarker = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySelectedCandidate))]
    [NotifyPropertyChangedFor(nameof(BatchRuleSourceText))]
    private FilenameRuleCandidate? _selectedCandidate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySelectedCandidate))]
    [NotifyPropertyChangedFor(nameof(HasCandidates))]
    [NotifyPropertyChangedFor(nameof(BatchRuleSourceText))]
    private bool _areCandidatesStale;

    public bool HasCandidates => Candidates.Count > 0 && !AreCandidatesStale;

    public bool CanApplySelectedCandidate =>
        SelectedCandidate is not null
        && !AreCandidatesStale
        && !SelectedCandidate.RequiresStageMappingConfirmation;

    [ObservableProperty]
    private string _generationStatusText = "Select filename characters for roles, then click Generate Candidate Rules.";

    [ObservableProperty]
    private string _generationDiagnosticsText = string.Empty;

    [ObservableProperty]
    private bool _hasGenerationDiagnostics;

    [ObservableProperty]
    private bool _hasPendingVisualChanges;

    [ObservableProperty]
    private string _pendingVisualChangesWarning = string.Empty;

    [ObservableProperty]
    private string _batchPasteText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanValidateBatch))]
    private bool _isBatchValidating;

    [ObservableProperty]
    private string _batchSummaryText = "Paste or select filenames, then click Validate Filenames.";

    public bool CanValidateBatch => !IsBatchValidating && BatchInputItems.Count > 0;

    public string BatchRuleSourceText => SelectedCandidate is not null && !AreCandidatesStale
        ? $"Using Selected Candidate: {SelectedCandidate.Title} ({SelectedCandidate.Kind}, v{SelectedCandidate.RequiredSchemaVersion})"
        : $"Using Applied Profile Rule ({_owner.FilenameMode}, v{_owner.SchemaVersion})";

    public void SyncSampleFromOwner()
    {
        var origPath = _owner.OriginalSampleFilePath;
        var origName = string.IsNullOrWhiteSpace(origPath) ? string.Empty : Path.GetFileName(origPath.Trim());
        var (origStem, origExt) = SplitStemAndExtension(origName, _owner.AcceptedExtensions);

        var retestPath = _owner.RetestSampleFilePath;
        var retestName = string.IsNullOrWhiteSpace(retestPath) ? string.Empty : Path.GetFileName(retestPath.Trim());
        var (retestStem, retestExt) = SplitStemAndExtension(retestName, _owner.AcceptedExtensions);

        var origChanged = !string.Equals(SampleFileName, origName, StringComparison.Ordinal)
            || !string.Equals(SampleStem, origStem, StringComparison.Ordinal)
            || !string.Equals(SampleExtension, origExt, StringComparison.Ordinal);

        var retestChanged = !string.Equals(RetestSampleFileName, retestName, StringComparison.Ordinal)
            || !string.Equals(RetestSampleStem, retestStem, StringComparison.Ordinal)
            || !string.Equals(RetestSampleExtension, retestExt, StringComparison.Ordinal);

        if (!origChanged && !retestChanged)
        {
            return;
        }

        if (origChanged)
        {
            SampleFileName = origName;
            SampleStem = origStem;
            SampleExtension = origExt;
            SelectionStart = 0;
            SelectionLength = 0;
            _selections.Clear();
            RefreshRoleAssignmentDisplays();
        }

        if (retestChanged)
        {
            RetestSampleFileName = retestName;
            RetestSampleStem = retestStem;
            RetestSampleExtension = retestExt;
            RetestSelectionStart = 0;
            RetestSelectionLength = 0;
            _retestSelections.Clear();
            RefreshRetestRoleAssignmentDisplays();
        }

        _appliedSignature = string.Empty;
        SyncStageMappingFromSelections();
        InvalidateCandidates("Sample file(s) changed. Re-select roles if needed and generate candidates.");
        UpdatePendingState();
        GenerateCandidatesCommand.NotifyCanExecuteChanged();
        AssignVisualSelectionCommand.NotifyCanExecuteChanged();
        ClearAllVisualSelectionsCommand.NotifyCanExecuteChanged();
        AssignRetestSelectionCommand.NotifyCanExecuteChanged();
        ClearAllRetestSelectionsCommand.NotifyCanExecuteChanged();
    }

    public void NotifyAppliedRuleChanged()
    {
        OnPropertyChanged(nameof(BatchRuleSourceText));
        if (!_isApplyingCandidate)
        {
            InvalidateCandidates("Manual filename rules changed. Click Generate Candidate Rules to refresh candidates.");
        }

        InvalidateBatchResults();
    }

    public void UpdateTextSelection(int start, int end)
    {
        if (!HasSampleStem)
        {
            SelectionStart = 0;
            SelectionLength = 0;
            AssignVisualSelectionCommand.NotifyCanExecuteChanged();
            return;
        }

        var normalizedStart = Math.Clamp(Math.Min(start, end), 0, SampleStem.Length);
        var normalizedEnd = Math.Clamp(Math.Max(start, end), 0, SampleStem.Length);
        SelectionStart = normalizedStart;
        SelectionLength = normalizedEnd - normalizedStart;
        AssignVisualSelectionCommand.NotifyCanExecuteChanged();
    }

    public void UpdateRetestTextSelection(int start, int end)
    {
        if (!HasRetestSample)
        {
            RetestSelectionStart = 0;
            RetestSelectionLength = 0;
            AssignRetestSelectionCommand.NotifyCanExecuteChanged();
            return;
        }

        var normalizedStart = Math.Clamp(Math.Min(start, end), 0, RetestSampleStem.Length);
        var normalizedEnd = Math.Clamp(Math.Max(start, end), 0, RetestSampleStem.Length);
        RetestSelectionStart = normalizedStart;
        RetestSelectionLength = normalizedEnd - normalizedStart;
        AssignRetestSelectionCommand.NotifyCanExecuteChanged();
    }

    private void AssignCurrentSelectionToRole()
    {
        if (!CanAssignVisualSelection)
        {
            return;
        }

        var text = SampleStem.Substring(SelectionStart, SelectionLength);
        _selections[SelectedRole] = new VisualRoleSelection(SelectedRole, SelectionStart, SelectionLength, text);
        RefreshRoleAssignmentDisplays();
        if (SelectedRole == VisualFilenameRole.TestStage)
        {
            SyncStageMappingFromSelections();
        }

        InvalidateCandidates("Visual role assignments changed. Click Generate Candidate Rules to update candidates.");
        UpdatePendingState();
        ClearAllVisualSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void ClearRoleSelection(VisualFilenameRole role)
    {
        if (!_selections.Remove(role))
        {
            return;
        }

        RefreshRoleAssignmentDisplays();
        if (role == VisualFilenameRole.TestStage)
        {
            SyncStageMappingFromSelections();
        }

        InvalidateCandidates("Visual role assignments changed. Click Generate Candidate Rules to update candidates.");
        UpdatePendingState();
        ClearAllVisualSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void ClearAllSelections()
    {
        if (_selections.Count == 0)
        {
            return;
        }

        _selections.Clear();
        RefreshRoleAssignmentDisplays();
        SyncStageMappingFromSelections();
        InvalidateCandidates("Visual selections cleared.");
        UpdatePendingState();
        ClearAllVisualSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void AssignCurrentRetestSelectionToRole()
    {
        if (!CanAssignRetestSelection)
        {
            return;
        }

        var text = RetestSampleStem.Substring(RetestSelectionStart, RetestSelectionLength);
        _retestSelections[RetestSelectedRole] = new VisualRoleSelection(RetestSelectedRole, RetestSelectionStart, RetestSelectionLength, text);
        RefreshRetestRoleAssignmentDisplays();
        if (RetestSelectedRole == VisualFilenameRole.TestStage)
        {
            SyncStageMappingFromSelections();
        }

        InvalidateCandidates("Retest role assignments changed. Click Generate Candidate Rules to update candidates.");
        UpdatePendingState();
        ClearAllRetestSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void ClearRetestRoleSelection(VisualFilenameRole role)
    {
        if (!_retestSelections.Remove(role))
        {
            return;
        }

        RefreshRetestRoleAssignmentDisplays();
        if (role == VisualFilenameRole.TestStage)
        {
            SyncStageMappingFromSelections();
        }

        InvalidateCandidates("Retest role assignments changed. Click Generate Candidate Rules to update candidates.");
        UpdatePendingState();
        ClearAllRetestSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void ClearAllRetestSelections()
    {
        if (_retestSelections.Count == 0)
        {
            return;
        }

        _retestSelections.Clear();
        RefreshRetestRoleAssignmentDisplays();
        SyncStageMappingFromSelections();
        InvalidateCandidates("Retest visual selections cleared.");
        UpdatePendingState();
        ClearAllRetestSelectionsCommand.NotifyCanExecuteChanged();
    }

    private void ConfirmStageMapping()
    {
        if (!CanConfirmStageMapping)
        {
            return;
        }

        IsStageMappingConfirmed = true;
        OnPropertyChanged(nameof(StageMappingStatusText));
        if (Candidates.Count > 0 || AreCandidatesStale)
        {
            GenerateCandidates();
        }
        else
        {
            UpdatePendingState();
        }
    }

    private void GenerateCandidates()
    {
        if (!HasSampleStem)
        {
            GenerationStatusText = "Load a sample file in Step 1 first.";
            return;
        }

        _generationVersion++;
        Candidates.Clear();
        SelectedCandidate = null;
        AreCandidatesStale = false;
        HasGenerationDiagnostics = false;
        GenerationDiagnosticsText = string.Empty;

        var existingRules = _owner.BuildProfile().FilenameRules;
        var orderedSelections = OriginalRoles
            .Where(r => _selections.ContainsKey(r))
            .Select(r => _selections[r])
            .ToArray();

        if (orderedSelections.Length == 0)
        {
            GenerationStatusText = "Select at least one role in the Original filename stem before generating candidates.";
            ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
            return;
        }

        AnnotatedSampleFilename? retestSample = null;
        if (HasRetestSample)
        {
            var orderedRetest = RetestRoles
                .Where(r => _retestSelections.ContainsKey(r))
                .Select(r => _retestSelections[r])
                .ToArray();

            var hasRetestLot = orderedRetest.Any(s => s.Role == VisualFilenameRole.LotId);
            var hasRetestStage = orderedRetest.Any(s => s.Role == VisualFilenameRole.TestStage);
            if (!hasRetestLot || !hasRetestStage)
            {
                GenerationStatusText = "Retest sample is loaded: select both LotId and TestStage in the Retest stem before generating candidates.";
                GenerationDiagnosticsText = "Dual-sample generation will not fall back to Original-only rules while Retest selections are incomplete.";
                HasGenerationDiagnostics = true;
                OnPropertyChanged(nameof(HasCandidates));
                ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
                UpdatePendingState();
                return;
            }

            retestSample = new AnnotatedSampleFilename(RetestSampleFileName, orderedRetest, FtTestRole.Retest);
        }

        IReadOnlyList<FilenameStageMapping>? confirmedMappings = null;
        if (ShowStageMappingSection && IsStageMappingConfirmed && CanConfirmStageMapping)
        {
            confirmedMappings =
            [
                new FilenameStageMapping
                {
                    Kind = StageMappingKind,
                    RetestStage = MappingRetestStage.Trim(),
                    CanonicalStage = MappingCanonicalStage.Trim()
                }
            ];
        }

        var additionalSamples = BatchInputItems
            .Where(r => !string.Equals(r.FileName, SampleFileName, StringComparison.OrdinalIgnoreCase)
                && (!HasRetestSample || !string.Equals(r.FileName, RetestSampleFileName, StringComparison.OrdinalIgnoreCase)))
            .Select(r =>
            {
                var item = r.ToValidationItem();
                return new AnnotatedSampleFilename(item.FileName, [], item.ExpectedRetestRole);
            })
            .ToArray();

        var preferredDelims = string.IsNullOrWhiteSpace(PreferredDelimitersText)
            ? null
            : PreferredDelimitersText.Distinct().ToArray();

        var request = new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = SampleFileName,
            Selections = orderedSelections,
            ExistingRules = existingRules,
            AdditionalSamples = additionalSamples.Length > 0 ? additionalSamples : null,
            PreferredDelimiters = preferredDelims,
            AllowOptionalPrefix = AllowOptionalPrefix,
            AllowOptionalRetestSegment = AllowOptionalRetestSegment,
            OriginalToken = string.IsNullOrWhiteSpace(GenerationOriginalToken) ? null : GenerationOriginalToken.Trim(),
            RetestMarker = string.IsNullOrWhiteSpace(GenerationRetestMarker) ? null : GenerationRetestMarker.Trim(),
            RetestSample = retestSample,
            ConfirmedStageMappings = confirmedMappings,
            MaxCandidates = 5
        };

        var result = _generator.Generate(request);
        if (!result.IsSuccess || result.Candidates.Count == 0)
        {
            GenerationStatusText = result.ErrorMessage ?? "Could not generate valid candidates. Existing applied rule is unchanged.";
            if (result.Diagnostics.Count > 0)
            {
                GenerationDiagnosticsText = string.Join(Environment.NewLine, result.Diagnostics);
                HasGenerationDiagnostics = true;
            }

            OnPropertyChanged(nameof(HasCandidates));
            ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
            UpdatePendingState();
            return;
        }

        foreach (var candidate in result.Candidates)
        {
            Candidates.Add(candidate);
        }

        SelectedCandidate = Candidates[0];
        GenerationStatusText = SelectedCandidate.RequiresStageMappingConfirmation
            ? $"Generated {Candidates.Count} candidate(s). Confirm the suggested TestStage mapping before applying."
            : $"Generated {Candidates.Count} candidate rule(s). Review and click Apply Rule to activate.";
        if (result.Diagnostics.Count > 0)
        {
            GenerationDiagnosticsText = string.Join(Environment.NewLine, result.Diagnostics);
            HasGenerationDiagnostics = true;
        }

        OnPropertyChanged(nameof(HasCandidates));
        ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
        UpdatePendingState();
        InvalidateBatchResults();
    }

    private void ApplySelectedCandidate()
    {
        if (!CanApplySelectedCandidate || SelectedCandidate is null)
        {
            return;
        }

        var ruleSet = SelectedCandidate.RuleSet;
        _isApplyingCandidate = true;
        try
        {
            _owner.ApplyGeneratedFilenameRuleSet(ruleSet, SelectedCandidate.RequiredSchemaVersion);
        }
        finally
        {
            _isApplyingCandidate = false;
        }

        _appliedSignature = ComputeCurrentVisualSignature();
        HasPendingVisualChanges = false;
        PendingVisualChangesWarning = string.Empty;
        GenerationStatusText = $"Applied '{SelectedCandidate.Title}' ({ruleSet.Mode}, v{_owner.SchemaVersion}) to profile draft.";
        OnPropertyChanged(nameof(BatchRuleSourceText));
        InvalidateBatchResults();
    }

    public void AddBatchFileNames(IEnumerable<string> rawNames)
    {
        var added = 0;
        foreach (var raw in rawNames)
        {
            var trimmed = raw?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            var fileName = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(fileName))
            {
                continue;
            }

            BatchInputItems.Add(new BatchValidationInputRow(fileName));
            added++;
        }

        if (added > 0)
        {
            BatchSummaryText = $"Added {added} filename(s). Total: {BatchInputItems.Count}.";
            InvalidateBatchResults();
            ValidateBatchCommand.NotifyCanExecuteChanged();
            ClearBatchInputCommand.NotifyCanExecuteChanged();
        }
    }

    private void AddBatchLines()
    {
        if (string.IsNullOrWhiteSpace(BatchPasteText))
        {
            return;
        }

        var lines = BatchPasteText.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);
        AddBatchFileNames(lines);
        BatchPasteText = string.Empty;
    }

    private void RemoveBatchInputItem(BatchValidationInputRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (BatchInputItems.Remove(row))
        {
            InvalidateBatchResults();
            ValidateBatchCommand.NotifyCanExecuteChanged();
            ClearBatchInputCommand.NotifyCanExecuteChanged();
        }
    }

    private void ClearBatchInput()
    {
        CancelBatchValidation();
        BatchInputItems.Clear();
        BatchResults.Clear();
        BatchSummaryText = "Batch list cleared.";
        ValidateBatchCommand.NotifyCanExecuteChanged();
        ClearBatchInputCommand.NotifyCanExecuteChanged();
    }

    private async void StartBatchValidation()
    {
        if (BatchInputItems.Count == 0)
        {
            return;
        }

        CancelBatchValidation();
        var cts = new CancellationTokenSource();
        _batchCts = cts;
        var runVersion = ++_batchRunVersion;

        var profile = _owner.BuildProfile();
        if (SelectedCandidate is not null && !AreCandidatesStale)
        {
            profile = profile with
            {
                SchemaVersion = Math.Max(profile.SchemaVersion, SelectedCandidate.RequiredSchemaVersion),
                FilenameRules = SelectedCandidate.RuleSet
            };
        }

        var sourceLabel = BatchRuleSourceText;
        var items = BatchInputItems.Select(r => r.ToValidationItem()).ToList();

        IsBatchValidating = true;
        BatchSummaryText = $"Validating {items.Count} filename(s)...";
        ValidateBatchCommand.NotifyCanExecuteChanged();
        CancelBatchValidationCommand.NotifyCanExecuteChanged();

        try
        {
            var result = await Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
                var res = _batchValidator.Validate(profile, items);
                cts.Token.ThrowIfCancellationRequested();
                return res;
            }, cts.Token);

            if (cts.IsCancellationRequested || runVersion != _batchRunVersion)
            {
                return;
            }

            BatchResults.Clear();
            foreach (var entry in result.Entries)
            {
                BatchResults.Add(BatchValidationResultRow.FromEntry(entry));
            }

            var notProvided = result.TotalCount - result.ExpectedCheckedCount;
            BatchSummaryText =
                $"{sourceLabel} | Total: {result.TotalCount} | Extracted: {result.ExtractedCount}, Failed: {result.FailedCount} | " +
                $"Expected Matched: {result.ExpectedMatchedCount}, Mismatched: {result.ExpectedMismatchedCount}, Not Provided: {notProvided}";
        }
        catch (OperationCanceledException)
        {
            if (runVersion == _batchRunVersion)
            {
                BatchSummaryText = "Batch validation cancelled.";
            }
        }
        finally
        {
            if (ReferenceEquals(_batchCts, cts))
            {
                _batchCts = null;
            }

            cts.Dispose();
            if (runVersion == _batchRunVersion)
            {
                IsBatchValidating = false;
                ValidateBatchCommand.NotifyCanExecuteChanged();
                CancelBatchValidationCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private void CancelBatchValidation()
    {
        _batchRunVersion++;
        _batchCts?.Cancel();
        if (IsBatchValidating)
        {
            IsBatchValidating = false;
            ValidateBatchCommand.NotifyCanExecuteChanged();
            CancelBatchValidationCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnPreferredDelimitersTextChanged(string value) => InvalidateCandidates("Generation options changed.");
    partial void OnAllowOptionalPrefixChanged(bool value) => InvalidateCandidates("Generation options changed.");
    partial void OnAllowOptionalRetestSegmentChanged(bool value) => InvalidateCandidates("Generation options changed.");
    partial void OnGenerationOriginalTokenChanged(string value) => InvalidateCandidates("Generation options changed.");
    partial void OnGenerationRetestMarkerChanged(string value) => InvalidateCandidates("Generation options changed.");
    partial void OnBatchPasteTextChanged(string value) => AddBatchLinesCommand.NotifyCanExecuteChanged();

    partial void OnStageMappingKindChanged(FilenameStageMappingKind value) => OnMappingInputEdited();
    partial void OnMappingRetestStageChanged(string value) => OnMappingInputEdited();
    partial void OnMappingCanonicalStageChanged(string value) => OnMappingInputEdited();

    private void OnMappingInputEdited()
    {
        if (_suppressMappingReset)
        {
            return;
        }

        IsStageMappingConfirmed = false;
        ConfirmStageMappingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StageMappingStatusText));
        InvalidateCandidates("TestStage mapping changed. Confirm mapping and regenerate candidates.");
        UpdatePendingState();
    }

    partial void OnSelectedCandidateChanged(FilenameRuleCandidate? value)
    {
        ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
        InvalidateBatchResults();
    }

    private void SyncStageMappingFromSelections()
    {
        OnPropertyChanged(nameof(ShowStageMappingSection));
        _suppressMappingReset = true;
        try
        {
            IsStageMappingConfirmed = false;
            if (ShowStageMappingSection)
            {
                var origStage = _selections[VisualFilenameRole.TestStage].SelectedText;
                var retestStage = _retestSelections[VisualFilenameRole.TestStage].SelectedText;
                var suggested = FilenameRuleCandidateGenerator.SuggestStageMapping(origStage, retestStage);
                if (suggested is not null)
                {
                    StageMappingKind = suggested.Kind;
                    MappingRetestStage = suggested.RetestStage;
                    MappingCanonicalStage = suggested.CanonicalStage;
                }
                else
                {
                    StageMappingKind = FilenameStageMappingKind.Exact;
                    MappingRetestStage = retestStage;
                    MappingCanonicalStage = origStage;
                }
            }
            else
            {
                MappingRetestStage = string.Empty;
                MappingCanonicalStage = string.Empty;
            }
        }
        finally
        {
            _suppressMappingReset = false;
        }

        ConfirmStageMappingCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StageMappingStatusText));
        OnPropertyChanged(nameof(StageMappingExamplesText));
    }

    private void InvalidateCandidates(string reason)
    {
        _generationVersion++;
        if (Candidates.Count > 0 || SelectedCandidate is not null)
        {
            Candidates.Clear();
            SelectedCandidate = null;
            AreCandidatesStale = true;
            GenerationStatusText = reason;
        }
        else
        {
            AreCandidatesStale = false;
        }

        OnPropertyChanged(nameof(HasCandidates));
        ApplySelectedCandidateCommand.NotifyCanExecuteChanged();
        InvalidateBatchResults();
    }

    private void InvalidateBatchResults()
    {
        CancelBatchValidation();
        if (BatchResults.Count > 0)
        {
            BatchResults.Clear();
            if (BatchInputItems.Count > 0)
            {
                BatchSummaryText = "Rules or filenames changed. Click Validate Filenames to refresh results.";
            }
        }
    }

    private void UpdatePendingState()
    {
        var sig = ComputeCurrentVisualSignature();
        var hasSelections = _selections.Count > 0 || _retestSelections.Count > 0;
        var pending = hasSelections && !string.Equals(sig, _appliedSignature, StringComparison.Ordinal);
        HasPendingVisualChanges = pending;
        PendingVisualChangesWarning = pending
            ? "Unapplied visual selections/candidates exist. Click 'Apply Rule' to apply them; leaving or saving now keeps the currently applied rule."
            : string.Empty;
    }

    private string ComputeCurrentVisualSignature()
    {
        if (_selections.Count == 0 && _retestSelections.Count == 0)
        {
            return string.Empty;
        }

        var origPart = string.Join("|", OriginalRoles
            .Where(r => _selections.ContainsKey(r))
            .Select(r =>
            {
                var s = _selections[r];
                return $"O:{s.Role}:{s.StartIndex}:{s.Length}:{s.SelectedText}";
            }));

        var retestPart = string.Join("|", RetestRoles
            .Where(r => _retestSelections.ContainsKey(r))
            .Select(r =>
            {
                var s = _retestSelections[r];
                return $"R:{s.Role}:{s.StartIndex}:{s.Length}:{s.SelectedText}";
            }));

        var mapPart = ShowStageMappingSection
            ? $"M:{IsStageMappingConfirmed}:{StageMappingKind}:{MappingRetestStage}:{MappingCanonicalStage}"
            : string.Empty;

        return $"{origPart}||{retestPart}||{mapPart}";
    }

    private void RefreshRoleAssignmentDisplays()
    {
        for (var i = 0; i < OriginalRoles.Length; i++)
        {
            var role = OriginalRoles[i];
            _selections.TryGetValue(role, out var sel);
            RoleAssignments[i] = new VisualRoleAssignmentDisplay(role, sel, sel is not null);
        }
    }

    private void RefreshRetestRoleAssignmentDisplays()
    {
        for (var i = 0; i < RetestRoles.Length; i++)
        {
            var role = RetestRoles[i];
            _retestSelections.TryGetValue(role, out var sel);
            RetestRoleAssignments[i] = new VisualRoleAssignmentDisplay(role, sel, sel is not null);
        }
    }

    internal static (string Stem, string Extension) SplitStemAndExtension(string fileName, IReadOnlyList<string> acceptedExtensions)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return (string.Empty, string.Empty);
        }

        foreach (var ext in acceptedExtensions.OrderByDescending(e => e.Length))
        {
            if (!string.IsNullOrEmpty(ext) && fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return (fileName[..^ext.Length], fileName[^ext.Length..]);
            }
        }

        var outerExt = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(outerExt)
            && CompoundArchiveSuffixes.Any(s => string.Equals(s, outerExt, StringComparison.OrdinalIgnoreCase)))
        {
            var innerStem = fileName[..^outerExt.Length];
            var innerExt = Path.GetExtension(innerStem);
            if (!string.IsNullOrEmpty(innerExt) && innerExt.Length is >= 2 and <= 10 && !innerExt.Skip(1).All(char.IsDigit))
            {
                var compoundExt = innerExt + outerExt;
                return (fileName[..^compoundExt.Length], compoundExt);
            }
        }

        return string.IsNullOrEmpty(outerExt)
            ? (fileName, string.Empty)
            : (fileName[..^outerExt.Length], outerExt);
    }

    public void Dispose()
    {
        CancelBatchValidation();
    }
}

public sealed record VisualRoleAssignmentDisplay(
    VisualFilenameRole Role,
    VisualRoleSelection? Selection,
    bool IsAssigned)
{
    public string RoleLabel => Role.ToString();

    public string ValueDisplay => Selection is null
        ? "<not assigned>"
        : $"\"{Selection.SelectedText}\" [{Selection.StartIndex}..{Selection.StartIndex + Selection.Length}]";
}

public sealed partial class BatchValidationInputRow : ObservableObject
{
    public BatchValidationInputRow(string fileName)
    {
        FileName = fileName;
    }

    public string FileName { get; }

    [ObservableProperty]
    private string _expectedLotId = string.Empty;

    [ObservableProperty]
    private string _expectedTestStage = string.Empty;

    [ObservableProperty]
    private string _expectedRetestRole = string.Empty;

    [ObservableProperty]
    private string _expectedRetestRound = string.Empty;

    [ObservableProperty]
    private string _expectedFilePart = string.Empty;

    public BatchFilenameValidationItem ToValidationItem()
    {
        FtTestRole? role = null;
        if (Enum.TryParse<FtTestRole>(ExpectedRetestRole.Trim(), ignoreCase: true, out var parsedRole))
        {
            role = parsedRole;
        }

        int? round = int.TryParse(ExpectedRetestRound.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
            ? r
            : null;
        int? part = int.TryParse(ExpectedFilePart.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)
            ? p
            : null;

        return new BatchFilenameValidationItem(
            FileName,
            string.IsNullOrWhiteSpace(ExpectedLotId) ? null : ExpectedLotId.Trim(),
            string.IsNullOrWhiteSpace(ExpectedTestStage) ? null : ExpectedTestStage.Trim(),
            role,
            round,
            part);
    }
}

public sealed record BatchValidationResultRow(
    string FileName,
    bool ExtractionSucceeded,
    string ExtractionStatusText,
    string LotIdText,
    string TestStageText,
    string RetestRoleText,
    string RetestRoundText,
    string FilePartText,
    bool HasExpectedValues,
    bool? ExpectedValuesMatched,
    string ExpectedStatusText,
    string DetailsText)
{
    public static BatchValidationResultRow FromEntry(BatchFilenameValidationEntry entry)
    {
        var extractionStatus = entry.ExtractionSucceeded ? "Extracted" : $"Failed ({entry.ErrorCode})";
        var expectedStatus = !entry.HasExpectedValues
            ? "Not Provided"
            : (entry.ExpectedValuesMatched == true ? "Matched" : "Mismatched");

        var details = !entry.ExtractionSucceeded
            ? (entry.Diagnostic ?? "Filename did not match rule.")
            : (entry.Mismatches.Count > 0 ? string.Join("; ", entry.Mismatches) : string.Empty);

        return new BatchValidationResultRow(
            entry.FileName,
            entry.ExtractionSucceeded,
            extractionStatus,
            entry.LotId ?? "-",
            entry.TestStage ?? "-",
            entry.RetestRole?.ToString() ?? "-",
            entry.RetestRound?.ToString(CultureInfo.InvariantCulture) ?? "-",
            entry.FilePart?.ToString(CultureInfo.InvariantCulture) ?? "-",
            entry.HasExpectedValues,
            entry.ExpectedValuesMatched,
            expectedStatus,
            details);
    }
}
