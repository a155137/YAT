using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.Export;
using YAT.Application.FtImport;
using YAT.app.Export;
using YAT.app.FtImport;

namespace YAT.app.ViewModels;

public sealed record FtDiagnosticSummaryDisplayRow(string Item, string Value);

public sealed partial class FtImportDiagnosticReportViewModel : ViewModelBase, IDisposable
{
    private readonly IFtImportWizardDialogs _dialogs;
    private readonly IExcelWorkbookWriter _workbookWriter;
    private readonly Func<string?>? _getActiveProjectFilePath;
    private readonly string? _workingDatabaseFilePath;
    private readonly Action<string> _openFile;
    private CancellationTokenSource? _exportCts;
    private bool _disposed;

    public FtImportDiagnosticReportViewModel(
        FtImportDiagnosticReport report,
        IFtImportWizardDialogs dialogs,
        IExcelWorkbookWriter? workbookWriter = null,
        Func<string?>? getActiveProjectFilePath = null,
        string? workingDatabaseFilePath = null,
        Action<string>? openFile = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(dialogs);

        Report = report;
        _dialogs = dialogs;
        _workbookWriter = workbookWriter ?? new OpenXmlWorksheetExcelWriter();
        _getActiveProjectFilePath = getActiveProjectFilePath;
        _workingDatabaseFilePath = workingDatabaseFilePath;
        _openFile = openFile ?? dialogs.OpenDiagnosticExcelFile;

        SummaryRows = BuildSummaryRows(report);
    }

    public FtImportDiagnosticReport Report { get; }

    public IReadOnlyList<FtDiagnosticSummaryDisplayRow> SummaryRows { get; }

    public IReadOnlyList<FtImportDiagnosticReportExcludedLotRow> ExcludedLots => Report.ExcludedLots;

    public IReadOnlyList<FtImportDiagnosticReportEntry> Diagnostics => Report.Diagnostics;

    public string PrivacyReminderText => FtImportDiagnosticReport.PrivacyReminder;

    public bool HasExcludedLots => Report.ExcludedLots.Count > 0;

    public bool HasDiagnostics => Report.Diagnostics.Count > 0;

    public bool HasTruncationNotice => Report.Summary.IsDiagnosticsTruncated;

    public string TruncationNoticeText => HasTruncationNotice
        ? $"Diagnostic details are capped at {FtImportDiagnosticReport.MaxDiagnosticEntries:N0} entries ({Report.Summary.TotalDiagnosticCount:N0} total observed). Complete Excluded Lots summaries remain intact."
        : string.Empty;

    public string ExcludedLotsTabHeader => $"Excluded Lots ({Report.ExcludedLots.Count})";

