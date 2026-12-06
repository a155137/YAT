using System.ComponentModel;
using YAT.Application.Queries;
using YAT.app.ViewModels;

namespace YAT.app.Composition;

// Isolated bridge connecting MainWindowViewModel + MainWindowSession lifecycle events
// to WorksheetViewportDataCoordinator without modifying MainWindowViewModel or MainWindow.
internal sealed class WorksheetViewportSessionBridge : IDisposable
{
    private readonly MainWindowViewModel _viewModel;
    private readonly MainWindowSession _session;
    private readonly WorksheetViewportDataCoordinator _coordinator;
    private Guid? _lastWorksheetId;
    private bool _pendingInvalidation;
    private bool _disposed;

    public WorksheetViewportSessionBridge(
        MainWindowViewModel viewModel,
        MainWindowSession session,
        WorksheetViewportDataCoordinator coordinator)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _session.ProjectModified += OnProjectModified;

        SyncFromViewModel();
    }

    public void SyncFromViewModel()
    {
        if (_disposed)
        {
            return;
        }

        var ws = _viewModel.SelectedWorksheet;
        if (ws is null)
        {
            _lastWorksheetId = null;
            _pendingInvalidation = false;
            _coordinator.Clear();
            return;
        }

        if (_lastWorksheetId != ws.Id)
        {
            _lastWorksheetId = ws.Id;
            _pendingInvalidation = false;
            if (_viewModel.IsGridLoading)
            {
                _coordinator.Clear();
                return;
            }
        }

        if (_viewModel.IsGridLoading)
        {
            return;
        }

        if (_viewModel.SelectedWorksheetColumns is { } columns)
        {
            var rowOffset = _viewModel.GridRowOffset;
            var totalRowCount = _viewModel.TotalRowCount;
            var pageRowCount = rowOffset >= totalRowCount
                ? 0
                : (int)Math.Min(MainWindowSession.GridPageSize, totalRowCount - rowOffset);
            var metadata = new WorksheetPageMetadata(
                ws.Id,
                totalRowCount,
                rowOffset,
                pageRowCount,
                columns.ToArray());
            _pendingInvalidation = false;
            _coordinator.ApplyPageMetadata(metadata);
            return;
        }

        _pendingInvalidation = false;
        _coordinator.SetWorksheet(ws.Id, _viewModel.GridRowOffset);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedWorksheet)
            or nameof(MainWindowViewModel.GridRowOffset)
            or nameof(MainWindowViewModel.IsGridLoading)
            or nameof(MainWindowViewModel.GridColumns))
        {
            SyncFromViewModel();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsBusy)
            && !_viewModel.IsBusy
            && _pendingInvalidation
            && !_disposed
            && _lastWorksheetId is not null)
        {
            _pendingInvalidation = false;
            _coordinator.InvalidateData();
        }
    }

    private void OnProjectModified(object? sender, EventArgs e)
    {
        if (_disposed || _lastWorksheetId is null)
        {
            return;
        }

        if (_viewModel.IsBusy)
        {
            _pendingInvalidation = true;
            return;
        }

        _pendingInvalidation = false;
        _coordinator.InvalidateData();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _session.ProjectModified -= OnProjectModified;
    }
}
