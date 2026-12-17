using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using YAT.Application.Graphs;
using YAT.app.Graphs;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;

namespace YAT.app.Views;

// Opens graphs as windows of the desktop application. The graph window is not modal: the user keeps working in the main
// window while it is open.
//
// The presenter carries the export workflow factory to every graph window it opens, so the windows never build their
// own export dependencies.
//
// The windows of one request - a graph for each of several variables - open one step apart, down and to the right, so
// each can be seen and picked; the first opens where a graph window always opens.
//
// Every window it opens is listed in the Graphs list (Task #061) while it is open: under its title as it changes, marked while
// it is the graph last activated, and brought back - restored, moved into view, activated - when it is chosen there.
public sealed class AvaloniaGraphWindowPresenter : IGraphWindowPresenter
{
    // Short monotonic window during which Win32 taskbar restoration of the owner window may spontaneously un-minimize
    // owned graph windows that were explicitly minimized beforehand (REL-100B-R01).
    internal const long OwnerRestoreSuppressionMs = 350;

    private readonly Window _owner;
    private readonly IGraphExportWorkflowFactory _exports;
    private readonly IGraphPaletteLibraryAccess? _palettes;
    private readonly OpenGraphsViewModel? _openGraphs;
    private readonly List<TrackedGraphWindow> _trackedWindows = [];
    private readonly Func<long> _clockTicks;
    private bool _ownerSubscribed;
    private bool _ownerIsMinimized;
    private long _suppressOwnerRestoreUntilTick;
    private bool _reassertScheduled;

    private sealed class TrackedGraphWindow(Window window, OpenGraphItem item, WindowState preMinimizeState)
    {
        public Window Window { get; } = window;
        public OpenGraphItem Item { get; } = item;
        public WindowState PreMinimizeState { get; set; } = preMinimizeState;
        public bool MinimizedBeforeOwnerMinimized { get; set; }
        public bool ExplicitRestoreInProgress { get; set; }
    }

    // palettes: the user's palettes, offered by every graph window's Edit Appearance... (Task #050).
    // openGraphs: the Graphs list the windows are listed in (Task #061); none lists them nowhere.
    public AvaloniaGraphWindowPresenter(
        Window owner,
        IGraphExportWorkflowFactory exports,
        IGraphPaletteLibraryAccess? palettes = null,
        OpenGraphsViewModel? openGraphs = null)
        : this(owner, exports, palettes, openGraphs, () => Environment.TickCount64)
    {
    }

