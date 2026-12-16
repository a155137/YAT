namespace YAT.Application.FtImport;

public enum FtImportDiagnosticReportState
{
    PreImport = 0,
    Succeeded = 1,
    SucceededWithExcludedLots = 2,
    Failed = 3,
    Cancelled = 4
}

public enum FtImportDiagnosticReportPhase
{
    Discovery = 0,
    StructureScan = 1,
    SchemaPreparation = 2,
    Streaming = 3,
    Verification = 4,
    Outcome = 5
}

public sealed record FtImportDiagnosticReportSummary(
    DateTimeOffset GeneratedAtUtc,
    string ProfileName,
    bool IsForceImport,
    bool IgnoreFilenameCase,
    FtImportRecoveryMode RecoveryMode,
    FtImportDiagnosticReportState State,
    string OutcomeLabel,
    int SelectedLotCount,
    int? ImportedLotCount,
    int ExcludedLotCount,
    int SelectedFileCount,
    int? ImportedFileCount,
    int ExcludedFileCount,
    int UnidentifiedFileCount,
    long? ProcessedRowCount,
    long? RetainedRowCount,
    long? CommittedRowCount,
    bool VerificationEnabled,
    string VerificationStatusText,
    string VerificationScopeText,
    int TotalDiagnosticCount,
    int IncludedDiagnosticCount,
    bool IsDiagnosticsTruncated,
    int ExcludedLotsTotalCount,
    string? TargetWorksheetName,
    IReadOnlyList<string> ColumnsExclusiveToExcludedLots);

public sealed record FtImportDiagnosticReportExcludedLotRow(
    string LotId,
    string TestStage,
    FtImportFailurePhase Phase,
    string TriggerFileName,
    int? SourceRowNumber,
    string? ColumnName,
    FtImportDiagnosticCode ErrorCode,
    string Reason,
    IReadOnlyList<string> AffectedFileNames,
    string ExclusionAction);

public sealed record FtImportDiagnosticReportEntry(
    FtImportDiagnosticReportPhase Phase,
    FtImportDiagnosticSeverity Severity,
    FtImportDiagnosticCode ErrorCode,
    string? FileName,
    string? LotId,
    string? TestStage,
    int? SourceRowNumber,
    string? ColumnName,
    string Description);

public sealed record FtImportDiagnosticReport(
    FtImportDiagnosticReportSummary Summary,
    IReadOnlyList<FtImportDiagnosticReportExcludedLotRow> ExcludedLots,
    IReadOnlyList<FtImportDiagnosticReportEntry> Diagnostics)
{
    public const int MaxDiagnosticEntries = 1_000;

    public const string PrivacyReminder =
        "Review this report before sharing externally. Absolute source paths and raw datalog records are redacted by default, " +
        "but filenames, Lot IDs, and measurement column names may still be sensitive.";
}
