using Avalonia;
using YAT.Application.Graphs;
using YAT.app.Graphs.Export;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;
using YAT.app.Views;

namespace YAT.App.Tests;

// The Graphs list (Task #061): the graph windows open now, in the order they opened, under their titles as they change,
// the one last activated marked, gone when closed; choosing one brings its window back; the panel shown or hidden from
// the View menu. And where a chosen window is put so it can be seen: inside its screen's working area.
public class GraphWindowListTests
{
    // ---- The list ----

    [Fact]
    public void WindowsAreListedInTheOrderTheyOpenUnderTheirTitles()
    {
        var graphs = new OpenGraphsViewModel();
        Assert.Equal("Graphs", graphs.Header);
        Assert.False(graphs.HasGraphs);

        graphs.Add("Histogram of Vout", () => { });
        graphs.Add("Boxplot of Reg1, Reg2, Reg3", () => { });
        graphs.Add("Histogram of Vout", () => { });

        Assert.Equal(["Histogram of Vout", "Boxplot of Reg1, Reg2, Reg3", "Histogram of Vout"], graphs.Items.Select(item => item.Title));
        Assert.Equal("Graphs (3)", graphs.Header);
        Assert.True(graphs.HasGraphs);
        Assert.All(graphs.Items, item => Assert.False(item.IsActive));
    }

    [Fact]
    public void FiftyWindowsAreFiftyItemsAndEachClosedOneLeaves()
    {
        var graphs = new OpenGraphsViewModel();
        var items = Enumerable.Range(1, 50).Select(index => graphs.Add($"Histogram of Vout{index:00}", () => { })).ToList();
        Assert.Equal("Graphs (50)", graphs.Header);

        graphs.Remove(items[0]);
        graphs.Remove(items[24]);
        graphs.Remove(items[49]);

        Assert.Equal(47, graphs.Items.Count);
        Assert.DoesNotContain(items[24], graphs.Items);
        Assert.Equal("Histogram of Vout02", graphs.Items[0].Title);
        Assert.Equal("Graphs (47)", graphs.Header);
    }

    [Fact]
    public void ATitleFollowsItsWindow()
    {
        var graphs = new OpenGraphsViewModel();
        var item = graphs.Add("Histogram of Vout", () => { });
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        graphs.Rename(item, "Output voltage");

        Assert.Equal("Output voltage", item.Title);
        Assert.Contains(nameof(OpenGraphItem.Title), changed);
    }

    [Fact]
    public void OnlyTheGraphLastActivatedIsMarked()
    {
        var graphs = new OpenGraphsViewModel();
        var first = graphs.Add("A", () => { });
        var second = graphs.Add("B", () => { });

        graphs.MarkActive(first);
        Assert.Equal([true, false], graphs.Items.Select(item => item.IsActive));

        graphs.MarkActive(second);
        Assert.Equal([false, true], graphs.Items.Select(item => item.IsActive));
        Assert.Same(second, graphs.ActiveItem);

        graphs.Remove(second);
        Assert.False(Assert.Single(graphs.Items).IsActive);
        Assert.Null(graphs.ActiveItem);
    }

    [Fact]
    public void ChoosingAGraphBringsOnlyItsWindowBack()
    {
        var graphs = new OpenGraphsViewModel();
        var brought = new List<string>();
        var first = graphs.Add("Same title", () => brought.Add("first"));
        var second = graphs.Add("Same title", () => brought.Add("second"));

        graphs.BringToFrontCommand.Execute(second);
        graphs.BringToFrontCommand.Execute(first);
        graphs.BringToFrontCommand.Execute(null);

        Assert.Equal(["second", "first"], brought);
    }

    [Fact]
    public void ThePanelIsShownToBeginWithAndToggledFromTheViewMenu()
    {
        var graphs = new OpenGraphsViewModel();
        Assert.True(graphs.IsPanelVisible);

        graphs.TogglePanelCommand.Execute(null);
        Assert.False(graphs.IsPanelVisible);

        graphs.TogglePanelCommand.Execute(null);
        Assert.True(graphs.IsPanelVisible);
    }

