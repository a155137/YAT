using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;

namespace YAT.app.FtImport;

/// <summary>
/// Formats concise UI summaries and structured plain-text clipboard reports for FT import
/// verification outcomes without exposing full datalog contents or absolute source paths.
/// </summary>
internal static class FtImportVerificationReportFormatter
{
    public const string CheckboxText = "Verify imported data";
    public const string CheckboxSupportingText =
        "Independently verify all imported rows and measurement values against source datalogs.";
    public const string CheckboxDurationWarningText =
        "Verification may increase import duration, especially for large datasets.";
    public const string ScopeSummaryText =
        "Verifies selected source datalogs against the persisted worksheet using the active profile. " +
        "Does not independently validate whether profile rules, omitted/unidentified files, original tester data, or outer ZIP container headers are correct.";

    public static string GetOutcomeTitle(FtImportVerificationResult result) => result.Status switch
    {
        FtImportVerificationStatus.Disabled => "Verification Not Enabled",
        FtImportVerificationStatus.Passed => "Verification Passed",
        FtImportVerificationStatus.Mismatch => "Verification Mismatch Detected",
        FtImportVerificationStatus.Cancelled => "Verification Cancelled",
        FtImportVerificationStatus.Failed when result.FailureKind == FtImportVerificationFailureKind.SourceIntegrityFailed =>
            "Source Integrity Failure",
        FtImportVerificationStatus.Failed => "Verification Failed",
        _ => "Verification Result"
    };

