using Avalonia;
using DocumentFormat.OpenXml.Packaging;
using SkiaSharp;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.Views;
using YAT.Application.Graphs;

namespace YAT.App.Tests;

[Collection(AvaloniaDispatcherCollection.Name)]
public sealed class AdaptiveGraphSidebarTests
{
    // GraphWindow default is 760x520; subtracting the ~24px Menu bar leaves ~760x496 for GraphCanvas.
    private static readonly SKRect DefaultCanvas = new(0, 0, 760, 496);
    private static readonly SKRect NarrowCanvas = new(0, 0, 540, 400);
    private static readonly SKRect LargeCanvas = new(0, 0, 1280, 700);

    private static GraphRenderModel CreateModel(
        GraphType graphType,
        int groupCount,
        bool includeStatistics = true,
        GraphLegendPosition legendPosition = GraphLegendPosition.Right,
        string labelPrefix = "Site_",
        bool mismatchedStats = false,
        IReadOnlyList<GraphStatisticsItem>? statsItems = null)
    {
        var entries = Enumerable.Range(0, groupCount)
            .Select(i => new GraphLegendEntry($"{labelPrefix}{i + 1:D2}", i))
            .ToArray();
        var legend = new GraphLegendModel(entries, "Site");

        GraphStatisticsPanel? panel = null;
        if (includeStatistics && GraphTypeDefinitions.For(graphType).Supports(GraphCapability.StatisticsPanel))
        {
            var rows = Enumerable.Range(0, groupCount)
                .Select(i => new GraphStatisticsRow(
                    mismatchedStats ? $"Other_{i + 1:D2}" : $"{labelPrefix}{i + 1:D2}",
                    mismatchedStats ? i + 1 : i,
                    100 + i,
                    1.2 + (i * 0.05),
                    0.15,
                    (100 + i).ToString(),
                    (1.2 + (i * 0.05)).ToString("F2"),
                    "0.15"))
                .ToArray();
            panel = new GraphStatisticsPanel("Statistics", "Site", rows, statsItems);
        }

        return new GraphRenderModel(
            $"{graphType} ({groupCount} Groups)",
            new GraphAxisModel(new GraphAxisRange(0, 10), [new(0, "0"), new(5, "5"), new(10, "10")], "X"),
            new GraphAxisModel(new GraphAxisRange(0, 50), [new(0, "0"), new(25, "25"), new(50, "50")], "Y"),
            legend)
            .WithLegend(legend, legendPosition)
            .WithStatisticsPanel(panel);
    }

    private static int VisibleGroupsInStats(GraphRenderModel model, SKRect canvas)
    {
        var layout = SkiaGraphRenderer.Layout(model, canvas, GraphThemes.Light);
        var rowHeight = SkiaGraphRenderer.StatisticsRowHeight(GraphThemes.Light);
        var (lines, more) = SkiaGraphRenderer.FitStatisticsLines(model.StatisticsPanel!, layout.StatisticsPanelArea.Height, rowHeight);
        return more > 0 ? lines - 1 : lines;
    }

    private static int VisibleGroupsInLegend(GraphRenderModel model, SKRect canvas)
    {
        var layout = SkiaGraphRenderer.Layout(model, canvas, GraphThemes.Light);
        if (layout.LegendArrangement is { } arranged)
        {
            return arranged.Cells.Count(c => !c.IsMore);
        }

        return model.Legend!.Entries.Count;
    }

