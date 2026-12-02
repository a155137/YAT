namespace YAT.Application.FtImport;

public enum ExternalHeaderInputFormat
{
    Csv = 0,
    Tsv = 1
}

public enum ExternalHeaderMappingMode
{
    Disabled = 0,
    Replace = 1,
    Combine = 2
}

public enum ExternalHeaderPreviewStatus
{
    Unmapped = 0,
    Mapped = 1,
    PreservedEmptyNewHeader = 2,
    PreservedIdentical = 3,
    Conflict = 4
}

public sealed record ExternalHeaderMappingEntry(
    int ColumnIndex,
    string OriginalHeader,
    string NewHeader);

public sealed record ExternalHeaderMappingSpec(
    ExternalHeaderInputFormat Format,
    string? SourceLabel,
    IReadOnlyList<ExternalHeaderMappingEntry> Entries,
    int TotalFieldCount);

public sealed record ExternalHeaderMappingOptions(
    ExternalHeaderMappingMode Mode,
    ExternalHeaderMappingSpec? Spec = null)
{
    public static ExternalHeaderMappingOptions Disabled { get; } =
        new(ExternalHeaderMappingMode.Disabled, null);
}

public sealed record ExternalHeaderParseDiagnostic(
    bool IsError,
    string Code,
    string Message,
    int? RowNumber = null,
    int? ColumnIndex = null);

public sealed record ExternalHeaderParseResult(
    bool IsSuccess,
    ExternalHeaderMappingSpec? Spec,
    IReadOnlyList<ExternalHeaderParseDiagnostic> Diagnostics);

public sealed record ExternalHeaderDisplayItem(
    string OriginalHeader,
    string? ExternalHeader,
    string FinalHeader,
    ExternalHeaderPreviewStatus Status);

public sealed record ExternalHeaderPreviewRow(
    string OriginalHeader,
    string? ExternalHeader,
    string FinalHeader,
    ExternalHeaderPreviewStatus Status,
    string? DiagnosticMessage = null);

public sealed record ExternalHeaderResolutionResult(
    bool IsValid,
    IReadOnlyList<string> FinalHeaders,
    IReadOnlyList<ExternalHeaderPreviewRow> PreviewRows,
    IReadOnlyList<FtImportDiagnostic> Errors,
    IReadOnlyList<FtImportDiagnostic> Warnings,
    int IgnoredProtectedCount = 0);
