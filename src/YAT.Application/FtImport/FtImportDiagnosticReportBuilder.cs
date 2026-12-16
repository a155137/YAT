using System.Globalization;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport.Verification;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.FtImport;

public sealed record FtImportDiagnosticReportInput(
    DateTimeOffset GeneratedAtUtc,
    string ProfileName,
    bool IsForceImport,
    bool IgnoreFilenameCase,
    FtImportRecoveryMode RecoveryMode,
    bool VerificationEnabled,
    string? TargetWorksheetName,
    int SelectedLotCount,
    int SelectedFileCount,
    int UnidentifiedFileCount,
    IReadOnlyList<string> UnidentifiedFileNames,
    FtImportOutcomeStatus? OutcomeStatus,
    FtStreamingImportResult? ImportResult,
    FtImportVerificationResult? VerificationResult,
    IReadOnlyList<FtImportDiagnostic> Step1Diagnostics,
    IReadOnlyList<FtImportDiagnostic> Step2Diagnostics,
    IReadOnlyList<FtImportDiagnostic> Step3Diagnostics,
    IReadOnlyList<FtExcludedLotSummary> EarlyExcludedLots,
    IReadOnlyList<FtExcludedLotSummary> LateExcludedLots,
    IReadOnlyList<string> ColumnsExclusiveToExcludedLots,
    long? AttemptedProcessedRowCount = null,
    long? AttemptedRetainedRowCount = null);

