using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;

namespace YAT.Application.Tests;

public sealed class FtImportDiagnosticReportTests
{
    [Fact]
    public void DiagnosticSanitizer_RedactsDriveAndUncPaths_WithoutExposingRawPaths()
    {
        var raw = @"Failed opening C:\Users\SecretUser\Documents\wafer_data\lot1.Reg.zip and \\corp-nas\yield\lot2.csv";
        var sanitized = FtImportDiagnosticSanitizer.SanitizeReason(raw);

        Assert.DoesNotContain(@"C:\Users\SecretUser", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\\corp-nas\yield", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lot1.Reg.zip", sanitized);
        Assert.Contains("lot2.csv", sanitized);
    }

    [Fact]
    public void DiagnosticSanitizer_RedactsRawNumericExcerptsFromParserErrors()
    {
        var raw = "Source 'lot1.csv' (row 12) [column 'VDD']: Invalid numeric value 'SECRET_RAW_CELL_99' in column 'VDD' at row 12.";
        var sanitized = FtImportDiagnosticSanitizer.SanitizeReason(raw);

        Assert.DoesNotContain("SECRET_RAW_CELL_99", sanitized, StringComparison.Ordinal);
        Assert.Contains("Invalid numeric value '<redacted-value>'", sanitized);
        Assert.Contains("row 12", sanitized);
    }

    [Fact]
    public void Builder_CapsDiagnosticsAt1000_SetsTruncationNotice_AndPreservesAllExcludedLots()
    {
        var step1 = Enumerable.Range(1, 1250)
            .Select(i => new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Warning,
                FtImportDiagnosticCode.FilenameMatchFailed,
                $"Unidentified file_{i}.csv",
                SourcePath: $@"C:\Secret\Folder\file_{i}.csv"))
            .ToArray();

        var excludedLots = Enumerable.Range(1, 5)
            .Select(i => new FtExcludedLotSummary(
                LotId: $"LOT{i:D2}",
                TestStage: "F1",
                Phase: FtImportFailurePhase.Streaming,
                TriggerFileName: $"lot{i}_R1_1.Reg.zip",
                AffectedFileNames: [$"lot{i}_F1_1.Reg.zip", $"lot{i}_R1_1.Reg.zip"],
                SourceRowNumber: 75480,
                ColumnHeader: null,
                ErrorCode: FtImportDiagnosticCode.RecordTooLarge,
                Reason: "Record exceeded 4194304 characters."))
            .ToArray();

        var report = FtImportDiagnosticReportBuilder.Build(new FtImportDiagnosticReportInput(
            GeneratedAtUtc: new DateTimeOffset(2026, 12, 16, 15, 0, 0, TimeSpan.Zero),
            ProfileName: "TestProfile",
            IsForceImport: false,
            IgnoreFilenameCase: true,
            RecoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            VerificationEnabled: true,
            TargetWorksheetName: "WS_1",
            SelectedLotCount: 10,
            SelectedFileCount: 20,
            UnidentifiedFileCount: 0,
            UnidentifiedFileNames: [],
            OutcomeStatus: FtImportOutcomeStatus.Failed,
            ImportResult: null,
            VerificationResult: null,
            Step1Diagnostics: step1,
            Step2Diagnostics: [],
            Step3Diagnostics: [],
            EarlyExcludedLots: [],
            LateExcludedLots: excludedLots,
            ColumnsExclusiveToExcludedLots: [],
            AttemptedProcessedRowCount: 500,
            AttemptedRetainedRowCount: 400));

        Assert.Equal(1250, report.Summary.TotalDiagnosticCount);
        Assert.Equal(1000, report.Summary.IncludedDiagnosticCount);
        Assert.True(report.Summary.IsDiagnosticsTruncated);
        Assert.Equal(1000, report.Diagnostics.Count);
        Assert.Equal(5, report.ExcludedLots.Count); // Never truncated by detail limit
        Assert.Equal(0, report.Summary.CommittedRowCount);
        Assert.Equal(500, report.Summary.ProcessedRowCount);
        Assert.All(report.Diagnostics, d => Assert.DoesNotContain(@"C:\Secret", d.Description, StringComparison.OrdinalIgnoreCase));

        var text = FtImportDiagnosticReportTextFormatter.Format(report);
        Assert.Contains("truncated at 1,000", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Privacy Notice:", text);
        Assert.Contains("LOT05", text);
    }

    [Fact]
    public void Builder_VerificationMismatch_NeverIncludesExpectedOrActualMeasurementPayloads()
    {
        var ver = new FtImportVerificationResult(
            Status: FtImportVerificationStatus.Mismatch,
            FailureKind: FtImportVerificationFailureKind.DataMismatch,
            IsComplete: false,
            CheckedSourceFileCount: 1,
            Metrics: new FtImportVerificationMetrics(10, 10, 10, 10, 5, 10, 5, TimeSpan.FromSeconds(0.1)),
            TotalMismatchCount: 1,
            RepresentativeMismatches:
            [
                new FtImportVerificationMismatch("ValueMismatch", "lot1.csv", 2, 0, "VDD", "SECRET_EXP_1.234", "SECRET_ACT_9.999", "Value mismatch")
            ],
            SourceParsingErrors: [],
            SourceIntegrityErrors: [],
            Limitations: FtImportVerificationResult.StandardLimitations,
            SummaryMessage: "Verification detected 1 discrepancy across 10 rows.");

        var report = FtImportDiagnosticReportBuilder.Build(new FtImportDiagnosticReportInput(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            ProfileName: "P",
            IsForceImport: false,
            IgnoreFilenameCase: true,
            RecoveryMode: FtImportRecoveryMode.Strict,
            VerificationEnabled: true,
            TargetWorksheetName: "WS",
            SelectedLotCount: 1,
            SelectedFileCount: 1,
            UnidentifiedFileCount: 0,
            UnidentifiedFileNames: [],
            OutcomeStatus: FtImportOutcomeStatus.Failed,
            ImportResult: null,
            VerificationResult: ver,
            Step1Diagnostics: [],
            Step2Diagnostics: [],
            Step3Diagnostics: [],
            EarlyExcludedLots: [],
            LateExcludedLots: [],
            ColumnsExclusiveToExcludedLots: []));

        var text = FtImportDiagnosticReportTextFormatter.Format(report);
        Assert.DoesNotContain("SECRET_EXP_1.234", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_ACT_9.999", text, StringComparison.Ordinal);
        Assert.Contains("Mismatch (1 discrepancies)", text);
    }
}