    internal AvaloniaGraphWindowPresenter(
        Window owner,
        IGraphExportWorkflowFactory exports,
        IGraphPaletteLibraryAccess? palettes,
        OpenGraphsViewModel? openGraphs,
        Func<long> clockTicks)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(exports);
        ArgumentNullException.ThrowIfNull(clockTicks);
        _owner = owner;
        _exports = exports;
        _palettes = palettes;
        _openGraphs = openGraphs;
        _clockTicks = clockTicks;
        _ownerIsMinimized = _owner.WindowState == WindowState.Minimized;
    }

    // How far each further window of a request opens from the one before it, in layout units.
    internal const int CascadeStep = 24;

    public void ShowGraph(
        GraphPresentationState graph,
        IGraphPlotRenderer? plot,
        int cascade = 0,
        IReadOnlyList<GraphPanel>? panels = null,
        GraphWindowSource? source = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentOutOfRangeException.ThrowIfNegative(cascade);

        var window = new GraphWindow(graph, plot, _exports, _palettes, panels);
        if (cascade > 0)
        {
            // Placed first where every graph window is placed (centred on its owner), then moved along.
            window.Opened += (_, _) =>
            {
                var step = (int)Math.Round(cascade * CascadeStep * window.DesktopScaling);
                window.Position = new PixelPoint(window.Position.X + step, window.Position.Y + step);
            };
        }

        if (_openGraphs is { } openGraphs)
        {
            List(openGraphs, window, graph.Definition.GraphType, source);
        }

        window.Show(_owner);
    }

    private void EnsureOwnerSubscribed()
    {
        if (_ownerSubscribed)
        {
            return;
        }

        _ownerSubscribed = true;
        _ownerIsMinimized = _owner.WindowState == WindowState.Minimized;
        _owner.PropertyChanged += OnOwnerPropertyChanged;
        _owner.Closed += OnOwnerClosed;
    }

    private void OnOwnerClosed(object? sender, EventArgs e)
    {
        if (!_ownerSubscribed)
        {
            return;
        }

        _ownerSubscribed = false;
        _owner.PropertyChanged -= OnOwnerPropertyChanged;
        _owner.Closed -= OnOwnerClosed;
        _trackedWindows.Clear();
    }

    private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty)
        {
            return;
        }

        var current = _owner.WindowState;
        if (current == WindowState.Minimized)
        {
            if (!_ownerIsMinimized)
            {
                _ownerIsMinimized = true;
                foreach (var entry in _trackedWindows)
                {
                    entry.MinimizedBeforeOwnerMinimized = entry.Window.WindowState == WindowState.Minimized;
                }
            }

            return;
        }

        if (_ownerIsMinimized && current is WindowState.Normal or WindowState.Maximized)
        {
            _ownerIsMinimized = false;
            _suppressOwnerRestoreUntilTick = _clockTicks() + OwnerRestoreSuppressionMs;
            ReassertPreMinimizedGraphWindows();

            if (!_reassertScheduled && Dispatcher.UIThread.CheckAccess())
            {
                _reassertScheduled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _reassertScheduled = false;
                    ReassertPreMinimizedGraphWindows();
                }, DispatcherPriority.Background);
            }
        }
    }

    private bool IsSuppressingOwnerRestore() =>
        _ownerIsMinimized || _clockTicks() <= _suppressOwnerRestoreUntilTick;

    private void ReassertPreMinimizedGraphWindows()
    {
        var reassertedAny = false;
        foreach (var entry in _trackedWindows)
        {
            if (entry.MinimizedBeforeOwnerMinimized
                && !entry.ExplicitRestoreInProgress
                && entry.Window.WindowState != WindowState.Minimized)
            {
                entry.Window.WindowState = WindowState.Minimized;
                reassertedAny = true;
            }
        }

        if (reassertedAny && _owner.WindowState != WindowState.Minimized)
        {
            _owner.Activate();
        }
    }

    // Listed from now until it closes, under its title as it changes and marked whenever it is activated.
    // All window event subscriptions are explicitly detached when the window closes.
    private void List(
        OpenGraphsViewModel openGraphs,
        GraphWindow window,
        GraphType graphType,
        GraphWindowSource? source) =>
        TrackWindow(openGraphs, window, window.CaptureExportSnapshot, graphType, source);

    internal OpenGraphItem TrackWindow(
        OpenGraphsViewModel openGraphs,
        Window window,
        Func<Graphs.Export.GraphExportSnapshot>? captureSnapshot,
        GraphType graphType,
        GraphWindowSource? source = null)
    {
        EnsureOwnerSubscribed();

        var initialState = window.WindowState == WindowState.Minimized ? WindowState.Normal : window.WindowState;
        TrackedGraphWindow? tracked = null;
        OpenGraphItem? item = null;

        item = openGraphs.Add(
            Title(window),
            () =>
            {
                if (tracked is not null)
                {
                    tracked.ExplicitRestoreInProgress = true;
                    tracked.MinimizedBeforeOwnerMinimized = false;
                }

                try
                {
                    BringToFront(window, tracked?.PreMinimizeState ?? initialState);
                    if (item is not null)
                    {
                        openGraphs.NotifyItemWindowStateChanged(item, isMinimized: false);
                    }
                }
                finally
                {
                    if (tracked is not null)
                    {
                        tracked.ExplicitRestoreInProgress = false;
                    }
                }
            },
            window.Close,
            title => window.Title = title,
            captureSnapshot,
            graphType,
            source?.WorksheetId,
            source?.WorksheetName,
            isMinimized: () => window.WindowState == WindowState.Minimized,
            batchMinimize: () =>
            {
                if (window.WindowState == WindowState.Minimized)
                {
                    return false;
                }

                if (tracked is not null)
                {
                    tracked.PreMinimizeState = window.WindowState;
                    tracked.MinimizedBeforeOwnerMinimized = _ownerIsMinimized;
                }

                window.WindowState = WindowState.Minimized;
                return true;
            },
            batchRestore: () =>
            {
                if (tracked is not null)
                {
                    tracked.ExplicitRestoreInProgress = true;
                    tracked.MinimizedBeforeOwnerMinimized = false;
                }

                try
                {
                    if (window.WindowState == WindowState.Minimized)
                    {
                        RestoreFromMinimized(window, tracked?.PreMinimizeState ?? initialState);
                    }
                }
                finally
                {
                    if (tracked is not null)
                    {
                        tracked.ExplicitRestoreInProgress = false;
                    }
                }
            });

        tracked = new TrackedGraphWindow(window, item, initialState);
        _trackedWindows.Add(tracked);

        EventHandler<AvaloniaPropertyChangedEventArgs>? onPropertyChanged = null;
        EventHandler? onActivated = null;
        EventHandler? onClosed = null;

        onPropertyChanged = (_, e) =>
        {
            if (e.Property == Window.TitleProperty)
            {
                openGraphs.Rename(item, Title(window));
            }
            else if (e.Property == Window.WindowStateProperty)
            {
                if (window.WindowState is WindowState.Normal or WindowState.Maximized)
                {
                    if (!tracked.ExplicitRestoreInProgress
                        && tracked.MinimizedBeforeOwnerMinimized
                        && IsSuppressingOwnerRestore())
                    {
                        window.WindowState = WindowState.Minimized;
                        return;
                    }

                    tracked.MinimizedBeforeOwnerMinimized = false;
                    tracked.PreMinimizeState = window.WindowState;
                    openGraphs.NotifyItemWindowStateChanged(item, isMinimized: false);
                }
            }
        };
        onActivated = (_, _) => openGraphs.MarkActive(item);
        onClosed = (_, _) =>
        {
            window.PropertyChanged -= onPropertyChanged;
            window.Activated -= onActivated;
            window.Closed -= onClosed;
            _trackedWindows.Remove(tracked);
            openGraphs.Remove(item);
        };

        window.PropertyChanged += onPropertyChanged;
        window.Activated += onActivated;
        window.Closed += onClosed;
        return item;
    }

    private static string Title(Window window) => window.Title ?? string.Empty;

    private static void RestoreFromMinimized(Window window, WindowState targetState)
    {
        window.WindowState = targetState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        if (window.WindowState == WindowState.Normal
            && (window.Screens.ScreenFromWindow(window) ?? (window.Owner is WindowBase owner ? window.Screens.ScreenFromWindow(owner) : null) ?? window.Screens.Primary) is { } screen)
        {
            var size = PixelSize.FromSize(window.FrameSize ?? window.ClientSize, window.DesktopScaling);
            var position = GraphWindowPlacement.IntoView(new PixelRect(window.Position, size), screen.WorkingArea);
            if (position != window.Position)
            {
                window.Position = position;
            }
        }
    }

    // A window chosen in the Graphs list: restored if minimized, moved into its screen's working area if it lies beyond it
    // (GraphWindowPlacement), then activated - in that order, since activating alone leaves a minimized window minimized
    // and an off-screen one out of sight.
    internal static void BringToFront(Window window, WindowState preMinimizeState = WindowState.Normal)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            RestoreFromMinimized(window, preMinimizeState);
        }
        else if (window.WindowState == WindowState.Normal
            && (window.Screens.ScreenFromWindow(window) ?? (window.Owner is WindowBase owner ? window.Screens.ScreenFromWindow(owner) : null) ?? window.Screens.Primary) is { } screen)
        {
            var size = PixelSize.FromSize(window.FrameSize ?? window.ClientSize, window.DesktopScaling);
            var position = GraphWindowPlacement.IntoView(new PixelRect(window.Position, size), screen.WorkingArea);
            if (position != window.Position)
            {
                window.Position = position;
            }
        }

        window.Activate();
    }
}
