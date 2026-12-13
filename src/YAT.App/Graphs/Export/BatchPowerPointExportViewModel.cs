using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;

namespace YAT.app.Graphs.Export;

public enum BatchExportTheme
{
    Light,
    Dark,
    Current
}

public sealed record BatchSlideLayoutOption(int GraphsPerSlide, string Label);

public sealed record BatchThemeOption(BatchExportTheme Theme, string Label);

public interface IBatchPowerPointExportDialogs
{
    Task<string?> PickPowerPointAsync(string suggestedFileName);
    Task ShowErrorAsync(string message);
    void OpenFile(string path);
}

public sealed partial class BatchGraphSelectionItem : ObservableObject
{
    public BatchGraphSelectionItem(Guid id, string title, string metadataSummary, GraphExportSnapshot snapshot, bool isSelected = true)
    {
        Id = id;
        Title = title;
        MetadataSummary = metadataSummary;
        Snapshot = snapshot;
        IsSelected = isSelected;
    }

    public Guid Id { get; }
    public string Title { get; }
    public string MetadataSummary { get; }
    public GraphExportSnapshot Snapshot { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

// Coordinates batch PowerPoint export: captures immutable snapshots on the UI thread, renders sequentially on a
// background thread, writes atomically via IPowerPointGraphExporter, and prevents concurrent exports.
public sealed partial class BatchPowerPointExportViewModel : ObservableObject
{
    private readonly GraphExportService _exportService;
    private readonly IBatchPowerPointGraphExporter _powerPoint;
    private readonly IBatchPowerPointExportDialogs _dialogs;
    private CancellationTokenSource? _exportCts;
    private long _exportGeneration;
    private bool _isExportOperationActive;
    private volatile bool _isClosed;

    internal Task? ActiveExportTask { get; private set; }

    public BatchPowerPointExportViewModel(
        IReadOnlyList<OpenGraphItem> openGraphs,
        GraphExportService exportService,
        IBatchPowerPointGraphExporter powerPoint,
        IBatchPowerPointExportDialogs dialogs)
    {
        ArgumentNullException.ThrowIfNull(openGraphs);
        ArgumentNullException.ThrowIfNull(exportService);
        ArgumentNullException.ThrowIfNull(powerPoint);
        ArgumentNullException.ThrowIfNull(dialogs);

        _exportService = exportService;
        _powerPoint = powerPoint;
        _dialogs = dialogs;

        Items = [];
        foreach (var graph in openGraphs)
        {
            if (graph.CaptureSnapshot() is { } snapshot)
            {
                var item = new BatchGraphSelectionItem(graph.Id, graph.Title, graph.MetadataSummary, snapshot, isSelected: true);
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(BatchGraphSelectionItem.IsSelected))
                    {
                        NotifySelectionChanged();
                    }
                };
                Items.Add(item);
            }
        }

        SelectedLayout = LayoutOptions[2]; // Default: 4 (2×2)
        SelectedTheme = ThemeOptions[0];   // Default: Light
    }

    public ObservableCollection<BatchGraphSelectionItem> Items { get; }

    public IReadOnlyList<BatchSlideLayoutOption> LayoutOptions { get; } =
    [
        new(1, "1 per slide (1×1)"),
        new(2, "2 per slide (2×1)"),
        new(4, "4 per slide (2×2)"),
        new(6, "6 per slide (3×2)")
    ];

    public IReadOnlyList<BatchThemeOption> ThemeOptions { get; } =
    [
        new(BatchExportTheme.Light, "Light"),
        new(BatchExportTheme.Dark, "Dark"),
        new(BatchExportTheme.Current, "Current")
    ];

    [ObservableProperty]
    public partial BatchSlideLayoutOption SelectedLayout { get; set; }

    [ObservableProperty]
    public partial BatchThemeOption SelectedTheme { get; set; }

    [ObservableProperty]
    public partial string SlideTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OpenAfterExport { get; set; } = true;

    [ObservableProperty]
    public partial bool IsExporting { get; private set; }

    [ObservableProperty]
    public partial int ExportedCount { get; private set; }

    [ObservableProperty]
    public partial int TotalToExport { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public int SelectedCount => Items.Count(i => i.IsSelected);

    public int EstimatedSlideCount
    {
        get
        {
            var selected = SelectedCount;
            if (selected == 0)
            {
                return 0;
            }

            var perSlide = SelectedLayout.GraphsPerSlide;
            return (selected + perSlide - 1) / perSlide;
        }
    }

    public string SummaryText => string.Create(
        CultureInfo.InvariantCulture,
        $"{SelectedCount} graph(s) selected · {EstimatedSlideCount} slide(s) (16:9)");

    public bool CanExport => !_isClosed && !_isExportOperationActive && !IsExporting && SelectedCount > 0;

    public string? LastExportedPath { get; private set; }

    public event EventHandler? RequestClose;

    partial void OnSelectedLayoutChanged(BatchSlideLayoutOption value) => NotifySelectionChanged();

    partial void OnIsExportingChanged(bool value) => NotifyOperationStateChanged();

    private void NotifyOperationStateChanged()
    {
        OnPropertyChanged(nameof(CanExport));
        ExportCommand.NotifyCanExecuteChanged();
        SelectAllCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(EstimatedSlideCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(CanExport));
        ExportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(NotExporting))]
    private void SelectAll()
    {
        foreach (var item in Items)
        {
            item.IsSelected = true;
        }
    }

    [RelayCommand(CanExecute = nameof(NotExporting))]
    private void ClearSelection()
    {
        foreach (var item in Items)
        {
            item.IsSelected = false;
        }
    }