public static class FtImportDiagnosticReportBuilder
{
    public static FtImportDiagnosticReport Build(FtImportDiagnosticReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var mergedExcluded = MergeExcludedLots(
            input.EarlyExcludedLots,
            input.LateExcludedLots,
            input.IgnoreFilenameCase);

        var excludedLotRows = new FtImportDiagnosticReportExcludedLotRow[mergedExcluded.Count];
        var excludedFileCount = 0;
        for (var i = 0; i < mergedExcluded.Count; i++)
        {
            var ex = mergedExcluded[i];
            excludedFileCount += ex.AffectedFileNames.Count;
            var action = ex.Phase == FtImportFailurePhase.StructureScan
                ? "Excluded entire Lot during structure scan"
                : "Excluded entire Lot during streaming; written rows discarded";
            excludedLotRows[i] = new FtImportDiagnosticReportExcludedLotRow(
                LotId: ex.LotId,
                TestStage: ex.TestStage,
                Phase: ex.Phase,
                TriggerFileName: ex.TriggerFileName,
                SourceRowNumber: ex.SourceRowNumber,
                ColumnName: ex.ColumnHeader,
                ErrorCode: ex.ErrorCode,
                Reason: FtImportDiagnosticSanitizer.SanitizeReason(ex.Reason, fileName: ex.TriggerFileName),
                AffectedFileNames: ex.AffectedFileNames,
                ExclusionAction: action);
        }

        var state = ResolveState(input.OutcomeStatus, input.ImportResult, mergedExcluded.Count);
        var outcomeLabel = state switch
        {
            FtImportDiagnosticReportState.PreImport => "Not yet executed (pre-import diagnostics)",
            FtImportDiagnosticReportState.Succeeded => "Succeeded",
            FtImportDiagnosticReportState.SucceededWithExcludedLots => "Succeeded with excluded lots",
            FtImportDiagnosticReportState.Failed => "Failed (no worksheet committed)",
            FtImportDiagnosticReportState.Cancelled => "Cancelled (no worksheet committed)",
            _ => "Unknown"
        };

        int? importedLotCount;
        int? importedFileCount;
        long? processedRows;
        long? retainedRows;
        long? committedRows;

        if (state == FtImportDiagnosticReportState.PreImport)
        {
            importedLotCount = null;
            importedFileCount = null;
            processedRows = null;
            retainedRows = null;
            committedRows = null;
        }
        else if (state is FtImportDiagnosticReportState.Succeeded or FtImportDiagnosticReportState.SucceededWithExcludedLots
            && input.ImportResult is { IsSuccess: true } ok)
        {
            importedLotCount = Math.Max(0, input.SelectedLotCount - mergedExcluded.Count);
            importedFileCount = ok.SourceSummaries.Count > 0
                ? ok.SourceSummaries.Count
                : Math.Max(0, input.SelectedFileCount - excludedFileCount);
            processedRows = ok.TotalProcessedRowCount;
            retainedRows = ok.TotalRetainedRowCount;
            committedRows = ok.TotalRetainedRowCount;
        }
        else
        {
            importedLotCount = 0;
            importedFileCount = 0;
            processedRows = input.AttemptedProcessedRowCount;
            retainedRows = input.AttemptedRetainedRowCount;
            committedRows = 0;
        }

        var verResult = input.VerificationResult ?? input.ImportResult?.VerificationResult;
        var verStatusText = ResolveVerificationStatusText(input.VerificationEnabled, state, verResult);
        var verScopeText = ResolveVerificationScopeText(input.VerificationEnabled, state, mergedExcluded.Count, verResult);

        var allEntries = CollectDiagnostics(input, state, verResult);
        var totalDiagCount = allEntries.Count;
        var isTruncated = totalDiagCount > FtImportDiagnosticReport.MaxDiagnosticEntries;
        var includedEntries = isTruncated
            ? Array.AsReadOnly(allEntries.Take(FtImportDiagnosticReport.MaxDiagnosticEntries).ToArray())
            : Array.AsReadOnly(allEntries.ToArray());

        var summary = new FtImportDiagnosticReportSummary(
            GeneratedAtUtc: input.GeneratedAtUtc,
            ProfileName: string.IsNullOrWhiteSpace(input.ProfileName) ? "—" : input.ProfileName,
            IsForceImport: input.IsForceImport,
            IgnoreFilenameCase: input.IgnoreFilenameCase,
            RecoveryMode: input.RecoveryMode,
            State: state,
            OutcomeLabel: outcomeLabel,
            SelectedLotCount: input.SelectedLotCount,
            ImportedLotCount: importedLotCount,
            ExcludedLotCount: mergedExcluded.Count,
            SelectedFileCount: input.SelectedFileCount,
            ImportedFileCount: importedFileCount,
            ExcludedFileCount: excludedFileCount,
            UnidentifiedFileCount: input.UnidentifiedFileCount,
            ProcessedRowCount: processedRows,
            RetainedRowCount: retainedRows,
            CommittedRowCount: committedRows,
            VerificationEnabled: input.VerificationEnabled,
            VerificationStatusText: verStatusText,
            VerificationScopeText: verScopeText,
            TotalDiagnosticCount: totalDiagCount,
            IncludedDiagnosticCount: includedEntries.Count,
            IsDiagnosticsTruncated: isTruncated,
            ExcludedLotsTotalCount: excludedLotRows.Length,
            TargetWorksheetName: string.IsNullOrWhiteSpace(input.TargetWorksheetName) ? null : input.TargetWorksheetName.Trim(),
            ColumnsExclusiveToExcludedLots: Array.AsReadOnly(input.ColumnsExclusiveToExcludedLots.ToArray()));

        return new FtImportDiagnosticReport(
            Summary: summary,
            ExcludedLots: Array.AsReadOnly(excludedLotRows),
            Diagnostics: includedEntries);
    }