    public static string FormatMetricsSummary(FtImportVerificationResult result)
    {
        var m = result.Metrics;
        var sb = new StringBuilder();
        var completionText = result.IsComplete ? "Complete" : "Incomplete / Aborted";
        sb.AppendLine($"Status: {GetOutcomeTitle(result)} ({completionText})");

        if (result.Status == FtImportVerificationStatus.Disabled)
        {
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine($"Checked Source Files: {result.CheckedSourceFileCount:N0}");

        var expRows = result.IsComplete || m.ExpectedRetainedRowCount > 0
            ? m.ExpectedRetainedRowCount.ToString("N0", CultureInfo.InvariantCulture)
            : "Unavailable";
        var actRows = result.IsComplete || m.ActualRowCount > 0
            ? m.ActualRowCount.ToString("N0", CultureInfo.InvariantCulture)
            : "Unavailable";
        sb.AppendLine($"Retained Rows (Expected / Actual): {expRows} / {actRows}");

        if (m.CheckedColumnCount > 0)
        {
            var measCols = Math.Max(0L, m.CheckedColumnCount - 4);
            var measValues = m.ComparedRowCount * measCols;
            sb.AppendLine($"Checked Columns: {m.CheckedColumnCount:N0} total (4 system + {measCols:N0} measurements)");
            sb.AppendLine($"Checked Values: {measValues:N0} measurement values ({m.CheckedCellCount:N0} total cells including 4 system columns)");
        }
        else
        {
            sb.AppendLine("Checked Columns: Unavailable");
            sb.AppendLine("Checked Values: Unavailable");
        }

        sb.AppendLine(
            $"Discrepancies: {result.TotalMismatchCount:N0} total" +
            (result.RepresentativeMismatches.Count > 0
                ? $" (showing {result.RepresentativeMismatches.Count} representative detail(s))"
                : string.Empty));
        sb.Append($"Verification Duration: {m.Duration.TotalSeconds:F2} s");
        return sb.ToString();
    }

    public static string FormatMismatchLine(FtImportVerificationMismatch m)
    {
        var filePart = !string.IsNullOrWhiteSpace(m.SourceFileName) ? m.SourceFileName : "<worksheet>";
        var srcRowPart = m.SourceRowNumber.HasValue ? $"source row {m.SourceRowNumber.Value} (1-based)" : "source row N/A";
        var wsRowPart = m.WorksheetRowIndex.HasValue ? $"worksheet row {m.WorksheetRowIndex.Value} (0-based)" : "worksheet row N/A";
        var colPart = !string.IsNullOrWhiteSpace(m.ColumnName) ? $"column '{m.ColumnName}'" : "row-level";
        return $"[{m.Category}] {filePart} | {srcRowPart} -> {wsRowPart} | {colPart} | Expected: {m.ExpectedValue} | Actual: {m.ActualValue}";
    }

    public static string BuildClipboardReport(
        string worksheetName,
        FtImportVerificationResult result,
        IReadOnlyList<FtImportDiagnostic> diagnostics)
    {
        var sb = new StringBuilder();
        sb.AppendLine("YAT FT Import Verification Report");
        sb.AppendLine("=================================");
        sb.AppendLine($"Target Worksheet: {worksheetName}");
        sb.AppendLine(FormatMetricsSummary(result));
        sb.AppendLine();

        if (diagnostics.Count > 0)
        {
            sb.AppendLine("Diagnostics:");
            foreach (var d in diagnostics)
            {
                // Intentionally omit d.SourcePath and redact any embedded absolute paths to avoid leaking local directories.
                sb.AppendLine($"- [{d.Severity}] ({d.Code}) {SanitizeReportText(d.Message)}");
            }

            sb.AppendLine();
        }

        if (result.SourceIntegrityErrors.Count > 0)
        {
            sb.AppendLine("Source Integrity Details:");
            foreach (var err in result.SourceIntegrityErrors)
            {
                sb.AppendLine($"- {SanitizeReportText(err)}");
            }

            sb.AppendLine();
        }

        if (result.SourceParsingErrors.Count > 0)
        {
            sb.AppendLine("Source Parsing Details:");
            foreach (var err in result.SourceParsingErrors)
            {
                sb.AppendLine($"- {SanitizeReportText(err)}");
            }

            sb.AppendLine();
        }

        if (result.RepresentativeMismatches.Count > 0)
        {
            sb.AppendLine($"Representative Mismatches ({result.RepresentativeMismatches.Count} of {result.TotalMismatchCount:N0} total):");
            foreach (var m in result.RepresentativeMismatches)
            {
                sb.AppendLine($"- {FormatMismatchLine(m)}");
            }

            sb.AppendLine();
        }

        sb.AppendLine("Verification Scope & Limitations:");
        sb.AppendLine("- Verifies selected source datalogs against the imported worksheet using the configured profile.");
        sb.AppendLine("- Does not independently validate whether the configured ImportProfile rules are correct.");
        sb.AppendLine("- Does not validate whether unselected or unidentified files should have been imported.");
        sb.AppendLine("- Does not validate whether the original tester measurement data is externally accurate.");
        sb.AppendLine("- For ZIP inputs, SHA-256 integrity covers the selected datalog entry bytes, not outer ZIP headers.");
        return sb.ToString().TrimEnd();
    }

    internal static string SanitizeReportText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // Strip trailing exception stack-trace lines if an exception message ever carried them.
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("at ", StringComparison.Ordinal) ||
                trimmed.StartsWith("於 ", StringComparison.Ordinal) ||
                trimmed.StartsWith("--- End of ", StringComparison.Ordinal))
            {
                break;
            }

            kept.Add(line);
        }

        var joined = string.Join(" ", kept).Trim();
        // Redact Windows drive paths (C:\...\file), UNC paths (\\server\share\file), and Unix-style multi-segment paths (/dir/file) to filename only.
        joined = Regex.Replace(
            joined,
            @"(?:[A-Za-z]:[\\/]|\\\\[^\\/\s'"",;<>|]+[\\/])[^\s'"",;<>|]+",
            m =>
            {
                var file = Path.GetFileName(m.Value.TrimEnd('\\', '/'));
                return string.IsNullOrEmpty(file) ? "<redacted-path>" : file;
            });

        return joined;
    }
}
