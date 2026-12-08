using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.app.Composition;
using YAT.app.Graphs.Export;
using YAT.Domain.Entities;

namespace YAT.app.Export;

public sealed partial class WorksheetExcelExportViewModel : ObservableObject
{
    private const long ProgressThrottleTicks = TimeSpan.TicksPerMillisecond * 40;

    private readonly MainWindowSession _session;
    private readonly Guid _projectId;
    private readonly string _projectName;
    private readonly IReadOnlyList<Worksheet> _worksheets;
    private readonly Worksheet? _targetWorksheet;
    private readonly bool _lockScopeToTarget;
    private readonly Func<string?> _getActiveProjectFilePath;
    private readonly Func<bool> _isSessionValid;
    private readonly IWorksheetExcelExportDialogs _dialogs;
    private readonly Func<Action, Task> _dispatchToUi;

    private CancellationTokenSource? _exportCts;
    private long _exportGeneration;
    private long _lastProgressTimestamp;
    private bool _isExportOperationActive;
    private volatile bool _isClosed;

    internal Task? ActiveExportTask { get; private set; }

    public WorksheetExcelExportViewModel(
        MainWindowSession session,
        Guid projectId,
        string projectName,
        IReadOnlyList<Worksheet> worksheets,
        Worksheet? initialTargetWorksheet,
        bool lockScopeToTarget,
        Func<string?> getActiveProjectFilePath,
        Func<bool> isSessionValid,
        IWorksheetExcelExportDialogs dialogs,
        Func<Action, Task>? dispatchToUi = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(worksheets);
        ArgumentNullException.ThrowIfNull(getActiveProjectFilePath);
        ArgumentNullException.ThrowIfNull(isSessionValid);
        ArgumentNullException.ThrowIfNull(dialogs);

        if (lockScopeToTarget && initialTargetWorksheet is null)
        {
            throw new ArgumentException("A target worksheet is required when scope is locked.", nameof(initialTargetWorksheet));
        }

        _session = session;
        _projectId = projectId;
        _projectName = projectName;
        _worksheets = worksheets;
        _targetWorksheet = initialTargetWorksheet;
        _lockScopeToTarget = lockScopeToTarget;
        _getActiveProjectFilePath = getActiveProjectFilePath;
        _isSessionValid = isSessionValid;
        _dialogs = dialogs;
        _dispatchToUi = dispatchToUi ?? (action => Dispatcher.UIThread.InvokeAsync(action).GetTask());

        _isCurrentScope = initialTargetWorksheet is not null;
        StatusText = "Ready to export.";
        RecalculateSummary();
    }

    private bool _isCurrentScope;

    public bool IsCurrentScope
    {
        get => _isCurrentScope;
        set
        {
            if (_lockScopeToTarget && !value)
            {
                return;
            }

            if (value && _targetWorksheet is null)
            {
                return;
            }

            if (SetProperty(ref _isCurrentScope, value))
            {
                OnPropertyChanged(nameof(IsAllScope));
                RecalculateSummary();
            }
        }
    }

    public bool IsAllScope
    {
        get => !_isCurrentScope;
        set => IsCurrentScope = !value;
    }

    public bool CanChooseScope => !_lockScopeToTarget && _targetWorksheet is not null && !IsExporting && !_isExportOperationActive;

    public bool CanSelectCurrentScope => _targetWorksheet is not null && CanChooseScope;

    public bool CanSelectAllScope => !_lockScopeToTarget && _worksheets.Count > 0 && !IsExporting && !_isExportOperationActive;

    public string TargetDescription => _lockScopeToTarget
        ? $"Target worksheet: {_targetWorksheet!.Name}"
        : _targetWorksheet is not null
            ? $"Current worksheet: {_targetWorksheet.Name}  |  Project: {_projectName}"
            : $"Project: {_projectName} (no active worksheet)";

    [ObservableProperty]
    public partial int ExportedWorksheetCount { get; private set; }

    [ObservableProperty]
    public partial long TotalDataRows { get; private set; }

    [ObservableProperty]
    public partial int MaxColumns { get; private set; }

    [ObservableProperty]
    public partial int EstimatedExcelSheets { get; private set; }

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ValidationMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsExporting { get; private set; }

    [ObservableProperty]
    public partial long ExportedDataRows { get; private set; }

