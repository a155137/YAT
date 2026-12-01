using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using YAT.app.ViewModels;

namespace YAT.app.Views.ImportProfilePreview;

internal enum SamplePreviewHitArea
{
    None,
    Corner,
    RowHeader,
    ColumnHeader,
    Cell
}

internal readonly record struct SamplePreviewHitResult(
    SamplePreviewHitArea Area,
    int RowIndex,
    int ColumnIndex);

// Lightweight viewport-rendered Skia preview table for FT-B01C-B.
// Eliminates O(rows * cols) Avalonia control instantiation and creates context menus on demand.
internal sealed class SamplePreviewTableControl : Grid, IDisposable
{
    private readonly SamplePreviewTableCanvas _canvas;
    private readonly ScrollBar _verticalScrollBar;
    private readonly ScrollBar _horizontalScrollBar;
    private bool _syncingScrollBars;

    public SamplePreviewTableControl(
        Func<int, ContextMenu> buildRowContextMenu,
        Func<PreviewColumnHeaderModel, ContextMenu> buildColumnContextMenu)
    {
        ArgumentNullException.ThrowIfNull(buildRowContextMenu);
        ArgumentNullException.ThrowIfNull(buildColumnContextMenu);

        Focusable = true;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        RowDefinitions = new RowDefinitions("*,Auto");

        _canvas = new SamplePreviewTableCanvas(buildRowContextMenu, buildColumnContextMenu);
        SetColumn(_canvas, 0);
        SetRow(_canvas, 0);

        _verticalScrollBar = new ScrollBar
        {
            Name = "TableVerticalScrollBar",
            Orientation = Orientation.Vertical,
            AllowAutoHide = false,
            SmallChange = SamplePreviewTableRenderer.RowHeight,
            LargeChange = SamplePreviewTableRenderer.RowHeight * 8
        };
        SetColumn(_verticalScrollBar, 1);
        SetRow(_verticalScrollBar, 0);

        _horizontalScrollBar = new ScrollBar
        {
            Name = "TableHorizontalScrollBar",
            Orientation = Orientation.Horizontal,
            AllowAutoHide = false,
            SmallChange = 40,
            LargeChange = SamplePreviewTableRenderer.ColumnWidth * 2
        };
        SetColumn(_horizontalScrollBar, 0);
        SetRow(_horizontalScrollBar, 1);

        Children.Add(_canvas);
        Children.Add(_verticalScrollBar);
        Children.Add(_horizontalScrollBar);

        _verticalScrollBar.ValueChanged += (_, e) =>
        {
            if (!_syncingScrollBars)
            {
                _canvas.SetScroll(_canvas.ScrollX, e.NewValue);
            }
        };

        _horizontalScrollBar.ValueChanged += (_, e) =>
        {
            if (!_syncingScrollBars)
            {
                _canvas.SetScroll(e.NewValue, _canvas.ScrollY);
            }
        };

        _canvas.ScrollMetricsChanged += SyncScrollBars;
        SyncScrollBars();
    }

    internal double ScrollX => _canvas.ScrollX;

    internal double ScrollY => _canvas.ScrollY;

    internal bool IsRendererDisposed => _canvas.IsRendererDisposed;

    public void UpdateSnapshot(
        IReadOnlyList<PreviewColumnHeaderModel> columns,
        IReadOnlyList<PreviewTableRowModel> rows,
        bool resetScroll = false) =>
        _canvas.UpdateSnapshot(columns, rows, resetScroll);

    public void SetScroll(double scrollX, double scrollY) => _canvas.SetScroll(scrollX, scrollY);

    internal SamplePreviewHitResult HitTest(Point canvasPoint) => _canvas.HitTestPoint(canvasPoint);

    internal ContextMenu? OpenRowContextMenuForSourceRow(int sourceRowNumber) =>
        _canvas.OpenRowContextMenuForSourceRow(sourceRowNumber);

    internal ContextMenu? OpenColumnContextMenuForIndex(int columnIndex) =>
        _canvas.OpenColumnContextMenuForIndex(columnIndex);

    public void Dispose() => _canvas.Dispose();

    private void SyncScrollBars()
    {
        _syncingScrollBars = true;
        try
        {
            var bodyW = Math.Max(0, _canvas.Bounds.Width - SamplePreviewTableRenderer.RowHeaderWidth);
            var bodyH = Math.Max(0, _canvas.Bounds.Height - SamplePreviewTableRenderer.HeaderHeight);
            var maxX = Math.Max(0, (_canvas.ColumnCount * SamplePreviewTableRenderer.ColumnWidth) - bodyW);
            var maxY = Math.Max(0, (_canvas.RowCount * SamplePreviewTableRenderer.RowHeight) - bodyH);

            _horizontalScrollBar.Minimum = 0;
            _horizontalScrollBar.Maximum = maxX;
            _horizontalScrollBar.ViewportSize = bodyW;
            _horizontalScrollBar.Value = Math.Clamp(_canvas.ScrollX, 0, maxX);
            _horizontalScrollBar.IsEnabled = maxX > 0.5;

            _verticalScrollBar.Minimum = 0;
            _verticalScrollBar.Maximum = maxY;
            _verticalScrollBar.ViewportSize = bodyH;
            _verticalScrollBar.Value = Math.Clamp(_canvas.ScrollY, 0, maxY);
            _verticalScrollBar.IsEnabled = maxY > 0.5;
        }
        finally
        {
            _syncingScrollBars = false;
        }
    }

