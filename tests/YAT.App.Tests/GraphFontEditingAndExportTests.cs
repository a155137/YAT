using DocumentFormat.OpenXml.Packaging;
using SkiaSharp;
using YAT.Analytics.Statistics;
using YAT.Application.Graphs;
using YAT.app.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.Domain.Enums;
using YAT.Infrastructure.Settings;

namespace YAT.App.Tests;

public class GraphFontEditingAndExportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "yat-font-e02cd-" + Guid.NewGuid().ToString("N"));

    private static string ArtifactDir => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "gr-e02c-d"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GraphColumnInfo Col(string name, WorksheetDataType type = WorksheetDataType.Numeric) =>
        new(Guid.NewGuid(), name, type);

    private static (GraphPresentationState State, IGraphPlotRenderer Plot) BuildProbabilityState(bool withStats = false)
    {
        var values = Enumerable.Range(1, 80)
            .Select(i => 10.0 + NormalDistribution.InverseCdf(i / 81.0) * 0.4)
            .ToArray();
        var groups = new StringGroupData(Col("Site", WorksheetDataType.String), values.Select((_, i) => (string?)$"S{(i % 2) + 1}").ToArray());
        var model = new ProbabilityPlotRenderModelBuilder().Build(
            new UnivariateGraphData(GraphType.ProbabilityPlot, Guid.NewGuid(), Col("Vth"), values, groups),
            new ProbabilityPlotLabels("Vth", "Site"),
            Token)!;

        var frame = model.Frame.WithReferenceLines([
            new GraphReferenceLine(GraphReferenceAxis.X, 10.0, "Target", GraphReferenceLineKind.Target)
        ]);
        if (withStats)
        {
            frame = frame.WithStatisticsPanel(new GraphStatisticsPanel(
                "Statistics",
                "Site",
                [
                    new GraphStatisticsRow("S1", 0, 40, 10.0, 0.4, "40", "10.00", "0.40"),
                    new GraphStatisticsRow("S2", 1, 40, 10.0, 0.4, "40", "10.00", "0.40")
                ]));
        }

        var state = new GraphPresentationState(
            frame,
            GraphTypeDefinitions.For(GraphType.ProbabilityPlot),
            GraphLabelOptions.Default,
            GraphAxisRangeOptions.Default,
            GraphLegendOptions.Default,
            GraphStatisticsOptions.Default,
            GraphAppearanceOptions.Default);

        return (state, new ProbabilityPlotRenderer(model));
    }

    [Theory]
    [InlineData(BatchExportTheme.Current)]
    [InlineData(BatchExportTheme.Light)]
    [InlineData(BatchExportTheme.Dark)]
    public void BatchExportPreservesAllNineCustomFontSizesAcrossAllThemeModes(BatchExportTheme themeChoice)
    {
        var (state, plot) = BuildProbabilityState();
        var customFonts = new GraphFontSizes(24f, 15f, 16f, 13f, 14f, 15f, 12.5f, 19f, 13.5f);
        var updated = state.WithAppearance(new GraphAppearanceOptions(FontSizes: customFonts));
        var resolvedTheme = GraphAppearance.Resolve(GraphThemes.Light, updated.AppearanceOptions);
        var snapshot = new GraphExportSnapshot(updated.Frame, plot, resolvedTheme);

        var exportSnap = BatchPowerPointExportViewModel.ResolveSnapshotTheme(snapshot, themeChoice);
        Assert.Equal(24f, exportSnap.Theme.TitleFontSize);
        Assert.Equal(15f, exportSnap.Theme.EffectiveXAxisTitleFontSize);
        Assert.Equal(16f, exportSnap.Theme.EffectiveYAxisTitleFontSize);
        Assert.Equal(13f, exportSnap.Theme.EffectiveXTickLabelFontSize);
        Assert.Equal(14f, exportSnap.Theme.EffectiveYTickLabelFontSize);
        Assert.Equal(15f, exportSnap.Theme.EffectiveLegendFontSize);
        Assert.Equal(12.5f, exportSnap.Theme.EffectiveStatisticsFontSize);
        Assert.Equal(19f, exportSnap.Theme.EffectivePanelTitleFontSize);
        Assert.Equal(13.5f, exportSnap.Theme.EffectiveReferenceLineLabelFontSize);
    }

    [Fact]
    public void BatchPowerPointExportEmbedsExactCustomizedFontRenderingAfterPostCreationEdit()
    {
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(ArtifactDir);
        var (state, plot) = BuildProbabilityState();

        // Simulate post-creation font edit
        var customFonts = new GraphFontSizes(Title: 26f, XAxisTitle: 17f, YAxisTitle: 18f, YTickLabel: 15f, Legend: 15f);
        var updated = state.WithAppearance(new GraphAppearanceOptions(FontSizes: customFonts));
        var theme = GraphAppearance.Resolve(GraphThemes.Dark, updated.AppearanceOptions);
        var snapshot = new GraphExportSnapshot(updated.Frame, plot, theme);

        // Export via BatchPowerPointExportViewModel.ResolveSnapshotTheme (Light mode) + PowerPointGraphExporter.SaveBatch
        var resolvedForPptx = BatchPowerPointExportViewModel.ResolveSnapshotTheme(snapshot, BatchExportTheme.Light);
        var expectedPng = new GraphExportService().RenderPng(resolvedForPptx);
        var pptxPath = Path.Combine(_tempDir, "batch_custom_fonts.pptx");
        new PowerPointGraphExporter().SaveBatch(
            pptxPath,
            new BatchPowerPointOptions(GraphsPerSlide: 1, SlideTitle: "Custom Fonts"),
            [() => new PowerPointSlideImage(expectedPng, GraphExportService.ExportWidth, GraphExportService.ExportHeight, "FFFFFF")],
            cancellationToken: Token);

        using var doc = PresentationDocument.Open(pptxPath, false);
        var slidePart = doc.PresentationPart!.SlideParts.Single();
        var imagePart = slidePart.ImageParts.Single();
        using var ms = new MemoryStream();
        using (var imgStream = imagePart.GetStream())
        {
            imgStream.CopyTo(ms);
        }

        var embeddedBytes = ms.ToArray();
        Assert.Equal(expectedPng, embeddedBytes);
        File.WriteAllBytes(Path.Combine(ArtifactDir, "01_pptx_embedded_custom_fonts.png"), embeddedBytes);
    }

    [Fact]
    public void TextElementGeometryHitTestsAllNineElementsAndPreservesAxisScaleLineHit()
    {
        var (state, plot) = BuildProbabilityState(withStats: false);
        var bounds = new SKRect(0, 0, 800, 550);
        var theme = GraphThemes.Light;
        var elements = SkiaGraphRenderer.TextElementGeometry(state.Frame, bounds, theme, isPanel: false);

        foreach (var expected in new[]
        {
            GraphFontElement.Title,
            GraphFontElement.XAxisTitle,
            GraphFontElement.YAxisTitle,
            GraphFontElement.XTickLabel,
            GraphFontElement.YTickLabel,
            GraphFontElement.Legend,
            GraphFontElement.ReferenceLineLabel
        })
        {
            var geom = elements.First(e => e.Element == expected);
            var center = new SKPoint(geom.Bounds.MidX, geom.Bounds.MidY);
            Assert.Equal(expected, GraphTextElementHitTest.Find(elements, center));
        }

        // PanelTitle in multi-panel mode
        var panelElements = SkiaGraphRenderer.TextElementGeometry(
            GraphPanelLayout.PanelFrame(state.Frame, "Site = S1"),
            new SKRect(0, 0, 380, 260),
            GraphPanelLayout.PanelTheme(theme),
            isPanel: true);
        var panelTitleGeom = panelElements.First(e => e.Element == GraphFontElement.PanelTitle);
        Assert.Equal(GraphFontElement.PanelTitle, GraphTextElementHitTest.Find(panelElements, new SKPoint(panelTitleGeom.Bounds.MidX, panelTitleGeom.Bounds.MidY)));

        // Merged Legend + Statistics uses Statistics
        var (mergedState, _) = BuildProbabilityState(withStats: true);
        var mergedElements = SkiaGraphRenderer.TextElementGeometry(mergedState.Frame, bounds, theme, isPanel: false);
        Assert.DoesNotContain(mergedElements, e => e.Element == GraphFontElement.Legend);
        var statsGeom = Assert.Single(mergedElements, e => e.Element == GraphFontElement.Statistics);
        Assert.Equal(GraphFontElement.Statistics, GraphTextElementHitTest.Find(mergedElements, new SKPoint(statsGeom.Bounds.MidX, statsGeom.Bounds.MidY)));

        // Axis line outside tick text does NOT hit XTickLabel/YTickLabel so axis-scale editing stays intact
        var axisGeometry = SkiaGraphRenderer.AxisGeometry(state.Frame, bounds, theme);
        var xLineMid = new SKPoint(axisGeometry.Axes[0].Line.MidX, axisGeometry.Axes[0].Line.MidY);
        Assert.Null(GraphTextElementHitTest.Find(elements, xLineMid));
        Assert.Equal(GraphAxisField.X, GraphAxisHitTest.Find(axisGeometry, xLineMid));
    }

    [Fact]
    public async Task DirectFontEditingSynchronizesAppearanceDiscardsCancelAndNeverWritesGlobalDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        var defaultsPath = Path.Combine(_tempDir, "graph-appearance-defaults.json");
        var defaultsStore = new JsonGraphAppearanceDefaultsStore(defaultsPath);
        var (state, _) = BuildProbabilityState();

        var fakeFontDialog = new StubFontSizeDialog();
        var controller = new GraphAppearanceEditController(state, new StubAppearanceDialog(), fakeFontDialog);

        // Cancel leaves state untouched
        fakeFontDialog.NextResult = null;
        Assert.False(await controller.EditFontSizeAsync(GraphFontElement.Title));
        Assert.Same(state, controller.Graph);

        // OK updates ONLY that element, preserves BaseFrame/Frame references, and does not write global defaults
        fakeFontDialog.NextResult = 24.5f;
        Assert.True(await controller.EditFontSizeAsync(GraphFontElement.Title));
        Assert.Equal(24.5f, controller.Graph.AppearanceOptions.FontSizes?.Title);
        Assert.Same(state.BaseFrame, controller.Graph.BaseFrame);
        Assert.Same(state.Frame, controller.Graph.Frame);
        Assert.False(File.Exists(defaultsPath));
        Assert.Equal(GraphFontSizes.Default, defaultsStore.Load());
    }

    [Fact]
    public async Task CombinedLabelAndFontEditingAppliesOnOkAndDiscardsOnCancel()
    {
        var (state, _) = BuildProbabilityState();
        var dialog = new StubLabelsDialog();
        var controller = new GraphLabelEditController(state, dialog);

        // Cancel discards both label and font size
        dialog.NextResult = null;
        Assert.False(await controller.EditAsync(GraphLabelField.Title));
        Assert.Same(state, controller.Graph);

        // OK applies both label text and font size together
        var newLabels = state.LabelOptions with { Title = new GraphLabelOption(GraphLabelMode.Custom, "Custom Title") };
        dialog.NextResult = new GraphLabelsEdit(newLabels, 22.5f);
        Assert.True(await controller.EditAsync(GraphLabelField.Title));
        Assert.Equal("Custom Title", controller.Graph.Frame.Title);
        Assert.Equal(22.5f, controller.Graph.AppearanceOptions.FontSizes?.Title);
        Assert.Same(state.BaseFrame, controller.Graph.BaseFrame);
    }

    [Fact]
    public async Task CombinedScaleAndTickFontEditingAppliesOnOkAndDiscardsOnCancel()
    {
        var (state, _) = BuildProbabilityState();
        var dialog = new StubAxisScaleDialog();
        var controller = new GraphAxesEditController(state, new StubAxesDialog(), dialog);

        // Cancel discards both range/ticks and tick font size
        dialog.NextResult = null;
        Assert.False(await controller.EditScaleAsync(GraphAxisField.Y));
        Assert.Same(state, controller.Graph);

        // OK applies both scale/ticks and Y tick font size together
        dialog.NextResult = new GraphAxisScaleEdit(
            new GraphAxisRangeOption(10, 90),
            new GraphAxisTickOption.FixedInterval(10),
            15.5f);
        Assert.True(await controller.EditScaleAsync(GraphAxisField.Y));
        Assert.Equal(new GraphAxisRangeOption(10, 90), controller.Graph.AxisRangeOptions.Y);
        Assert.Equal(15.5f, controller.Graph.AppearanceOptions.FontSizes?.YTickLabel);
        Assert.Same(state.BaseFrame, controller.Graph.BaseFrame);
    }

    [Fact]
    public void ProbabilityPlotTickThinningAdaptsToLargerYTickFontSize()
    {
        var (state, _) = BuildProbabilityState();
        var smallCanvas = new SKRect(0, 0, 600, 260);
        var normalTheme = GraphThemes.Light;
        var largeYTickTheme = GraphAppearance.Resolve(normalTheme, new GraphAppearanceOptions(FontSizes: new GraphFontSizes(YTickLabel: 28f)));

        var normalTicks = SkiaGraphRenderer.TextElementGeometry(state.Frame, smallCanvas, normalTheme)
            .Where(e => e.Element == GraphFontElement.YTickLabel)
            .ToList();
        var largeTicks = SkiaGraphRenderer.TextElementGeometry(state.Frame, smallCanvas, largeYTickTheme)
            .Where(e => e.Element == GraphFontElement.YTickLabel)
            .ToList();

        Assert.True(largeTicks.Count < normalTicks.Count, $"Expected fewer Y ticks at 28pt ({largeTicks.Count}) than 11pt ({normalTicks.Count})");
    }

    private sealed class StubAppearanceDialog : IGraphAppearanceDialog
    {
        public Task<GraphAppearanceOptions?> EditAsync(GraphTypeDefinition definition, GraphAppearanceOptions current) =>
            Task.FromResult<GraphAppearanceOptions?>(null);
    }

    private sealed class StubFontSizeDialog : IGraphFontSizeDialog
    {
        public float? NextResult { get; set; }

        public Task<float?> EditAsync(GraphTypeDefinition definition, GraphFontElement element, float currentSize) =>
            Task.FromResult(NextResult);
    }

    private sealed class StubLabelsDialog : IGraphLabelsDialog
    {
        public GraphLabelsEdit? NextResult { get; set; }

        public Task<GraphLabelOptions?> EditAsync(GraphTypeDefinition definition, GraphLabelOptions current, GraphLabelField? focus, string? shownText) =>
            Task.FromResult(NextResult?.Labels);

        public Task<GraphLabelsEdit?> EditWithFontAsync(GraphTypeDefinition definition, GraphLabelOptions current, GraphLabelField? focus, string? shownText, float? currentFontSize) =>
            Task.FromResult(NextResult);
    }

    private sealed class StubAxesDialog : IGraphAxesDialog
    {
        public Task<GraphAxisRangeOptions?> EditAsync(GraphTypeDefinition definition, GraphAxisRangeOptions current, GraphRenderModel autoFrame, GraphAxisTickOptions ticks) =>
            Task.FromResult<GraphAxisRangeOptions?>(null);
    }

    private sealed class StubAxisScaleDialog : IGraphAxisScaleDialog
    {
        public GraphAxisScaleEdit? NextResult { get; set; }

        public Task<GraphAxisScaleEdit?> EditAsync(GraphTypeDefinition definition, GraphAxisField axis, GraphAxisRangeOptions currentRanges, GraphAxisTickOptions currentTicks, GraphRenderModel autoFrame) =>
            Task.FromResult(NextResult);
    }
}
