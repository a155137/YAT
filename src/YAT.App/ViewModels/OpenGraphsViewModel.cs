using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YAT.Application.Graphs;
using YAT.app.Graphs.Export;

namespace YAT.app.ViewModels;

// One open graph window in the Graphs list (Task #061 / GM-02): its session identity, title, graph type, source
// worksheet snapshot, and whether it is the graph window last activated. Window operations and snapshot capture are
// supplied by the presenter; nothing here holds or knows about Avalonia windows directly.
public sealed partial class OpenGraphItem : ObservableObject
{
    private Action? _bringToFront;
    private Action? _close;
    private Action<string>? _applyTitle;
    private Func<GraphExportSnapshot>? _captureSnapshot;
    private Func<bool>? _isMinimized;
    private Func<bool>? _batchMinimize;
    private Action? _batchRestore;

    internal OpenGraphItem(
        string title,
        Action bringToFront,
        Action? close = null,
        Action<string>? applyTitle = null,
        Func<GraphExportSnapshot>? captureSnapshot = null,
        GraphType? graphType = null,
        Guid? sourceWorksheetId = null,
        string? sourceWorksheetName = null,
        Func<bool>? isMinimized = null,
        Func<bool>? batchMinimize = null,
        Action? batchRestore = null)
    {
        ArgumentNullException.ThrowIfNull(bringToFront);
        Id = Guid.NewGuid();
        Title = title;
        GraphType = graphType;
        SourceWorksheetId = sourceWorksheetId;
        SourceWorksheetName = sourceWorksheetName ?? string.Empty;
        _bringToFront = bringToFront;
        _close = close;
        _applyTitle = applyTitle;
        _captureSnapshot = captureSnapshot;
        _isMinimized = isMinimized;
        _batchMinimize = batchMinimize;
        _batchRestore = batchRestore;
    }

    public Guid Id { get; }

    public GraphType? GraphType { get; }

    public Guid? SourceWorksheetId { get; }

    public string SourceWorksheetName { get; }

    public string GraphTypeLabel => GraphType is { } type
        ? GraphTypeDefinitions.For(type).DisplayName
        : string.Empty;

    public string MetadataSummary => (GraphTypeLabel, string.IsNullOrWhiteSpace(SourceWorksheetName)) switch
    {
        ("", true) => string.Empty,
        ("", false) => SourceWorksheetName,
        (_, true) => GraphTypeLabel,
        (_, false) => $"{GraphTypeLabel} · {SourceWorksheetName}"
    };

    [ObservableProperty]
    public partial string Title { get; internal set; }

    [ObservableProperty]
    public partial bool IsActive { get; internal set; }

    [ObservableProperty]
    public partial bool IsEditing { get; internal set; }

    [ObservableProperty]
    public partial bool IsBatchMinimized { get; internal set; }

    [ObservableProperty]
    public partial string EditingTitle { get; set; } = string.Empty;

    internal bool IsMinimized => _isMinimized?.Invoke() ?? false;

    internal bool BatchMinimize()
    {
        if (_batchMinimize?.Invoke() != true)
        {
            return false;
        }

        IsBatchMinimized = true;
        return true;
    }

    internal void BatchRestore()
    {
        if (!IsBatchMinimized)
        {
            return;
        }

        _batchRestore?.Invoke();
        IsBatchMinimized = false;
    }

    // Captures an immutable export snapshot on the UI thread from the associated graph window, or null if unavailable.
    public GraphExportSnapshot? CaptureSnapshot() => _captureSnapshot?.Invoke();

    internal void BringToFront() => _bringToFront?.Invoke();

    internal void Close() => _close?.Invoke();

    internal void ApplyTitle(string title) => _applyTitle?.Invoke(title);

    internal void Release()
    {
        _bringToFront = null;
        _close = null;
        _applyTitle = null;
        _captureSnapshot = null;
        _isMinimized = null;
        _batchMinimize = null;
        _batchRestore = null;
    }
}

// The graph windows open now (Task #061 / GM-02), appended in creation order and reorderable per session: a navigator
// and session registry, not a store. Nothing is kept once YAT closes; the windows themselves own their graphs.
public sealed partial class OpenGraphsViewModel : ObservableObject
{
    private Action? _focusMainWindow;

