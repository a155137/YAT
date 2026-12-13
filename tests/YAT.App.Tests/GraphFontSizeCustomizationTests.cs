using DocumentFormat.OpenXml.Packaging;
using SkiaSharp;
using YAT.Analytics.Statistics;
using YAT.Application.Graphs;
using YAT.app.Composition;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;
using YAT.Domain.Enums;

namespace YAT.App.Tests;

public class GraphFontSizeCustomizationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "yat-font-ui-tests-" + Guid.NewGuid().ToString("N"));

    private static string ArtifactDir => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "gr-e02b"));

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

    private static (GraphRenderModel Frame, IGraphPlotRenderer Plot) BuildGraph(GraphType type)
    {
        var values = Enumerable.Range(1, 80)
            .Select(i => 10.0 + NormalDistribution.InverseCdf(i / 81.0) * 0.4)
            .ToArray();
        var values2 = values.Select(v => v * 1.1 + 0.2).ToArray();
        var groups = new StringGroupData(Col("Site", WorksheetDataType.String), values.Select((_, i) => (string?)$"S{(i % 2) + 1}").ToArray());

        return type switch
        {
            GraphType.ScatterPlot => BuildScatter(values, values2, groups),
            GraphType.Histogram => BuildHistogram(values, groups),
            GraphType.ProbabilityPlot => BuildProbability(values, groups),
            GraphType.EmpiricalCdf => BuildEcdf(values, groups),
            _ => BuildBoxPlot(values, groups)
        };

        static (GraphRenderModel, IGraphPlotRenderer) BuildScatter(double[] x, double[] y, GraphGroupData g)
        {
            var m = new ScatterRenderModelBuilder().Build(new ScatterGraphData(Guid.NewGuid(), Col("X"), Col("Y"), x, y, g), new ScatterPlotLabels("X", "Y", "Site"), Token)!;
            return (m.Frame, new ScatterRenderer(m));
        }

        static (GraphRenderModel, IGraphPlotRenderer) BuildHistogram(double[] v, GraphGroupData g)
        {
            var m = new HistogramRenderModelBuilder().Build(new UnivariateGraphData(GraphType.Histogram, Guid.NewGuid(), Col("V"), v, g), new HistogramPlotLabels("V", "Site"), HistogramOptions.Default, Token)!;
            return (m.Frame, new HistogramRenderer(m));
        }

        static (GraphRenderModel, IGraphPlotRenderer) BuildProbability(double[] v, GraphGroupData g)
        {
            var m = new ProbabilityPlotRenderModelBuilder().Build(new UnivariateGraphData(GraphType.ProbabilityPlot, Guid.NewGuid(), Col("V"), v, g), new ProbabilityPlotLabels("V", "Site"), Token)!;
            return (m.Frame, new ProbabilityPlotRenderer(m));
        }

        static (GraphRenderModel, IGraphPlotRenderer) BuildEcdf(double[] v, GraphGroupData g)
        {
            var m = new EmpiricalCdfRenderModelBuilder().Build(new UnivariateGraphData(GraphType.EmpiricalCdf, Guid.NewGuid(), Col("V"), v, g), new EmpiricalCdfLabels("V", "Site"), Token)!;
            return (m.Frame, new EmpiricalCdfRenderer(m));
        }

        static (GraphRenderModel, IGraphPlotRenderer) BuildBoxPlot(double[] v, GraphGroupData g)
        {
            var m = new BoxPlotRenderModelBuilder().Build(new MultiVariableGraphData(GraphType.BoxPlot, Guid.NewGuid(), [new UnivariateGraphData(GraphType.BoxPlot, Guid.NewGuid(), Col("V"), v, g)]), new BoxPlotLabels(["V"], "Site"), Token)!;
            return (m.Frame, new BoxPlotRenderer(m));
        }
    }

    [Theory]
    [InlineData(6f, true)]
    [InlineData(6.5f, true)]
    [InlineData(48f, true)]
    [InlineData(5.5f, false)]
    [InlineData(48.5f, false)]
    [InlineData(12.3f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    public void FontSizeValidationEnforcesRangeAndHalfStep(float value, bool expectedValid)
    {
        var fonts = new GraphFontSizes(Title: value);
        Assert.Equal(expectedValid, fonts.IsValid);
        var appearance = new GraphAppearanceOptions(FontSizes: fonts);
        Assert.Equal(expectedValid, appearance.IsValid);
    }

    [Fact]
    public void FactoryDefaultAppearanceProducesIdenticalThemeAndPng()
    {
        var (frame, plot) = BuildGraph(GraphType.ProbabilityPlot);
        Assert.Same(GraphThemes.Light, GraphAppearance.Resolve(GraphThemes.Light, GraphAppearanceOptions.Default));

        var explicitFactory = new GraphAppearanceOptions(FontSizes: GraphFontSizes.Default);
        var resolved = GraphAppearance.Resolve(GraphThemes.Light, explicitFactory);
        var export = new GraphExportService();
        var defaultBytes = export.RenderPng(new GraphExportSnapshot(frame, plot, GraphThemes.Light));
        var factoryBytes = export.RenderPng(new GraphExportSnapshot(frame, plot, resolved));
        Assert.Equal(defaultBytes, factoryBytes);
    }

    [Fact]
    public void AllNineFontSizesAreIndependentInLayoutAndRendering()
    {
        var (frame, plot) = BuildGraph(GraphType.ProbabilityPlot);
        frame = frame
            .WithReferenceLines([new GraphReferenceLine(GraphReferenceAxis.X, 10.0, "Target", GraphReferenceLineKind.Target)])
            .WithStatisticsPanel(new GraphStatisticsPanel(
                "Statistics",
                "Site",
                [new GraphStatisticsRow("S1", 0, 80, 10.0, 0.4, "80", "10.00", "0.40")]));

        var baseTheme = GraphThemes.Light;
        var baseLayout = SkiaGraphRenderer.Layout(frame, new SKRect(0, 0, 800, 550), baseTheme);
        var export = new GraphExportService();
        var basePng = export.RenderPng(new GraphExportSnapshot(frame, plot, baseTheme));

        // Verify Legend independently when not merged with StatisticsPanel.
        var legendOnlyFrame = frame.WithStatisticsPanel(null);
        var baseLegendPng = export.RenderPng(new GraphExportSnapshot(legendOnlyFrame, plot, baseTheme));
        var customLegendPng = export.RenderPng(new GraphExportSnapshot(
            legendOnlyFrame,
            plot,
            GraphAppearance.Resolve(baseTheme, new GraphAppearanceOptions(FontSizes: new GraphFontSizes(Legend: 20f)))));
        Assert.NotEqual(baseLegendPng, customLegendPng);

        GraphFontSizes[] singleOverrides =
        [
            new(Title: 28f),
            new(XAxisTitle: 22f),
            new(YAxisTitle: 22f),
            new(XTickLabel: 20f),
            new(YTickLabel: 20f),
            new(Statistics: 20f),
            new(ReferenceLineLabel: 20f)
        ];

        foreach (var fontOverride in singleOverrides)
        {
            var resolved = GraphAppearance.Resolve(baseTheme, new GraphAppearanceOptions(FontSizes: fontOverride));
            var png = export.RenderPng(new GraphExportSnapshot(frame, plot, resolved));
            Assert.False(basePng.AsSpan().SequenceEqual(png), $"Expected PNG to differ for {fontOverride}");
        }

        // Verify XAxisTitle and YAxisTitle affect XAxisArea / YAxisArea independently.
        var bigXTitleLayout = SkiaGraphRenderer.Layout(frame, new SKRect(0, 0, 800, 550), GraphAppearance.Resolve(baseTheme, new GraphAppearanceOptions(FontSizes: new GraphFontSizes(XAxisTitle: 28f))));
        Assert.True(bigXTitleLayout.PlotArea.Bottom < baseLayout.PlotArea.Bottom);
        Assert.Equal(baseLayout.PlotArea.Left, bigXTitleLayout.PlotArea.Left, 2);

        var bigYTitleLayout = SkiaGraphRenderer.Layout(frame, new SKRect(0, 0, 800, 550), GraphAppearance.Resolve(baseTheme, new GraphAppearanceOptions(FontSizes: new GraphFontSizes(YAxisTitle: 28f))));
        Assert.True(bigYTitleLayout.PlotArea.Left > baseLayout.PlotArea.Left);
        Assert.Equal(baseLayout.PlotArea.Bottom, bigYTitleLayout.PlotArea.Bottom, 2);

        // Verify PanelTitle affects multi-panel independently of main graph Title.
        var panels = new[] { new GraphPanel("S1", plot), new GraphPanel("S2", plot) };
        var basePanelPng = export.RenderPng(new GraphExportSnapshot(frame, null, baseTheme) { Panels = panels });
        var customPanelTheme = GraphAppearance.Resolve(baseTheme, new GraphAppearanceOptions(FontSizes: new GraphFontSizes(PanelTitle: 26f)));
        var customPanelPng = export.RenderPng(new GraphExportSnapshot(frame, null, customPanelTheme) { Panels = panels });
        Assert.NotEqual(basePanelPng, customPanelPng);
    }

    [Theory]
    [MemberData(nameof(AllGraphTypes))]
    public void AllFiveGraphTypesRenderSafelyAtMinimumMaximumAndSmallCanvas(GraphType type)
    {
        var (frame, plot) = BuildGraph(type);
        var export = new GraphExportService();

        foreach (var size in new[] { 6f, 48f })
        {
            var fonts = new GraphFontSizes(size, size, size, size, size, size, size, size, size);
            var theme = GraphAppearance.Resolve(GraphThemes.Light, new GraphAppearanceOptions(FontSizes: fonts));
            var normal = export.RenderPng(new GraphExportSnapshot(frame, plot, theme), 800, 500);
            var tiny = export.RenderPng(new GraphExportSnapshot(frame, plot, theme), 180, 120);
            Assert.NotEmpty(normal);
            Assert.NotEmpty(tiny);
        }
    }

    public static TheoryData<GraphType> AllGraphTypes => [.. Enum.GetValues<GraphType>()];

    [Fact]
    public void AppearanceFontChangeDoesNotMutateDataFramesAndExportsToPptx()
    {
        var (frame, plot) = BuildGraph(GraphType.ProbabilityPlot);
        var state = new GraphPresentationState(
            frame,
            GraphTypeDefinitions.For(GraphType.ProbabilityPlot),
            GraphLabelOptions.Default,
            GraphAxisRangeOptions.Default,
            GraphLegendOptions.Default,
            GraphStatisticsOptions.Default,
            GraphAppearanceOptions.Default);

        var custom = new GraphAppearanceOptions(FontSizes: new GraphFontSizes(Title: 24f, YTickLabel: 16f, Legend: 15f));
        var updated = state.WithAppearance(custom);
        Assert.Same(state.BaseFrame, updated.BaseFrame);
        Assert.Same(state.ConfiguredFrame, updated.ConfiguredFrame);
        Assert.Same(state.Frame, updated.Frame);

        Directory.CreateDirectory(_tempDir);
        var pptxPath = Path.Combine(_tempDir, "fonts.pptx");
        var theme = GraphAppearance.Resolve(GraphThemes.Light, custom);
        var png = new GraphExportService().RenderPng(new GraphExportSnapshot(updated.Frame, plot, theme));
        new PowerPointGraphExporter().Save(
            pptxPath,
            new PowerPointSlideImage(png, GraphExportService.ExportWidth, GraphExportService.ExportHeight, "FFFFFF"));

        using var doc = PresentationDocument.Open(pptxPath, false);
        Assert.NotNull(doc.PresentationPart);
    }

    [Fact]
    public void DefaultsPersistenceSetResetAndRestoreFactoryWorkCorrectly()
    {
        Directory.CreateDirectory(_tempDir);
        var palettePath = Path.Combine(_tempDir, "graph-palettes.json");
        var root = new CompositionRoot(TimeProvider.System);
        var library = root.CreateGraphPaletteLibrary(palettePath);
        var access = root.GraphPaletteAccess(library);

        var vm = new GraphAppearanceEditorViewModel(
            GraphTypeDefinitions.For(GraphType.ProbabilityPlot),
            GraphAppearanceOptions.Default,
            access.Choices,
            access);

        vm.TitleFontSize = 24m;
        vm.YTickLabelFontSize = 14.5m;
        vm.SetAsDefaultCommand.Execute(null);
        Assert.Equal(24f, access.DefaultAppearance.FontSizes?.Title);
        Assert.Equal(14.5f, access.DefaultAppearance.FontSizes?.YTickLabel);

        // Restore Factory Defaults resets editor only, without clearing persisted user defaults.
        vm.RestoreFactoryDefaultsCommand.Execute(null);
        Assert.Equal(16m, vm.TitleFontSize);
        Assert.Equal(11m, vm.YTickLabelFontSize);
        Assert.Equal(24f, access.DefaultAppearance.FontSizes?.Title);

        // Reset to Default loads the persisted user defaults back into the editor.
        vm.ResetToDefaultCommand.Execute(null);
        Assert.Equal(24m, vm.TitleFontSize);
        Assert.Equal(14.5m, vm.YTickLabelFontSize);
    }

    [Fact]
    public void CaptureBeforeAndAfterScreenshots()
    {
        Directory.CreateDirectory(ArtifactDir);
        var (frame, plot) = BuildGraph(GraphType.ProbabilityPlot);
        var export = new GraphExportService();

        File.WriteAllBytes(
            Path.Combine(ArtifactDir, "01_before_default.png"),
            export.RenderPng(new GraphExportSnapshot(frame, plot, GraphThemes.Light), 1520, 1100));

        var custom = new GraphAppearanceOptions(
            FontSizes: new GraphFontSizes(
                Title: 24f,
                XAxisTitle: 16f,
                YAxisTitle: 16f,
                XTickLabel: 14f,
                YTickLabel: 15f,
                Legend: 15f,
                Statistics: 13f,
                PanelTitle: 18f,
                ReferenceLineLabel: 14f));
        var customTheme = GraphAppearance.Resolve(GraphThemes.Light, custom);

        File.WriteAllBytes(
            Path.Combine(ArtifactDir, "02_after_custom_fonts.png"),
            export.RenderPng(new GraphExportSnapshot(frame, plot, customTheme), 1520, 1100));

        var panels = new[] { new GraphPanel("Site = S1", plot), new GraphPanel("Site = S2", plot) };
        File.WriteAllBytes(
            Path.Combine(ArtifactDir, "03_after_custom_multipanel.png"),
            export.RenderPng(new GraphExportSnapshot(frame, null, customTheme) { Panels = panels }, 1520, 1100));
    }
}
