using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport.Verification;
using YAT.Domain.Entities;

namespace YAT.Application.FtImport;

public enum FtImportProgressPhase
{
    Validating,
    StreamingSource,
    Verifying,
    Committing,
    Completed
}

// Lightweight Application-level progress snapshot reported at throttled intervals during FT-03.3 streaming import.
// Distinguishes StreamingSource (reading/appending rows), Verifying (optional pre-commit verification),
// Committing (transaction commit), and Completed (post-commit).
public sealed record FtImportProgress(
    FtImportProgressPhase Phase,
    int CurrentFileIndex,
    int TotalFileCount,
    string? CurrentFileName,
    long ProcessedRowCount,
    long RetainedRowCount,
    long FilteredRowCount,
    long VerifiedRowCount = 0,
    long CheckedMeasurementValueCount = 0);

public sealed record FtSourceImportSummary(
    FtPlannedSourceFile SourceFile,
    long ProcessedRowCount,
    long RetainedRowCount,
    long FilteredRowCount);

public sealed record FtStreamingImportResult(
    bool IsSuccess,
    Worksheet? Worksheet,
    IReadOnlyList<WorksheetColumn> Columns,
    long TotalProcessedRowCount,
    long TotalRetainedRowCount,
    long TotalFilteredRowCount,
    IReadOnlyList<FtSourceImportSummary> SourceSummaries,
    IReadOnlyList<FtImportDiagnostic> Errors,
    IReadOnlyList<FtImportDiagnostic> Warnings,
    IReadOnlyList<FtImportDiagnostic> AllDiagnostics,
    FtImportVerificationResult? VerificationResult = null,
    FtImportOutcomeStatus? OutcomeStatus = null,
    IReadOnlyList<FtExcludedLotSummary>? ExcludedLots = null,
    IReadOnlyList<string>? ColumnsExclusiveToExcludedLots = null)
{
    public FtImportOutcomeStatus EffectiveOutcomeStatus =>
        OutcomeStatus ?? (IsSuccess
            ? (ExcludedLots is { Count: > 0 } ? FtImportOutcomeStatus.SucceededWithExcludedLots : FtImportOutcomeStatus.Succeeded)
            : FtImportOutcomeStatus.Failed);
}
