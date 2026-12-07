using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.app.ViewModels;

public sealed partial class ManualFilenameRuleDraft : ObservableObject
{
    [ObservableProperty]
    public partial string Id { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ManualFilenameRuleRole Role { get; set; } = ManualFilenameRuleRole.Original;

    [ObservableProperty]
    public partial string Pattern { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    [ObservableProperty]
    public partial ManualRetestSemantics RetestSemantics { get; set; } = ManualRetestSemantics.None;

    [ObservableProperty]
    public partial string FixedTestStage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IgnoreCase { get; set; }

    public string StageSourceSummary => string.IsNullOrWhiteSpace(FixedTestStage)
        ? "Captured (?<test_stage>)"
        : $"Fixed: {FixedTestStage}";

    public static ManualFilenameRuleDraft FromModel(ManualFilenameRule rule) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        Role = rule.Role,
        Pattern = rule.Pattern,
        IsEnabled = rule.IsEnabled,
        RetestSemantics = rule.RetestSemantics,
        FixedTestStage = rule.FixedTestStage ?? string.Empty,
        IgnoreCase = rule.IgnoreCase
    };

    public ManualFilenameRule ToModel() => new()
    {
        Id = Id.Trim(),
        Name = Name.Trim(),
        Role = Role,
        Pattern = Pattern,
        IsEnabled = IsEnabled,
        RetestSemantics = RetestSemantics,
        FixedTestStage = string.IsNullOrWhiteSpace(FixedTestStage) ? null : FixedTestStage,
        IgnoreCase = IgnoreCase
    };
}

public sealed partial class ManualStageMappingDraft : ObservableObject
{
    [ObservableProperty]
    public partial FilenameStageMappingKind Kind { get; set; } = FilenameStageMappingKind.Exact;

    [ObservableProperty]
    public partial string RetestStage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CanonicalStage { get; set; } = string.Empty;

    public static ManualStageMappingDraft FromModel(FilenameStageMapping mapping) => new()
    {
        Kind = mapping.Kind,
        RetestStage = mapping.RetestStage,
        CanonicalStage = mapping.CanonicalStage
    };

    public FilenameStageMapping ToModel() => new()
    {
        Kind = Kind,
        RetestStage = RetestStage.Trim(),
        CanonicalStage = CanonicalStage.Trim()
    };
}

public sealed record ManualAiPackagePreview(
    bool IsValidPackage,
    ManualAiRulePackage? Package,
    IReadOnlyList<string> PackageErrors,
    IReadOnlyList<string> RuleDescriptions,
    IReadOnlyList<string> StageMappingDescriptions,
    BatchFilenameValidationResult? ExampleValidation,
    bool HasExamples,
    bool HasExpectedAssertions,
    string VerificationStatusText,
    bool CanApply);

public sealed record ManualBatchValidationRow(
    string FileName,
    BatchFilenameOutcome Outcome,
    string OutcomeBadge,
    string LotId,
    string TestStage,
    string Role,
    string RetestRound,
    string FilePart,
    string MatchedRuleText,
    string ExpectedStatusText,
    string DiagnosticText);

// ViewModel for Advanced Manual Filename Mode (FT-E03E).
// Keeps AI prompt/package parsing, manual rule CRUD, and semantic batch validation off the UI thread
// where needed, never mutating the active profile draft on invalid AI input or canceled previews.
public sealed partial class ManualFilenameModeViewModel : ObservableObject, IDisposable
{
    private readonly ImportProfileBuilderViewModel _owner;
    private readonly ManualAiPromptBuilder _promptBuilder = new();
    private readonly ManualAiRulePackageParser _packageParser = new();
    private readonly ManualAiCorrectionReportBuilder _reportBuilder = new();
    private readonly FilenameBatchValidationService _batchValidator = new();

    private CancellationTokenSource? _batchCts;
    private CancellationTokenSource? _previewCts;
    private long _batchRunVersion;
    private long _previewVersion;
    private bool _isDisposed;
    private int _nextRuleOrdinal = 1;

    public ManualFilenameModeViewModel(ImportProfileBuilderViewModel owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));

