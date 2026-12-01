using Avalonia.Styling;
using SkiaSharp;
using YAT.app.ViewModels;
using YAT.app.Views.WorksheetGrid;

namespace YAT.app.Views.ImportProfilePreview;

internal sealed record SamplePreviewTableTheme(
    WorksheetTheme Base,
    SKColor RowHeaderTint,
    SKColor RowDataStartTint,
    SKColor RowOptionalTint,
    SKColor ColumnBinTint,
    SKColor ColumnSiteTint,
    SKColor ColumnIgnoredTint,
    SKColor ColumnConflictTint)
{
    public static SamplePreviewTableTheme Light { get; } = Create(WorksheetTheme.Light);

    public static SamplePreviewTableTheme Dark { get; } = Create(WorksheetTheme.Dark);

    public static SamplePreviewTableTheme For(ThemeVariant? variant) =>
        variant == ThemeVariant.Dark ? Dark : Light;

    private static SamplePreviewTableTheme Create(WorksheetTheme baseTheme) => new(
        baseTheme,
        RowHeaderTint: new SKColor(0x00, 0x78, 0xD4, 0x28),
        RowDataStartTint: new SKColor(0x10, 0x7C, 0x10, 0x26),
        RowOptionalTint: new SKColor(0xC6, 0x7E, 0x00, 0x24),
        ColumnBinTint: new SKColor(0x10, 0x7C, 0x10, 0x24),
        ColumnSiteTint: new SKColor(0x00, 0x78, 0xD4, 0x24),
        ColumnIgnoredTint: new SKColor(0x80, 0x80, 0x80, 0x22),
        ColumnConflictTint: new SKColor(0xD1, 0x34, 0x38, 0x30));

    public SKColor GetRowTint(PreviewRowRole role) => role switch
    {
        PreviewRowRole.Header => RowHeaderTint,
        PreviewRowRole.DataStart => RowDataStartTint,
        PreviewRowRole.Unit or PreviewRowRole.Target or PreviewRowRole.Lsl or PreviewRowRole.Usl => RowOptionalTint,
        _ => SKColors.Transparent
    };

    public SKColor GetColumnTint(PreviewColumnRole role) => role switch
    {
        PreviewColumnRole.Bin => ColumnBinTint,
        PreviewColumnRole.Site => ColumnSiteTint,
        PreviewColumnRole.Ignored => ColumnIgnoredTint,
        PreviewColumnRole.Conflict => ColumnConflictTint,
        _ => SKColors.Transparent
    };
}

// Lightweight viewport-only Skia renderer for the FT Profile Builder sample preview table.
// Reuses WorksheetTextRenderer and WorksheetTheme without coupling to MainWindowViewModel.
internal sealed class SamplePreviewTableRenderer : IDisposable
{
    public const double RowHeaderWidth = 92.0;
    public const double ColumnWidth = 116.0;
    public const double HeaderHeight = 32.0;
    public const double RowHeight = 26.0;
    private const float CellHorizontalPadding = 6f;

