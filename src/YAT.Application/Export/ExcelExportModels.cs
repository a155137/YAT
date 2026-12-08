using System.Text;

namespace YAT.Application.Export;

public enum ExcelExportScope
{
    CurrentWorksheet = 0,
    AllWorksheets = 1
}

public sealed record ExcelExportRequest(
    Guid ProjectId,
    ExcelExportScope Scope,
    Guid? WorksheetId,
    string DestinationPath);

public sealed record ExcelExportProgress(
    long ExportedDataRows,
    long TotalDataRows,
    int CompletedWorksheets,
    int TotalWorksheets,
    string CurrentWorksheetName);

public sealed record ExcelExportResult(
    string OutputPath,
    int ExportedWorksheetCount,
    int GeneratedSheetCount,
    long ExportedDataRows);

public static class ExcelLimits
{
    public const int MaxColumnsPerSheet = 16_384;
    public const int MaxTotalRowsPerSheet = 1_048_576;
    public const int MaxDataRowsPerSheet = MaxTotalRowsPerSheet - 1;
    public const int MaxSheetNameLength = 31;
    public const int MaxCellTextLength = 32_767;
    public const double MaxNumericMagnitude = 9.99999999999999E+307;
}

/// <summary>
/// Produces deterministic, Excel-compliant, case-insensitive unique sheet names (1..31 characters).
/// </summary>
public sealed class ExcelSheetNameAllocator
{
    private static readonly char[] InvalidSheetChars = ['\\', '/', '?', '*', '[', ']', ':'];
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);

    public string Allocate(string worksheetName, int partIndex = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(partIndex, 1);

        var sanitized = SanitizeBaseName(worksheetName);
        if (partIndex == 1 && _usedNames.Add(sanitized))
        {
            return sanitized;
        }

        var suffixStart = partIndex > 1 ? partIndex : 2;
        for (var n = suffixStart; ; n++)
        {
            var suffix = $"_{n}";
            var maxBaseLen = ExcelLimits.MaxSheetNameLength - suffix.Length;
            var basePart = sanitized.Length > maxBaseLen ? sanitized[..maxBaseLen] : sanitized;
            var candidate = basePart + suffix;
            if (_usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    public static string SanitizeBaseName(string? worksheetName)
    {
        if (string.IsNullOrWhiteSpace(worksheetName))
        {
            return "Sheet";
        }

        var sb = new StringBuilder(Math.Min(worksheetName.Length, ExcelLimits.MaxSheetNameLength));
        foreach (var ch in worksheetName)
        {
            if (InvalidSheetChars.Contains(ch) || char.IsControl(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var cleaned = sb.ToString().Trim().Trim('\'');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "Sheet";
        }

        if (string.Equals(cleaned, "History", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = "History_";
        }

        return cleaned.Length > ExcelLimits.MaxSheetNameLength
            ? cleaned[..ExcelLimits.MaxSheetNameLength]
            : cleaned;
    }
}
