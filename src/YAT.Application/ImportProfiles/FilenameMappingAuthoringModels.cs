using YAT.Application.FtImport;

namespace YAT.Application.ImportProfiles;

public enum VisualFilenameRole
{
    LotId,
    TestStage,
    RetestRole,
    RetestRound,
    FilePart
}

public sealed record VisualRoleSelection(
    VisualFilenameRole Role,
    int StartIndex,
    int Length,
    string SelectedText);

public sealed record AnnotatedSampleFilename(
    string FileName,
    IReadOnlyList<VisualRoleSelection> Selections,
    FtTestRole? ExpectedRole = null,
    string? OriginalToken = null,
    string? RetestMarker = null);

public sealed record FilenameCandidateGenerationRequest
{
    public required string PrimarySampleFileName { get; init; }

    public required IReadOnlyList<VisualRoleSelection> Selections { get; init; }

    public FilenameRuleSet? ExistingRules { get; init; }

    public IReadOnlyList<AnnotatedSampleFilename>? AdditionalSamples { get; init; }

    public IReadOnlyList<char>? PreferredDelimiters { get; init; }

    public bool AllowOptionalPrefix { get; init; } = true;

    public bool AllowOptionalRetestSegment { get; init; } = true;

    public string? OriginalToken { get; init; }

    public string? RetestMarker { get; init; }

    // Optional independent Retest sample selections for dual-sample authoring (FT-E01D-1).
    public AnnotatedSampleFilename? RetestSample { get; init; }

    // Explicitly user-confirmed Retest -> Canonical TestStage mappings.
    public IReadOnlyList<FilenameStageMapping>? ConfirmedStageMappings { get; init; }

    public int MaxCandidates { get; init; } = 5;
}

public enum FilenameRuleCandidateKind
{
    StructuredBoundary,
    BoundaryRegex,
    MarkerPatternRegex,
    FixedPositionFallback
}

public sealed record FilenameRuleCandidate(
    string Id,
    FilenameRuleCandidateKind Kind,
    int Rank,
    string Title,
    string Description,
    FilenameRuleSet RuleSet,
    MatchedDatalogFilename? PrimaryPreview,
    int MatchedSampleCount,
    int TotalSampleCount,
    IReadOnlyList<string> Warnings,
    MatchedDatalogFilename? RetestPreview = null,
    IReadOnlyList<FilenameStageMapping>? SuggestedStageMappings = null,
    bool RequiresStageMappingConfirmation = false,
    int RequiredSchemaVersion = ImportProfile.SchemaVersionV1);

public sealed record FilenameCandidateGenerationResult(
    bool IsSuccess,
    IReadOnlyList<FilenameRuleCandidate> Candidates,
    string? ErrorMessage,
    IReadOnlyList<string> Diagnostics)
{
    public static FilenameCandidateGenerationResult Failure(string errorMessage, IReadOnlyList<string>? diagnostics = null) =>
        new(false, [], errorMessage, diagnostics ?? []);
}

public enum BatchFilenameOutcome
{
    Matched,
    Unmatched,
    Ambiguous,
    Error
}

public sealed record BatchFilenameValidationItem(
    string FileName,
    string? ExpectedLotId = null,
    string? ExpectedTestStage = null,
    FtTestRole? ExpectedRetestRole = null,
    int? ExpectedRetestRound = null,
    int? ExpectedFilePart = null,
    bool CheckExpectedRetestRoundNull = false,
    bool CheckExpectedFilePartNull = false);

public sealed record BatchFilenameValidationEntry(
    string FileName,
    bool ExtractionSucceeded,
    string? LotId,
    string? TestStage,
    FtTestRole? RetestRole,
    int? RetestRound,
    int? FilePart,
    FilenameMatchErrorCode? ErrorCode,
    string? Diagnostic,
    bool HasExpectedValues,
    bool? ExpectedValuesMatched,
    IReadOnlyList<string> Mismatches,
    BatchFilenameOutcome Outcome = BatchFilenameOutcome.Matched,
    FilenameRuleDiagnosticRef? MatchedRule = null,
    IReadOnlyList<FilenameRuleDiagnosticRef>? ConflictingRules = null,
    IReadOnlyList<string>? Warnings = null);

public sealed record BatchFilenameValidationResult(
    int TotalCount,
    int ExtractedCount,
    int FailedCount,
    int ExpectedCheckedCount,
    int ExpectedMatchedCount,
    int ExpectedMismatchedCount,
    IReadOnlyList<BatchFilenameValidationEntry> Entries,
    int UnmatchedCount = 0,
    int AmbiguousCount = 0,
    int ErrorCount = 0,
    IReadOnlyList<string>? SemanticWarnings = null);