    private readonly WorksheetTextRenderer _textRenderer = new();
    private readonly SKTypeface _regularTypeface;
    private readonly SKTypeface _boldTypeface;
    private readonly SKFont _cellFont;
    private readonly SKFont _boldFont;
    private readonly SKPaint _fillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = false };
    private readonly SKPaint _strokePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = false };
    private readonly SKPaint _textPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private int _disposed;

    public SamplePreviewTableRenderer()
    {
        _regularTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        _boldTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? _regularTypeface;
        _cellFont = new SKFont(_regularTypeface, 11.5f);
        _boldFont = new SKFont(_boldTypeface, 11.5f);
    }

    public void Render(
        SKCanvas canvas,
        SKSize viewportSize,
        IReadOnlyList<PreviewColumnHeaderModel> columns,
        IReadOnlyList<PreviewTableRowModel> rows,
        double scrollX,
        double scrollY,
        SamplePreviewTableTheme theme)
    {
        if (Volatile.Read(ref _disposed) != 0 || viewportSize.Width <= 0 || viewportSize.Height <= 0)
        {
            return;
        }

        canvas.Clear(theme.Base.Background);

        var rowHeaderW = (float)RowHeaderWidth;
        var colW = (float)ColumnWidth;
        var headerH = (float)HeaderHeight;
        var rowH = (float)RowHeight;
        var bodyW = Math.Max(0f, viewportSize.Width - rowHeaderW);
        var bodyH = Math.Max(0f, viewportSize.Height - headerH);

        var firstCol = columns.Count == 0 || bodyW <= 0
            ? 0
            : Math.Clamp((int)Math.Floor(Math.Max(0, scrollX) / ColumnWidth), 0, columns.Count);
        var lastCol = columns.Count == 0 || bodyW <= 0
            ? 0
            : Math.Clamp((int)Math.Floor((Math.Max(0, scrollX) + bodyW) / ColumnWidth) + 1, firstCol, columns.Count);

        var firstRow = rows.Count == 0 || bodyH <= 0
            ? 0
            : Math.Clamp((int)Math.Floor(Math.Max(0, scrollY) / RowHeight), 0, rows.Count);
        var lastRow = rows.Count == 0 || bodyH <= 0
            ? 0
            : Math.Clamp((int)Math.Floor((Math.Max(0, scrollY) + bodyH) / RowHeight) + 1, firstRow, rows.Count);

        _strokePaint.Color = theme.Base.GridLine;
        _textPaint.Color = theme.Base.Text;

        var cellMetrics = _cellFont.Metrics;
        var cellTextOffsetY = ((rowH - (cellMetrics.Descent - cellMetrics.Ascent)) * 0.5f) - cellMetrics.Ascent;
        var headerTextOffsetY = ((headerH - (cellMetrics.Descent - cellMetrics.Ascent)) * 0.5f) - cellMetrics.Ascent;

        // 1. Visible data cells
        if (bodyW > 0 && bodyH > 0 && firstRow < lastRow && firstCol < lastCol)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(rowHeaderW, headerH, viewportSize.Width, viewportSize.Height));

            for (var r = firstRow; r < lastRow; r++)
            {
                var row = rows[r];
                var cellTop = headerH + (float)((r * RowHeight) - scrollY);
                var cellBottom = cellTop + rowH;
                var rowTint = theme.GetRowTint(row.AssignedRole);
                var maxCols = Math.Min(lastCol, Math.Max(columns.Count, row.Cells.Count));

                for (var c = firstCol; c < maxCols; c++)
                {
                    var cellLeft = rowHeaderW + (float)((c * ColumnWidth) - scrollX);
                    var cellRight = cellLeft + colW;

                    var cellTint = row.AssignedRole != PreviewRowRole.None
                        ? rowTint
                        : (c < columns.Count ? theme.GetColumnTint(columns[c].AssignedRole) : SKColors.Transparent);

                    if (cellTint.Alpha > 0)
                    {
                        _fillPaint.Color = cellTint;
                        canvas.DrawRect(cellLeft, cellTop, colW, rowH, _fillPaint);
                    }

                    canvas.DrawLine(cellRight - 0.5f, cellTop, cellRight - 0.5f, cellBottom, _strokePaint);
                    canvas.DrawLine(cellLeft, cellBottom - 0.5f, cellRight, cellBottom - 0.5f, _strokePaint);

                    if (c < row.Cells.Count && !string.IsNullOrEmpty(row.Cells[c]))
                    {
                        _textRenderer.DrawClippedText(
                            canvas,
                            row.Cells[c].AsSpan(),
                            cellLeft + CellHorizontalPadding,
                            cellTop + cellTextOffsetY,
                            Math.Max(0f, colW - (CellHorizontalPadding * 2f)),
                            SKTextAlign.Left,
                            _cellFont,
                            _textPaint);
                    }
                }
            }

            canvas.Restore();
        }

        // 2. Frozen row headers
        if (bodyH > 0 && firstRow < lastRow)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(0, headerH, rowHeaderW, viewportSize.Height));

            for (var r = firstRow; r < lastRow; r++)
            {
                var row = rows[r];
                var cellTop = headerH + (float)((r * RowHeight) - scrollY);
                var cellBottom = cellTop + rowH;

                _fillPaint.Color = theme.Base.RowNumberBackground;
                canvas.DrawRect(0, cellTop, rowHeaderW, rowH, _fillPaint);

                var rowTint = theme.GetRowTint(row.AssignedRole);
                if (rowTint.Alpha > 0)
                {
                    _fillPaint.Color = rowTint;
                    canvas.DrawRect(0, cellTop, rowHeaderW, rowH, _fillPaint);
                }

                canvas.DrawLine(rowHeaderW - 0.5f, cellTop, rowHeaderW - 0.5f, cellBottom, _strokePaint);
                canvas.DrawLine(0, cellBottom - 0.5f, rowHeaderW, cellBottom - 0.5f, _strokePaint);

                var label = string.IsNullOrEmpty(row.RoleBadgeText)
                    ? row.SourceRowNumber.ToString()
                    : $"{row.SourceRowNumber} [{row.RoleBadgeText}]";

                _textRenderer.DrawClippedText(
                    canvas,
                    label.AsSpan(),
                    CellHorizontalPadding,
                    cellTop + cellTextOffsetY,
                    Math.Max(0f, rowHeaderW - (CellHorizontalPadding * 2f)),
                    SKTextAlign.Left,
                    row.AssignedRole != PreviewRowRole.None ? _boldFont : _cellFont,
                    _textPaint);
            }

            canvas.Restore();
        }

        // 3. Frozen column headers
        if (bodyW > 0 && firstCol < lastCol)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(rowHeaderW, 0, viewportSize.Width, headerH));

            for (var c = firstCol; c < lastCol; c++)
            {
                var col = columns[c];
                var colLeft = rowHeaderW + (float)((c * ColumnWidth) - scrollX);
                var colRight = colLeft + colW;

                _fillPaint.Color = theme.Base.HeaderBackground;
                canvas.DrawRect(colLeft, 0, colW, headerH, _fillPaint);

                var colTint = theme.GetColumnTint(col.AssignedRole);
                if (colTint.Alpha > 0)
                {
                    _fillPaint.Color = colTint;
                    canvas.DrawRect(colLeft, 0, colW, headerH, _fillPaint);
                }

                canvas.DrawLine(colRight - 0.5f, 0, colRight - 0.5f, headerH, _strokePaint);
                canvas.DrawLine(colLeft, headerH - 0.5f, colRight, headerH - 0.5f, _strokePaint);

                var headerLabel = string.IsNullOrEmpty(col.RoleBadgeText)
                    ? col.DisplayHeader
                    : $"{col.DisplayHeader} {col.RoleBadgeText}";

                _textRenderer.DrawClippedText(
                    canvas,
                    headerLabel.AsSpan(),
                    colLeft + CellHorizontalPadding,
                    headerTextOffsetY,
                    Math.Max(0f, colW - (CellHorizontalPadding * 2f)),
                    SKTextAlign.Left,
                    col.AssignedRole != PreviewColumnRole.None ? _boldFont : _cellFont,
                    _textPaint);
            }

            canvas.Restore();
        }

        // 4. Frozen top-left corner
        _fillPaint.Color = theme.Base.HeaderBackground;
        canvas.DrawRect(0, 0, rowHeaderW, headerH, _fillPaint);
        canvas.DrawLine(rowHeaderW - 0.5f, 0, rowHeaderW - 0.5f, headerH, _strokePaint);
        canvas.DrawLine(0, headerH - 0.5f, rowHeaderW, headerH - 0.5f, _strokePaint);

        _textPaint.Color = theme.Base.HeaderText;
        _textRenderer.DrawClippedText(
            canvas,
            "Row".AsSpan(),
            CellHorizontalPadding,
            headerTextOffsetY,
            Math.Max(0f, rowHeaderW - (CellHorizontalPadding * 2f)),
            SKTextAlign.Left,
            _boldFont,
            _textPaint);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _textRenderer.Dispose();
        _cellFont.Dispose();
        _boldFont.Dispose();
        _boldTypeface.Dispose();
        _regularTypeface.Dispose();
        _fillPaint.Dispose();
        _strokePaint.Dispose();
        _textPaint.Dispose();
    }
}