    [Fact]
    public void CloseAllClosesEveryOpenGraphUpdatesStateAndAllowsReopening()
    {
        var graphs = new OpenGraphsViewModel();
        Assert.False(graphs.CloseAllCommand.CanExecute(null));

        // Executing when empty must not throw.
        graphs.CloseAllCommand.Execute(null);
        Assert.Empty(graphs.Items);

        var closedTitles = new List<string>();
        var nonGraphClosed = false;

        OpenGraphItem? scatter = null;
        scatter = graphs.Add("Scatterplot of V1 vs V2", () => { }, () => { closedTitles.Add("Scatter"); graphs.Remove(scatter!); });
        OpenGraphItem? histogram = null;
        histogram = graphs.Add("Histogram of V1 (Panelled)", () => { }, () => { closedTitles.Add("Histogram"); graphs.Remove(histogram!); });
        OpenGraphItem? boxplot = null;
        boxplot = graphs.Add("Boxplot of V1, V2", () => { }, () => { closedTitles.Add("Boxplot"); graphs.Remove(boxplot!); });
        OpenGraphItem? prob = null;
        prob = graphs.Add("Probability Plot of V1", () => { }, () => { closedTitles.Add("Probability"); graphs.Remove(prob!); });
        OpenGraphItem? ecdf = null;
        ecdf = graphs.Add("Empirical CDF of V1", () => { }, () => { closedTitles.Add("ECDF"); graphs.Remove(ecdf!); });

        graphs.MarkActive(histogram);
        Assert.True(graphs.CloseAllCommand.CanExecute(null));
        Assert.Equal("Graphs (5)", graphs.Header);

        // Single graph close leaves remaining graphs open and command enabled.
        graphs.Remove(prob);
        Assert.Equal(4, graphs.Items.Count);
        Assert.True(graphs.CloseAllCommand.CanExecute(null));

        // CloseAll closes every remaining graph via its window close callback.
        graphs.CloseAllCommand.Execute(null);

        Assert.Equal(["Scatter", "Histogram", "Boxplot", "ECDF"], closedTitles);
        Assert.Empty(graphs.Items);
        Assert.False(graphs.HasGraphs);
        Assert.Null(graphs.ActiveItem);
        Assert.Equal("Graphs", graphs.Header);
        Assert.False(graphs.CloseAllCommand.CanExecute(null));
        Assert.False(nonGraphClosed);

        // Re-opening graphs after CloseAll works normally.
        var reopened = graphs.Add("Histogram of V3", () => { }, () => { });
        Assert.Single(graphs.Items);
        Assert.True(graphs.CloseAllCommand.CanExecute(null));
        Assert.Same(reopened, graphs.Items[0]);
    }

    // ---- Into view ----

    private static readonly PixelRect Screen = new(0, 0, 1600, 852);

    [Fact]
    public void AWindowInViewStaysWhereItIs()
    {
        Assert.Equal(new PixelPoint(222, 112), GraphWindowPlacement.IntoView(new PixelRect(222, 112, 760, 520), Screen));
        Assert.Equal(new PixelPoint(840, 332), GraphWindowPlacement.IntoView(new PixelRect(840, 332, 760, 520), Screen));
    }

    [Theory]
    [InlineData(1398, 1288, 840, 332)]
    [InlineData(1000, 200, 840, 200)]
    [InlineData(300, 600, 300, 332)]
    [InlineData(-400, -50, 0, 0)]
    [InlineData(5000, 5000, 840, 332)]
    public void AWindowBeyondTheScreenIsMovedTheLeastWayIntoIt(int x, int y, int expectedX, int expectedY) =>
        Assert.Equal(new PixelPoint(expectedX, expectedY), GraphWindowPlacement.IntoView(new PixelRect(x, y, 760, 520), Screen));

    [Fact]
    public void AWindowLargerThanTheScreenShowsItsTopLeft()
    {
        Assert.Equal(new PixelPoint(0, 0), GraphWindowPlacement.IntoView(new PixelRect(300, 300, 2000, 1200), Screen));
        Assert.Equal(new PixelPoint(1920, 0), GraphWindowPlacement.IntoView(new PixelRect(1700, -30, 1000, 1200), new PixelRect(1920, 0, 1280, 1000)));
    }

    // ---- GM-02: Session Registry Identity, Rename, Move, Snapshot & Cleanup ----