    public string DiagnosticsTabHeader => Report.Summary.IsDiagnosticsTruncated
        ? $"Diagnostics ({Report.Diagnostics.Count:N0}/{Report.Summary.TotalDiagnosticCount:N0})"
        : $"Diagnostics ({Report.Diagnostics.Count:N0})";

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportToExcelCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelExportCommand))]
    private bool _isExporting;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarningMessage))]
    private string _warningMessage = string.Empty;

    public bool HasWarningMessage => !string.IsNullOrEmpty(WarningMessage);

    public string? LastExportedFilePath { get; private set; }

    public event Action? RequestClose;

    [RelayCommand(CanExecute = nameof(CanCopyReport))]
    private async Task CopyReportAsync()
    {
        WarningMessage = string.Empty;
        try
        {
            var text = FtImportDiagnosticReportTextFormatter.Format(Report);
            await _dialogs.WriteClipboardTextAsync(text);
            StatusMessage = "Diagnostic report copied to clipboard.";
        }
        catch (Exception ex)
        {
            WarningMessage = $"Could not copy diagnostic report to clipboard: {ex.Message}";
            StatusMessage = "Clipboard copy failed.";
        }
    }

    private bool CanCopyReport() => !IsExporting;

    [RelayCommand(CanExecute = nameof(CanExportToExcel))]
    private async Task ExportToExcelAsync()
    {
        WarningMessage = string.Empty;
        var suggested = $"FT_Diagnostic_Report_{Report.Summary.GeneratedAtUtc.LocalDateTime:yyyyMMdd_HHmmss}";
        var picked = await _dialogs.PickDiagnosticExcelSavePathAsync(suggested);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        await ExportToPathAsync(picked, confirmOverwrite: true);
    }

    private bool CanExportToExcel() => !IsExporting;

    internal async Task<bool> ExportToPathAsync(string destinationPath, bool confirmOverwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string rawFullPath;
        string fullPath;
        try
        {
            rawFullPath = Path.GetFullPath(destinationPath.Trim());
            var rawSafetyError = ValidateDestinationSafety(rawFullPath);
            if (rawSafetyError is not null)
            {
                WarningMessage = rawSafetyError;
                StatusMessage = "Export blocked by destination safety check.";
                return false;
            }

            fullPath = Path.GetFullPath(WithExcelExtension(rawFullPath));
        }
        catch (Exception ex)
        {
            WarningMessage = $"Invalid destination path: {ex.Message}";
            StatusMessage = "Export cancelled due to invalid path.";
            return false;
        }

        var safetyError = ValidateDestinationSafety(fullPath);
        if (safetyError is not null)
        {
            WarningMessage = safetyError;
            StatusMessage = "Export blocked by destination safety check.";
            return false;
        }

        if (confirmOverwrite && File.Exists(fullPath))
        {
            var confirmed = await _dialogs.ConfirmDiagnosticExcelOverwriteAsync(fullPath);
            if (!confirmed)
            {
                return false;
            }
        }

        IsExporting = true;
        WarningMessage = string.Empty;
        StatusMessage = $"Exporting diagnostic report to '{Path.GetFileName(fullPath)}'...";
        _exportCts?.Dispose();
        _exportCts = new CancellationTokenSource();
        var token = _exportCts.Token;

        try
        {
            var result = await Task.Run(() =>
            {
                using var session = new FtImportDiagnosticReportExportSession(Report);
                return _workbookWriter.WriteWorkbook(fullPath, session, progress: null, cancellationToken: token);
            }, token);

            LastExportedFilePath = result.OutputPath;
            try
            {
                _openFile(result.OutputPath);
                StatusMessage = $"Exported diagnostic report to '{Path.GetFileName(result.OutputPath)}' ({result.GeneratedSheetCount} sheets).";
            }
            catch (Exception openEx)
            {
                WarningMessage = $"Export succeeded, but the file could not be opened automatically: {openEx.Message}";
                StatusMessage = $"Exported diagnostic report to '{Path.GetFileName(result.OutputPath)}'.";
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Diagnostic report export was cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            WarningMessage = $"Diagnostic report export failed: {ex.Message}";
            StatusMessage = "Diagnostic report export failed.";
            return false;
        }
        finally
        {
            _exportCts?.Dispose();
            _exportCts = null;
            IsExporting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelExport))]
    private void CancelExport()
    {
        _exportCts?.Cancel();
        StatusMessage = "Cancelling export...";
    }

    private bool CanCancelExport() => IsExporting && _exportCts is not null;

    [RelayCommand]
    private void Close()
    {
        if (IsExporting)
        {
            _exportCts?.Cancel();
            return;
        }

        RequestClose?.Invoke();
    }

    private string? ValidateDestinationSafety(string destinationPath)
    {
        if (Directory.Exists(destinationPath))
        {
            return "The selected destination is a directory.";
        }

        foreach (var protectedPath in new[] { _getActiveProjectFilePath?.Invoke(), _workingDatabaseFilePath })
        {
            if (string.IsNullOrWhiteSpace(protectedPath))
            {
                continue;
            }

            var fullProtected = Path.GetFullPath(protectedPath);
            if (string.Equals(destinationPath, fullProtected, StringComparison.OrdinalIgnoreCase)
                || string.Equals(destinationPath, fullProtected + ".wal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(destinationPath, fullProtected + ".tmp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(destinationPath, fullProtected + ".wal.tmp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(destinationPath, fullProtected + "-wal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(destinationPath, fullProtected + "-shm", StringComparison.OrdinalIgnoreCase))
            {
                return "Cannot overwrite the active project database or its sidecar files.";
            }
        }

        if (destinationPath.EndsWith(".yat", StringComparison.OrdinalIgnoreCase)
            || destinationPath.EndsWith(".duckdb", StringComparison.OrdinalIgnoreCase)
            || destinationPath.EndsWith(".wal", StringComparison.OrdinalIgnoreCase)
            || destinationPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || (Path.HasExtension(destinationPath) && !string.Equals(Path.GetExtension(destinationPath), ".xlsx", StringComparison.OrdinalIgnoreCase)))
        {
            return "Export destination must be an Excel (.xlsx) file, not a database or temporary file.";
        }

        if (IsReparsePoint(destinationPath))
        {
            return "The destination cannot be safely overwritten because it is a symbolic link or reparse point.";
        }

        return null;
    }

    private static string WithExcelExtension(string path) =>
        path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? path : path + ".xlsx";

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static IReadOnlyList<FtDiagnosticSummaryDisplayRow> BuildSummaryRows(FtImportDiagnosticReport report)
    {
        var s = report.Summary;
        var rows = new List<FtDiagnosticSummaryDisplayRow>
        {
            new("Generated (UTC)", $"{s.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss} UTC"),
            new("Import Profile", s.ProfileName),
            new("Import Mode", s.IsForceImport ? "Force" : "Standard"),
            new("Ignore Filename Case", s.IgnoreFilenameCase ? "ON" : "OFF"),
            new("Recovery Mode", s.RecoveryMode == FtImportRecoveryMode.ExcludeAffectedLot ? "Exclude affected lots (Recovery)" : "Strict"),
            new("Final Outcome", s.OutcomeLabel),
            new("Target Worksheet", s.TargetWorksheetName ?? "N/A"),
            new("Lots (Selected / Imported / Excluded)", $"{s.SelectedLotCount:N0} / {(s.ImportedLotCount.HasValue ? s.ImportedLotCount.Value.ToString("N0") : "N/A")} / {s.ExcludedLotCount:N0}"),
            new("Files (Selected / Imported / Excluded / Unidentified)", $"{s.SelectedFileCount:N0} / {(s.ImportedFileCount.HasValue ? s.ImportedFileCount.Value.ToString("N0") : "N/A")} / {s.ExcludedFileCount:N0} / {s.UnidentifiedFileCount:N0}"),
            new("Rows (Processed / Retained / Committed)", $"{(s.ProcessedRowCount.HasValue ? s.ProcessedRowCount.Value.ToString("N0") : "N/A")} / {(s.RetainedRowCount.HasValue ? s.RetainedRowCount.Value.ToString("N0") : "N/A")} / {(s.CommittedRowCount.HasValue ? s.CommittedRowCount.Value.ToString("N0") : "N/A")}"),
            new("Verification", s.VerificationStatusText),
            new("Verification Scope", s.VerificationScopeText),
            new("Diagnostics", s.IsDiagnosticsTruncated ? $"{s.IncludedDiagnosticCount:N0} shown of {s.TotalDiagnosticCount:N0} total (truncated)" : $"{s.TotalDiagnosticCount:N0} total")
        };

        if (s.ColumnsExclusiveToExcludedLots.Count > 0)
        {
            rows.Add(new("Columns Exclusive to Excluded Lots (0.0 fill)", string.Join(", ", s.ColumnsExclusiveToExcludedLots)));
        }

        return Array.AsReadOnly(rows.ToArray());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _exportCts?.Cancel();
        _exportCts?.Dispose();
        _exportCts = null;
    }
}