    private static FtImportDiagnosticReportState ResolveState(
        FtImportOutcomeStatus? outcomeStatus,
        FtStreamingImportResult? result,
        int mergedExcludedCount)
    {
        if (outcomeStatus is not null)
        {
            return outcomeStatus.Value switch
            {
                FtImportOutcomeStatus.Succeeded => mergedExcludedCount > 0
                    ? FtImportDiagnosticReportState.SucceededWithExcludedLots
                    : FtImportDiagnosticReportState.Succeeded,
                FtImportOutcomeStatus.SucceededWithExcludedLots => FtImportDiagnosticReportState.SucceededWithExcludedLots,
                FtImportOutcomeStatus.Failed => FtImportDiagnosticReportState.Failed,
                FtImportOutcomeStatus.Cancelled => FtImportDiagnosticReportState.Cancelled,
                _ => FtImportDiagnosticReportState.PreImport
            };
        }

        if (result is null)
        {
            return FtImportDiagnosticReportState.PreImport;
        }

        if (result.IsSuccess)
        {
            return mergedExcludedCount > 0 || result.EffectiveOutcomeStatus == FtImportOutcomeStatus.SucceededWithExcludedLots
                ? FtImportDiagnosticReportState.SucceededWithExcludedLots
                : FtImportDiagnosticReportState.Succeeded;
        }

        return FtImportDiagnosticReportState.Failed;
    }

    private static string ResolveVerificationStatusText(
        bool verificationEnabled,
        FtImportDiagnosticReportState state,
        FtImportVerificationResult? ver)
    {
        if (!verificationEnabled)
        {
            return "Disabled";
        }

        if (ver is null)
        {
            return state == FtImportDiagnosticReportState.PreImport ? "Not run (pre-import)" : "Not executed";
        }

        return ver.Status switch
        {
            FtImportVerificationStatus.Disabled => "Disabled",
            FtImportVerificationStatus.Passed => "Passed",
            FtImportVerificationStatus.Mismatch => $"Mismatch ({ver.TotalMismatchCount:N0} discrepancies)",
            FtImportVerificationStatus.Cancelled => "Cancelled",
            FtImportVerificationStatus.Failed => $"Failed ({ver.FailureKind})",
            _ => ver.Status.ToString()
        };
    }

    private static string ResolveVerificationScopeText(
        bool verificationEnabled,
        FtImportDiagnosticReportState state,
        int excludedLotsCount,
        FtImportVerificationResult? ver)
    {
        if (!verificationEnabled || ver is null || ver.Status == FtImportVerificationStatus.Disabled)
        {
            return "N/A";
        }

        if (excludedLotsCount > 0 && state == FtImportDiagnosticReportState.SucceededWithExcludedLots)
        {
            return "Imported surviving lots only (excluded lots were not imported)";
        }

        return "All selected surviving lots";
    }

