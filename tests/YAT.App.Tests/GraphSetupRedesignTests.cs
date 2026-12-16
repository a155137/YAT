using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YAT.Application.Graphs;
using YAT.app.ViewModels;
using YAT.app.Views;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using AvaloniaApplication = Avalonia.Application;

namespace YAT.App.Tests;

public sealed class GraphSetupRedesignTests
{
    private static readonly Worksheet Worksheet = new() { Id = Guid.NewGuid(), Name = "FT_Demo_Sheet" };

    private static readonly WorksheetColumn Lot = Column("Lot", WorksheetDataType.String, 0);
    private static readonly WorksheetColumn Site = Column("SITE", WorksheetDataType.Numeric, 1);

    private static readonly IReadOnlyList<WorksheetColumn> Numeric =
        [.. Enumerable.Range(1, 55).Select(i => Column($"Vth_{i:00}", WorksheetDataType.Numeric, i + 1))];

    private static readonly IReadOnlyList<WorksheetColumn> Columns = [Lot, Site, .. Numeric];

    private static WorksheetColumn Column(string name, WorksheetDataType dataType, int index) => new()
    {
        Id = Guid.NewGuid(),
        WorksheetId = Worksheet.Id,
        Index = index,
        Name = name,
        DataType = dataType
    };

    private static GraphSetupViewModel CreateSetup(GraphType graphType, IReadOnlyList<WorksheetColumn>? columns = null) =>
        new(GraphTypeDefinitions.For(graphType), Worksheet, columns ?? Columns);

    [Fact]
    public void ScatterPlotDisablesAvailableVariablesSidebarWhileOtherFourEnableIt()
    {
        Assert.False(CreateSetup(GraphType.ScatterPlot).SupportsAvailableVariablesSidebar);
        Assert.True(CreateSetup(GraphType.Histogram).SupportsAvailableVariablesSidebar);
        Assert.True(CreateSetup(GraphType.BoxPlot).SupportsAvailableVariablesSidebar);
        Assert.True(CreateSetup(GraphType.ProbabilityPlot).SupportsAvailableVariablesSidebar);
        Assert.True(CreateSetup(GraphType.EmpiricalCdf).SupportsAvailableVariablesSidebar);
    }

    [Fact]
    public void SearchFiltersAvailableColumnsAndPreservesExistingSelection()
    {
        var setup = CreateSetup(GraphType.Histogram);
        var role = Assert.Single(setup.Roles, r => r.AllowsMultiple);

        Assert.True(setup.TryAssignColumnToRole(setup.AvailableColumns[2], GraphVariableRole.Variable)); // Vth_01
        setup.VariableSearchText = "Vth_5";

        Assert.All(setup.FilteredAvailableColumns, c => Assert.Contains("Vth_5", c.Name, StringComparison.OrdinalIgnoreCase));
        Assert.Single(role.SelectedOptions);
        Assert.Equal("Vth_01", role.SelectedOptions[0].Name);
    }

    [Fact]
    public void SelectAllRespectsSearchAndEmptySearchWithoutDuplicates()
    {
        var setup = CreateSetup(GraphType.ProbabilityPlot, [Lot, Site, .. Numeric.Take(12)]);
        var role = Assert.Single(setup.Roles, r => r.AllowsMultiple);

        setup.VariableSearchText = "Vth_0"; // Vth_01..Vth_09 (9 items)
        Assert.True(setup.TrySelectAllMatchingVariables());
        Assert.Equal(9, role.SelectedOptions.Count);
        Assert.Null(setup.BulkSelectionMessage);

        // Re-running must not create duplicates
        Assert.True(setup.TrySelectAllMatchingVariables());
        Assert.Equal(9, role.SelectedOptions.Count);

        // Clearing search selects all remaining eligible numeric columns (Lot is String -> excluded, Site + 12 = 13)
        setup.VariableSearchText = string.Empty;
        Assert.True(setup.TrySelectAllMatchingVariables());
        Assert.Equal(13, role.SelectedOptions.Count);
        Assert.DoesNotContain(role.SelectedOptions, o => o.Name == "Lot");
    }