    [Fact]
    public void AddAssignsUniqueSessionIdsAndWorksheetMetadataSnapshot()
    {
        var graphs = new OpenGraphsViewModel();
        var ws1 = Guid.NewGuid();
        var ws2 = Guid.NewGuid();

        var first = graphs.Add("Hist 1", () => { }, graphType: GraphType.Histogram, sourceWorksheetId: ws1, sourceWorksheetName: "Lot_A");
        var second = graphs.Add("Hist 1", () => { }, graphType: GraphType.ScatterPlot, sourceWorksheetId: ws2, sourceWorksheetName: "Lot_B");

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.NotEqual(Guid.Empty, second.Id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(GraphType.Histogram, first.GraphType);
        Assert.Equal(ws1, first.SourceWorksheetId);
        Assert.Equal("Lot_A", first.SourceWorksheetName);
        Assert.Equal(GraphType.ScatterPlot, second.GraphType);
        Assert.Equal(ws2, second.SourceWorksheetId);
        Assert.Equal("Lot_B", second.SourceWorksheetName);
    }

    [Fact]
    public void TryRenameSyncsWindowTitleRejectsBlankAndPreservesOrderDuringActivation()
    {
        var graphs = new OpenGraphsViewModel();
        var appliedTitles = new List<string>();
        var a = graphs.Add("A", () => { }, applyTitle: t => appliedTitles.Add($"A:{t}"));
        var b = graphs.Add("B", () => { }, applyTitle: t => appliedTitles.Add($"B:{t}"));
        var c = graphs.Add("C", () => { }, applyTitle: t => appliedTitles.Add($"C:{t}"));

        Assert.False(graphs.TryRename(b, "   "));
        Assert.Equal("B", b.Title);
        Assert.Empty(appliedTitles);

        Assert.True(graphs.Move(2, 0)); // C, A, B
        Assert.Equal([c, a, b], graphs.Items);

        graphs.MarkActive(b);
        Assert.True(graphs.TryRename(b, "  B Custom  "));
        Assert.Equal("B Custom", b.Title);
        Assert.Equal(["B:B Custom"], appliedTitles);
        Assert.Equal([c, a, b], graphs.Items);
        Assert.Same(b, graphs.ActiveItem);

        // Newly created graphs append to the end without disturbing existing order.
        var d = graphs.Add("D", () => { });
        Assert.Equal([c, a, b, d], graphs.Items);

        // Out-of-range or no-op moves return false.
        Assert.False(graphs.Move(-1, 0));
        Assert.False(graphs.Move(0, 99));
        Assert.False(graphs.Move(1, 1));
    }

    [Fact]
    public void RemoveReleasesWindowCallbacksAndSnapshotCapture()
    {
        var graphs = new OpenGraphsViewModel();
        var model = new GraphRenderModel(
            "Plot Title",
            new GraphAxisModel(new GraphAxisRange(0, 1), [], "X"),
            new GraphAxisModel(new GraphAxisRange(0, 1), [], "Y"));
        var snapshot = new GraphExportSnapshot(model, null, GraphThemes.Light);

        WeakReference CreateAndRemove()
        {
            var payload = new byte[1024 * 256];
            var holder = new object();
            var item = graphs.Add(
                "Plot Title",
                () => { _ = payload.Length; },
                () => { _ = holder; },
                title => { _ = title; _ = payload.Length; },
                () => snapshot);
            Assert.Same(snapshot, item.CaptureSnapshot());

            var weak = new WeakReference(payload);
            graphs.Remove(item);
            Assert.Empty(graphs.Items);
            Assert.False(item.IsActive);
            Assert.Null(item.CaptureSnapshot());
            return weak;
        }

        var weakRef = CreateAndRemove();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weakRef.IsAlive);
    }

    // ---- GM-03: Metadata Labels, Inline Rename, MoveById & Drop Index Calculation ----

    [Fact]
    public void GraphTypeLabelAndMetadataSummaryFormatCleanly()
    {
        var graphs = new OpenGraphsViewModel();
        var item = graphs.Add("Vout", () => { }, graphType: GraphType.ProbabilityPlot, sourceWorksheetId: Guid.NewGuid(), sourceWorksheetName: "Lot_42");

        Assert.Equal("Probability Plot", item.GraphTypeLabel);
        Assert.Equal("Probability Plot · Lot_42", item.MetadataSummary);

        var noWs = graphs.Add("Vout", () => { }, graphType: GraphType.BoxPlot);
        Assert.Equal("Box Plot", noWs.MetadataSummary);
    }

    [Fact]
    public void InlineRenameBeginCommitAndCancelManageEditingState()
    {
        var graphs = new OpenGraphsViewModel();
        var applied = new List<string>();
        var a = graphs.Add("Alpha", () => { }, applyTitle: t => applied.Add(t));
        var b = graphs.Add("Beta", () => { });

        graphs.BeginRename(a);
        Assert.True(a.IsEditing);
        Assert.Equal("Alpha", a.EditingTitle);

        // Starting rename on another item cancels the previous editor cleanly.
        graphs.BeginRename(b);
        Assert.False(a.IsEditing);
        Assert.True(b.IsEditing);

        b.EditingTitle = "   ";
        Assert.False(graphs.CommitRename(b));
        Assert.True(b.IsEditing);

        b.EditingTitle = "  Beta Renamed  ";
        Assert.True(graphs.CommitRename(b));
        Assert.False(b.IsEditing);
        Assert.Equal("Beta Renamed", b.Title);

        graphs.BeginRename(a);
        a.EditingTitle = "Discarded";
        graphs.CancelRename(a);
        Assert.False(a.IsEditing);
        Assert.Equal("Alpha", a.Title);
    }

    [Fact]
    public void MoveByIdAndDropTargetIndexHandleUpwardDownwardAndClosedMidDrag()
    {
        var graphs = new OpenGraphsViewModel();
        var a = graphs.Add("A", () => { });
        var b = graphs.Add("B", () => { });
        var c = graphs.Add("C", () => { });

        // Drag last (2) before first (0) -> target index 0
        var upTarget = OpenGraphsViewModel.ComputeDropTargetIndex(2, 0, insertAfter: false, graphs.Items.Count);
        Assert.Equal(0, upTarget);
        Assert.True(graphs.MoveById(c.Id, upTarget));
        Assert.Equal([c, a, b], graphs.Items);

        // Drag first (0) after last (2) -> target index 2
        var downTarget = OpenGraphsViewModel.ComputeDropTargetIndex(0, 2, insertAfter: true, graphs.Items.Count);
        Assert.Equal(2, downTarget);
        Assert.True(graphs.MoveById(c.Id, downTarget));
        Assert.Equal([a, b, c], graphs.Items);

        // Closed mid-drag -> safely returns false without exception
        graphs.Remove(b);
        Assert.False(graphs.MoveById(b.Id, 0));
        Assert.Equal([a, c], graphs.Items);
    }
}