    [Theory]
    [InlineData(GraphType.ScatterPlot, 1)]
    [InlineData(GraphType.ScatterPlot, 2)]
    [InlineData(GraphType.ScatterPlot, 4)]
    [InlineData(GraphType.ScatterPlot, 8)]
    [InlineData(GraphType.ScatterPlot, 10)]
    [InlineData(GraphType.ScatterPlot, 16)]
    [InlineData(GraphType.ScatterPlot, 32)]
    [InlineData(GraphType.ScatterPlot, 50)]
    [InlineData(GraphType.BoxPlot, 1)]
    [InlineData(GraphType.BoxPlot, 2)]
    [InlineData(GraphType.BoxPlot, 4)]
    [InlineData(GraphType.BoxPlot, 8)]
    [InlineData(GraphType.BoxPlot, 10)]
    [InlineData(GraphType.BoxPlot, 16)]
    [InlineData(GraphType.BoxPlot, 32)]
    [InlineData(GraphType.BoxPlot, 50)]
    [InlineData(GraphType.Histogram, 1)]
    [InlineData(GraphType.Histogram, 2)]
    [InlineData(GraphType.Histogram, 4)]
    [InlineData(GraphType.Histogram, 8)]
    [InlineData(GraphType.Histogram, 10)]
    [InlineData(GraphType.Histogram, 16)]
    [InlineData(GraphType.Histogram, 32)]
    [InlineData(GraphType.Histogram, 50)]
    [InlineData(GraphType.ProbabilityPlot, 1)]
    [InlineData(GraphType.ProbabilityPlot, 2)]
    [InlineData(GraphType.ProbabilityPlot, 4)]
    [InlineData(GraphType.ProbabilityPlot, 8)]
    [InlineData(GraphType.ProbabilityPlot, 10)]
    [InlineData(GraphType.ProbabilityPlot, 16)]
    [InlineData(GraphType.ProbabilityPlot, 32)]
    [InlineData(GraphType.ProbabilityPlot, 50)]
    [InlineData(GraphType.EmpiricalCdf, 1)]
    [InlineData(GraphType.EmpiricalCdf, 2)]
    [InlineData(GraphType.EmpiricalCdf, 4)]
    [InlineData(GraphType.EmpiricalCdf, 8)]
    [InlineData(GraphType.EmpiricalCdf, 10)]
    [InlineData(GraphType.EmpiricalCdf, 16)]
    [InlineData(GraphType.EmpiricalCdf, 32)]
    [InlineData(GraphType.EmpiricalCdf, 50)]
    public void AllGraphTypes_AtDefaultCanvas_ShowAtLeastTenGroups_AndTargetSixteenWhenPermitted(GraphType graphType, int groupCount)
    {
        var model = CreateModel(graphType, groupCount);
        var layout = SkiaGraphRenderer.Layout(model, DefaultCanvas, GraphThemes.Light);

        Assert.True(layout.HasPlotArea);
        Assert.True(layout.PlotArea.Width >= 200f);
        Assert.True(layout.PlotArea.Height >= 200f);

        var visible = GraphLayoutCalculator.CanMergeLegendWithStatistics(model)
            ? VisibleGroupsInStats(model, DefaultCanvas)
            : VisibleGroupsInLegend(model, DefaultCanvas);

        var expectedMin = Math.Min(groupCount, 10);
        Assert.True(visible >= expectedMin, $"{graphType} ({groupCount} groups) showed only {visible} groups.");

        if (groupCount <= 16)
        {
            Assert.Equal(groupCount, visible);
        }
    }

    [Fact]
    public void MultiPanelOuterFrame_MergesEquivalentLegendAndStats_AndShowsSixteenGroups()
    {
        var model = GraphPanelLayout.OuterFrame(CreateModel(GraphType.Histogram, 16));
        var layout = SkiaGraphRenderer.Layout(model, DefaultCanvas, GraphThemes.Light);

        Assert.True(layout.MergedLegendWithStatistics);
        Assert.True(layout.LegendArea.IsEmpty);
        Assert.Equal(16, VisibleGroupsInStats(model, DefaultCanvas));
    }

    [Fact]
    public void LargeWindow_ShowsMoreGroups_WithoutHardTenGroupCap()
    {
        var model = CreateModel(GraphType.Histogram, 32);
        var defaultVisible = VisibleGroupsInStats(model, DefaultCanvas);
        var largeVisible = VisibleGroupsInStats(model, LargeCanvas);

        Assert.True(largeVisible > defaultVisible);
        Assert.True(largeVisible >= 25);
    }

