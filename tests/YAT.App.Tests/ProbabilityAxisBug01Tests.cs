using System.Globalization;
using SkiaSharp;
using YAT.Analytics.Statistics;
using YAT.Application.Graphs;
using YAT.app.Graphs.Rendering;
using YAT.Domain.Enums;

namespace YAT.App.Tests;

public class ProbabilityAxisBug01Tests
{
    private static string ArtifactDir => Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "artifacts", "gr-bug-01"));

    private static ProbabilityPlotRenderModel BuildSample(int count = 100)
    {
        var values = Enumerable.Range(1, count)
            .Select(i => 10.0 + NormalDistribution.InverseCdf(i / (count + 1.0)) * 0.5)
            .ToArray();
        var data = new UnivariateGraphData(
            GraphType.ProbabilityPlot,
            Guid.NewGuid(),
            new GraphColumnInfo(Guid.NewGuid(), "Vth", WorksheetDataType.Numeric),
            values,
            group: null);
        return new ProbabilityPlotRenderModelBuilder().Build(
                   data,
                   new ProbabilityPlotLabels("Vth", string.Empty),
                   TestContext.Current.CancellationToken)
               ?? throw new InvalidOperationException("No model built.");
    }

    private static GraphPresentationState PresentProbability(ProbabilityPlotRenderModel model) =>
        new(
            model.Frame,
            GraphTypeDefinitions.For(GraphType.ProbabilityPlot),
            GraphLabelOptions.Default,
            GraphAxisRangeOptions.Default,
            GraphLegendOptions.Default,
            GraphStatisticsOptions.Default,
            GraphAppearanceOptions.Default);

    private static void SavePng(GraphRenderModel frame, ProbabilityPlotRenderModel plotModel, string relativePath, int width = 800, int height = 500)
    {
        var fullPath = Path.Combine(ArtifactDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var renderer = new SkiaGraphRenderer();
        var plot = new ProbabilityPlotRenderer(plotModel);
        renderer.Render(surface.Canvas, frame, new SKRect(0, 0, width, height), GraphThemes.Light, plot);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(fullPath);
        data.SaveTo(stream);
    }

    [Fact]
    public void AutoScaleUsesSparsePreferredMajorTicksAndKeepsAllPointsVisible()
    {
        var model = BuildSample(100);
        var yAxis = model.Frame.YAxis;

        Assert.Equal(
            ["0.0001", "0.01", "1", "5", "20", "50", "80", "95", "99", "99.99", "99.9999"],
            yAxis.Ticks.Select(t => t.Label));
        foreach (var tick in yAxis.Ticks)
        {
            var percent = double.Parse(tick.Label, CultureInfo.InvariantCulture);
            Assert.Equal(ProbabilityAxis.Score(percent), tick.Value, 1e-12);
        }

        foreach (var point in model.Series[0].Points.Span)
        {
            Assert.InRange(point.Score, yAxis.Range.Minimum, yAxis.Range.Maximum);
        }
    }

    [Fact]
    public void PoGrouped2700By8AutoScaleShowsAll11MajorTicksAt760x550()
    {
        const int perGroup = 2700;
        const int groupCount = 8;
        var values = new double[perGroup * groupCount];
        var groups = new string[perGroup * groupCount];
        for (var g = 0; g < groupCount; g++)
        {
            for (var i = 0; i < perGroup; i++)
            {
                var idx = (g * perGroup) + i;
                values[idx] = 10.0 + (g * 0.08) + (NormalDistribution.InverseCdf((i + 1) / (perGroup + 1.0)) * 0.4);
                groups[idx] = $"Site{g + 1}";
            }
        }

        var data = new UnivariateGraphData(
            GraphType.ProbabilityPlot,
            Guid.NewGuid(),
            new GraphColumnInfo(Guid.NewGuid(), "Vth", WorksheetDataType.Numeric),
            values,
            new StringGroupData(new GraphColumnInfo(Guid.NewGuid(), "SITE", WorksheetDataType.String), groups));

        var model = new ProbabilityPlotRenderModelBuilder().Build(
                        data,
                        new ProbabilityPlotLabels("Vth", "SITE"),
                        TestContext.Current.CancellationToken)
                    ?? throw new InvalidOperationException("No model built.");

        Assert.Equal(
            ["0.0001", "0.01", "1", "5", "20", "50", "80", "95", "99", "99.99", "99.9999"],
            model.Frame.YAxis.Ticks.Select(t => t.Label));

        var bounds = new SKRect(0, 0, 760, 550);
        var layout = SkiaGraphRenderer.Layout(model.Frame, bounds, GraphThemes.Light);
        var transform = new GraphCoordinateTransform(model.Frame.XAxis.Range, model.Frame.YAxis.Range, layout.PlotArea);
        var ys = model.Frame.YAxis.Ticks.Select(t => (float)transform.ToScreenY(t.Value)).ToArray();
        var minPixelGap = ys.Zip(ys.Skip(1), (a, b) => Math.Abs(a - b)).Min();
        Assert.True(minPixelGap > 16f, $"Expected all 11 ticks to have >16px spacing at 760x550, got {minPixelGap:F2}px");

        SavePng(model.Frame, model, "after/06_po_2700x8_760x550.png", 760, 550);
    }

    [Fact]
    public void ExtremePercentilesIncludeTailMajorTicksWithoutTrailingZeros()
    {
        var axis = ProbabilityAxis.Axis(-5.25, 5.25);

        Assert.Equal(
            ["0.0001", "0.01", "1", "5", "20", "50", "80", "95", "99", "99.99", "99.9999"],
            axis.Ticks.Select(t => t.Label));
    }

    [Fact]
    public void RestrictedManualRangesAddAppropriateTicksWithoutTrailingZeros()
    {
        var state = PresentProbability(BuildSample(100));

        var narrow49To51 = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(49, 51)),
            GraphAxisTickOptions.Default);
        Assert.Equal(["49", "49.5", "50", "50.5", "51"], narrow49To51.Frame.YAxis.Ticks.Select(t => t.Label));

        var tail0001To01 = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(0.0001, 0.01)),
            GraphAxisTickOptions.Default);
        Assert.Equal(["0.0001", "0.001", "0.01"], tail0001To01.Frame.YAxis.Ticks.Select(t => t.Label));

        var mid5To20 = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(5, 20)),
            GraphAxisTickOptions.Default);
        Assert.Equal(["5", "10", "20"], mid5To20.Frame.YAxis.Ticks.Select(t => t.Label));
    }

    [Fact]
    public void CustomTicksTrimTrailingZerosWhileFixedIntervalPreservesExplicitPrecision()
    {
        var state = PresentProbability(BuildSample(100));

        var custom = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(0.0001, 99.9999)),
            GraphAxisTickOptions.Default with { Y = new GraphAxisTickOption.CustomValues([0.0001, 50, 99.9999]) });
        Assert.Equal(["0.0001", "50", "99.9999"], custom.Frame.YAxis.Ticks.Select(t => t.Label));

        var explicitInterval = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(49, 51)),
            GraphAxisTickOptions.Default with { Y = new GraphAxisTickOption.FixedInterval(0.5) });
        Assert.Equal(["49.0", "49.5", "50.0", "50.5", "51.0"], explicitInterval.Frame.YAxis.Ticks.Select(t => t.Label));
    }

    [Fact]
    public void RepeatedAutoManualSwitchingRestoresDefaultAutoTicks()
    {
        var state = PresentProbability(BuildSample(100));
        var expectedAutoLabels = new[] { "0.0001", "0.01", "1", "5", "20", "50", "80", "95", "99", "99.99", "99.9999" };

        for (var i = 0; i < 3; i++)
        {
            var manual = state.WithAxisScale(
                new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(49, 51)),
                GraphAxisTickOptions.Default with { Y = new GraphAxisTickOption.FixedInterval(0.5) });
            Assert.Equal(["49.0", "49.5", "50.0", "50.5", "51.0"], manual.Frame.YAxis.Ticks.Select(t => t.Label));

            var restored = manual.WithAxisScale(GraphAxisRangeOptions.Default, GraphAxisTickOptions.Default);
            Assert.Equal(expectedAutoLabels, restored.Frame.YAxis.Ticks.Select(t => t.Label));
            Assert.Equal(state.Frame.YAxis.Range, restored.Frame.YAxis.Range);
            state = restored;
        }
    }

    [Fact]
    public void SmallPlotHeightPreventsLabelOverlapAndPreservesFittedLineTransform()
    {
        var model = BuildSample(100);
        var largeAxis = ProbabilityAxis.Axis(-4.9, 4.9);
        var frame = model.Frame.WithYAxis(largeAxis);
        var bounds = new SKRect(0, 0, 500, 180);
        var layout = SkiaGraphRenderer.Layout(frame, bounds, GraphThemes.Light);
        var transform = new GraphCoordinateTransform(frame.XAxis.Range, frame.YAxis.Range, layout.PlotArea);

        var line = Assert.Single(model.Series).FittedLine!;
        Assert.Equal(
            layout.PlotArea.Bottom - ((0 - frame.YAxis.Range.Minimum) / frame.YAxis.Range.Span * layout.PlotArea.Height),
            transform.ToScreenY(0),
            1e-6);
        Assert.True(double.IsFinite(transform.ToScreenX(line.FromValue)));
        Assert.True(double.IsFinite(transform.ToScreenY(line.FromScore)));

        using var surface = SKSurface.Create(new SKImageInfo(500, 180, SKColorType.Bgra8888, SKAlphaType.Premul));
        var renderer = new SkiaGraphRenderer();
        renderer.Render(surface.Canvas, frame, bounds, GraphThemes.Light, new ProbabilityPlotRenderer(model));
    }

    [Fact]
    public void CaptureAfterScreenshots()
    {
        var model = BuildSample(100);
        var state = PresentProbability(model);

        SavePng(state.Frame, model, "after/01_auto_default_800x500.png", 800, 500);
        SavePng(state.Frame, model, "after/02_auto_small_height_600x260.png", 600, 260);

        var largeAxis = ProbabilityAxis.Axis(-4.9, 4.9);
        SavePng(model.Frame.WithYAxis(largeAxis), model, "after/03_auto_extreme_800x500.png", 800, 500);

        var narrow = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(49, 51)),
            GraphAxisTickOptions.Default);
        SavePng(narrow.Frame, model, "after/04_manual_49_51_800x500.png", 800, 500);

        var custom = state.WithAxisScale(
            new GraphAxisRangeOptions(GraphAxisRangeOption.Auto, new GraphAxisRangeOption(0.0001, 99.9999)),
            GraphAxisTickOptions.Default with { Y = new GraphAxisTickOption.CustomValues([0.0001, 50, 99.9999]) });
        SavePng(custom.Frame, model, "after/05_manual_custom_ticks_800x500.png", 800, 500);
    }
}