    internal static SamplePreviewHitResult HitTestCoordinates(
        Point point,
        Size bounds,
        double scrollX,
        double scrollY,
        int columnCount,
        int rowCount)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= bounds.Width || point.Y >= bounds.Height)
        {
            return new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
        }

        var inHeaderY = point.Y < SamplePreviewTableRenderer.HeaderHeight;
        var inRowHeaderX = point.X < SamplePreviewTableRenderer.RowHeaderWidth;

        if (inHeaderY && inRowHeaderX)
        {
            return new SamplePreviewHitResult(SamplePreviewHitArea.Corner, -1, -1);
        }

        if (inHeaderY)
        {
            if (columnCount <= 0)
            {
                return new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
            }

            var colIndex = (int)Math.Floor((point.X - SamplePreviewTableRenderer.RowHeaderWidth + Math.Max(0, scrollX)) / SamplePreviewTableRenderer.ColumnWidth);
            return colIndex >= 0 && colIndex < columnCount
                ? new SamplePreviewHitResult(SamplePreviewHitArea.ColumnHeader, -1, colIndex)
                : new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
        }

        var rowIndex = (int)Math.Floor((point.Y - SamplePreviewTableRenderer.HeaderHeight + Math.Max(0, scrollY)) / SamplePreviewTableRenderer.RowHeight);
        if (rowIndex < 0 || rowIndex >= rowCount)
        {
            return new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
        }

        if (inRowHeaderX)
        {
            return new SamplePreviewHitResult(SamplePreviewHitArea.RowHeader, rowIndex, -1);
        }

        if (columnCount <= 0)
        {
            return new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
        }

        var cellCol = (int)Math.Floor((point.X - SamplePreviewTableRenderer.RowHeaderWidth + Math.Max(0, scrollX)) / SamplePreviewTableRenderer.ColumnWidth);
        return cellCol >= 0 && cellCol < columnCount
            ? new SamplePreviewHitResult(SamplePreviewHitArea.Cell, rowIndex, cellCol)
            : new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1);
    }

    private sealed class SamplePreviewTableCanvas : Control, IDisposable
    {
        private readonly Func<int, ContextMenu> _buildRowContextMenu;
        private readonly Func<PreviewColumnHeaderModel, ContextMenu> _buildColumnContextMenu;
        private RefCountedRenderer? _rendererRef;
        private IReadOnlyList<PreviewColumnHeaderModel> _columns = [];
        private IReadOnlyList<PreviewTableRowModel> _rows = [];
        private double _scrollX;
        private double _scrollY;
        private bool _disposed;

        public SamplePreviewTableCanvas(
            Func<int, ContextMenu> buildRowContextMenu,
            Func<PreviewColumnHeaderModel, ContextMenu> buildColumnContextMenu)
        {
            _buildRowContextMenu = buildRowContextMenu;
            _buildColumnContextMenu = buildColumnContextMenu;
            ClipToBounds = true;
            _rendererRef = new RefCountedRenderer(new SamplePreviewTableRenderer());
        }

        public event Action? ScrollMetricsChanged;

        public double ScrollX => _scrollX;

        public double ScrollY => _scrollY;

        public int ColumnCount => _columns.Count;

        public int RowCount => _rows.Count;

        public bool IsRendererDisposed => _rendererRef is null || _rendererRef.IsDisposed;

        public void UpdateSnapshot(
            IReadOnlyList<PreviewColumnHeaderModel> columns,
            IReadOnlyList<PreviewTableRowModel> rows,
            bool resetScroll)
        {
            if (_disposed)
            {
                return;
            }

            _columns = columns.ToArray();
            _rows = rows.ToArray();
            if (resetScroll)
            {
                _scrollX = 0;
                _scrollY = 0;
            }
            else
            {
                ClampScrollOffsets();
            }

            ScrollMetricsChanged?.Invoke();
            InvalidateVisual();
        }

        public void SetScroll(double scrollX, double scrollY)
        {
            if (_disposed)
            {
                return;
            }

            var prevX = _scrollX;
            var prevY = _scrollY;
            _scrollX = scrollX;
            _scrollY = scrollY;
            ClampScrollOffsets();

            if (Math.Abs(_scrollX - prevX) > 0.01 || Math.Abs(_scrollY - prevY) > 0.01)
            {
                ScrollMetricsChanged?.Invoke();
                InvalidateVisual();
            }
        }

        public SamplePreviewHitResult HitTestPoint(Point point) =>
            HitTestCoordinates(point, Bounds.Size, _scrollX, _scrollY, _columns.Count, _rows.Count);

        public ContextMenu? OpenRowContextMenuForSourceRow(int sourceRowNumber)
        {
            if (_disposed)
            {
                return null;
            }

            var menu = _buildRowContextMenu(sourceRowNumber);
            OpenTransientMenu(menu);
            return menu;
        }

        public ContextMenu? OpenColumnContextMenuForIndex(int columnIndex)
        {
            if (_disposed || columnIndex < 0 || columnIndex >= _columns.Count)
            {
                return null;
            }

            var menu = _buildColumnContextMenu(_columns[columnIndex]);
            OpenTransientMenu(menu);
            return menu;
        }

        private void OpenTransientMenu(ContextMenu menu)
        {
            ContextMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(ContextMenu, menu))
                {
                    ContextMenu = null;
                }
            };
            menu.Open(this);
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            ClampScrollOffsets();
            ScrollMetricsChanged?.Invoke();
            InvalidateVisual();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (_disposed)
            {
                return;
            }

            var horizontal = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);
            var nextX = _scrollX;
            var nextY = _scrollY;

            if (horizontal)
            {
                var delta = Math.Abs(e.Delta.X) > 0.001 ? e.Delta.X : e.Delta.Y;
                nextX -= delta * 60.0;
            }
            else
            {
                nextY -= e.Delta.Y * (SamplePreviewTableRenderer.RowHeight * 3);
            }

            SetScroll(nextX, nextY);
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (_disposed || !e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                return;
            }

            var hit = HitTestPoint(e.GetPosition(this));
            if (hit.Area == SamplePreviewHitArea.ColumnHeader && hit.ColumnIndex >= 0 && hit.ColumnIndex < _columns.Count)
            {
                OpenColumnContextMenuForIndex(hit.ColumnIndex);
                e.Handled = true;
            }
            else if (hit.Area == SamplePreviewHitArea.RowHeader && hit.RowIndex >= 0 && hit.RowIndex < _rows.Count)
            {
                OpenRowContextMenuForSourceRow(_rows[hit.RowIndex].SourceRowNumber);
                e.Handled = true;
            }
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = new Rect(Bounds.Size);
            if (bounds.Width <= 0 || bounds.Height <= 0 || _disposed)
            {
                return;
            }

            var rendererRef = _rendererRef;
            if (rendererRef is null || !rendererRef.TryAddRef())
            {
                rendererRef = new RefCountedRenderer(new SamplePreviewTableRenderer());
                _rendererRef = rendererRef;
                if (!rendererRef.TryAddRef())
                {
                    return;
                }
            }

            context.Custom(new DrawOperation(
                bounds,
                rendererRef,
                _columns,
                _rows,
                _scrollX,
                _scrollY,
                SamplePreviewTableTheme.For(ActualThemeVariant)));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ContextMenu = null;
            var current = Interlocked.Exchange(ref _rendererRef, null);
            current?.Release();
        }

        private void ClampScrollOffsets()
        {
            var bodyW = Math.Max(0, Bounds.Width - SamplePreviewTableRenderer.RowHeaderWidth);
            var bodyH = Math.Max(0, Bounds.Height - SamplePreviewTableRenderer.HeaderHeight);
            var maxX = Math.Max(0, (_columns.Count * SamplePreviewTableRenderer.ColumnWidth) - bodyW);
            var maxY = Math.Max(0, (_rows.Count * SamplePreviewTableRenderer.RowHeight) - bodyH);
            _scrollX = Math.Clamp(_scrollX, 0, maxX);
            _scrollY = Math.Clamp(_scrollY, 0, maxY);
        }

        private sealed class RefCountedRenderer(SamplePreviewTableRenderer renderer)
        {
            private int _refCount = 1;

            public SamplePreviewTableRenderer Renderer { get; } = renderer;

            public bool IsDisposed => Volatile.Read(ref _refCount) == 0;

            public bool TryAddRef()
            {
                while (true)
                {
                    var current = Volatile.Read(ref _refCount);
                    if (current <= 0)
                    {
                        return false;
                    }

                    if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                    {
                        return true;
                    }
                }
            }

            public void Release()
            {
                if (Interlocked.Decrement(ref _refCount) == 0)
                {
                    Renderer.Dispose();
                }
            }
        }

        private sealed class DrawOperation(
            Rect bounds,
            RefCountedRenderer rendererRef,
            IReadOnlyList<PreviewColumnHeaderModel> columns,
            IReadOnlyList<PreviewTableRowModel> rows,
            double scrollX,
            double scrollY,
            SamplePreviewTableTheme theme) : ICustomDrawOperation
        {
            private int _disposed;

            public Rect Bounds { get; } = bounds;

            public bool HitTest(Point p) => Bounds.Contains(p);

            public void Render(ImmediateDrawingContext context)
            {
                if (Volatile.Read(ref _disposed) != 0 || rendererRef.IsDisposed)
                {
                    return;
                }

                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature)
                {
                    return;
                }

                using var lease = feature.Lease();
                rendererRef.Renderer.Render(
                    lease.SkCanvas,
                    new SKSize((float)Bounds.Width, (float)Bounds.Height),
                    columns,
                    rows,
                    scrollX,
                    scrollY,
                    theme);
            }

            public bool Equals(ICustomDrawOperation? other) => false;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    rendererRef.Release();
                }
            }
        }
    }
}