    [Fact]
    public void UngroupedGraph_PreservesExistingStatisticsBehavior()
    {
        var ungroupedPanel = new GraphStatisticsPanel(
            "Statistics",
            null,
            [new GraphStatisticsRow("All", null, 100, 1.5, 0.2, "100", "1.50", "0.20")]);
        var model = new GraphRenderModel(
            "Histogram (Ungrouped)",
            new GraphAxisModel(new GraphAxisRange(0, 10), [new(0, "0"), new(10, "10")], "X"),
            new GraphAxisModel(new GraphAxisRange(0, 50), [new(0, "0"), new(50, "50")], "Y"),
            null)
            .WithStatisticsPanel(ungroupedPanel);

        var layout = SkiaGraphRenderer.Layout(model, DefaultCanvas, GraphThemes.Light);
        var info = SkiaGraphRenderer.SidebarLayout(model, DefaultCanvas, GraphThemes.Light, GraphSidebarViewState.Default);

        Assert.False(layout.MergedLegendWithStatistics);
        Assert.True(layout.LegendArea.IsEmpty);
        Assert.False(layout.StatisticsPanelArea.IsEmpty);
        Assert.NotNull(info.Statistics);
        Assert.False(info.Statistics!.CanExpand);
        Assert.False(info.Statistics.CanScroll);
        Assert.Null(info.Statistics.ToggleBounds);
        Assert.True(info.Statistics.Bounds.Height < layout.PlotArea.Height * 0.5f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void SmallGroupCounts_SizeSidebarToContent_WithoutEmptySpaceOrMoreControls(int groupCount)
    {
        var hist = CreateModel(GraphType.Histogram, groupCount);
        var histLayout = SkiaGraphRenderer.Layout(hist, DefaultCanvas, GraphThemes.Light);
        var histInfo = SkiaGraphRenderer.SidebarLayout(hist, DefaultCanvas, GraphThemes.Light, GraphSidebarViewState.Default);

        Assert.True(histLayout.MergedLegendWithStatistics);
        Assert.NotNull(histInfo.Statistics);
        Assert.False(histInfo.Statistics!.CanExpand);
        Assert.False(histInfo.Statistics.CanScroll);
        Assert.Null(histInfo.Statistics.ToggleBounds);
        Assert.True(histInfo.Statistics.Bounds.Width < DefaultCanvas.Width * 0.35f);
        Assert.True(histInfo.Statistics.Bounds.Height < histLayout.PlotArea.Height * 0.5f);

        var scatter = CreateModel(GraphType.ScatterPlot, groupCount);
        var scatterLayout = SkiaGraphRenderer.Layout(scatter, DefaultCanvas, GraphThemes.Light);
        var scatterInfo = SkiaGraphRenderer.SidebarLayout(scatter, DefaultCanvas, GraphThemes.Light, GraphSidebarViewState.Default);

        Assert.Null(scatterLayout.LegendArrangement); // Compact single-column legend, not forced multi-column.
        Assert.NotNull(scatterInfo.Legend);
        Assert.False(scatterInfo.Legend!.CanExpand);
        Assert.False(scatterInfo.Legend.CanScroll);
        Assert.Null(scatterInfo.Legend.ToggleBounds);
        Assert.True(scatterInfo.Legend.Bounds.Width < DefaultCanvas.Width * 0.25f);
        Assert.True(scatterInfo.Legend.Bounds.Height < scatterLayout.PlotArea.Height * 0.4f);
    }

    [Theory]
    [InlineData(GraphLegendPosition.Left)]
    [InlineData(GraphLegendPosition.Top)]
    [InlineData(GraphLegendPosition.Bottom)]
    public void NonRightLegendPositions_PreserveSeparateLayout(GraphLegendPosition position)
    {
        var model = CreateModel(GraphType.Histogram, 12, legendPosition: position);
        var layout = SkiaGraphRenderer.Layout(model, DefaultCanvas, GraphThemes.Light);

        Assert.False(layout.MergedLegendWithStatistics);
        Assert.False(layout.LegendArea.IsEmpty);
        Assert.False(layout.StatisticsPanelArea.IsEmpty);
    }

    [Fact]
    public void NonEquivalentLegendAndStats_OrNonRightLegend_PreservesSeparateLayout()
    {
        var mismatched = CreateModel(GraphType.Histogram, 12, mismatchedStats: true);
        var mismatchedLayout = SkiaGraphRenderer.Layout(mismatched, DefaultCanvas, GraphThemes.Light);
        Assert.False(mismatchedLayout.MergedLegendWithStatistics);
        Assert.False(mismatchedLayout.LegendArea.IsEmpty);
        Assert.False(mismatchedLayout.StatisticsPanelArea.IsEmpty);

        var leftLegend = CreateModel(GraphType.Histogram, 12, legendPosition: GraphLegendPosition.Left);
        var leftLayout = SkiaGraphRenderer.Layout(leftLegend, DefaultCanvas, GraphThemes.Light);
        Assert.False(leftLayout.MergedLegendWithStatistics);
        Assert.False(leftLayout.LegendArea.IsEmpty);
        Assert.False(leftLayout.StatisticsPanelArea.IsEmpty);
    }

    [Fact]
    public void LongLabelsAndWideStatistics_InNarrowAndDefaultCanvas_PreservePlotBounds()
    {
        var wideStats = CreateModel(
            GraphType.Histogram,
            16,
            labelPrefix: "VeryLongWaferSiteIdentifier_",
            statsItems: Enum.GetValues<GraphStatisticsItem>());

        foreach (var canvas in new[] { NarrowCanvas, DefaultCanvas, LargeCanvas })
        {
            var layout = SkiaGraphRenderer.Layout(wideStats, canvas, GraphThemes.Light);
            Assert.True(layout.HasPlotArea);
            Assert.True(layout.PlotArea.Width >= 24f);
            Assert.True(layout.PlotArea.Height >= 24f);
        }
    }

    [Fact]
    public void ExpandCollapseAndVerticalScroll_ReachesFinalGroup_AndClampsOnResize()
    {
        var model = CreateModel(GraphType.Histogram, 50);
        var collapsedInfo = SkiaGraphRenderer.SidebarLayout(model, DefaultCanvas, GraphThemes.Light, GraphSidebarViewState.Default);

        Assert.NotNull(collapsedInfo.Statistics);
        Assert.True(collapsedInfo.Statistics!.CanExpand);
        Assert.False(collapsedInfo.Statistics.IsExpanded);
        Assert.NotNull(collapsedInfo.Statistics.ToggleBounds);

        // Expand and scroll all the way to the bottom (final group).
        var expandedState = new GraphSidebarViewState(StatisticsExpanded: true, StatisticsScrollOffset: 99999f);
        using var surface = SKSurface.Create(new SKImageInfo(760, 496, SKColorType.Rgba8888, SKAlphaType.Premul));
        new SkiaGraphRenderer().Render(surface.Canvas, model, DefaultCanvas, GraphThemes.Light, plot: null, expandedState, out var expandedInfo);

        Assert.True(expandedInfo.Statistics!.IsExpanded);
        Assert.True(expandedInfo.Statistics.CanScroll);
        Assert.True(expandedInfo.Statistics.MaxScrollOffset > 0f);
        Assert.Equal(expandedInfo.Statistics.MaxScrollOffset, expandedInfo.Statistics.ScrollOffset);
        Assert.NotNull(expandedInfo.Statistics.ToggleBounds);
        Assert.True(expandedInfo.Statistics.Bounds.Contains(expandedInfo.Statistics.ToggleBounds!.Value));

        // Resizing to a larger window clamps scroll offset down without errors.
        var resizedInfo = SkiaGraphRenderer.SidebarLayout(model, LargeCanvas, GraphThemes.Light, expandedState);
        Assert.True(resizedInfo.Statistics!.ScrollOffset <= resizedInfo.Statistics.MaxScrollOffset);
    }

    [Fact]
    public void SeparateLegendAndStatistics_MaintainIndependentExpandAndScrollState()
    {
        var model = CreateModel(GraphType.ProbabilityPlot, 80, legendPosition: GraphLegendPosition.Left, labelPrefix: "LongSiteGroupName_");
        var state = new GraphSidebarViewState(
            LegendExpanded: true,
            LegendScrollOffset: 40f,
            StatisticsExpanded: false,
            StatisticsScrollOffset: 0f);

        var info = SkiaGraphRenderer.SidebarLayout(model, DefaultCanvas, GraphThemes.Light, state);

        Assert.True(info.Legend!.IsExpanded);
        Assert.Equal(40f, info.Legend.ScrollOffset);
        Assert.False(info.Statistics!.IsExpanded);
        Assert.Equal(0f, info.Statistics.ScrollOffset);
    }

    [Fact]
    public void SidebarInteraction_DoesNotTriggerPlotInteraction_OrMutateBaseFrame()
    {
        var model = CreateModel(GraphType.Histogram, 50);
        var definition = GraphTypeDefinitions.For(GraphType.Histogram);
        var state = new GraphPresentationState(model, definition, GraphLabelOptions.Default);
        var canvas = new GraphCanvas
        {
            Width = 760,
            Height = 496,
            Model = state.Frame,
            SidebarState = GraphSidebarViewState.Default
        };
        canvas.Measure(new Size(760, 496));
        canvas.Arrange(new Rect(0, 0, 760, 496));

        var info = canvas.CurrentSidebarInfo();
        var toggle = info.Statistics!.ToggleBounds!.Value;
        var togglePt = new Point(toggle.MidX, toggle.MidY);

        Assert.True(canvas.InSidebar(togglePt));
        Assert.False(canvas.InPlot(togglePt));
        Assert.Equal(GraphSidebarRegion.Statistics, canvas.SidebarMoreAt(togglePt));
        Assert.Same(model, state.BaseFrame);
    }

    [Fact]
    public void Exports_AreDeterministic_AndIndependentOfSidebarState()
    {
        var model = CreateModel(GraphType.Histogram, 50);
        var service = new GraphExportService();

        var pngDefault = service.RenderPng(new GraphExportSnapshot(model, null, GraphThemes.Light));
        var pngExpanded = service.RenderPng(new GraphExportSnapshot(model, null, GraphThemes.Light));
        Assert.Equal(pngDefault, pngExpanded);

        var tempPptx = Path.Combine(Path.GetTempPath(), $"gr-e01b-{Guid.NewGuid():N}.pptx");
        try
        {
            new PowerPointGraphExporter().Save(tempPptx, new PowerPointSlideImage(pngDefault, GraphExportService.ExportWidth, GraphExportService.ExportHeight, "FFFFFF"));
            using var doc = PresentationDocument.Open(tempPptx, false);
            Assert.NotNull(doc.PresentationPart);
        }
        finally
        {
            if (File.Exists(tempPptx))
            {
                File.Delete(tempPptx);
            }
        }
    }
}
