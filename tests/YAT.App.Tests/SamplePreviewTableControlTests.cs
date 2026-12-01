using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;
using YAT.app.ViewModels;
using YAT.app.Views.ImportProfilePreview;

namespace YAT.App.Tests;

public sealed class SamplePreviewTableControlTests
{
    [Fact]
    public void HitTestCoordinates_ResolvesCornerHeadersCellsAndScrolledPositions()
    {
        var bounds = new Size(600, 300);

        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.Corner, -1, -1),
            SamplePreviewTableControl.HitTestCoordinates(new Point(20, 10), bounds, 0, 0, 10, 10));

        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.ColumnHeader, -1, 0),
            SamplePreviewTableControl.HitTestCoordinates(
                new Point(SamplePreviewTableRenderer.RowHeaderWidth + 5, 10), bounds, 0, 0, 10, 10));

        // Scrolled horizontally by 2 columns (2 * 116 = 232) -> col 2
        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.ColumnHeader, -1, 2),
            SamplePreviewTableControl.HitTestCoordinates(
                new Point(SamplePreviewTableRenderer.RowHeaderWidth + 5, 10),
                bounds,
                SamplePreviewTableRenderer.ColumnWidth * 2,
                0,
                10,
                10));

        // Scrolled vertically by 3 rows (3 * 26 = 78) -> row 3
        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.RowHeader, 3, -1),
            SamplePreviewTableControl.HitTestCoordinates(
                new Point(20, SamplePreviewTableRenderer.HeaderHeight + 5),
                bounds,
                0,
                SamplePreviewTableRenderer.RowHeight * 3,
                10,
                10));

        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.Cell, 3, 2),
            SamplePreviewTableControl.HitTestCoordinates(
                new Point(SamplePreviewTableRenderer.RowHeaderWidth + 5, SamplePreviewTableRenderer.HeaderHeight + 5),
                bounds,
                SamplePreviewTableRenderer.ColumnWidth * 2,
                SamplePreviewTableRenderer.RowHeight * 3,
                10,
                10));

        // Out of bounds
        Assert.Equal(
            new SamplePreviewHitResult(SamplePreviewHitArea.None, -1, -1),
            SamplePreviewTableControl.HitTestCoordinates(new Point(-1, 10), bounds, 0, 0, 10, 10));
    }

    [Fact]
    public void ScrollClamping_AndDynamicContextMenus_WorkAcrossUpdatesAndCompositeColumns()
    {
        var openedRows = new List<int>();
        var openedCols = new List<PreviewColumnHeaderModel>();

        using var control = new SamplePreviewTableControl(
            rowNum =>
            {
                openedRows.Add(rowNum);
                return new ContextMenu();
            },
            col =>
            {
                openedCols.Add(col);
                return new ContextMenu();
            });

        control.Width = 400;
        control.Height = 200;
        control.Measure(new Size(400, 200));
        control.Arrange(new Rect(0, 0, 400, 200));

        var cols = Enumerable.Range(0, 20)
            .Select(i => new PreviewColumnHeaderModel(
                i,
                i + 1,
                $"Col_{i}",
                $"Col_{i}",
                IsCompositeExpanded: i is 1 or 2,
                i == 1 ? PreviewColumnRole.Bin : PreviewColumnRole.None,
                i == 1 ? "[BIN] [EXP]" : string.Empty,
                PhysicalColumnIndex: i is 1 or 2 ? 1 : i))
            .ToArray();
        var rows = Enumerable.Range(1, 20)
            .Select(r => new PreviewTableRowModel(r, PreviewRowRole.None, string.Empty, ["A", "B", "C"], false))
            .ToArray();

        control.UpdateSnapshot(cols, rows);
        control.SetScroll(1000, 200);
        Assert.True(control.ScrollX > 0);
        Assert.True(control.ScrollY > 0);

        // Shrink table -> scroll offsets clamp to 0 cleanly
        control.UpdateSnapshot(cols[..1], rows[..1]);
        Assert.Equal(0, control.ScrollX);
        Assert.Equal(0, control.ScrollY);

        // Restore and open composite-expanded column menu -> preserves PhysicalColumnIndex
        control.UpdateSnapshot(cols, rows);
        var menu = control.OpenColumnContextMenuForIndex(2);
        Assert.NotNull(menu);
        var capturedCol = Assert.Single(openedCols);
        Assert.Equal(2, capturedCol.Index);
        Assert.Equal(1, capturedCol.PhysicalColumnIndex);

        var rowMenu = control.OpenRowContextMenuForSourceRow(5);
        Assert.NotNull(rowMenu);
        Assert.Equal([5], openedRows);
    }

    [Fact]
    public void Renderer_DrawsLightDarkAndDpiScaledViewports_AndDisposesCleanly()
    {
        var cols = new[]
        {
            new PreviewColumnHeaderModel(0, 1, "UNIT_ID", "UNIT_ID", false, PreviewColumnRole.Ignored, "[IGN]", 0),
            new PreviewColumnHeaderModel(1, 2, "BIN", "BIN", true, PreviewColumnRole.Bin, "[BIN] [EXP]", 1),
            new PreviewColumnHeaderModel(2, 3, "SITE", "SITE", false, PreviewColumnRole.Site, "[SITE]", 2)
        };
        var rows = new[]
        {
            new PreviewTableRowModel(1, PreviewRowRole.Header, "HDR", ["UNIT_ID", "BIN", "SITE"], false),
            new PreviewTableRowModel(2, PreviewRowRole.DataStart, "DATA", ["1", "01", "0"], false),
            new PreviewTableRowModel(3, PreviewRowRole.Unit, "UNIT", ["", "", ""], false)
        };

        using var renderer = new SamplePreviewTableRenderer();
        foreach (var theme in new[] { SamplePreviewTableTheme.Light, SamplePreviewTableTheme.Dark })
        {
            foreach (var scale in new[] { 1.0f, 2.0f })
            {
                using var bitmap = new SKBitmap((int)(600 * scale), (int)(260 * scale));
                using var canvas = new SKCanvas(bitmap);
                canvas.Scale(scale, scale);
                renderer.Render(canvas, new SKSize(600, 260), cols, rows, 0, 0, theme);
                renderer.Render(canvas, new SKSize(600, 260), cols, rows, 50, 10, theme);
            }
        }

        using var control = new SamplePreviewTableControl(_ => new ContextMenu(), _ => new ContextMenu());
        Assert.False(control.IsRendererDisposed);
        control.Dispose();
        Assert.True(control.IsRendererDisposed);
        control.Dispose(); // idempotent
        Assert.True(control.IsRendererDisposed);
    }
}