    [Fact]
    public void SelectAllExceedingFiftyLimitPreservesPreviousSelectionAndReportsMessage()
    {
        var setup = CreateSetup(GraphType.EmpiricalCdf); // 1 String + 56 Numeric (Site + 55 Vth)
        var role = Assert.Single(setup.Roles, r => r.AllowsMultiple);

        // Pick 3 valid columns first
        Assert.True(setup.TryAssignColumnToRole(setup.AvailableColumns[2], GraphVariableRole.Variable));
        Assert.True(setup.TryAssignColumnToRole(setup.AvailableColumns[3], GraphVariableRole.Variable));
        Assert.True(setup.TryAssignColumnToRole(setup.AvailableColumns[4], GraphVariableRole.Variable));
        var before = role.SelectedOptions.Select(o => o.Name).ToArray();

        // Bulk Select All across all 56 numeric columns exceeds 50 -> must reject without altering previous selection
        Assert.False(setup.TrySelectAllMatchingVariables());
        Assert.Equal(before, role.SelectedOptions.Select(o => o.Name).ToArray());
        Assert.NotNull(setup.BulkSelectionMessage);
        Assert.Contains("50", setup.BulkSelectionMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ClearSelectionClearsVariablesWithoutResettingGroupPanelOrOptions()
    {
        var setup = CreateSetup(GraphType.Histogram);
        var varRole = Assert.Single(setup.Roles, r => r.AllowsMultiple);
        var groupRole = Assert.Single(setup.Roles, r => r.Role == GraphVariableRole.Group);
        var lotOption = Assert.Single(groupRole.Options, o => o.Name == "Lot");

        groupRole.SelectedOption = lotOption;
        setup.Labels.GraphTitleText = "Custom Title";
        setup.TryAssignColumnToRole(setup.AvailableColumns[2], GraphVariableRole.Variable);

        setup.ClearVariableSelection();

        Assert.Empty(varRole.SelectedOptions);
        Assert.Equal(lotOption, groupRole.SelectedOption);
        Assert.Equal("Custom Title", setup.Labels.GraphTitleText);
        Assert.Null(setup.BulkSelectionMessage);
    }

    [Fact]
    public void SecondaryOptionSummariesReflectCustomizedSettings()
    {
        var setup = CreateSetup(GraphType.Histogram);
        Assert.Equal("Auto", setup.LabelsSummary);
        Assert.False(setup.IsLabelsCustomized);
        Assert.Equal("Auto", setup.AxesSummary);
        Assert.False(setup.IsAxesCustomized);
        Assert.Equal("Auto", setup.LegendAndStatisticsSummary);
        Assert.False(setup.IsLegendOrStatisticsCustomized);

        setup.Labels.SelectedGraphTitleMode = setup.Labels.LabelModeChoices.First(m => m.Value == GraphLabelMode.Custom);
        setup.Labels.GraphTitleText = "Vth Distribution";
        Assert.Equal("Custom", setup.LabelsSummary);
        Assert.True(setup.IsLabelsCustomized);

        setup.Axes.XMinimumText = "0.4";
        Assert.Equal("Custom", setup.AxesSummary);
        Assert.True(setup.IsAxesCustomized);

        setup.Legend.SelectedMode = setup.Legend.ModeChoices.First(m => m.Value == GraphLegendMode.Hide);
        Assert.Contains("Legend:", setup.LegendAndStatisticsSummary, StringComparison.Ordinal);
        Assert.True(setup.IsLegendOrStatisticsCustomized);
    }

    [Fact(Explicit = true)]
    public void GraphSetupWindowRendersAllFiveTypesAndCapturesScreenshots()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (AvaloniaApplication.Current is null)
                {
                    AppBuilder.Configure<YAT.app.App>()
                        .UsePlatformDetect()
                        .WithInterFont()
                        .SetupWithoutStarting();
                }

                var app = AvaloniaApplication.Current!;
                var originalTheme = app.RequestedThemeVariant;
                var repoRoot = FindRepoRoot();
                var dir = Path.Combine(repoRoot, "artifacts", "ui-04");
                Directory.CreateDirectory(dir);

                try
                {
                    WorksheetColumn[] sampleCols = [Lot, Site, .. Numeric.Take(8)];

                    // 1. Compact Scatter Plot (Light)
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    var scatterSetup = CreateSetup(GraphType.ScatterPlot, sampleCols);
                    var scatterWin = new GraphSetupWindow(scatterSetup);
                    scatterWin.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.Null(scatterWin.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "AvailableVariablesPanel"));
                    Assert.True(scatterWin.Width <= 660);
                    CaptureWindow(scatterWin, Path.Combine(dir, "01-scatter-setup-light.png"));
                    scatterWin.Close();

                    // 2. Histogram (Dark + Select All)
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                    var histSetup = CreateSetup(GraphType.Histogram, sampleCols);
                    histSetup.TrySelectAllMatchingVariables();
                    var histWin = new GraphSetupWindow(histSetup);
                    histWin.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotNull(histWin.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "AvailableVariablesPanel"));
                    Assert.NotNull(histWin.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "SelectAll"));
                    Assert.NotNull(histWin.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ClearSelection"));
                    CaptureWindow(histWin, Path.Combine(dir, "02-histogram-setup-dark.png"));
                    histWin.Close();

                    // 3. Box Plot, Probability Plot, Empirical CDF (Light)
                    app.RequestedThemeVariant = ThemeVariant.Light;
                    foreach (var (gt, file) in new[]
                             {
                                 (GraphType.BoxPlot, "03-boxplot-setup-light.png"),
                                 (GraphType.ProbabilityPlot, "04-probplot-setup-light.png"),
                                 (GraphType.EmpiricalCdf, "05-ecdf-setup-light.png")
                             })
                    {
                        var vm = CreateSetup(gt, sampleCols);
                        vm.TryAssignColumnToRole(vm.AvailableColumns[2], GraphVariableRole.Variable);
                        var win = new GraphSetupWindow(vm);
                        win.Show();
                        Dispatcher.UIThread.RunJobs();
                        CaptureWindow(win, Path.Combine(dir, file));
                        win.Close();
                    }
                }
                finally
                {
                    app.RequestedThemeVariant = originalTheme;
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new AggregateException(failure);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "YAT.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private static void CaptureWindow(Window window, string path)
    {
        var pixelSize = new PixelSize(Math.Max(1, (int)Math.Ceiling(window.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(window.Bounds.Height)));
        using var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        rtb.Render(window);
#pragma warning disable CS0618
        rtb.Save(path);
#pragma warning restore CS0618
    }
}
