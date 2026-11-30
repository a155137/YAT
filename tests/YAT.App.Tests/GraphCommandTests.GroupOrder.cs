using YAT.Application.Filtering;
using YAT.Application.Graphs;
using YAT.app.Graphs.Rendering;
using YAT.app.ViewModels;

namespace YAT.App.Tests;

// The order a graph's groups are drawn in (Task #059), from the Graph menu over a real project: a numeric group column's
// groups from the smallest value up with "(Missing)" last - after the row filter as before it - and a text column's in
// the order they are first seen. The legend, the colours and the statistics panel follow the same order.
public partial class GraphCommandTests
{
    private const string GroupOrderData =
        "Reg1\tSITE\tLOT\n" +
        "15.02\t5\tB\n14.97\t1\tA\n15.10\t7\t\n15.00\t3\tC\n15.05\t\tB\n14.95\t7\tA\n15.08\t3\tC\n15.12\t5\tB\n";

    private static async Task<GraphPresentationState> DrawGroupedAsync(
        Runtime runtime,
        GraphType type,
        string group,
        Action<GraphSetupViewModel>? options = null,
        string variable = "Reg1")
    {
        runtime.GraphDialogs.Answer = setup =>
        {
            options?.Invoke(setup);
            return ConfirmWithVariables(setup, [variable], group);
        };
        await Command(runtime, type).ExecuteAsync(null);
        return runtime.GraphWindows.Graphs[^1];
    }

    [Theory]
    [InlineData(GraphType.Histogram)]
    [InlineData(GraphType.ProbabilityPlot)]
    [InlineData(GraphType.EmpiricalCdf)]
    [InlineData(GraphType.BoxPlot)]
    public async Task ANumericGroupColumnIsDrawnFromItsSmallestValueUpWithMissingLast(GraphType type)
    {
        using var runtime = new Runtime();
        await runtime.StartAsync();
        await runtime.PasteAsync(GroupOrderData);

        var graph = await DrawGroupedAsync(runtime, type, "SITE");

        // Seen as 5, 1, 7, 3, Missing.
        Assert.Equal([("1", 0), ("3", 1), ("5", 2), ("7", 3), ("(Missing)", 4)], graph.Frame.Legend!.Entries.Select(entry => (entry.Label, entry.SeriesIndex)));
        if (graph.Frame.StatisticsPanel is { } panel)
        {
            Assert.Equal(["1", "3", "5", "7", "(Missing)"], panel.Rows.Select(row => row.Label));
            Assert.Equal([0, 1, 2, 3, 4], panel.Rows.Select(row => row.SeriesIndex!.Value));
        }
    }

    [Fact]
    public async Task AFilteredNumericGroupColumnKeepsItsOrder()
    {
        using var runtime = new Runtime();
        await runtime.StartAsync();
        await runtime.PasteAsync(GroupOrderData);

        var graph = await DrawGroupedAsync(runtime, GraphType.Histogram, "SITE", setup =>
        {
            var site = setup.AvailableColumns.Single(option => option.Name == "SITE").WorksheetColumnId!.Value;
            setup.Filter = new RowFilter(new NumericValueSetCondition(site, [7, 3]));
        });

        Assert.Equal([("3", 0), ("7", 1)], graph.Frame.Legend!.Entries.Select(entry => (entry.Label, entry.SeriesIndex)));
        Assert.Equal(["3", "7"], graph.Frame.StatisticsPanel!.Rows.Select(row => row.Label));
    }

    [Fact]
    public async Task ATextGroupColumnKeepsTheOrderItsValuesAreFirstSeenIn()
    {
        using var runtime = new Runtime();
        await runtime.StartAsync();
        await runtime.PasteAsync(GroupOrderData);

        var graph = await DrawGroupedAsync(runtime, GraphType.EmpiricalCdf, "LOT");

        Assert.Equal(["B", "A", "(Missing)", "C"], graph.Frame.Legend!.Entries.Select(entry => entry.Label));
    }

    [Fact]
    public async Task FtImportedSiteColumnOrdersGroupsNumericallyBeforeAndAfterSaveReopen()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yat_fts01_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var csvPath = Path.Combine(dir, "LOT001_FT1_1.csv");
            File.WriteAllText(csvPath,
                "ID,BIN,SITE,PARM1\n" +
                "1,1,10,1.1\n" +
                "2,1,2,1.2\n" +
                "3,1,0,1.3\n" +
                "4,1,11,1.4\n" +
                "5,1,1,1.5\n" +
                "6,1,,1.6\n");

