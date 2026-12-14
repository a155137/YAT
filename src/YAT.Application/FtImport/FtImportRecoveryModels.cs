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

internal static class FtImportDiagnosticSanitizer
{
    private const int MaxReasonLength = 240;

    public static string SanitizeReason(string? rawReason, string? sourcePath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(rawReason))
        {
            return "Source datalog failed validation.";
        }

        var text = rawReason.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            text = text.Replace(sourcePath, fileName, StringComparison.OrdinalIgnoreCase);
            try
            {
                var full = Path.GetFullPath(sourcePath);
                text = text.Replace(full, fileName, StringComparison.OrdinalIgnoreCase);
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

        if (text.Length > MaxReasonLength)
        {
            text = text[..MaxReasonLength].TrimEnd() + "...";
        }

        return text;
    }
}
