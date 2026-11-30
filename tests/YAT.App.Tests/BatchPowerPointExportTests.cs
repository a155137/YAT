using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using SkiaSharp;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace YAT.App.Tests;

public class BatchPowerPointExportTests
{
    private static GraphExportSnapshot MakeSnapshot(string title, GraphTheme? theme = null)
    {
        var model = new GraphRenderModel(
            title,
            new GraphAxisModel(new GraphAxisRange(0, 10), [new GraphAxisTick(0, "0"), new GraphAxisTick(10, "10")], "X"),
            new GraphAxisModel(new GraphAxisRange(0, 5), [new GraphAxisTick(0, "0"), new GraphAxisTick(5, "5")], "Y"));
        return new GraphExportSnapshot(model, null, theme ?? GraphThemes.Light);
    }

    private static OpenGraphsViewModel MakeRegistry(params (string Title, GraphTheme Theme)[] specs)
    {
        var vm = new OpenGraphsViewModel();
        foreach (var (title, theme) in specs)
        {
            var snap = MakeSnapshot(title, theme);
            vm.Add(title, () => { }, () => { }, null, () => snap, GraphType.Histogram, Guid.NewGuid(), "Lot_1");
        }
        return vm;
    }

    [Theory]
    [InlineData(1, 5, 5)]
    [InlineData(2, 5, 3)]
    [InlineData(4, 5, 2)]
    [InlineData(6, 7, 2)]
    public void SaveBatch_ProducesValid16By9OpenXmlSlidesWithoutDuplicatingPartialFinalSlide(
        int graphsPerSlide,
        int graphCount,
        int expectedSlides)
    {
        using var dir = new TemporaryDirectory();
        var path = dir.File($"batch_{graphsPerSlide}.pptx");
        var service = new GraphExportService();
        var exporter = new PowerPointGraphExporter();

        var expectedPngs = Enumerable.Range(0, graphCount)
            .Select(i => service.RenderPng(MakeSnapshot($"Graph_{i}")))
            .ToList();

        var providers = expectedPngs
            .Select<byte[], Func<PowerPointSlideImage>>(png => () => new PowerPointSlideImage(png, 1600, 1000, "FFFFFF"))
            .ToList();

        exporter.SaveBatch(path, new BatchPowerPointOptions(graphsPerSlide, "Wafer Summary"), providers, null, TestContext.Current.CancellationToken);

        using var doc = PresentationDocument.Open(path, false);
        var validator = new OpenXmlValidator();
        var errors = validator.Validate(doc, TestContext.Current.CancellationToken).ToList();
        Assert.Empty(errors);

        var presPart = doc.PresentationPart!;
        var masterPart = Assert.Single(presPart.SlideMasterParts);
        Assert.NotNull(masterPart.ThemePart);
        var layoutPart = Assert.Single(masterPart.SlideLayoutParts);
        Assert.Same(masterPart, layoutPart.SlideMasterPart);

        var slideIds = presPart.Presentation!.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(expectedSlides, slideIds.Count);
        Assert.Equal(SlideImageLayout.SlideWidth, presPart.Presentation.SlideSize!.Cx!.Value);
        Assert.Equal(SlideImageLayout.SlideHeight, presPart.Presentation.SlideSize!.Cy!.Value);

        var extractedPngs = new List<byte[]>();
        foreach (var slideId in slideIds)
        {
            var slidePart = (SlidePart)presPart.GetPartById(slideId.RelationshipId!);
            var pictures = slidePart.Slide!.Descendants<P.Picture>().ToList();
            var titles = slidePart.Slide.Descendants<P.Shape>().Select(s => s.InnerText).ToList();
            Assert.Contains("Wafer Summary", titles);

            // Unique picture shape IDs so each image is independently selectable.
            var picIds = pictures.Select(p => p.NonVisualPictureProperties!.NonVisualDrawingProperties!.Id!.Value).ToList();
            Assert.Equal(picIds.Count, picIds.Distinct().Count());

            var minY = SlideImageLayout.Margin + SlideImageLayout.TitleHeight + SlideImageLayout.TitleGap;
            var boxes = new List<(long Left, long Top, long Right, long Bottom)>();

            foreach (var pic in pictures)
            {
                var off = pic.ShapeProperties!.Transform2D!.Offset!;
                var ext = pic.ShapeProperties!.Transform2D!.Extents!;
                var left = off.X!.Value;
                var top = off.Y!.Value;
                var right = left + ext.Cx!.Value;
                var bottom = top + ext.Cy!.Value;

                // Strictly within margins and below optional title band.
                Assert.True(left >= SlideImageLayout.Margin);
                Assert.True(top >= minY);
                Assert.True(right <= SlideImageLayout.SlideWidth - SlideImageLayout.Margin);
                Assert.True(bottom <= SlideImageLayout.SlideHeight - SlideImageLayout.Margin);

                // Zero overlap with any other picture on the slide.
                foreach (var other in boxes)
                {
                    var overlaps = left < other.Right && right > other.Left && top < other.Bottom && bottom > other.Top;
                    Assert.False(overlaps);
                }
                boxes.Add((left, top, right, bottom));

                var ratio = (double)ext.Cx!.Value / ext.Cy!.Value;
                Assert.InRange(ratio, 1.59, 1.61); // 1600x1000 = 1.6 aspect ratio preserved
                Assert.True(pic.NonVisualPictureProperties!.NonVisualPictureDrawingProperties!.PictureLocks!.NoChangeAspect!.Value);

                var relId = pic.BlipFill!.Blip!.Embed!.Value!;
                var imgPart = (ImagePart)slidePart.GetPartById(relId);
                using var ms = new MemoryStream();
                using var stream = imgPart.GetStream();
                stream.CopyTo(ms);
                extractedPngs.Add(ms.ToArray());
            }

            // Verify row-major ordering of picture coordinates when multiple graphs are on a slide.
            for (var idx = 1; idx < boxes.Count; idx++)
            {
                var prev = boxes[idx - 1];
                var curr = boxes[idx];
                Assert.True(curr.Top > prev.Top || (curr.Top == prev.Top && curr.Left > prev.Left));
            }
        }

        Assert.Equal(graphCount, extractedPngs.Count);
        for (var i = 0; i < graphCount; i++)
        {
            Assert.Equal(expectedPngs[i], extractedPngs[i]);
        }
    }