    private static List<FtImportDiagnosticReportEntry> CollectDiagnostics(
        FtImportDiagnosticReportInput input,
        FtImportDiagnosticReportState state,
        FtImportVerificationResult? ver)
    {
        var entries = new List<FtImportDiagnosticReportEntry>();

        AddPhaseDiagnostics(entries, FtImportDiagnosticReportPhase.Discovery, input.Step1Diagnostics);

        // Add per-file unidentified entries (bounded so huge folders don't bloat).
        var maxUnid = Math.Min(input.UnidentifiedFileNames.Count, FtImportDiagnosticReport.MaxDiagnosticEntries);
        for (var i = 0; i < maxUnid; i++)
        {
            var fileName = Path.GetFileName(input.UnidentifiedFileNames[i]);
            entries.Add(new FtImportDiagnosticReportEntry(
                Phase: FtImportDiagnosticReportPhase.Discovery,
                Severity: FtImportDiagnosticSeverity.Warning,
                ErrorCode: FtImportDiagnosticCode.FilenameMatchFailed,
                FileName: fileName,
                LotId: null,
                TestStage: null,
                SourceRowNumber: null,
                ColumnName: null,
                Description: $"Unidentified filename '{fileName}' does not match the active profile and is excluded from import."));
        }

        AddPhaseDiagnostics(entries, FtImportDiagnosticReportPhase.StructureScan, input.Step2Diagnostics);

        var streamPhase = state == FtImportDiagnosticReportState.Cancelled
            ? FtImportDiagnosticReportPhase.Outcome
            : FtImportDiagnosticReportPhase.Streaming;
        AddPhaseDiagnostics(entries, streamPhase, input.Step3Diagnostics);

        if (ver is not null && ver.Status is FtImportVerificationStatus.Mismatch or FtImportVerificationStatus.Failed or FtImportVerificationStatus.Cancelled)
        {
            var verSeverity = ver.Status == FtImportVerificationStatus.Cancelled
                ? FtImportDiagnosticSeverity.Warning
                : FtImportDiagnosticSeverity.Error;
            var verCode = ver.FailureKind == FtImportVerificationFailureKind.SourceIntegrityFailed
                ? FtImportDiagnosticCode.VerificationSourceIntegrityFailed
                : FtImportDiagnosticCode.WorksheetCreationFailed;

            entries.Add(new FtImportDiagnosticReportEntry(
                Phase: FtImportDiagnosticReportPhase.Verification,
                Severity: verSeverity,
                ErrorCode: verCode,
                FileName: null,
                LotId: null,
                TestStage: null,
                SourceRowNumber: null,
                ColumnName: null,
                Description: FtImportDiagnosticSanitizer.SanitizeReason(ver.SummaryMessage)));

            foreach (var err in ver.SourceParsingErrors)
            {
                entries.Add(new FtImportDiagnosticReportEntry(
                    Phase: FtImportDiagnosticReportPhase.Verification,
                    Severity: FtImportDiagnosticSeverity.Error,
                    ErrorCode: FtImportDiagnosticCode.RowParseFailed,
                    FileName: null,
                    LotId: null,
                    TestStage: null,
                    SourceRowNumber: null,
                    ColumnName: null,
                    Description: FtImportDiagnosticSanitizer.SanitizeReason(err)));
            }

            foreach (var err in ver.SourceIntegrityErrors)
            {
                entries.Add(new FtImportDiagnosticReportEntry(
                    Phase: FtImportDiagnosticReportPhase.Verification,
                    Severity: FtImportDiagnosticSeverity.Error,
                    ErrorCode: FtImportDiagnosticCode.VerificationSourceIntegrityFailed,
                    FileName: null,
                    LotId: null,
                    TestStage: null,
                    SourceRowNumber: null,
                    ColumnName: null,
                    Description: FtImportDiagnosticSanitizer.SanitizeReason(err)));
            }
        }

        if (state == FtImportDiagnosticReportState.Cancelled)
        {
            entries.Add(new FtImportDiagnosticReportEntry(
                Phase: FtImportDiagnosticReportPhase.Outcome,
                Severity: FtImportDiagnosticSeverity.Warning,
                ErrorCode: FtImportDiagnosticCode.WorksheetCreationFailed,
                FileName: null,
                LotId: null,
                TestStage: null,
                SourceRowNumber: null,
                ColumnName: null,
                Description: "Import was cancelled before commit; no worksheet was created."));
        }

        return entries;
    }

    private static void AddPhaseDiagnostics(
        List<FtImportDiagnosticReportEntry> target,
        FtImportDiagnosticReportPhase phase,
        IReadOnlyList<FtImportDiagnostic> source)
    {
        for (var i = 0; i < source.Count; i++)
        {
            var d = source[i];
            var fileName = !string.IsNullOrWhiteSpace(d.SourcePath) ? Path.GetFileName(d.SourcePath) : null;
            target.Add(new FtImportDiagnosticReportEntry(
                Phase: phase,
                Severity: d.Severity,
                ErrorCode: d.Code,
                FileName: fileName,
                LotId: d.LotId,
                TestStage: d.TestStage,
                SourceRowNumber: null,
                ColumnName: null,
                Description: FtImportDiagnosticSanitizer.SanitizeReason(d.Message, d.SourcePath, fileName)));
        }
    }

    private static List<FtExcludedLotSummary> MergeExcludedLots(
        IReadOnlyList<FtExcludedLotSummary> early,
        IReadOnlyList<FtExcludedLotSummary> late,
        bool ignoreFilenameCase)
    {
        var comparer = ignoreFilenameCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<(string LotId, string Stage)>(new LotStageKeyComparer(comparer));
        var merged = new List<FtExcludedLotSummary>(early.Count + late.Count);

        for (var i = 0; i < early.Count; i++)
        {
            var item = early[i];
            if (seen.Add((item.LotId, item.TestStage ?? string.Empty)))
            {
                merged.Add(item);
            }
        }

        for (var i = 0; i < late.Count; i++)
        {
            var item = late[i];
            if (seen.Add((item.LotId, item.TestStage ?? string.Empty)))
            {
                merged.Add(item);
            }
        }

        return merged;
    }

