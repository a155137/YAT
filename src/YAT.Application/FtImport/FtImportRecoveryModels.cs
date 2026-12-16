using System.Text.RegularExpressions;

namespace YAT.Application.FtImport;

public enum FtImportRecoveryMode
{
    Strict = 0,
    ExcludeAffectedLot = 1
}

public enum FtImportOutcomeStatus
{
    Succeeded = 0,
    SucceededWithExcludedLots = 1,
    Failed = 2,
    Cancelled = 3
}

public enum FtImportFailurePhase
{
    StructureScan = 0,
    Streaming = 1
}

public sealed record FtExcludedLotSummary(
    string LotId,
    string TestStage,
    FtImportFailurePhase Phase,
    string TriggerFileName,
    IReadOnlyList<string> AffectedFileNames,
    int? SourceRowNumber,
    string? ColumnHeader,
    FtImportDiagnosticCode ErrorCode,
    string Reason);

internal static partial class FtImportDiagnosticSanitizer
{
    private const int MaxReasonLength = 240;

    [GeneratedRegex(@"[A-Za-z]:\\[^\r\n""'<>|]+", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDrivePathRegex();

    [GeneratedRegex(@"\\\\[^\r\n""'<>|]+", RegexOptions.CultureInvariant)]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"\b(Invalid numeric value|Numeric overflow)\s+'[^']*'", RegexOptions.CultureInvariant)]
    private static partial Regex RawNumericExcerptRegex();

    public static string SanitizeReason(string? rawReason, string? sourcePath = null, string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(rawReason))
        {
            return "Source datalog failed validation.";
        }

        var text = rawReason.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var safeName = !string.IsNullOrWhiteSpace(fileName)
            ? fileName
            : (!string.IsNullOrWhiteSpace(sourcePath) ? Path.GetFileName(sourcePath) : "<file>");

        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            text = text.Replace(sourcePath, safeName, StringComparison.OrdinalIgnoreCase);
            try
            {
                var full = Path.GetFullPath(sourcePath);
                text = text.Replace(full, safeName, StringComparison.OrdinalIgnoreCase);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                {
                    text = text.Replace(dir + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase);
                    text = text.Replace(dir + Path.AltDirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase);
                    text = text.Replace(dir, string.Empty, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // Ignore path normalization failures during message sanitization.
            }
        }

        text = UncPathRegex().Replace(text, m => RedactPathMatch(m.Value));
        text = WindowsDrivePathRegex().Replace(text, m => RedactPathMatch(m.Value));
        text = RawNumericExcerptRegex().Replace(text, "$1 '<redacted-value>'");

        if (text.Length > MaxReasonLength)
        {
            text = text[..MaxReasonLength].TrimEnd() + "...";
        }

        return text;
    }

    private static string RedactPathMatch(string matchedPath)
    {
        try
        {
            var trimmed = matchedPath.TrimEnd('.', ',', ';', ':', ')', ']');
            var trailing = matchedPath[trimmed.Length..];
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? "<redacted-path>" + trailing : name + trailing;
        }
        catch
        {
            return "<redacted-path>";
        }
    }
}