    [Fact]
    public async Task ViewModel_SelectionOrderDefaultsAndThemeOverrideDoNotMutateLiveSnapshots()
    {
        using var dir = new TemporaryDirectory();
        var registry = MakeRegistry(
            ("First", GraphThemes.Light),
            ("Second", GraphThemes.Dark),
            ("Third", GraphThemes.Light));

        // Reorder: Third, First, Second
        Assert.True(registry.MoveById(registry.Items[2].Id, 0));

        var dialogs = new StubBatchDialogs { SavePath = dir.File("reordered.pptx") };
        var vm = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), new PowerPointGraphExporter(), dialogs);

        Assert.Equal(4, vm.SelectedLayout.GraphsPerSlide);
        Assert.Equal(BatchExportTheme.Light, vm.SelectedTheme.Theme);
        Assert.True(vm.OpenAfterExport);
        Assert.Equal(3, vm.SelectedCount);
        Assert.Equal(1, vm.EstimatedSlideCount);
        Assert.True(vm.CanExport);

        // Clear disables export; SelectAll restores.
        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(0, vm.EstimatedSlideCount);
        Assert.False(vm.CanExport);

        vm.SelectAllCommand.Execute(null);
        Assert.Equal(3, vm.SelectedCount);

        // Deselect First (index 1 after reorder) -> exports [Third, Second]
        vm.Items[1].IsSelected = false;
        Assert.Equal(2, vm.SelectedCount);

        // Override theme to Dark; live snapshots in registry must stay Light/Dark as created.
        vm.SelectedTheme = vm.ThemeOptions.Single(t => t.Theme == BatchExportTheme.Dark);
        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal(dialogs.SavePath, vm.LastExportedPath);
        Assert.Equal(dialogs.SavePath, dialogs.OpenedPath);
        Assert.Equal(GraphThemes.Light, registry.Items[1].CaptureSnapshot()!.Theme);

        using var doc = PresentationDocument.Open(dialogs.SavePath!, false);
        var slidePart = doc.PresentationPart!.SlideParts.Single();
        Assert.Equal(2, slidePart.Slide!.Descendants<P.Picture>().Count());
        var bgHex = slidePart.Slide.CommonSlideData!.Background!.BackgroundProperties!.GetFirstChild<A.SolidFill>()!.RgbColorModelHex!.Val!.Value;
        Assert.Equal("202020", bgHex);
    }

    [Fact]
    public async Task ViewModel_MixedCurrentThemes_AndOpenFailureDoesNotInvalidateExport()
    {
        using var dir = new TemporaryDirectory();
        var registry = MakeRegistry(
            ("LightGraph", GraphThemes.Light),
            ("DarkGraph", GraphThemes.Dark));

        var dialogs = new StubBatchDialogs
        {
            SavePath = dir.File("mixed.pptx"),
            OpenException = new InvalidOperationException("No PowerPoint installed")
        };
        var vm = new BatchPowerPointExportViewModel(registry.Items, new GraphExportService(), new PowerPointGraphExporter(), dialogs);
        vm.SelectedLayout = vm.LayoutOptions.Single(l => l.GraphsPerSlide == 1);
        vm.SelectedTheme = vm.ThemeOptions.Single(t => t.Theme == BatchExportTheme.Current);

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal(dialogs.SavePath, vm.LastExportedPath);
        Assert.Empty(dialogs.Errors);
        Assert.True(File.Exists(dialogs.SavePath));

        using var doc = PresentationDocument.Open(dialogs.SavePath!, false);
        var presPart = doc.PresentationPart!;
        var masterPart = Assert.Single(presPart.SlideMasterParts);
        Assert.NotNull(masterPart.ThemePart);
        var layoutPart = Assert.Single(masterPart.SlideLayoutParts);
        Assert.Same(masterPart, layoutPart.SlideMasterPart);

        var slideIds = presPart.Presentation!.SlideIdList!.Elements<P.SlideId>().ToList();
        Assert.Equal(2, slideIds.Count);
        var s0 = ((SlidePart)presPart.GetPartById(slideIds[0].RelationshipId!)).Slide!;
        var s1 = ((SlidePart)presPart.GetPartById(slideIds[1].RelationshipId!)).Slide!;
        Assert.Equal("FFFFFF", s0.CommonSlideData!.Background!.BackgroundProperties!.GetFirstChild<A.SolidFill>()!.RgbColorModelHex!.Val!.Value);
        Assert.Equal("202020", s1.CommonSlideData!.Background!.BackgroundProperties!.GetFirstChild<A.SolidFill>()!.RgbColorModelHex!.Val!.Value);
    }

    [Fact]
    public void SaveBatch_CancellationOrFailureLeavesExistingDestinationIntactAndNoTempFiles()
    {
        using var dir = new TemporaryDirectory();
        var dest = dir.File("existing.pptx");
        byte[] sentinel = [1, 2, 3, 4, 5];
        File.WriteAllBytes(dest, sentinel);

        using var cts = new CancellationTokenSource();
        var exporter = new PowerPointGraphExporter();
        var service = new GraphExportService();
        var png = service.RenderPng(MakeSnapshot("G1"));

        var providers = new List<Func<PowerPointSlideImage>>
        {
            () =>
            {
                cts.Cancel();
                return new PowerPointSlideImage(png, 1600, 1000, "FFFFFF");
            },
            () => new PowerPointSlideImage(png, 1600, 1000, "FFFFFF")
        };

        Assert.Throws<OperationCanceledException>(() =>
            exporter.SaveBatch(dest, new BatchPowerPointOptions(4), providers, null, cts.Token));

        Assert.Equal(sentinel, File.ReadAllBytes(dest));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dest)!));
    }

    [Fact]
    public void ResolveSnapshotTheme_PreservesCustomSeriesPaletteAndShowGridWithoutMutatingSource()
    {
        SKColor[] customPalette = [new(0xAA, 0x11, 0x22), new(0x33, 0xBB, 0x44)];
        var customTheme = GraphThemes.Light with { SeriesPalette = customPalette, ShowGrid = false };
        var original = MakeSnapshot("Custom", customTheme);

        var darkOverride = BatchPowerPointExportViewModel.ResolveSnapshotTheme(original, BatchExportTheme.Dark);
        Assert.Equal(GraphThemes.Dark.Background, darkOverride.Theme.Background);
        Assert.Equal(customPalette, darkOverride.Theme.SeriesPalette);
        Assert.False(darkOverride.Theme.ShowGrid);
        Assert.Equal(GraphThemes.Light.Background, original.Theme.Background);

        var lightOverride = BatchPowerPointExportViewModel.ResolveSnapshotTheme(
            MakeSnapshot("CustomDark", GraphThemes.Dark with { SeriesPalette = customPalette, ShowGrid = false }),
            BatchExportTheme.Light);
        Assert.Equal(GraphThemes.Light.Background, lightOverride.Theme.Background);
        Assert.Equal(customPalette, lightOverride.Theme.SeriesPalette);
        Assert.False(lightOverride.Theme.ShowGrid);
    }

    private sealed class StubBatchDialogs : IBatchPowerPointExportDialogs
    {
        public string? SavePath { get; set; }
        public string? OpenedPath { get; private set; }
        public Exception? OpenException { get; set; }
        public List<string> Errors { get; } = [];

        public Task<string?> PickPowerPointAsync(string suggestedFileName) => Task.FromResult(SavePath);
        public Task ShowErrorAsync(string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }
        public void OpenFile(string path)
        {
            if (OpenException is not null)
            {
                throw OpenException;
            }
            OpenedPath = path;
        }
    }
}