    [ObservableProperty]
    public partial long ProgressTotalRows { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public ExcelExportResult? Result { get; private set; }

    public string? SuccessSummary { get; private set; }

    public double ProgressPercentage =>
        ProgressTotalRows <= 0
            ? (IsExporting ? 0.0 : 100.0)
            : Math.Clamp((double)ExportedDataRows * 100.0 / ProgressTotalRows, 0.0, 100.0);

    public bool CanExport =>
        !_isClosed
        && !_isExportOperationActive
        && !IsExporting
        && ExportedWorksheetCount > 0
        && MaxColumns <= ExcelLimits.MaxColumnsPerSheet;

    public string CancelButtonText => IsExporting ? "Cancel Export" : "Cancel";

    public event EventHandler? RequestClose;

    internal void NotifyWindowClosing()
    {
        _isClosed = true;
        _exportGeneration++;
        try
        {
            _exportCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        NotifyOperationStateChanged();
    }

    private void RecalculateSummary()
    {
        var selected = GetSelectedWorksheets();
        ExportedWorksheetCount = selected.Count;
        TotalDataRows = selected.Sum(w => w.RowCount);
        MaxColumns = selected.Count == 0 ? 0 : selected.Max(w => w.ColumnCount);
        EstimatedExcelSheets = selected.Sum(EstimateSheetsForWorksheet);

        SummaryText = string.Create(
            CultureInfo.InvariantCulture,
            $"Worksheets: {ExportedWorksheetCount:N0}   •   Data rows: {TotalDataRows:N0}   •   Max columns: {MaxColumns:N0}   •   Estimated Excel sheets: {EstimatedExcelSheets:N0}");

        ValidationMessage = ExportedWorksheetCount == 0
            ? "No worksheets are available to export."
            : MaxColumns > ExcelLimits.MaxColumnsPerSheet
                ? $"Selected scope exceeds Excel's maximum of {ExcelLimits.MaxColumnsPerSheet:N0} columns ({MaxColumns:N0})."
                : null;

        OnPropertyChanged(nameof(CanExport));
        ExportCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<Worksheet> GetSelectedWorksheets()
    {
        if (IsCurrentScope)
        {
            return _targetWorksheet is not null ? [_targetWorksheet] : [];
        }

        return _worksheets;
    }

    private static int EstimateSheetsForWorksheet(Worksheet ws)
    {
        if (ws.RowCount <= 0 || ws.ColumnCount <= 0)
        {
            return 1;
        }

        return (int)((ws.RowCount + ExcelLimits.MaxDataRowsPerSheet - 1) / ExcelLimits.MaxDataRowsPerSheet);
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (!CanExport)
        {
            return;
        }

        _isExportOperationActive = true;
        NotifyOperationStateChanged();
        var generation = ++_exportGeneration;

        try
        {
            var scope = IsCurrentScope ? ExcelExportScope.CurrentWorksheet : ExcelExportScope.AllWorksheets;
            var suggestedBase = scope == ExcelExportScope.CurrentWorksheet && _targetWorksheet is not null
                ? _targetWorksheet.Name
                : (string.IsNullOrWhiteSpace(_projectName) ? "YAT_Workbook" : _projectName);
            var suggestedFileName = ExportFileNames.Suggest(suggestedBase, "xlsx");

            var pickedPath = await _dialogs.PickExcelAsync(suggestedFileName);
            if (_isClosed || generation != _exportGeneration || string.IsNullOrWhiteSpace(pickedPath))
            {
                return;
            }

            if (!_isSessionValid())
            {
                await _dialogs.ShowErrorAsync("The active project changed before export could start.");
                return;
            }

            var fullPicked = Path.GetFullPath(pickedPath);
            var validationError = ValidateDestinationSafety(fullPicked);
            if (validationError is not null)
            {
                await _dialogs.ShowErrorAsync(validationError);
                return;
            }

            var destinationPath = WithExcelExtension(fullPicked);
            validationError = ValidateDestinationSafety(destinationPath);
            if (validationError is not null)
            {
                await _dialogs.ShowErrorAsync(validationError);
                return;
            }

            if (File.Exists(destinationPath))
            {
                if (!await _dialogs.ConfirmOverwriteAsync(destinationPath))
                {
                    return;
                }

                if (_isClosed || generation != _exportGeneration)
                {
                    return;
                }

                if (!_isSessionValid())
                {
                    await _dialogs.ShowErrorAsync("The active project changed before export could start.");
                    return;
                }

                validationError = ValidateDestinationSafety(destinationPath);
                if (validationError is not null)
                {
                    await _dialogs.ShowErrorAsync(validationError);
                    return;
                }
            }

            _exportCts = new CancellationTokenSource();
            var token = _exportCts.Token;
            _lastProgressTimestamp = 0;

            IsExporting = true;
            ExportedDataRows = 0;
            ProgressTotalRows = Math.Max(1, TotalDataRows);
            OnPropertyChanged(nameof(ProgressPercentage));
            StatusText = "Preparing export...";
            NotifyOperationStateChanged();

            var progress = new SyncProgress(p => _ = _dispatchToUi(() => ApplyProgress(generation, p)));
            var request = new ExcelExportRequest(
                _projectId,
                scope,
                scope == ExcelExportScope.CurrentWorksheet ? _targetWorksheet?.Id : null,
                destinationPath);

            var exportTask = _session.ExportExcelAsync(request, progress, token);
            ActiveExportTask = exportTask;
            var result = await exportTask;

            // Publication already succeeded: never treat post-publication cancellation as rollback.
            Result = result;
            ExportedDataRows = result.ExportedDataRows;
            ProgressTotalRows = Math.Max(1, result.ExportedDataRows);
            OnPropertyChanged(nameof(ProgressPercentage));

            SuccessSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"Exported {result.ExportedWorksheetCount} worksheet(s) ({result.ExportedDataRows:N0} rows) to '{Path.GetFileName(result.OutputPath)}'.");
            StatusText = SuccessSummary;

            try
            {
                _dialogs.OpenFile(result.OutputPath);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                if (!_isClosed)
                {
                    await _dialogs.ShowErrorAsync(
                        $"Exported to '{Path.GetFileName(result.OutputPath)}', but the file could not be opened automatically: {ex.Message}");
                }
            }

            if (!_isClosed)
            {
                RequestClose?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (Result is not null)
        {
            // Committed publication preserved.
        }
        catch (OperationCanceledException)
        {
            StatusText = "Export canceled.";
        }
        catch (ProjectSessionClosedException)
        {
            StatusText = "Export canceled because the project was closed or replaced.";
        }
        catch (Exception ex) when (ex is ValidationException or EntityNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText = "Export failed.";
            if (!_isClosed)
            {
                await _dialogs.ShowErrorAsync($"Unable to export to Excel: {ex.Message}");
            }
        }
        catch (Exception)
        {
            StatusText = "Export failed.";
            if (!_isClosed)
            {
                await _dialogs.ShowErrorAsync("Unable to export to Excel.");
            }
        }
        finally
        {
            _exportGeneration++;
            _exportCts?.Dispose();
            _exportCts = null;
            ActiveExportTask = null;
            _isExportOperationActive = false;
            IsExporting = false;
            NotifyOperationStateChanged();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsExporting)
        {
            try
            {
                _exportCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            return;
        }

        if (!_isClosed)
        {
            RequestClose?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void ApplyProgress(long generation, ExcelExportProgress p)
    {
        if (_isClosed || generation != _exportGeneration)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var isFinal = p.TotalDataRows > 0 && p.ExportedDataRows >= p.TotalDataRows;
        if (!isFinal && _lastProgressTimestamp != 0 && (now - _lastProgressTimestamp) < ProgressThrottleTicks)
        {
            return;
        }

        _lastProgressTimestamp = now;
        ExportedDataRows = p.ExportedDataRows;
        ProgressTotalRows = Math.Max(1, p.TotalDataRows);
        OnPropertyChanged(nameof(ProgressPercentage));

        StatusText = isFinal
            ? "Finalizing workbook..."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Exporting '{p.CurrentWorksheetName}' ({p.CompletedWorksheets + 1}/{p.TotalWorksheets}) — {p.ExportedDataRows:N0} / {p.TotalDataRows:N0} rows...");
    }

    private string? ValidateDestinationSafety(string destinationPath)
    {
        if (Directory.Exists(destinationPath))
        {
            return "The selected destination is a directory.";
        }

        foreach (var protectedPath in new[] { _getActiveProjectFilePath(), _session.WorkingDatabaseFilePath })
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

    private void NotifyOperationStateChanged()
    {
        OnPropertyChanged(nameof(CanChooseScope));
        OnPropertyChanged(nameof(CanSelectCurrentScope));
        OnPropertyChanged(nameof(CanSelectAllScope));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CancelButtonText));
        ExportCommand.NotifyCanExecuteChanged();
    }

    private sealed class SyncProgress(Action<ExcelExportProgress> onReport) : IProgress<ExcelExportProgress>
    {
        public void Report(ExcelExportProgress value) => onReport(value);
    }
}
