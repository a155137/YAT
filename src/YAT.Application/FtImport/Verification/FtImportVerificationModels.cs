using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport.Verification;

public enum FtImportVerificationStatus
{
    Disabled = 0,
    Passed = 1,
    Mismatch = 2,
    Failed = 3,
    Cancelled = 4
}

public enum FtImportVerificationFailureKind
{
    None = 0,
    SourceIntegrityFailed = 1,
    SourceParsingFailed = 2,
    SchemaMismatch = 3,
    DataMismatch = 4,
    ExecutionFailed = 5,
    Cancelled = 6
}

public sealed record FtImportVerificationMismatch(
    string Category,
    string? SourceFileName,
    int? SourceRowNumber,
    long? WorksheetRowIndex,
    string? ColumnName,
    string ExpectedValue,
    string ActualValue,
    string Message);

public sealed record FtImportVerificationMetrics(
    long ProcessedSourceRowCount,
    long ExpectedRetainedRowCount,
    long ActualRowCount,
    long ComparedRowCount,
    long CheckedColumnCount,
    long CheckedCellCount,
    int SingleRowBufferColumns,
    TimeSpan Duration);

public sealed record FtImportVerificationProgress(
    int CurrentFileIndex,
    int TotalFileCount,
    string? CurrentFileName,
    long VerifiedRowCount,
    long CheckedMeasurementValueCount = 0);

/// <summary>
/// Raw identified source file input for independent verification.
/// Intentionally excludes production-derived MeasurementMapping, BinRetentionPolicy, or DatalogStructureScanResult.
/// </summary>
public sealed record FtImportVerificationSourceInput(
    string SourcePath,
    string FileName,
    string LotId,
    string TestStage,
    FtTestRole TestRole,
    int? RetestRound,
    FtSourceFileStamp ExpectedFileStamp,
    FtSourceDigest? ExpectedDigest = null);

/// <summary>
/// Complete raw input contract for independent FT import data verification.
/// Contains only immutable user intent, raw profile rules, and identified source file semantics.
/// </summary>
public sealed record FtImportVerificationRequest(
    string ExpectedWorksheetName,
    ImportProfile Profile,
    IReadOnlyList<string> SelectedMeasurementIdentities,
    ExternalHeaderMappingOptions ExternalHeaderMapping,
    IReadOnlyList<FtImportVerificationSourceInput> Sources,
    bool IsEnabled = true,
    int MaxMismatchDetails = 20,
    bool IgnoreFilenameCase = false,
    bool ForceImport = false,
    bool PreserveSelectedMeasurementOrderForRecoveredImport = false);

/// <summary>
/// Immutable result of independent FT import data verification.
/// Never persisted to worksheet metadata or project storage.
/// </summary>
public sealed record FtImportVerificationResult(
    FtImportVerificationStatus Status,
    FtImportVerificationFailureKind FailureKind,
    bool IsComplete,
    int CheckedSourceFileCount,
    FtImportVerificationMetrics Metrics,
    long TotalMismatchCount,
    IReadOnlyList<FtImportVerificationMismatch> RepresentativeMismatches,
    IReadOnlyList<string> SourceParsingErrors,
    IReadOnlyList<string> SourceIntegrityErrors,
    IReadOnlyList<string> Limitations,
    string SummaryMessage)
{
    public const int DefaultMaxMismatchDetails = 20;

    public static IReadOnlyList<string> StandardLimitations { get; } = Array.AsReadOnly(
    [
        "Verifies persisted worksheet data against the selected source files, raw import profile, external header mapping, and frozen FT retention semantics.",
        "Does not validate whether the user-configured ImportProfile rules, filename classification, omitted files, or original tester datalog measurements are externally correct.",
        "For ZIP archives, SHA-256 integrity covers the complete decompressed datalog entry byte stream and entry name, not outer ZIP container headers."
    ]);
}