    public OpenGraphsViewModel()
    {
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Header));
            OnPropertyChanged(nameof(HasGraphs));
            NotifyBatchMinimizeStateChanged();
            CloseAllCommand.NotifyCanExecuteChanged();
            MinimizeRestoreAllCommand.NotifyCanExecuteChanged();
        };
    }

    internal void SetFocusMainWindow(Action? focusMainWindow) => _focusMainWindow = focusMainWindow;

    public bool HasBatchMinimizedGraphs => Items.Any(item => item.IsBatchMinimized);

    public string MinimizeRestoreAllButtonText => HasBatchMinimizedGraphs ? "Restore All" : "Minimize All";

    public string MinimizeRestoreAllToolTip => HasBatchMinimizedGraphs
        ? "Restore Batch-Minimized Graphs"
        : "Minimize All Graphs and Focus Main Window";

    private void NotifyBatchMinimizeStateChanged()
    {
        OnPropertyChanged(nameof(HasBatchMinimizedGraphs));
        OnPropertyChanged(nameof(MinimizeRestoreAllButtonText));
        OnPropertyChanged(nameof(MinimizeRestoreAllToolTip));
    }

    public ObservableCollection<OpenGraphItem> Items { get; } = [];

    // "Graphs (12)", or "Graphs" with none open.
    public string Header => Items.Count == 0
        ? "Graphs"
        : string.Create(CultureInfo.InvariantCulture, $"Graphs ({Items.Count})");

    public bool HasGraphs => Items.Count > 0;

    // The graph window last activated, while it is open; the list shows it selected.
    [ObservableProperty]
    public partial OpenGraphItem? ActiveItem { get; private set; }

    // Whether the Graphs list is shown in the main window (View > Graphs); shown to begin with.
    [ObservableProperty]
    public partial bool IsPanelVisible { get; set; } = true;

    // Appends a newly shown graph window to the end of the session list.
    public OpenGraphItem Add(
        string title,
        Action bringToFront,
        Action? close = null,
        Action<string>? applyTitle = null,
        Func<GraphExportSnapshot>? captureSnapshot = null,
        GraphType? graphType = null,
        Guid? sourceWorksheetId = null,
        string? sourceWorksheetName = null,
        Func<bool>? isMinimized = null,
        Func<bool>? batchMinimize = null,
        Action? batchRestore = null)
    {
        var item = new OpenGraphItem(
            title,
            bringToFront,
            close,
            applyTitle,
            captureSnapshot,
            graphType,
            sourceWorksheetId,
            sourceWorksheetName,
            isMinimized,
            batchMinimize,
            batchRestore);
        Items.Add(item);
        return item;
    }

    internal void NotifyItemWindowStateChanged(OpenGraphItem item, bool isMinimized)
    {
        if (!isMinimized && item.IsBatchMinimized)
        {
            item.IsBatchMinimized = false;
            NotifyBatchMinimizeStateChanged();
        }
    }

    // Bidirectional title synchronization: updates the list item and, when an applyTitle callback is registered, syncs
    // the host window title without touching the graph's internal plot title. Preserves list order.
    public void Rename(OpenGraphItem item, string title)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(title);
        if (string.Equals(item.Title, title, StringComparison.Ordinal))
        {
            return;
        }

        item.Title = title;
        item.ApplyTitle(title);
    }

    // Validates and applies a manager-initiated rename (rejecting empty/whitespace titles) without altering plot titles.
    public bool TryRename(OpenGraphItem item, string? newTitle)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(newTitle) || !Items.Contains(item))
        {
            return false;
        }

        Rename(item, newTitle.Trim());
        return true;
    }

    // Reorders an item in the session list, preserving activation state and identity.
    public bool Move(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Items.Count || newIndex < 0 || newIndex >= Items.Count || oldIndex == newIndex)
        {
            return false;
        }

        Items.Move(oldIndex, newIndex);
        return true;
    }

    public bool Move(OpenGraphItem item, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(item);
        var oldIndex = Items.IndexOf(item);
        return oldIndex >= 0 && Move(oldIndex, newIndex);
    }

    // Reorders an item by its stable session Graph ID. Safely returns false if the item was closed mid-drag.
    public bool MoveById(Guid graphId, int newIndex)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Id == graphId)
            {
                return Move(i, newIndex);
            }
        }

        return false;
    }

    // Computes the final ObservableCollection target index when dropping a dragged item before or after a hovered row.
    public static int ComputeDropTargetIndex(int draggedIndex, int hoveredIndex, bool insertAfter, int itemCount)
    {
        if (itemCount <= 1 || draggedIndex < 0 || draggedIndex >= itemCount || hoveredIndex < 0 || hoveredIndex >= itemCount)
        {
            return draggedIndex;
        }

        var insertionSlot = insertAfter ? hoveredIndex + 1 : hoveredIndex;
        if (insertionSlot > draggedIndex)
        {
            insertionSlot--;
        }

        return Math.Clamp(insertionSlot, 0, itemCount - 1);
    }

    public void BeginRename(OpenGraphItem? item)
    {
        if (item is null || !Items.Contains(item))
        {
            return;
        }

        foreach (var other in Items)
        {
            if (!ReferenceEquals(other, item) && other.IsEditing)
            {
                other.IsEditing = false;
                other.EditingTitle = other.Title;
            }
        }

        item.EditingTitle = item.Title;
        item.IsEditing = true;
    }

    public bool CommitRename(OpenGraphItem? item)
    {
        if (item is null || !item.IsEditing)
        {
            return false;
        }

        if (!TryRename(item, item.EditingTitle))
        {
            return false;
        }

        item.IsEditing = false;
        return true;
    }

    public void CancelRename(OpenGraphItem? item)
    {
        if (item is null)
        {
            return;
        }

        item.IsEditing = false;
        item.EditingTitle = item.Title;
    }

    // The window was activated: it alone is marked. List order is preserved.
    public void MarkActive(OpenGraphItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        foreach (var other in Items)
        {
            other.IsActive = ReferenceEquals(other, item);
        }

        ActiveItem = item;
    }

    // The window closed: removes the entry and releases all window delegate references.
    public void Remove(OpenGraphItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.IsBatchMinimized = false;
        Items.Remove(item);
        item.IsActive = false;
        if (ReferenceEquals(ActiveItem, item))
        {
            ActiveItem = null;
        }

        item.Release();
        NotifyBatchMinimizeStateChanged();
    }

    // Minimizes all open non-minimized graph windows and focuses MainWindow, or restores only batch-minimized ones.
    [RelayCommand(CanExecute = nameof(HasGraphs))]
    private void MinimizeRestoreAll()
    {
        if (HasBatchMinimizedGraphs)
        {
            foreach (var item in Items.Where(candidate => candidate.IsBatchMinimized).ToArray())
            {
                item.BatchRestore();
            }
        }
        else
        {
            foreach (var item in Items.ToArray())
            {
                if (!item.IsMinimized)
                {
                    item.BatchMinimize();
                }
            }

            _focusMainWindow?.Invoke();
        }

        NotifyBatchMinimizeStateChanged();
    }

    // Brings the chosen graph's window back: restored, in view and active.
    [RelayCommand]
    private void BringToFront(OpenGraphItem? item) => item?.BringToFront();

    [RelayCommand]
    private void CloseItem(OpenGraphItem? item) => item?.Close();

    [RelayCommand]
    private void TogglePanel() => IsPanelVisible = !IsPanelVisible;

    // Closes every open graph window through its normal window close lifecycle (snapshot avoids mutation while closing).
    [RelayCommand(CanExecute = nameof(HasGraphs))]
    private void CloseAll()
    {
        foreach (var item in Items.ToArray())
        {
            item.Close();
        }
    }

    // Closes and removes all open graph entries associated with worksheetId after committed worksheet deletion.
    // Continues closing remaining entries if an individual window close callback throws; returns false if any failed.
    internal bool CloseForWorksheet(Guid worksheetId)
    {
        var allClean = true;
        foreach (var item in Items.Where(i => i.SourceWorksheetId == worksheetId).ToArray())
        {
            try
            {
                item.Close();
            }
            catch
            {
                allClean = false;
            }
            finally
            {
                if (Items.Contains(item))
                {
                    Remove(item);
                }
            }
        }

        return allClean;
    }
}