            var profile = new YAT.Application.ImportProfiles.ImportProfile
            {
                Id = Guid.NewGuid(),
                Name = "FTS01_Site",
                SchemaVersion = YAT.Application.ImportProfiles.ImportProfile.CurrentSchemaVersion,
                FilenameRules = new YAT.Application.ImportProfiles.FilenameRuleSet
                {
                    AcceptedExtensions = [".csv"],
                    Mode = YAT.Application.ImportProfiles.FilenameRuleMode.Structured,
                    SegmentDelimiters = ['_'],
                    LotId = new YAT.Application.ImportProfiles.FilenameFieldRule { Kind = YAT.Application.ImportProfiles.FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                    TestStage = new YAT.Application.ImportProfiles.FilenameFieldRule { Kind = YAT.Application.ImportProfiles.FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                    FilePart = new YAT.Application.ImportProfiles.FilenameFieldRule { Kind = YAT.Application.ImportProfiles.FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                    Retest = new YAT.Application.ImportProfiles.FilenameRetestRule
                    {
                        OriginalToken = "FT1",
                        RoleField = new YAT.Application.ImportProfiles.FilenameFieldRule { Kind = YAT.Application.ImportProfiles.FilenameFieldKind.WholeSegment, SegmentIndex = 1 }
                    }
                },
                StructureRules = new YAT.Application.ImportProfiles.DatalogStructureRuleSet
                {
                    Delimiter = ",",
                    HeaderRow = new YAT.Application.ImportProfiles.RowIdentifier { Kind = YAT.Application.ImportProfiles.RowMatchKind.FixedRowIndex, RowNumber = 1 },
                    DataStartRow = new YAT.Application.ImportProfiles.RowIdentifier { Kind = YAT.Application.ImportProfiles.RowMatchKind.FixedRowIndex, RowNumber = 2 },
                    BinColumn = new YAT.Application.ImportProfiles.ColumnSelector { Kind = YAT.Application.ImportProfiles.ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
                    SiteColumn = new YAT.Application.ImportProfiles.ColumnSelector { Kind = YAT.Application.ImportProfiles.ColumnSelectorKind.HeaderName, HeaderName = "SITE" },
                    IgnoredColumns = [new YAT.Application.ImportProfiles.ColumnSelector { Kind = YAT.Application.ImportProfiles.ColumnSelectorKind.HeaderName, HeaderName = "ID" }]
                },
                BinRules = new YAT.Application.ImportProfiles.BinRuleSet { GoodBins = ["1"], NonRetestFailBins = [] },
                MissingValueRules = new YAT.Application.ImportProfiles.MissingValueRuleSet { Policy = YAT.Application.ImportProfiles.MissingValuePolicy.UseMissing, Markers = [""] }
            };

            var projectPath = Path.Combine(dir, "fts01.yat");
            using (var runtime = new Runtime())
            {
                await runtime.StartAsync();
                var ct = TestContext.Current.CancellationToken;
                var discovered = new YAT.Application.FtImport.FtFileDiscoveryService().DiscoverFiles(profile, [csvPath], cancellationToken: ct);
                var plan = new YAT.Application.FtImport.FtImportSelectionModel(discovered).BuildImportPlan().Plan!;
                var schemaSvc = new YAT.Application.FtImport.FtSchemaPreparationService();
                var schema = schemaSvc.ScanUnionSchema(plan, ct).UnionSchema!;
                var prep = schemaSvc.PrepareImportPlan(schema, ["PARM1"], cancellationToken: ct).Plan!;
                var imported = await runtime.Lifecycle.CurrentSession!.ImportFtDatalogAsync("FT_Site", prep, cancellationToken: ct);
                Assert.True(imported.IsSuccess);
                await runtime.Project.PublishImportedWorksheetAsync(imported.Worksheet!, imported.Columns);
                await runtime.Project.GridLoadTask;

                var graph = await DrawGroupedAsync(runtime, GraphType.Histogram, "Site", variable: "PARM1");
                Assert.Equal(["0", "1", "2", "10", "11", "(Missing)"], graph.Frame.Legend!.Entries.Select(e => e.Label));
                Assert.Equal(["0", "1", "2", "10", "11", "(Missing)"], graph.Frame.StatisticsPanel!.Rows.Select(r => r.Label));

                runtime.ProjectDialogs.SavePaths.Enqueue(projectPath);
                Assert.True(await runtime.Lifecycle.SaveAsAsync());
            }

            using (var reopened = new Runtime())
            {
                await reopened.StartAsync();
                reopened.ProjectDialogs.OpenPaths.Enqueue(projectPath);
                Assert.True(await reopened.Lifecycle.OpenProjectAsync());
                reopened.Project.SelectedWorksheet = reopened.Project.Worksheets.Single(w => w.Name == "FT_Site");
                await reopened.Project.GridLoadTask;
                var graphAfterReopen = await DrawGroupedAsync(reopened, GraphType.Histogram, "Site", variable: "PARM1");
                Assert.Equal(["0", "1", "2", "10", "11", "(Missing)"], graphAfterReopen.Frame.Legend!.Entries.Select(e => e.Label));
                Assert.Equal(["0", "1", "2", "10", "11", "(Missing)"], graphAfterReopen.Frame.StatisticsPanel!.Rows.Select(r => r.Label));
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
