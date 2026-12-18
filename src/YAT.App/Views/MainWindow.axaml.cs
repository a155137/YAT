using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.app.Composition;
using YAT.app.Graphs.Export;
using YAT.app.ViewModels;

namespace YAT.app.Views;

public partial class MainWindow : Window
{
    private MainWindowShellViewModel? _shell;

    // The shown project's view model (the shell's Project).
    private MainWindowViewModel? _viewModel;

    private bool _closeApproved;
    private bool _closeDecisionRunning;

    // The explorer column's width and minimum while the Project Explorer is hidden; null while it is shown.
    private (GridLength Width, double MinWidth)? _hiddenLeftColumn;
    private GridLength? _hiddenExplorerRow;
    private GridLength? _hiddenGraphsRow;
    private OpenGraphsViewModel? _openGraphs;
    private (Guid GraphId, Point StartPoint)? _pendingGraphDrag;
    private Guid? _draggingGraphId;
    private (int HoveredIndex, bool InsertAfter)? _dropTarget;
    private ListBoxItem? _dropIndicatorContainer;
    private WorksheetViewportDataCoordinator? _viewportCoordinator;
    private WorksheetViewportSessionBridge? _viewportBridge;
    private int _openContextMenuCount;

    public MainWindow()
    {
        InitializeComponent();

        // The list marks Enter handled as it selects; the Graphs list (Task #061) still takes it to bring the graph back.
        GraphsList.AddHandler(KeyDownEvent, OnGraphsListKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    internal WorksheetViewportDataCoordinator? ViewportCoordinator => _viewportCoordinator;

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await AboutWindow.ShowAsync(this);

    // Worksheet shortcuts use the bubbling KeyDown event rather than Window.KeyBindings: key bindings are matched before
    // the focused control sees the key, which would take Ctrl+V or Delete away from text boxes. A focused TextBox
    // handles its own keys first, so these only run when no control handled the gesture.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || _viewModel is not { } viewModel)
        {
            return;
        }

        var hotkeys = this.GetPlatformSettings()?.HotkeyConfiguration;
        if (hotkeys?.Paste.Any(gesture => gesture.Matches(e)) == true)
        {
            e.Handled = TryExecute(viewModel.PasteCommand);
        }
        else if (WorksheetKeyRouting.IsCopyColumnsGesture(hotkeys?.Copy.Any(gesture => gesture.Matches(e)) == true, e.Handled, e.Source))
        {
            e.Handled = TryExecute(viewModel.CopySelectedColumnsCommand);
        }
        else if (WorksheetKeyRouting.IsDeleteColumnsGesture(e.Key, e.KeyModifiers, e.Handled, e.Source))
        {
            e.Handled = TryExecute(viewModel.DeleteSelectedColumnsCommand);
        }
    }

    private static bool TryExecute(System.Windows.Input.ICommand command)
    {
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    // Close requests (File > Exit, title bar, Alt+F4) all run the same lifecycle decision. The first request is cancelled
    // while the asynchronous decision (save prompt, Save As) runs; if closing is approved, the window closes again with
    // the approval set, so the decision runs only once and never loops.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (_closeApproved || _shell is null)
        {
            return;
        }

        e.Cancel = true;
        if (!_closeDecisionRunning)
        {
            _ = DecideCloseAsync(_shell);
        }
    }

    // Install Update (Task #051.C): the same close decision as any close request - the save prompt included. When it lets
    // YAT close, the project is closed and the window will close without asking again.
    internal async Task<bool> CloseForUpdateAsync()
    {
        if (_shell is null || _closeDecisionRunning || _closeApproved)
        {
            return _closeApproved;
        }

        _closeDecisionRunning = true;
        try
        {
            if (!await _shell.RequestCloseAsync())
            {
                return false;
            }

            _closeApproved = true;
            return true;
        }
        finally
        {
            _closeDecisionRunning = false;
        }
    }

    private async Task DecideCloseAsync(MainWindowShellViewModel shell)
    {
        _closeDecisionRunning = true;
        try
        {
            if (await shell.RequestCloseAsync())
            {
                _closeApproved = true;
                Close();
            }
        }
        finally
        {
            _closeDecisionRunning = false;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellPropertyChanged;
            _shell.CreateExcelExportDialogs = null;
            _shell.ShowExcelExportDialogAsync = null;
        }

        if (_openGraphs is not null)
        {
            _openGraphs.PropertyChanged -= OnOpenGraphsPropertyChanged;
            _openGraphs.SetFocusMainWindow(null);
        }

        _shell = DataContext as MainWindowShellViewModel;
        _openGraphs = _shell?.OpenGraphs;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellPropertyChanged;
            _shell.CreateExcelExportDialogs = () => new WorksheetExcelExportWindow.DialogHost(this);
            _shell.ShowExcelExportDialogAsync = exportVm =>
            {
                var win = new WorksheetExcelExportWindow { DataContext = exportVm };
                exportVm.RequestClose += (_, _) => win.Close();
                return win.ShowDialog(this);
            };
        }

        if (_openGraphs is not null)
        {
            _openGraphs.PropertyChanged += OnOpenGraphsPropertyChanged;
            _openGraphs.SetFocusMainWindow(() => Activate());
        }

        AttachProject(_shell?.Project);
        ApplyLeftPanelVisibility();
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowShellViewModel.Project))
        {
            AttachProject(_shell?.Project);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        DetachViewportServices();
        VirtualizedWorksheetGrid.Dispose();
        base.OnClosed(e);
    }

    private void DetachViewportServices()
    {
        if (_viewportCoordinator is not null)
        {
            _viewportCoordinator.ViewportDataChanged -= OnViewportDataChanged;
        }

        _viewportBridge?.Dispose();
        _viewportBridge = null;
        _viewportCoordinator?.Dispose();
        _viewportCoordinator = null;
        VirtualizedWorksheetGrid.Attach(null, null);
    }

    private void OnViewportDataChanged(object? sender, EventArgs e)
    {
        _viewModel?.ReportViewportError(_viewportCoordinator?.LastErrorMessage);
    }

    // Shows another project's view model: the virtualized worksheet coordinator and bridge are rebuilt for it.
    private void AttachProject(MainWindowViewModel? viewModel)
    {
        if (ReferenceEquals(viewModel, _viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ConfirmDeleteWorksheetAsync = null;
        }

        DetachViewportServices();

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.ConfirmDeleteWorksheetAsync = (ws, graphCount) =>
                LifecycleMessageWindow.ConfirmDeleteWorksheetAsync(this, ws.Name, ws.RowCount, ws.ColumnCount, graphCount);
            _viewportCoordinator = new WorksheetViewportDataCoordinator(_viewModel.Session);
            _viewportCoordinator.ViewportDataChanged += OnViewportDataChanged;
            _viewportBridge = new WorksheetViewportSessionBridge(_viewModel, _viewModel.Session, _viewportCoordinator);
            VirtualizedWorksheetGrid.Attach(_viewModel, _viewportCoordinator);
        }

        ApplyLeftPanelVisibility();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.IsProjectPanelVisible):
                ApplyLeftPanelVisibility();
                break;
            case nameof(MainWindowViewModel.SelectedWorksheet):
                // A rename can change the worksheet title in the same layout pass that hides the error bar. Avalonia then
                // re-measures the title while resizing the workspace, but never re-arranges the header (its bounds did
                // not change), so the title kept its previous width and was clipped. Invalidating the header here
                // makes the layout pass arrange it again.
                WorksheetHeader.InvalidateMeasure();
                ScheduleWorkspaceKeyboardFocusCheck();
                break;
        }
    }

    private void OnExplorerContextMenuOpened(object? sender, RoutedEventArgs e)
        => _openContextMenuCount++;

    private void OnExplorerContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (_openContextMenuCount > 0)
        {
            _openContextMenuCount--;
        }

        ScheduleWorkspaceKeyboardFocusCheck();
    }

    private void ScheduleWorkspaceKeyboardFocusCheck()
        => Dispatcher.UIThread.Post(EnsureWorkspaceKeyboardFocus, DispatcherPriority.Loaded);

    // Ensures keyboard focus stays on a live, visible element inside MainWindow after worksheet creation/switching
    // or context-menu dismissal (e.g., when a previously focused grid becomes hidden or a closed PopupRoot held focus).
    private void EnsureWorkspaceKeyboardFocus()
    {
        if (!IsVisible
            || !IsEnabled
            || _closeApproved
            || _closeDecisionRunning
            || _viewModel is null
            || _openContextMenuCount > 0
            || OwnedWindows.Any(window => window.IsActive))
        {
            return;
        }

        var focusManager = FocusManager;
        if (focusManager?.GetFocusedElement() is Control focused
            && ReferenceEquals(TopLevel.GetTopLevel(focused), this)
            && focused.IsEffectivelyVisible
            && focused.IsEffectivelyEnabled)
        {
            return;
        }

        if (_viewModel.HasGridColumns && VirtualizedWorksheetGrid.IsEffectivelyVisible)
        {
            VirtualizedWorksheetGrid.Focus();
            return;
        }

        if (ProjectExplorerTree.IsEffectivelyVisible)
        {
            var container = (_viewModel.ProjectExplorer.SelectedItem is { } selected
                ? ProjectExplorerTree.TreeContainerFromItem(selected)
                : null)
                ?? ProjectExplorerTree.ContainerFromIndex(0);
            if (container is Control target && target.Focus())
            {
                return;
            }
        }

        focusManager?.Focus(null);
    }

    private void OnOpenGraphsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpenGraphsViewModel.IsPanelVisible))
        {
            ApplyLeftPanelVisibility();
        }
        else if (e.PropertyName == nameof(OpenGraphsViewModel.ActiveItem) && _openGraphs?.ActiveItem is { } active)
        {
            // The selection follows the graph last activated; selecting never activates anything (only a click or Enter).
            GraphsList.SelectedItem = active;
        }
    }

    // The left column holds the Project Explorer over the Graphs list (Task #061), each shown or hidden on its own. A
    // hidden one gives its row to the other (and the splitter between them goes), keeping its own (user-resized) height
    // for when it is shown again. Only with both hidden does the column collapse, since it would otherwise leave its width
    // empty; showing either again restores the width and its limits.
    private void ApplyLeftPanelVisibility()
    {
        var explorer = _viewModel?.IsProjectPanelVisible ?? true;
        var graphs = _openGraphs?.IsPanelVisible ?? true;

        _hiddenExplorerRow = Collapse(WorkspaceGrid.RowDefinitions[0], explorer, _hiddenExplorerRow);
        _hiddenGraphsRow = Collapse(WorkspaceGrid.RowDefinitions[2], graphs, _hiddenGraphsRow);
        LeftPanelSplitter.IsVisible = explorer && graphs;
        WorkspaceSplitter.IsVisible = explorer || graphs;
        ApplyLeftColumnVisibility(explorer || graphs);
    }

    // A row of the left column hidden (height 0, its height kept) or shown again (its height back); what is kept now.
    private static GridLength? Collapse(RowDefinition row, bool isVisible, GridLength? hidden)
    {
        if (!isVisible && hidden is null)
        {
            var height = row.Height;
            row.Height = new GridLength(0);
            return height;
        }

        if (isVisible && hidden is { } shown)
        {
            row.Height = shown;
            return null;
        }

        return hidden;
    }

    private void ApplyLeftColumnVisibility(bool isVisible)
    {
        var column = WorkspaceGrid.ColumnDefinitions[0];

        if (!isVisible && _hiddenLeftColumn is null)
        {
            _hiddenLeftColumn = (column.Width, column.MinWidth);
            column.MinWidth = 0;
            column.Width = new GridLength(0);
        }
        else if (isVisible && _hiddenLeftColumn is { } shown)
        {
            _hiddenLeftColumn = null;
            column.Width = shown.Width;
            column.MinWidth = shown.MinWidth;
        }
    }

    // Double-click or Enter on a graph in the Graphs list brings its window back (Task #061 / GM-03).
    private void OnGraphsListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_draggingGraphId is null
            && e.Source is Visual source
            && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<TextBox>(includeSelf: true) is null
            && !(source is StyledElement styled && styled.Classes.Contains("yat-graph-drag-handle"))
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: OpenGraphItem item })
        {
            _openGraphs?.BringToFrontCommand.Execute(item);
        }
    }

    private void OnGraphsListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_draggingGraphId is not null || _pendingGraphDrag is not null))
        {
            e.Handled = true;
            CancelGraphDrag(e.Source as IPointer);
            return;
        }

        if (GraphsList.SelectedItem is not OpenGraphItem item || item.IsEditing)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _openGraphs?.BringToFrontCommand.Execute(item);
        }
        else if (e.Key == Key.F2)
        {
            e.Handled = true;
            BeginGraphRename(item);
        }
    }

    private async void OnExportPptxClick(object? sender, RoutedEventArgs e)
    {
        if (_openGraphs is null || !_openGraphs.HasGraphs)
        {
            return;
        }

        var dialog = new BatchPowerPointExportWindow();
        var vm = new BatchPowerPointExportViewModel(
            _openGraphs.Items,
            new GraphExportService(),
            new PowerPointGraphExporter(),
            new BatchPowerPointExportWindow.DialogHost(dialog));
        vm.RequestClose += (_, _) => dialog.Close();
        dialog.DataContext = vm;
        await dialog.ShowDialog(this);
    }

    private void OnGraphMenuActivateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: OpenGraphItem item })
        {
            _openGraphs?.BringToFrontCommand.Execute(item);
        }
    }

    private void OnGraphMenuRenameClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: OpenGraphItem item })
        {
            BeginGraphRename(item);
        }
    }

    private void OnGraphMenuCloseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: OpenGraphItem item })
        {
            _openGraphs?.CloseItemCommand.Execute(item);
        }
    }

    internal void BeginGraphRename(OpenGraphItem item)
    {
        if (_openGraphs is null)
        {
            return;
        }

        _openGraphs.BeginRename(item);
        if (GraphsList.ContainerFromItem(item) is ListBoxItem container
            && container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } editor)
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    editor.Focus();
                    editor.SelectAll();
                },
                DispatcherPriority.Loaded);
        }
    }

    private void OnGraphRenameEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_openGraphs is null || sender is not TextBox { DataContext: OpenGraphItem item } editor)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (_openGraphs.CommitRename(item) || !item.IsEditing)
                {
                    editor.FindAncestorOfType<ListBoxItem>()?.Focus();
                }

                break;
            case Key.Escape:
                e.Handled = true;
                _openGraphs.CancelRename(item);
                editor.FindAncestorOfType<ListBoxItem>()?.Focus();
                break;
            case Key.Up:
            case Key.Down:
                e.Handled = true;
                break;
        }
    }

    private void OnGraphRenameEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_openGraphs is null || sender is not TextBox { DataContext: OpenGraphItem item } || !item.IsEditing)
        {
            return;
        }

        if (!_openGraphs.CommitRename(item))
        {
            _openGraphs.CancelRename(item);
        }
    }

    private void OnGraphDragHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_openGraphs is null
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || sender is not Control { DataContext: OpenGraphItem item }
            || item.IsEditing)
        {
            return;
        }

        _pendingGraphDrag = (item.Id, e.GetPosition(GraphsList));
        _draggingGraphId = null;
        e.Pointer.Capture(GraphsList);
        e.Handled = true;
    }

    private void OnGraphsListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_openGraphs is null)
        {
            return;
        }

        var pos = e.GetPosition(GraphsList);
        if (_draggingGraphId is null)
        {
            if (_pendingGraphDrag is not { } pending)
            {
                return;
            }

            var delta = pos - pending.StartPoint;
            if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
            {
                return;
            }

            _draggingGraphId = pending.GraphId;
        }

        UpdateDropIndicator(pos);
    }

    private void OnGraphsListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_openGraphs is not null && _draggingGraphId is { } draggedId && _dropTarget is { } target)
        {
            var draggedIndex = -1;
            for (var i = 0; i < _openGraphs.Items.Count; i++)
            {
                if (_openGraphs.Items[i].Id == draggedId)
                {
                    draggedIndex = i;
                    break;
                }
            }

            if (draggedIndex >= 0)
            {
                var targetIndex = OpenGraphsViewModel.ComputeDropTargetIndex(
                    draggedIndex,
                    target.HoveredIndex,
                    target.InsertAfter,
                    _openGraphs.Items.Count);
                _openGraphs.MoveById(draggedId, targetIndex);
            }
        }

        CancelGraphDrag(e.Pointer);
    }

    private void OnGraphsListPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) =>
        CancelGraphDrag(null);

    private void CancelGraphDrag(IPointer? pointer)
    {
        _pendingGraphDrag = null;
        _draggingGraphId = null;
        _dropTarget = null;
        ClearDropIndicator();
        if (pointer?.Captured == GraphsList)
        {
            pointer.Capture(null);
        }
    }

    private void UpdateDropIndicator(Point listPosition)
    {
        ClearDropIndicator();
        if (_openGraphs is null || _openGraphs.Items.Count == 0)
        {
            _dropTarget = null;
            return;
        }

        var hoveredIndex = -1;
        var insertAfter = false;
        ListBoxItem? targetContainer = null;

        for (var i = 0; i < _openGraphs.Items.Count; i++)
        {
            if (GraphsList.ContainerFromIndex(i) is not ListBoxItem container)
            {
                continue;
            }

            var topLeft = container.TranslatePoint(new Point(0, 0), GraphsList);
            if (topLeft is not { } origin)
            {
                continue;
            }

            var top = origin.Y;
            var bottom = top + container.Bounds.Height;
            if (listPosition.Y >= top && listPosition.Y <= bottom)
            {
                hoveredIndex = i;
                insertAfter = listPosition.Y > top + (container.Bounds.Height / 2.0);
                targetContainer = container;
                break;
            }
        }

        if (hoveredIndex < 0)
        {
            // Above first or below last visible item.
            hoveredIndex = listPosition.Y < 0 ? 0 : _openGraphs.Items.Count - 1;
            insertAfter = listPosition.Y >= 0;
            targetContainer = GraphsList.ContainerFromIndex(hoveredIndex) as ListBoxItem;
        }

        _dropTarget = (hoveredIndex, insertAfter);
        if (targetContainer is not null)
        {
            targetContainer.Classes.Add(insertAfter ? "drop-after" : "drop-before");
            _dropIndicatorContainer = targetContainer;
        }
    }

    private void ClearDropIndicator()
    {
        if (_dropIndicatorContainer is not null)
        {
            _dropIndicatorContainer.Classes.Remove("drop-before");
            _dropIndicatorContainer.Classes.Remove("drop-after");
            _dropIndicatorContainer = null;
        }
    }

    // Double-click on a Project Explorer name starts inline rename. Only the name text starts it: the event is handled
    // here so the tree item does not also expand or collapse, while the expander chevron keeps its own behavior.
    private void OnExplorerNameDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is null || sender is not Control { DataContext: ProjectExplorerItem item, Parent: Panel panel })
        {
            return;
        }

        e.Handled = true;
        _viewModel.ProjectExplorer.BeginRename(item);

        if (panel.Children.OfType<TextBox>().FirstOrDefault() is { } editor)
        {
            // The editor becomes visible on the next layout pass; focus it once it can take focus.
            Dispatcher.UIThread.Post(
                () =>
                {
                    editor.Focus();
                    editor.SelectAll();
                },
                DispatcherPriority.Loaded);
        }
    }

    // Enter commits (a rejected name stays in edit mode), Esc cancels. Up/Down are kept from the tree while editing, so
    // they cannot move the tree selection to another item.
    private async void OnExplorerEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || sender is not TextBox { DataContext: ProjectExplorerItem item } editor)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (await _viewModel.ProjectExplorer.CommitRenameAsync(item) || !item.IsEditing)
                {
                    editor.FindAncestorOfType<TreeViewItem>()?.Focus();
                }

                break;
            case Key.Escape:
                e.Handled = true;
                _viewModel.ProjectExplorer.CancelRename(item);
                editor.FindAncestorOfType<TreeViewItem>()?.Focus();
                break;
            case Key.Up:
            case Key.Down:
                e.Handled = true;
                break;
        }
    }

    // Focus loss commits; a rejected name ends editing and restores the current name (the error stays shown).
    private async void OnExplorerEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is TextBox { DataContext: ProjectExplorerItem item })
        {
            await _viewModel.ProjectExplorer.CommitOrCancelRenameAsync(item);
        }
    }
}