    private sealed class LotStageKeyComparer(StringComparer comparer)
        : IEqualityComparer<(string LotId, string Stage)>
    {
        public bool Equals((string LotId, string Stage) x, (string LotId, string Stage) y) =>
            comparer.Equals(x.LotId, y.LotId) && comparer.Equals(x.Stage, y.Stage);

        public int GetHashCode((string LotId, string Stage) obj) =>
            HashCode.Combine(comparer.GetHashCode(obj.LotId), comparer.GetHashCode(obj.Stage));
    }
}

public static class FtImportDiagnosticReportTextFormatter
{
    public static string Format(FtImportDiagnosticReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var s = report.Summary;
        var sb = new StringBuilder();

        sb.AppendLine("YAT FT Datalog Import Diagnostic Report");
        sb.AppendLine("=======================================");
        sb.AppendLine($"Privacy Notice: {FtImportDiagnosticReport.PrivacyReminder}");
        sb.AppendLine();

        sb.AppendLine("1. Summary");
        sb.AppendLine("----------");
        sb.AppendLine($"Generated (UTC): {s.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"Import Profile: {s.ProfileName}");
        sb.AppendLine($"Import Mode: {(s.IsForceImport ? "Force" : "Standard")}");
        sb.AppendLine($"Ignore Filename Case: {(s.IgnoreFilenameCase ? "ON" : "OFF")}");
        sb.AppendLine($"Recovery Mode: {(s.RecoveryMode == FtImportRecoveryMode.ExcludeAffectedLot ? "Exclude affected lots (Recovery)" : "Strict")}");
        sb.AppendLine($"Outcome: {s.OutcomeLabel}");
        if (!string.IsNullOrWhiteSpace(s.TargetWorksheetName))
        {
            sb.AppendLine($"Target Worksheet: {s.TargetWorksheetName}");
        }

        sb.AppendLine($"Lots (Selected / Imported / Excluded): {s.SelectedLotCount} / {FormatNullableInt(s.ImportedLotCount)} / {s.ExcludedLotCount}");
        sb.AppendLine($"Files (Selected / Imported / Excluded / Unidentified): {s.SelectedFileCount} / {FormatNullableInt(s.ImportedFileCount)} / {s.ExcludedFileCount} / {s.UnidentifiedFileCount}");
        sb.AppendLine($"Rows (Processed / Retained / Committed): {FormatNullableLong(s.ProcessedRowCount)} / {FormatNullableLong(s.RetainedRowCount)} / {FormatNullableLong(s.CommittedRowCount)}");
        sb.AppendLine($"Verification: {s.VerificationStatusText}");
        sb.AppendLine($"Verification Scope: {s.VerificationScopeText}");
        sb.AppendLine($"Diagnostics: {s.IncludedDiagnosticCount} shown of {s.TotalDiagnosticCount} total{(s.IsDiagnosticsTruncated ? $" (truncated at {FtImportDiagnosticReport.MaxDiagnosticEntries:N0})" : string.Empty)}");
        if (s.ColumnsExclusiveToExcludedLots.Count > 0)
        {
            sb.AppendLine($"Columns Exclusive to Excluded Lots (0.0 fill): {string.Join(", ", s.ColumnsExclusiveToExcludedLots)}");
        }

        sb.AppendLine();
        sb.AppendLine($"2. Excluded Lots ({report.ExcludedLots.Count})");
        sb.AppendLine("--------------------");
        if (report.ExcludedLots.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            foreach (var lot in report.ExcludedLots)
            {
                var rowText = lot.SourceRowNumber is { } r ? r.ToString(CultureInfo.InvariantCulture) : "N/A";
                var colText = string.IsNullOrWhiteSpace(lot.ColumnName) ? "N/A" : lot.ColumnName;
                sb.AppendLine($"- Lot: {lot.LotId} | Stage: {lot.TestStage} | Phase: {lot.Phase} | Error: {lot.ErrorCode} | Trigger: {lot.TriggerFileName} | Row: {rowText} | Column: {colText}");
                sb.AppendLine($"  Action: {lot.ExclusionAction}");
                sb.AppendLine($"  Affected Files ({lot.AffectedFileNames.Count}): {string.Join(", ", lot.AffectedFileNames)}");
                sb.AppendLine($"  Reason: {lot.Reason}");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"3. Diagnostics ({report.Diagnostics.Count} of {s.TotalDiagnosticCount})");
        sb.AppendLine("----------------------------------");
        if (s.IsDiagnosticsTruncated)
        {
            sb.AppendLine($"[NOTICE] Diagnostic details truncated to {FtImportDiagnosticReport.MaxDiagnosticEntries:N0} entries (total observed: {s.TotalDiagnosticCount:N0}). Complete Excluded Lots summaries remain intact above.");
        }

        if (report.Diagnostics.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            foreach (var d in report.Diagnostics)
            {
                var file = string.IsNullOrWhiteSpace(d.FileName) ? "—" : d.FileName;
                var lot = string.IsNullOrWhiteSpace(d.LotId) ? "—" : d.LotId;
                var stage = string.IsNullOrWhiteSpace(d.TestStage) ? "—" : d.TestStage;
                var row = d.SourceRowNumber is { } r ? r.ToString(CultureInfo.InvariantCulture) : "—";
                var col = string.IsNullOrWhiteSpace(d.ColumnName) ? "—" : d.ColumnName;
                sb.AppendLine($"[{d.Phase}] [{d.Severity}] {d.ErrorCode} | File: {file} | Lot: {lot} | Stage: {stage} | Row: {row} | Col: {col} | {d.Description}");
            }
        }

        return sb.ToString();
    }

    private static string FormatNullableInt(int? value) =>
        value.HasValue ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : "N/A";

    private static string FormatNullableLong(long? value) =>
        value.HasValue ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : "N/A";
}

/// <summary>
/// Read-only in-memory IWorksheetExportReadSession projecting a unified FT diagnostic report into
/// three Excel sheets (Summary, Excluded Lots, Diagnostics) without touching project storage.
/// </summary>
public sealed class FtImportDiagnosticReportExportSession : IWorksheetExportReadSession
{
    private sealed record CellValue(string? Text, double? Number);

    private readonly Dictionary<Guid, List<CellValue[]>> _rowsBySheetId = new();

    public FtImportDiagnosticReportExportSession(FtImportDiagnosticReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var projectId = Guid.Empty;
        var summarySheet = CreateSheetSnapshot(
            projectId,
            "Summary",
            [
                ("Item", WorksheetDataType.String),
                ("Numeric_Value", WorksheetDataType.Numeric),
                ("Details", WorksheetDataType.String)
            ],
            BuildSummaryRows(report));

        var excludedSheet = CreateSheetSnapshot(
            projectId,
            "Excluded Lots",
            [
                ("Lot_ID", WorksheetDataType.String),
                ("Test_Stage", WorksheetDataType.String),
                ("Failure_Phase", WorksheetDataType.String),
                ("Trigger_Filename", WorksheetDataType.String),
                ("Source_Row", WorksheetDataType.Numeric),
                ("Column_Name", WorksheetDataType.String),
                ("Error_Code", WorksheetDataType.String),
                ("Exclusion_Action", WorksheetDataType.String),
                ("Affected_Filenames", WorksheetDataType.String),
                ("Reason", WorksheetDataType.String)
            ],
            BuildExcludedLotRows(report));

        var diagnosticsSheet = CreateSheetSnapshot(
            projectId,
            "Diagnostics",
            [
                ("Phase", WorksheetDataType.String),
                ("Severity", WorksheetDataType.String),
                ("Error_Code", WorksheetDataType.String),
                ("Filename", WorksheetDataType.String),
                ("Lot_ID", WorksheetDataType.String),
                ("Test_Stage", WorksheetDataType.String),
                ("Source_Row", WorksheetDataType.Numeric),
                ("Column_Name", WorksheetDataType.String),
                ("Description", WorksheetDataType.String)
            ],
            BuildDiagnosticRows(report));

        Worksheets = Array.AsReadOnly([summarySheet, excludedSheet, diagnosticsSheet]);
    }

    public IReadOnlyList<WorksheetExportSnapshot> Worksheets { get; }

    public IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_rowsBySheetId.TryGetValue(worksheetId, out var rows))
        {
            throw new KeyNotFoundException($"Diagnostic export sheet '{worksheetId}' was not found.");
        }

        var snapshot = Worksheets.First(w => w.Worksheet.Id == worksheetId);
        return new InMemoryCursor(snapshot.Columns.Count, rows, cancellationToken);
    }