    private bool NotExporting() => !_isClosed && !_isExportOperationActive && !IsExporting;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (_isClosed || _isExportOperationActive || IsExporting)
        {
            return;
        }

        var selected = Items.Where(i => i.IsSelected).Select(i => i.Snapshot).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        _isExportOperationActive = true;
        NotifyOperationStateChanged();
        var generation = ++_exportGeneration;

        try
        {
            var suggestedName = ExportFileNames.Suggest(
                string.IsNullOrWhiteSpace(SlideTitle) ? "YAT_Graphs" : SlideTitle,
                GraphExportController.PowerPointExtension);

            var path = await _dialogs.PickPowerPointAsync(suggestedName);
            if (_isClosed || generation != _exportGeneration || string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var layout = SelectedLayout.GraphsPerSlide;
            var themeChoice = SelectedTheme.Theme;
            var title = string.IsNullOrWhiteSpace(SlideTitle) ? null : SlideTitle.Trim();
            var openAfter = OpenAfterExport;

            var dispatchToUi = CreateUiDispatcher();
            _exportCts = new CancellationTokenSource();
            var token = _exportCts.Token;

            IsExporting = true;
            ExportedCount = 0;
            TotalToExport = selected.Count;
            StatusText = string.Create(CultureInfo.InvariantCulture, $"Exporting 0 / {selected.Count}...");

            var providers = selected
                .Select<GraphExportSnapshot, Func<PowerPointSlideImage>>(snap => () => RenderSlideImage(snap, themeChoice))
                .ToList();

            var options = new BatchPowerPointOptions(layout, title);
            var exportTask = Task.Run(() =>
                _powerPoint.SaveBatch(
                    path,
                    options,
                    providers,
                    (done, total) => dispatchToUi(() => ApplyProgress(generation, done, total)),
                    token),
                token);

            ActiveExportTask = exportTask;
            await exportTask;

            LastExportedPath = path;
            StatusText = "Export complete.";

            if (!_isClosed && openAfter)
            {
                try
                {
                    _dialogs.OpenFile(path);
                }
                catch
                {
                    // Failure to launch PowerPoint must not invalidate a successful export.
                }
            }

            if (!_isClosed)
            {
                RequestClose?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Export canceled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText = "Export failed.";
            if (!_isClosed)
            {
                await _dialogs.ShowErrorAsync($"Unable to export PowerPoint: {ex.Message}");
            }
        }
        catch (Exception)
        {
            StatusText = "Export failed.";
            if (!_isClosed)
            {
                await _dialogs.ShowErrorAsync("Unable to export PowerPoint.");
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

    /// <summary>
    /// Cancels any active export and detaches UI/dialog callbacks when the host window is closing.
    /// Does not dispose the active CancellationTokenSource; <see cref="ExportAsync"/> owns disposal.
    /// </summary>
    public void NotifyWindowClosing()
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

        OnPropertyChanged(nameof(CanExport));
        NotifyOperationStateChanged();
    }

    private void ApplyProgress(long generation, int done, int total)
    {
        if (_isClosed || !IsExporting || generation != _exportGeneration)
        {
            return;
        }

        if (done > ExportedCount)
        {
            ExportedCount = done;
            StatusText = string.Create(CultureInfo.InvariantCulture, $"Exporting {done} / {total}...");
        }
    }

    private static Action<Action> CreateUiDispatcher()
    {
        if (SynchronizationContext.Current is { } syncContext)
        {
            return action => syncContext.Post(_ => action(), null);
        }

        return action =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
        };
    }

    internal PowerPointSlideImage RenderSlideImage(GraphExportSnapshot snapshot, BatchExportTheme themeChoice)
    {
        var resolved = ResolveSnapshotTheme(snapshot, themeChoice);
        var png = _exportService.RenderPng(resolved);
        var bg = resolved.Theme.Background;
        return new PowerPointSlideImage(
            png,
            GraphExportService.ExportWidth,
            GraphExportService.ExportHeight,
            PowerPointGraphExporter.Hex(bg.Red, bg.Green, bg.Blue));
    }

    internal static GraphExportSnapshot ResolveSnapshotTheme(GraphExportSnapshot snapshot, BatchExportTheme themeChoice)
    {
        if (themeChoice == BatchExportTheme.Current)
        {
            return snapshot;
        }

        var targetBase = themeChoice == BatchExportTheme.Dark ? GraphThemes.Dark : GraphThemes.Light;
        var resolvedTheme = targetBase with
        {
            SeriesPalette = snapshot.Theme.SeriesPalette,
            ShowGrid = snapshot.Theme.ShowGrid,
            TitleFontSize = snapshot.Theme.TitleFontSize,
            XAxisTitleFontSize = snapshot.Theme.XAxisTitleFontSize,
            YAxisTitleFontSize = snapshot.Theme.YAxisTitleFontSize,
            XTickLabelFontSize = snapshot.Theme.XTickLabelFontSize,
            YTickLabelFontSize = snapshot.Theme.YTickLabelFontSize,
            LegendFontSize = snapshot.Theme.LegendFontSize,
            StatisticsFontSize = snapshot.Theme.StatisticsFontSize,
            PanelTitleFontSize = snapshot.Theme.PanelTitleFontSize,
            ReferenceLineLabelFontSize = snapshot.Theme.ReferenceLineLabelFontSize
        };
        return new GraphExportSnapshot(snapshot.Frame, snapshot.Plot, resolvedTheme) { Panels = snapshot.Panels };
    }
}