        AddOriginalRuleCommand = new RelayCommand(() => AddRule(ManualFilenameRuleRole.Original));
        AddRetestRuleCommand = new RelayCommand(() => AddRule(ManualFilenameRuleRole.Retest));
        RemoveRuleCommand = new RelayCommand<ManualFilenameRuleDraft>(RemoveRule);
        AddStageMappingCommand = new RelayCommand(AddStageMapping);
        RemoveStageMappingCommand = new RelayCommand<ManualStageMappingDraft>(RemoveStageMapping);

        ConfirmApplyAiPackageCommand = new RelayCommand(ConfirmApplyPendingPackage, () => CanApplyPendingPackage);
        CancelAiPackagePreviewCommand = new RelayCommand(CancelPendingPackage, () => HasPendingPreview);

        AddBatchLinesCommand = new RelayCommand(AddBatchLines, () => !string.IsNullOrWhiteSpace(BatchPasteText));
        RemoveBatchInputItemCommand = new RelayCommand<BatchValidationInputRow>(RemoveBatchInputItem);
        ClearBatchInputCommand = new RelayCommand(ClearBatchInput, () => BatchInputItems.Count > 0 || BatchResults.Count > 0);
        ValidateBatchCommand = new RelayCommand(StartBatchValidation, () => CanValidateBatch);
        CancelBatchValidationCommand = new RelayCommand(CancelBatchValidation, () => IsBatchValidating);
    }

    public ObservableCollection<ManualFilenameRuleDraft> Rules { get; } = [];

    public ObservableCollection<ManualStageMappingDraft> StageMappings { get; } = [];

    public ObservableCollection<BatchValidationInputRow> BatchInputItems { get; } = [];

    public ObservableCollection<ManualBatchValidationRow> BatchResults { get; } = [];

    public IReadOnlyList<ManualFilenameRuleRole> AvailableRoles { get; } = Enum.GetValues<ManualFilenameRuleRole>();

    public IReadOnlyList<ManualRetestSemantics> AvailableRetestSemantics { get; } = Enum.GetValues<ManualRetestSemantics>();

    public IReadOnlyList<FilenameStageMappingKind> AvailableMappingKinds { get; } = Enum.GetValues<FilenameStageMappingKind>();

    public IRelayCommand AddOriginalRuleCommand { get; }
    public IRelayCommand AddRetestRuleCommand { get; }
    public IRelayCommand<ManualFilenameRuleDraft> RemoveRuleCommand { get; }
    public IRelayCommand AddStageMappingCommand { get; }
    public IRelayCommand<ManualStageMappingDraft> RemoveStageMappingCommand { get; }
    public IRelayCommand ConfirmApplyAiPackageCommand { get; }
    public IRelayCommand CancelAiPackagePreviewCommand { get; }
    public IRelayCommand AddBatchLinesCommand { get; }
    public IRelayCommand<BatchValidationInputRow> RemoveBatchInputItemCommand { get; }
    public IRelayCommand ClearBatchInputCommand { get; }
    public IRelayCommand ValidateBatchCommand { get; }
    public IRelayCommand CancelBatchValidationCommand { get; }

    [ObservableProperty]
    public partial bool IsAdvancedSettingsExpanded { get; set; }

    [ObservableProperty]
    public partial string RuleSummaryText { get; set; } = "No manual rules configured yet. Use Copy AI Prompt -> Paste AI Rules, or expand Advanced Rule Settings.";

    [ObservableProperty]
    public partial string ActionFeedbackText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPreview))]
    [NotifyPropertyChangedFor(nameof(CanApplyPendingPackage))]
    public partial ManualAiPackagePreview? PendingPreview { get; private set; }

    public bool HasPendingPreview => PendingPreview is not null;

    public bool CanApplyPendingPackage => PendingPreview is { CanApply: true };

    [ObservableProperty]
    public partial bool IsParsingPreview { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanValidateBatch))]
    public partial string BatchPasteText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanValidateBatch))]
    public partial bool IsBatchValidating { get; private set; }

    [ObservableProperty]
    public partial string BatchSummaryText { get; set; } = "Paste filenames or select files to validate your manual rules.";

    [ObservableProperty]
    public partial string BatchSemanticWarningsText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReportPrivacySummaryText))]
    public partial bool IncludeRulesContextInReport { get; set; } = true;

    public string ReportPrivacySummaryText => IncludeRulesContextInReport
        ? "Before copying: report will include validation diagnostics, listed filenames, and current rule context (never datalog contents)."
        : "Before copying: report will include validation diagnostics and listed filenames only (no rules or datalog contents).";

    public BatchFilenameValidationResult? LastBatchResult { get; private set; }

    public bool CanValidateBatch => !IsBatchValidating && BatchInputItems.Count > 0 && Rules.Count > 0;

    partial void OnBatchPasteTextChanged(string value)
    {
        AddBatchLinesCommand.NotifyCanExecuteChanged();
    }

    partial void OnPendingPreviewChanged(ManualAiPackagePreview? value)
    {
        ConfirmApplyAiPackageCommand.NotifyCanExecuteChanged();
        CancelAiPackagePreviewCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBatchValidatingChanged(bool value)
    {
        ValidateBatchCommand.NotifyCanExecuteChanged();
        CancelBatchValidationCommand.NotifyCanExecuteChanged();
    }

    public void LoadFromRuleSet(FilenameRuleSet ruleSet)
    {
        ArgumentNullException.ThrowIfNull(ruleSet);
        CancelPendingPreview();
        CancelBatchValidation();
        UnhookAllDrafts();
        Rules.Clear();
        if (ruleSet.ManualRules is not null)
        {
            foreach (var r in ruleSet.ManualRules)
            {
                var draft = ManualFilenameRuleDraft.FromModel(r);
                HookRuleDraft(draft);
                Rules.Add(draft);
            }
        }

        StageMappings.Clear();
        if (ruleSet.RetestStageMappings is not null)
        {
            foreach (var m in ruleSet.RetestStageMappings)
            {
                var draft = ManualStageMappingDraft.FromModel(m);
                HookMappingDraft(draft);
                StageMappings.Add(draft);
            }
        }

        _nextRuleOrdinal = Rules.Count + 1;
        RefreshSummary();
        InvalidateValidationResults();
    }

    public void ResetDefaults()
    {
        CancelPendingPreview();
        CancelBatchValidation();
        UnhookAllDrafts();
        Rules.Clear();
        StageMappings.Clear();
        PendingPreview = null;
        BatchInputItems.Clear();
        BatchResults.Clear();
        LastBatchResult = null;
        BatchSemanticWarningsText = string.Empty;
        BatchSummaryText = "Paste filenames or select files to validate your manual rules.";
        ActionFeedbackText = string.Empty;
        _nextRuleOrdinal = 1;
        RefreshSummary();
    }

    public IReadOnlyList<ManualFilenameRule> BuildManualRules() =>
        Rules.Select(r => r.ToModel()).ToArray();

    public IReadOnlyList<FilenameStageMapping>? BuildStageMappings() =>
        StageMappings.Count == 0 ? null : StageMappings.Select(m => m.ToModel()).ToArray();

    public string BuildAiPrompt(bool includeAcceptedExtensions = false, bool includeSampleFilenames = false)
    {
        var exts = includeAcceptedExtensions ? _owner.AcceptedExtensions.ToArray() : null;
        var samples = includeSampleFilenames && BatchInputItems.Count > 0
            ? BatchInputItems.Select(i => i.FileName).Take(20).ToArray()
            : null;
        return _promptBuilder.BuildPrompt(new ManualAiPromptOptions(exts, samples));
    }

    public Task PreviewPastedAiPackageAsync(string? rawClipboardText)
    {
        if (_isDisposed)
        {
            return Task.CompletedTask;
        }

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var version = Interlocked.Increment(ref _previewVersion);
        IsParsingPreview = true;

        var scheduler = SynchronizationContext.Current is not null
            ? TaskScheduler.FromCurrentSynchronizationContext()
            : TaskScheduler.Default;

        return Task.Run(() =>
        {
            var parseResult = _packageParser.Parse(rawClipboardText);
            if (!parseResult.IsSuccess || parseResult.Package is not { } pkg)
            {
                return new ManualAiPackagePreview(
                    IsValidPackage: false,
                    Package: null,
                    PackageErrors: parseResult.Errors,
                    RuleDescriptions: [],
                    StageMappingDescriptions: [],
                    ExampleValidation: null,
                    HasExamples: false,
                    HasExpectedAssertions: false,
                    VerificationStatusText: "Package validation failed. Review errors or copy Correction Report for AI.",
                    CanApply: false);
            }

            var ruleDescs = pkg.ManualRules.Select(r =>
                $"[{r.Role}] {r.Name} ({r.Id}) — Stage: {r.FixedTestStage ?? "captured"} | Retest: {r.RetestSemantics} | Enabled: {r.IsEnabled} | IgnoreCase: {r.IgnoreCase}").ToArray();
            var mapDescs = (pkg.RetestStageMappings ?? []).Select(m =>
                $"{m.Kind}: {m.RetestStage} -> {m.CanonicalStage}").ToArray();

            BatchFilenameValidationResult? exampleRes = null;
            var hasExamples = pkg.Examples is { Count: > 0 };
            var hasExpected = false;
            var canApply = true;
            string statusText;

            if (hasExamples)
            {
                exampleRes = _batchValidator.ValidateWithCancellation(
                    pkg.ToValidationProfile(_owner.BuildProfile()),
                    pkg.Examples!,
                    cts.Token);
                hasExpected = exampleRes.ExpectedCheckedCount > 0;
                if (exampleRes.FailedCount > 0 || exampleRes.ExpectedMismatchedCount > 0)
                {
                    canApply = false;
                    statusText = $"Validation failed: {exampleRes.FailedCount} unmatched/error, {exampleRes.ExpectedMismatchedCount} expected-result mismatch(es). Cannot apply until fixed.";
                }
                else if (hasExpected)
                {
                    statusText = $"All {exampleRes.ExpectedMatchedCount} expected-result assertion(s) passed.";
                }
                else
                {
                    statusText = $"Matched {exampleRes.ExtractedCount} example filename(s), but no expected results were supplied (semantic correctness not verified).";
                }
            }
            else
            {
                statusText = "No validation examples included in package (semantic correctness not verified). You may apply and test with your own filenames below.";
            }

            return new ManualAiPackagePreview(
                IsValidPackage: true,
                Package: pkg,
                PackageErrors: [],
                RuleDescriptions: ruleDescs,
                StageMappingDescriptions: mapDescs,
                ExampleValidation: exampleRes,
                HasExamples: hasExamples,
                HasExpectedAssertions: hasExpected,
                VerificationStatusText: statusText,
                CanApply: canApply);
        }, cts.Token).ContinueWith(t =>
        {
            if (_isDisposed || t.IsCanceled || Volatile.Read(ref _previewVersion) != version)
            {
                return;
            }

            IsParsingPreview = false;
            if (t.IsFaulted)
            {
                PendingPreview = new ManualAiPackagePreview(
                    false, null, [t.Exception?.GetBaseException().Message ?? "Failed to parse AI package."],
                    [], [], null, false, false, "Failed to parse AI package.", false);
                return;
            }

            PendingPreview = t.Result;
        }, scheduler);
    }

    public void ConfirmApplyPendingPackage()
    {
        if (PendingPreview is not { CanApply: true, Package: { } pkg })
        {
            return;
        }

        var previewResult = PendingPreview.ExampleValidation;

        // Replace filename settings only; preserve StructureRules, BinRules, MissingValueRules, and ProfileName.
        _owner.AcceptedExtensions.Clear();
        foreach (var ext in pkg.AcceptedExtensions)
        {
            _owner.AcceptedExtensions.Add(ext);
        }

        LoadFromRuleSet(pkg.ToFilenameRuleSet());
        _owner.RetestStageMappings = pkg.RetestStageMappings?.ToArray();
        _owner.FilenameMode = FilenameRuleMode.ManualRegex;

        if (pkg.Examples is { Count: > 0 })
        {
            BatchInputItems.Clear();
            foreach (var ex in pkg.Examples)
            {
                BatchInputItems.Add(new BatchValidationInputRow(ex.FileName)
                {
                    ExpectedLotId = ex.ExpectedLotId ?? string.Empty,
                    ExpectedTestStage = ex.ExpectedTestStage ?? string.Empty,
                    ExpectedRetestRole = ex.ExpectedRetestRole?.ToString() ?? string.Empty,
                    ExpectedRetestRound = ex.ExpectedRetestRound?.ToString() ?? string.Empty,
                    ExpectedFilePart = ex.ExpectedFilePart?.ToString() ?? string.Empty
                });
            }
        }

        ActionFeedbackText = $"Applied AI filename rules ({Rules.Count} rules). Unrelated profile settings preserved.";

        if (previewResult is not null)
        {
            ApplyBatchResult(previewResult);
        }

        _owner.NotifyManualRulesChanged();
    }

    public void CancelPendingPreview()
    {
        Interlocked.Increment(ref _previewVersion);
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        IsParsingPreview = false;
        PendingPreview = null;
    }

    public void CancelPendingPackage()
    {
        CancelPendingPreview();
        ActionFeedbackText = "AI package preview canceled. Previous draft preserved.";
    }

    public void AddBatchLines()
    {
        if (string.IsNullOrWhiteSpace(BatchPasteText))
        {
            return;
        }

        var lines = BatchPasteText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        AddBatchFileNames(lines);
        BatchPasteText = string.Empty;
    }

    public void AddBatchFileNames(IEnumerable<string> fileNames)
    {
        var existing = new HashSet<string>(BatchInputItems.Select(i => i.FileName), StringComparer.OrdinalIgnoreCase);
        var added = false;
        foreach (var raw in fileNames)
        {
            var name = Path.GetFileName(raw.Trim());
            if (!string.IsNullOrWhiteSpace(name) && existing.Add(name))
            {
                BatchInputItems.Add(new BatchValidationInputRow(name));
                added = true;
            }
        }

        if (added)
        {
            InvalidateValidationResults();
            ClearBatchInputCommand.NotifyCanExecuteChanged();
            ValidateBatchCommand.NotifyCanExecuteChanged();
        }
    }

    public void RemoveBatchInputItem(BatchValidationInputRow? row)
    {
        if (row is not null && BatchInputItems.Remove(row))
        {
            InvalidateValidationResults();
            ClearBatchInputCommand.NotifyCanExecuteChanged();
            ValidateBatchCommand.NotifyCanExecuteChanged();
        }
    }

    public void ClearBatchInput()
    {
        CancelBatchValidation();
        BatchInputItems.Clear();
        InvalidateValidationResults("Batch input cleared.");
        ClearBatchInputCommand.NotifyCanExecuteChanged();
        ValidateBatchCommand.NotifyCanExecuteChanged();
    }

    public void StartBatchValidation() => _ = ValidateBatchAsync();

    public Task ValidateBatchAsync()
    {
        if (_isDisposed || !CanValidateBatch)
        {
            return Task.CompletedTask;
        }

        CancelBatchValidation();
        var cts = new CancellationTokenSource();
        _batchCts = cts;
        var version = Interlocked.Increment(ref _batchRunVersion);
        IsBatchValidating = true;
        BatchSummaryText = "Validating filenames...";

        var profileSnapshot = _owner.BuildProfile();
        var items = BatchInputItems.Select(r => new BatchFilenameValidationItem(
            r.FileName,
            string.IsNullOrWhiteSpace(r.ExpectedLotId) ? null : r.ExpectedLotId.Trim(),
            string.IsNullOrWhiteSpace(r.ExpectedTestStage) ? null : r.ExpectedTestStage.Trim(),
            Enum.TryParse<FtTestRole>(r.ExpectedRetestRole, true, out var role) ? role : null,
            int.TryParse(r.ExpectedRetestRound, out var round) ? round : null,
            int.TryParse(r.ExpectedFilePart, out var part) ? part : null)).ToArray();

        var batchScheduler = SynchronizationContext.Current is not null
            ? TaskScheduler.FromCurrentSynchronizationContext()
            : TaskScheduler.Default;

        return Task.Run(() => _batchValidator.ValidateWithCancellation(profileSnapshot, items, cts.Token), cts.Token)
            .ContinueWith(t =>
            {
                if (_isDisposed || t.IsCanceled || Volatile.Read(ref _batchRunVersion) != version)
                {
                    return;
                }

                IsBatchValidating = false;
                if (t.IsFaulted)
                {
                    BatchSummaryText = $"Validation failed: {t.Exception?.GetBaseException().Message}";
                    return;
                }

                ApplyBatchResult(t.Result);
            }, batchScheduler);
    }

    public void CancelBatchValidation()
    {
        _batchCts?.Cancel();
        _batchCts?.Dispose();
        _batchCts = null;
        if (IsBatchValidating)
        {
            IsBatchValidating = false;
            BatchSummaryText = "Validation canceled.";
        }
    }

    public string BuildCorrectionReport()
    {
        ManualAiRulePackage? pkgContext = null;
        if (IncludeRulesContextInReport && Rules.Count > 0)
        {
            pkgContext = new ManualAiRulePackage
            {
                PackageType = ManualAiRulePackage.ExpectedPackageType,
                PackageVersion = ManualAiRulePackage.CurrentPackageVersion,
                AcceptedExtensions = _owner.AcceptedExtensions.ToArray(),
                ManualRules = BuildManualRules(),
                RetestStageMappings = BuildStageMappings()
            };
        }

        var report = _reportBuilder.BuildReport(
            PendingPreview?.PackageErrors,
            LastBatchResult,
            pkgContext);

        var flags = new List<string>();
        if (LastBatchResult is not null) flags.Add("filenames & diagnostics");
        if (pkgContext is not null) flags.Add("current rule context");
        ActionFeedbackText = flags.Count > 0
            ? $"Copied AI Correction Report (includes: {string.Join(", ", flags)})."
            : "Copied AI Correction Report.";
        return report;
    }

    public void InvalidateValidationResults(string? reason = null)
    {
        Interlocked.Increment(ref _batchRunVersion);
        LastBatchResult = null;
        BatchResults.Clear();
        BatchSemanticWarningsText = string.Empty;
        BatchSummaryText = reason ?? (BatchInputItems.Count > 0
            ? "Rules or filenames changed. Click Validate Filenames to run."
            : "Paste filenames or select files to validate your manual rules.");
        ClearBatchInputCommand.NotifyCanExecuteChanged();
    }

    private void ApplyBatchResult(BatchFilenameValidationResult result)
    {
        LastBatchResult = result;
        BatchResults.Clear();
        foreach (var e in result.Entries)
        {
            var matchedRuleText = e.MatchedRule is { } mr
                ? $"{mr.Name} ({mr.Id})"
                : e.ConflictingRules is { Count: > 0 } cr
                    ? "Conflicts: " + string.Join(", ", cr.Select(c => c.Name))
                    : "-";
            var expectedText = !e.HasExpectedValues
                ? "Not checked"
                : e.ExpectedValuesMatched == true
                    ? "Expected OK"
                    : string.Join("; ", e.Mismatches);

            BatchResults.Add(new ManualBatchValidationRow(
                e.FileName,
                e.Outcome,
                e.Outcome.ToString(),
                e.LotId ?? "-",
                e.TestStage ?? "-",
                e.RetestRole?.ToString() ?? "-",
                e.RetestRound?.ToString() ?? "-",
                e.FilePart?.ToString() ?? "-",
                matchedRuleText,
                expectedText,
                e.Diagnostic ?? string.Empty));
        }

        BatchSummaryText = $"Total: {result.TotalCount} | Matched: {result.ExtractedCount} | Unmatched: {result.UnmatchedCount} | Ambiguous: {result.AmbiguousCount} | Error: {result.ErrorCount}";
        BatchSemanticWarningsText = result.SemanticWarnings is { Count: > 0 }
            ? string.Join(Environment.NewLine, result.SemanticWarnings)
            : string.Empty;
        ClearBatchInputCommand.NotifyCanExecuteChanged();
    }

    private void AddRule(ManualFilenameRuleRole role)
    {
        var ord = _nextRuleOrdinal++;
        var draft = new ManualFilenameRuleDraft
        {
            Id = role == ManualFilenameRuleRole.Original ? $"orig-{ord}" : $"retest-{ord}",
            Name = role == ManualFilenameRuleRole.Original ? $"Original Rule {ord}" : $"Retest Rule {ord}",
            Role = role,
            RetestSemantics = role == ManualFilenameRuleRole.Original ? ManualRetestSemantics.None : ManualRetestSemantics.Numbered,
            Pattern = role == ManualFilenameRuleRole.Original
                ? @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv"
                : @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)\.csv",
            IsEnabled = true
        };
        HookRuleDraft(draft);
        Rules.Add(draft);
        RefreshSummary();
        InvalidateValidationResults();
        ValidateBatchCommand.NotifyCanExecuteChanged();
        _owner.NotifyManualRulesChanged();
    }

    private void RemoveRule(ManualFilenameRuleDraft? draft)
    {
        if (draft is not null && Rules.Remove(draft))
        {
            draft.PropertyChanged -= OnRuleDraftPropertyChanged;
            RefreshSummary();
            InvalidateValidationResults();
            ValidateBatchCommand.NotifyCanExecuteChanged();
            _owner.NotifyManualRulesChanged();
        }
    }

    private void AddStageMapping()
    {
        var draft = new ManualStageMappingDraft
        {
            Kind = FilenameStageMappingKind.Exact,
            RetestStage = "RT",
            CanonicalStage = "FT1"
        };
        HookMappingDraft(draft);
        StageMappings.Add(draft);
        RefreshSummary();
        InvalidateValidationResults();
        _owner.NotifyManualRulesChanged();
    }

    private void RemoveStageMapping(ManualStageMappingDraft? draft)
    {
        if (draft is not null && StageMappings.Remove(draft))
        {
            draft.PropertyChanged -= OnMappingDraftPropertyChanged;
            RefreshSummary();
            InvalidateValidationResults();
            _owner.NotifyManualRulesChanged();
        }
    }

    private void HookRuleDraft(ManualFilenameRuleDraft draft)
    {
        draft.PropertyChanged += OnRuleDraftPropertyChanged;
    }

    private void HookMappingDraft(ManualStageMappingDraft draft)
    {
        draft.PropertyChanged += OnMappingDraftPropertyChanged;
    }

    private void UnhookAllDrafts()
    {
        foreach (var r in Rules)
        {
            r.PropertyChanged -= OnRuleDraftPropertyChanged;
        }
        foreach (var m in StageMappings)
        {
            m.PropertyChanged -= OnMappingDraftPropertyChanged;
        }
    }

    private void OnRuleDraftPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RefreshSummary();
        InvalidateValidationResults();
        _owner.NotifyManualRulesChanged();
    }

    private void OnMappingDraftPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        RefreshSummary();
        InvalidateValidationResults();
        _owner.NotifyManualRulesChanged();
    }

    public void RefreshSummary()
    {
        var origCount = Rules.Count(r => r.Role == ManualFilenameRuleRole.Original && r.IsEnabled);
        var rtCount = Rules.Count(r => r.Role == ManualFilenameRuleRole.Retest && r.IsEnabled);
        var disabledCount = Rules.Count(r => !r.IsEnabled);
        var extText = _owner.AcceptedExtensions.Count == 0 ? "none" : string.Join(", ", _owner.AcceptedExtensions);

        RuleSummaryText = Rules.Count == 0
            ? $"No manual rules configured yet. Extensions: {extText}"
            : $"{origCount} enabled Original, {rtCount} enabled Retest{(disabledCount > 0 ? $", {disabledCount} disabled" : string.Empty)} | Stage Mappings: {StageMappings.Count} | Extensions: {extText}";
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        UnhookAllDrafts();
        _batchCts?.Cancel();
        _batchCts?.Dispose();
        _batchCts = null;
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
    }
}