    public void Dispose()
    {
    }

    private WorksheetExportSnapshot CreateSheetSnapshot(
        Guid projectId,
        string name,
        (string Name, WorksheetDataType Type)[] colDefs,
        List<CellValue[]> rows)
    {
        var wsId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ws = new Worksheet
        {
            Id = wsId,
            ProjectId = projectId,
            Name = name,
            RowCount = rows.Count,
            ColumnCount = colDefs.Length,
            CreatedAt = now,
            UpdatedAt = now
        };

        var cols = new WorksheetColumn[colDefs.Length];
        for (var i = 0; i < colDefs.Length; i++)
        {
            cols[i] = new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = wsId,
                Index = i,
                Name = colDefs[i].Name,
                DataType = colDefs[i].Type
            };
        }

        _rowsBySheetId[wsId] = rows;
        return new WorksheetExportSnapshot(ws, Array.AsReadOnly(cols), rows.Count);
    }

    private static List<CellValue[]> BuildSummaryRows(FtImportDiagnosticReport report)
    {
        var s = report.Summary;
        static CellValue Str(string? v) => new(v, null);
        static CellValue Num(double? v) => new(null, v);

        var rows = new List<CellValue[]>
        {
            new[] { Str("Privacy Notice"), Num(null), Str(FtImportDiagnosticReport.PrivacyReminder) },
            new[] { Str("Generated (UTC)"), Num(null), Str(s.GeneratedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)) },
            new[] { Str("Import Profile"), Num(null), Str(s.ProfileName) },
            new[] { Str("Import Mode"), Num(null), Str(s.IsForceImport ? "Force" : "Standard") },
            new[] { Str("Ignore Filename Case"), Num(null), Str(s.IgnoreFilenameCase ? "ON" : "OFF") },
            new[] { Str("Recovery Mode"), Num(null), Str(s.RecoveryMode == FtImportRecoveryMode.ExcludeAffectedLot ? "Exclude affected lots (Recovery)" : "Strict") },
            new[] { Str("Final Outcome"), Num(null), Str(s.OutcomeLabel) },
            new[] { Str("Target Worksheet"), Num(null), Str(s.TargetWorksheetName ?? "N/A") },
            new[] { Str("Selected Lots"), Num(s.SelectedLotCount), Str(null) },
            new[] { Str("Imported Lots"), Num(s.ImportedLotCount), Str(s.ImportedLotCount.HasValue ? null : "N/A") },
            new[] { Str("Excluded Lots"), Num(s.ExcludedLotCount), Str(null) },
            new[] { Str("Selected Files"), Num(s.SelectedFileCount), Str(null) },
            new[] { Str("Imported Files"), Num(s.ImportedFileCount), Str(s.ImportedFileCount.HasValue ? null : "N/A") },
            new[] { Str("Excluded Files"), Num(s.ExcludedFileCount), Str(null) },
            new[] { Str("Unidentified Files"), Num(s.UnidentifiedFileCount), Str(null) },
            new[] { Str("Processed Rows"), Num(s.ProcessedRowCount), Str(s.ProcessedRowCount.HasValue ? null : "N/A") },
            new[] { Str("Retained Rows"), Num(s.RetainedRowCount), Str(s.RetainedRowCount.HasValue ? null : "N/A") },
            new[] { Str("Committed Rows"), Num(s.CommittedRowCount), Str(s.CommittedRowCount.HasValue ? null : "N/A") },
            new[] { Str("Verification Enabled"), Num(null), Str(s.VerificationEnabled ? "Enabled" : "Disabled") },
            new[] { Str("Verification Result"), Num(null), Str(s.VerificationStatusText) },
            new[] { Str("Verification Scope"), Num(null), Str(s.VerificationScopeText) },
            new[] { Str("Total Observed Diagnostics"), Num(s.TotalDiagnosticCount), Str(null) },
            new[] { Str("Included Diagnostics"), Num(s.IncludedDiagnosticCount), Str(s.IsDiagnosticsTruncated ? $"Truncated at {FtImportDiagnosticReport.MaxDiagnosticEntries:N0}" : "Complete") },
            new[] { Str("Columns Exclusive to Excluded Lots"), Num(s.ColumnsExclusiveToExcludedLots.Count), Str(s.ColumnsExclusiveToExcludedLots.Count > 0 ? string.Join(", ", s.ColumnsExclusiveToExcludedLots) : "None") }
        };
        return rows;
    }

    private static List<CellValue[]> BuildExcludedLotRows(FtImportDiagnosticReport report)
    {
        static CellValue Str(string? v) => new(v, null);
        static CellValue Num(double? v) => new(null, v);

        var rows = new List<CellValue[]>(report.ExcludedLots.Count);
        foreach (var l in report.ExcludedLots)
        {
            rows.Add(
            [
                Str(l.LotId),
                Str(l.TestStage),
                Str(l.Phase.ToString()),
                Str(l.TriggerFileName),
                Num(l.SourceRowNumber),
                Str(l.ColumnName),
                Str(l.ErrorCode.ToString()),
                Str(l.ExclusionAction),
                Str(string.Join(", ", l.AffectedFileNames)),
                Str(l.Reason)
            ]);
        }

        return rows;
    }

    private static List<CellValue[]> BuildDiagnosticRows(FtImportDiagnosticReport report)
    {
        static CellValue Str(string? v) => new(v, null);
        static CellValue Num(double? v) => new(null, v);

        var rows = new List<CellValue[]>(report.Diagnostics.Count);
        foreach (var d in report.Diagnostics)
        {
            rows.Add(
            [
                Str(d.Phase.ToString()),
                Str(d.Severity.ToString()),
                Str(d.ErrorCode.ToString()),
                Str(d.FileName),
                Str(d.LotId),
                Str(d.TestStage),
                Num(d.SourceRowNumber),
                Str(d.ColumnName),
                Str(d.Description)
            ]);
        }

        return rows;
    }

    private sealed class InMemoryCursor(int columnCount, List<CellValue[]> rows, CancellationToken ct) : IWorksheetExportRowCursor
    {
        private int _index = -1;

        public int ColumnCount { get; } = columnCount;
        public long TotalRowCount { get; } = rows.Count;
        public long CurrentRowIndex => _index;

        public bool MoveNext()
        {
            ct.ThrowIfCancellationRequested();
            if (_index + 1 >= rows.Count)
            {
                return false;
            }

            _index++;
            return true;
        }

        public bool IsNull(int columnIndex)
        {
            var cell = rows[_index][columnIndex];
            return cell.Text is null && !cell.Number.HasValue;
        }

        public double GetDouble(int columnIndex) =>
            rows[_index][columnIndex].Number ?? throw new InvalidOperationException("Cell is not numeric.");

        public string GetString(int columnIndex) =>
            rows[_index][columnIndex].Text ?? string.Empty;

        public void Dispose()
        {
        }
    }
}
