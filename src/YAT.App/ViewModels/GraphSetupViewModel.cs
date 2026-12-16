using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using YAT.Application.Analyses;
using YAT.Application.Filtering;
using YAT.Application.Graphs;
using YAT.Application.Specifications;
using YAT.app.Graphs;
using YAT.Domain.Entities;

namespace YAT.app.ViewModels;

// One entry of an option list in the setup: the value it stands for and the text the list shows.
public sealed record SetupChoice<T>(T Value, string Name)
{
    public override string ToString() => Name;
}

// One choice in a role's list: a worksheet column, or "(None)" for an optional role.
public sealed record GraphColumnOption(Guid? WorksheetColumnId, string Name, string DataTypeName)
{
    public static readonly GraphColumnOption None = new(null, "(None)", string.Empty);

    public bool IsNone => WorksheetColumnId is null;

    public override string ToString() => Name;
}

// One role of the graph being set up, with the columns that may be assigned to it.
//
// A role takes either one column (SelectedOption) or several (SelectedOptions); which of the two is the role's own
// business, not the graph type's, so the dialog reads AllowsMultiple and nothing else.
public sealed partial class GraphRoleViewModel : ObservableObject
{
    internal GraphRoleViewModel(GraphRoleDefinition definition, IReadOnlyList<GraphColumnOption> options)
    {
        Definition = definition;
        Options = options;
        SelectedOptions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(SelectionSummary));
    }

    internal GraphRoleDefinition Definition { get; }

    public GraphVariableRole Role => Definition.Role;

    public string DisplayName => Definition.DisplayName;

    public bool IsRequired => Definition.IsRequired;

    // True when the role takes more than one column (a box plot's graph variables).
    public bool AllowsMultiple => Definition.AllowsMultiple;

    // Only columns whose data type the role allows; an optional role also offers "(None)" first.
    public IReadOnlyList<GraphColumnOption> Options { get; }

    [ObservableProperty]
    public partial GraphColumnOption? SelectedOption { get; set; }

    // The columns picked for a role that takes several. The order they were picked in is not kept: the configuration
    // reads them in the order the worksheet lists them (see SelectedColumnIds).
    public ObservableCollection<GraphColumnOption> SelectedOptions { get; } = [];

    public Guid? SelectedColumnId => SelectedOption?.WorksheetColumnId;

    // How many of the most a role that takes several columns may be given are picked (Task #060): "Selected: 3 / 50".
    public string SelectionSummary =>
        string.Create(CultureInfo.InvariantCulture, $"Selected: {SelectedOptions.Count} / {GraphRoleDefinition.MaximumColumns}");

    // Picks the role's columns in the order the worksheet lists them, as many as the role may be given
    // (GraphRoleDefinition.MaximumColumns) and no more, so Select All never asks for a graph the setup would refuse.
    public void SelectAll()
    {
        if (!AllowsMultiple)
        {
            return;
        }

        var wanted = Options.Where(option => !option.IsNone).Take(GraphRoleDefinition.MaximumColumns).ToArray();
        foreach (var option in SelectedOptions.Except(wanted).ToArray())
        {
            SelectedOptions.Remove(option);
        }

        foreach (var option in wanted.Where(option => !SelectedOptions.Contains(option)))
        {
            SelectedOptions.Add(option);
        }
    }

    // Picks none of the role's columns.
    public void ClearSelection()
    {
        if (AllowsMultiple)
        {
            SelectedOptions.Clear();
        }
    }

    // Every column this role is assigned, in worksheet order.
    public IReadOnlyList<Guid> SelectedColumnIds => AllowsMultiple
        ? [.. Options.Where(option => !option.IsNone && SelectedOptions.Contains(option))
            .Select(option => option.WorksheetColumnId!.Value)]
        : SelectedColumnId is { } columnId ? [columnId] : [];
}

// The graph setup dialog's state: the worksheet's columns, the roles of the chosen graph type, and the configuration
// that the assignments produce. Roles come from the graph specification, so no graph type is special-cased here.
// Metadata only: no worksheet values are read.
public sealed partial class GraphSetupViewModel : ViewModelBase
{
    private static readonly GraphConfigurationValidator Validator = new();

    private readonly GraphTypeDefinition _definition;
    private readonly IReadOnlyList<WorksheetColumn> _columns;
    private readonly Func<Guid, CancellationToken, Task<FilterValues>>? _loadFilterValues;

    // loadFilterValues: reads the values a filter condition can be chosen from (Tasks #049, #053); without it the setup
    // offers no filter.
    // appearance: how the graph is to look to begin with (Task #050: the default palette's colours, copied when the setup
    // is made); without it, the graph theme's own look.
    // palettes: the user's palettes, offered in the Appearance... dialog with the Palette Manager; none without them.
    public GraphSetupViewModel(
        GraphTypeDefinition definition,
        Worksheet worksheet,
        IReadOnlyList<WorksheetColumn> columns,
        Func<Guid, CancellationToken, Task<FilterValues>>? loadFilterValues = null,
        GraphAppearanceOptions? appearance = null,
        IGraphPaletteLibraryAccess? palettes = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(worksheet);
        ArgumentNullException.ThrowIfNull(columns);

        _definition = definition;
        _columns = columns;
        _loadFilterValues = loadFilterValues;
        Palettes = palettes;
        WorksheetId = worksheet.Id;
        WorksheetName = worksheet.Name;
        AvailableColumns = [.. columns.Select(Option)];

        Roles =
        [
            .. definition.Roles.Select(role => new GraphRoleViewModel(
                role,
                [
                    .. role.IsRequired ? Array.Empty<GraphColumnOption>() : [GraphColumnOption.None],
                    .. columns.Where(column => role.Allows(column.DataType)).Select(Option)
                ]))
        ];

        foreach (var role in Roles)
        {
            // Required roles start unassigned: the user chooses, nothing is guessed.
            role.SelectedOption = role.IsRequired ? null : GraphColumnOption.None;
            role.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraphRoleViewModel.SelectedOption))
                {
                    OnSelectionChanged();
                }
            };

            role.SelectedOptions.CollectionChanged += (_, _) => OnSelectionChanged();
        }

        // The fitted line is shown unless the user turns it off (only offered where the graph type draws one).
        ShowFittedLine = ProbabilityPlotOptions.Default.ShowFittedLine;

        // Several variables are drawn together unless the user asks for a graph of each.
        Layout = GraphVariableLayout.Together;

        // A specification starts empty: nothing is drawn until the user enters a value.
        LowerLimitText = string.Empty;
        TargetText = string.Empty;
        UpperLimitText = string.Empty;

        // A histogram starts as it always was: frequency over automatic bins, with nothing typed for the other modes,
        // and no normal fit.
        SelectedYScale = YScaleChoices[0];
        SelectedBinning = BinningChoices[0];
        BinCountText = string.Empty;
        BinWidthText = string.Empty;
        BinStartText = string.Empty;
        ShowNormalFit = HistogramOptions.Default.ShowNormalFit;

        // Every label starts as the graph type gives it, with nothing typed; whatever changes in the labels is checked
        // with the rest of the setup.
        Labels = new GraphLabelsEditorViewModel();
        Labels.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphLabelsEditorViewModel.Options))
            {
                OnSelectionChanged();
            }
        };

        // The legend starts as the graph type gives it, on the right.
        Legend = new GraphLegendEditorViewModel();
        Legend.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphLegendEditorViewModel.Options))
            {
                OnPropertyChanged(nameof(LegendAndStatisticsSummary));
                OnPropertyChanged(nameof(IsLegendOrStatisticsCustomized));
            }
        };

        // The appearance starts as the graph theme draws it, or with the palette it was given; it is chosen in a dialog of
        // its own (Appearance...).
        Appearance = appearance ?? GraphAppearanceOptions.Default;
        if (!Appearance.IsValid)
        {
            throw new ArgumentException("The appearance is not valid.", nameof(appearance));
        }

        // The boxes start as they have always been drawn; their options are chosen in a dialog of their own
        // (Box Plot Options...).
        BoxPlot = BoxPlotOptions.Default;

        // The statistics panel starts as the graph type gives it, with every statistic; a shown panel without any
        // statistic is checked with the rest of the setup.
        Statistics = new GraphStatisticsEditorViewModel(definition);
        Statistics.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphStatisticsEditorViewModel.Options))
            {
                OnSelectionChanged();
            }
        };

        // Every axis starts Auto, with nothing typed; the ranges are checked with the rest of the setup, too.
        Axes = new GraphAxesEditorViewModel(definition);
        Axes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphAxesEditorViewModel.Options))
            {
                OnSelectionChanged();
            }
        };

        OnSelectionChanged();
    }

    // What the histogram's bars can measure, in the order the setup offers them; the first is the default.
    public IReadOnlyList<SetupChoice<HistogramYScale>> YScaleChoices { get; } =
    [
        new(HistogramYScale.Frequency, "Frequency"),
        new(HistogramYScale.Percent, "Percent"),
        new(HistogramYScale.Density, "Density")
    ];

    // How the histogram's bins can be chosen; the first is the default.
    public IReadOnlyList<SetupChoice<HistogramBinningMode>> BinningChoices { get; } =
    [
        new(HistogramBinningMode.Auto, "Auto"),
        new(HistogramBinningMode.Count, "Number of bins"),
        new(HistogramBinningMode.WidthAndStart, "Bin width and start")
    ];

    // Whether the graph type can draw several variables together or each in a graph of its own; the setup offers the
    // choice only when it can.
    public bool SupportsVariableLayout => _definition.Supports(GraphCapability.VariableLayout);

    // How several variables are drawn: together in one graph (the default) or each in a graph of its own. It means
    // something only once two or more variables are selected.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTogether), nameof(IsSeparate))]
    public partial GraphVariableLayout Layout { get; set; }

    public bool IsTogether
    {
        get => Layout == GraphVariableLayout.Together;
        set
        {
            if (value)
            {
                Layout = GraphVariableLayout.Together;
            }
        }
    }

    public bool IsSeparate
    {
        get => Layout == GraphVariableLayout.Separate;
        set
        {
            if (value)
            {
                Layout = GraphVariableLayout.Separate;
            }
        }
    }

    // Whether the layout choice does anything: only with two or more variables selected.
    public bool IsLayoutEnabled => SelectedVariableCount >= 2;

    private int SelectedVariableCount =>
        Roles.Where(role => role.Role == GraphVariableRole.Variable).Sum(role => role.SelectedColumnIds.Count);

    // Whether the graph type has the histogram's Y scale and bins; the setup shows them only when it does.
    public bool SupportsHistogramControls => _definition.Supports(GraphCapability.HistogramControls);

    [ObservableProperty]
    public partial SetupChoice<HistogramYScale> SelectedYScale { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBinCountEnabled), nameof(IsBinWidthAndStartEnabled))]
    public partial SetupChoice<HistogramBinningMode> SelectedBinning { get; set; }

    // The number of bins, and the bin width and start, as typed. Only the fields of the chosen mode are read: text in
    // the others never stops the setup from being confirmed.
    [ObservableProperty]
    public partial string BinCountText { get; set; }

    [ObservableProperty]
    public partial string BinWidthText { get; set; }

    [ObservableProperty]
    public partial string BinStartText { get; set; }

    public bool IsBinCountEnabled => SelectedBinning?.Value == HistogramBinningMode.Count;

    public bool IsBinWidthAndStartEnabled => SelectedBinning?.Value == HistogramBinningMode.WidthAndStart;

    // Show normal fit: one of the histogram's own options, so it is offered with them. Unchecked to begin with.
    [ObservableProperty]
    public partial bool ShowNormalFit { get; set; }

    // Whether the graph type has a title and axis titles the user may change; the setup shows the labels only when it
    // does.
    public bool SupportsLabels => _definition.Supports(GraphCapability.Labels);

    // The graph title and the axis titles, edited the way the Edit Labels dialog of a drawn graph edits them.
    public GraphLabelsEditorViewModel Labels { get; }

    // Whether the graph type lets the user choose an axis range; the setup shows the ranges only when it does.
    public bool SupportsAxisRanges => Axes.SupportsAxisRanges;

    // The axis ranges, edited the way the Edit Axes dialog of a drawn graph edits them. Blank is Auto.
    public GraphAxesEditorViewModel Axes { get; }

    // Whether the graph type can have a legend; the setup shows the legend options only when it can.
    public bool SupportsLegend => _definition.Supports(GraphCapability.Legend);

    // The legend options, edited the way the Edit Legend dialog of a drawn graph edits them.
    public GraphLegendEditorViewModel Legend { get; }

    public string Title => _definition.DisplayName;

    // Whether the graph type offers a statistics panel; the setup shows the statistics options only when it does.
    public bool SupportsStatisticsPanel => _definition.Supports(GraphCapability.StatisticsPanel);

    // The statistics options, edited the way the Edit Statistics dialog of a drawn graph edits them.
    public GraphStatisticsEditorViewModel Statistics { get; }

    // Whether the graph type has an appearance the user may change; the setup offers Appearance... only when it does.
    public bool SupportsAppearance => _definition.Supports(GraphCapability.Appearance);

    // The appearance confirmed in the setup's Appearance... dialog - the same dialog a drawn graph's Edit Appearance...
    // opens. The graph theme's own look until then.
    [ObservableProperty]
    public partial GraphAppearanceOptions Appearance { get; set; }

    // Whether the graph type draws boxes with options of their own; the setup offers Box Plot Options... only when it
    // does.
    public bool SupportsBoxPlotControls => _definition.Supports(GraphCapability.BoxPlotControls);

    // The box plot options confirmed in the setup's Box Plot Options... dialog - the same dialog a drawn box plot's Edit
    // Box Plot... opens. Boxes as they have always been drawn until then.
    [ObservableProperty]
    public partial BoxPlotOptions BoxPlot { get; set; }

    // Whether the graph type draws a fitted line the user may hide; the setup shows the option only when it does.
    public bool SupportsFittedLine => _definition.Supports(GraphCapability.FittedLine);

    // Show fitted line: checked to begin with.
    [ObservableProperty]
    public partial bool ShowFittedLine { get; set; }

    // Whether the graph type draws a specification; the setup shows the LSL, Target and USL fields only when it does.
    public bool SupportsSpecificationLines => _definition.Supports(GraphCapability.SpecificationLines);

    // The specification as typed. Blank means "no value"; anything else must be a number (see SpecificationLimitParser).
    [ObservableProperty]
    public partial string LowerLimitText { get; set; }

    [ObservableProperty]
    public partial string TargetText { get; set; }

    [ObservableProperty]
    public partial string UpperLimitText { get; set; }

    // Whether the setup can filter the graph's rows (Tasks #049, #053): every graph type can, given a way to read a
    // column's values.
    public bool SupportsFilter => _loadFilterValues is not null;

    // Which rows the graph uses: null - every row - until conditions are applied in the Filter dialog. Not tied to the
    // graph's roles: any Numeric or String columns of the worksheet.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterSummary))]
    public partial RowFilter? Filter { get; set; }

    // The filter in a few words: "All rows", "1 condition", "3 conditions".
    public string FilterSummary => RowFilterEditorViewModel.Describe(Filter);

    // The Filter dialog's editor for the filter as it is now. A new condition starts on the group column the setup has
    // chosen, when there is one.
    public RowFilterEditorViewModel CreateFilterEditor() =>
        new(
            _columns,
            Filter,
            _loadFilterValues ?? throw new InvalidOperationException("This setup offers no filter."),
            Roles.FirstOrDefault(role => role.Role == GraphVariableRole.Group)?.SelectedColumnId);

    // The user's palettes for the Appearance... dialog (Task #050); null when there are none to offer.
    public IGraphPaletteLibraryAccess? Palettes { get; }

    public GraphType GraphType => _definition.GraphType;

    public Guid WorksheetId { get; }

    public string WorksheetName { get; }

    // True for multi-variable graph types (Histogram, Box Plot, Probability Plot, Empirical CDF); false for Scatter Plot.
    public bool SupportsAvailableVariablesSidebar => Roles.Any(role => role.AllowsMultiple);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredAvailableColumns))]
    public partial string VariableSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? BulkSelectionMessage { get; private set; }

    public IReadOnlyList<GraphColumnOption> FilteredAvailableColumns =>
        string.IsNullOrWhiteSpace(VariableSearchText)
            ? AvailableColumns
            : [.. AvailableColumns.Where(column => column.Name.Contains(VariableSearchText.Trim(), StringComparison.OrdinalIgnoreCase))];

    public bool IsLabelsCustomized => SupportsLabels && Labels.Options != GraphLabelOptions.Default;

    public string LabelsSummary => IsLabelsCustomized ? "Custom" : "Auto";

    public bool IsAxesCustomized => SupportsAxisRanges && (Axes.Options != GraphAxisRangeOptions.Default || Axes.ParseErrors.Count > 0);

    public string AxesSummary => IsAxesCustomized ? "Custom" : "Auto";

    public bool IsLegendOrStatisticsCustomized
    {
        get
        {
            var legendChanged = SupportsLegend && Legend.Options != GraphLegendOptions.Default;
            var statsChanged = SupportsStatisticsPanel && Statistics.Options != GraphStatisticsOptions.Default;
            return legendChanged || statsChanged;
        }
    }

    public string LegendAndStatisticsSummary
    {
        get
        {
            var parts = new List<string>(2);
            if (SupportsLegend && Legend.Options != GraphLegendOptions.Default)
            {
                parts.Add($"Legend: {Legend.SelectedMode.Name}");
            }

            if (SupportsStatisticsPanel && Statistics.Options != GraphStatisticsOptions.Default)
            {
                parts.Add("Stats: Custom");
            }

            return parts.Count == 0 ? "Auto" : string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// Selects all eligible variables matching the current search text without exceeding the 50-variable limit,
    /// without silent truncation, and without adding duplicates.
    /// </summary>
    public bool TrySelectAllMatchingVariables()
    {
        var role = Roles.FirstOrDefault(candidate => candidate.AllowsMultiple);
        if (role is null)
        {
            return false;
        }

        var eligibleIds = role.Options
            .Where(option => !option.IsNone)
            .Select(option => option.WorksheetColumnId!.Value)
            .ToHashSet();

        var toAdd = FilteredAvailableColumns
            .Where(option => option.WorksheetColumnId is { } id && eligibleIds.Contains(id))
            .Select(option => role.Options.First(candidate => candidate.WorksheetColumnId == option.WorksheetColumnId))
            .Where(option => !role.SelectedOptions.Contains(option))
            .ToArray();

        if (role.SelectedOptions.Count + toAdd.Length > GraphRoleDefinition.MaximumColumns)
        {
            BulkSelectionMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"Cannot add {toAdd.Length} variable(s): total would exceed the {GraphRoleDefinition.MaximumColumns}-variable limit (current: {role.SelectedOptions.Count} / {GraphRoleDefinition.MaximumColumns}).");
            return false;
        }

        foreach (var option in toAdd)
        {
            role.SelectedOptions.Add(option);
        }

        BulkSelectionMessage = null;
        return true;
    }

    /// <summary>
    /// Clears the multi-variable measurement selection without resetting unrelated settings.
    /// </summary>
    public void ClearVariableSelection()
    {
        var role = Roles.FirstOrDefault(candidate => candidate.AllowsMultiple);
        role?.ClearSelection();
        BulkSelectionMessage = null;
    }

    /// <summary>
    /// Explicitly assigns a column from the Available Variables sidebar to the specified target role.
    /// </summary>
    public bool TryAssignColumnToRole(GraphColumnOption column, GraphVariableRole targetRole)
    {
        ArgumentNullException.ThrowIfNull(column);
        var role = Roles.FirstOrDefault(candidate => candidate.Role == targetRole);
        if (role is null || column.WorksheetColumnId is null)
        {
            return false;
        }

        var matching = role.Options.FirstOrDefault(option => option.WorksheetColumnId == column.WorksheetColumnId);
        if (matching is null)
        {
            BulkSelectionMessage = $"{column.Name} ({column.DataTypeName}) is not compatible with {role.DisplayName}.";
            return false;
        }

        if (role.AllowsMultiple)
        {
            if (role.SelectedOptions.Contains(matching))
            {
                BulkSelectionMessage = null;
                return true;
            }

            if (role.SelectedOptions.Count >= GraphRoleDefinition.MaximumColumns)
            {
                BulkSelectionMessage = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Cannot add {column.Name}: maximum {GraphRoleDefinition.MaximumColumns} variables reached.");
                return false;
            }

            role.SelectedOptions.Add(matching);
            BulkSelectionMessage = null;
            return true;
        }

        role.SelectedOption = matching;
        BulkSelectionMessage = null;
        return true;
    }

    // All columns of the worksheet, for the dialog's column list.
    public IReadOnlyList<GraphColumnOption> AvailableColumns { get; }

    public IReadOnlyList<GraphRoleViewModel> Roles { get; }

    // False while a required role is unassigned, an assignment is not valid or the specification is not.
    [ObservableProperty]
    public partial bool CanConfirm { get; private set; }

    // Why the current assignments cannot be confirmed; null when they can.
    [ObservableProperty]
    public partial string? ValidationMessage { get; private set; }

    // What the setup asks for when it is confirmed - the configuration and how its variables are drawn - or null when
    // the configuration is not valid (ValidationMessage says why).
    public GraphSetupRequest? ConfirmRequest() =>
        Confirm() is { } configuration
            ? new GraphSetupRequest(configuration, SupportsVariableLayout ? Layout : GraphVariableLayout.Together)
            : null;

    // The configuration of the current assignments, or null when they are not valid (ValidationMessage says why).
    public GraphConfiguration? Confirm()
    {
        var (configuration, result) = Build();
        ValidationMessage = GraphValidationMessages.For(result, _definition);
        CanConfirm = result.IsValid;
        return result.IsValid ? configuration : null;
    }

    partial void OnLowerLimitTextChanged(string value) => OnSelectionChanged();

    partial void OnTargetTextChanged(string value) => OnSelectionChanged();

    partial void OnUpperLimitTextChanged(string value) => OnSelectionChanged();

    // The configuration the dialog describes, and everything that is wrong with it, in the order the dialog reads:
    // the column assignments first, then specification text that is not a number, then specification values that do
    // not fit together, then the labels, which the dialog shows last. A value that is not a number is left out of the
    // specification, so it is reported once, as text, and not again by the rules.
    private (GraphConfiguration Configuration, GraphValidationResult Result) Build()
    {
        var parseErrors = new List<GraphValidationError>();
        var specification = SupportsSpecificationLines
            ? new Specification(
                Parse(parseErrors, LowerLimitText, SpecificationField.LowerLimit),
                Parse(parseErrors, TargetText, SpecificationField.Target),
                Parse(parseErrors, UpperLimitText, SpecificationField.UpperLimit))
            : Specification.None;

        // One assignment per column a role is given: a role that takes several columns contributes one assignment
        // each, in worksheet order.
        var configuration = new GraphConfiguration(_definition.GraphType, WorksheetId,
        [
            .. Roles.SelectMany(role => role.SelectedColumnIds.Select(columnId => new GraphColumnAssignment(role.Role, columnId)))
        ])
        {
            StatisticsOptions = SupportsStatisticsPanel ? Statistics.Options : GraphStatisticsOptions.Default,
            AppearanceOptions = SupportsAppearance ? Appearance : GraphAppearanceOptions.Default,
            BoxPlotOptions = SupportsBoxPlotControls ? BoxPlot : BoxPlotOptions.Default,

            // Carried whatever the graph type; only one that declares FittedLine reads it.
            ProbabilityPlotOptions = new ProbabilityPlotOptions(ShowFittedLine),
            HistogramOptions = SupportsHistogramControls ? HistogramOptionsFromFields() : HistogramOptions.Default,
            Specification = specification,
            LabelOptions = SupportsLabels ? Labels.Options : GraphLabelOptions.Default,
            AxisRangeOptions = SupportsAxisRanges ? Axes.Options : GraphAxisRangeOptions.Default,
            LegendOptions = SupportsLegend ? Legend.Options : GraphLegendOptions.Default,
            Filter = Filter
        };

        var validation = Validator.Validate(configuration, _columns).Errors;
        IReadOnlyList<GraphValidationError> errors =
        [
            .. validation.Where(error => error.Field is null && error.LabelField is null && error.Axis is null),
            .. parseErrors,
            .. validation.Where(error => error.Field is not null),
            .. validation.Where(error => error.LabelField is not null),
            .. SupportsAxisRanges ? Axes.ParseErrors : Array.Empty<GraphValidationError>(),
            .. validation.Where(error => error.Axis is not null)
        ];

        return (configuration, errors.Count == 0 ? GraphValidationResult.Valid : new GraphValidationResult(errors));
    }

    // The value typed into one specification field, or null when it is blank - or when it is not a number, which is
    // then reported for that field. The parser is the one capability limits are read with.
    private static double? Parse(List<GraphValidationError> errors, string? text, SpecificationField field)
    {
        if (SpecificationLimitParser.TryParse(text, out var value))
        {
            return value;
        }

        errors.Add(new GraphValidationError(GraphValidationReason.SpecificationValueNotNumeric, Field: field));
        return null;
    }

    // The histogram options the fields describe. Only the chosen mode's fields are read; text that is not a usable
    // number is left out, and the validator then says which value is missing - one message per field, whether it was
    // blank or not a number. Numbers are read as everywhere in YAT: invariant culture, whole numbers for a count.
    private HistogramOptions HistogramOptionsFromFields()
    {
        var mode = SelectedBinning.Value;
        return new HistogramOptions(
            SelectedYScale.Value,
            mode,
            BinCount: mode == HistogramBinningMode.Count ? ParseCount(BinCountText) : null,
            BinWidth: mode == HistogramBinningMode.WidthAndStart ? ParseNumber(BinWidthText) : null,
            BinStart: mode == HistogramBinningMode.WidthAndStart ? ParseNumber(BinStartText) : null,
            ShowNormalFit: ShowNormalFit);
    }

    private static int? ParseCount(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : null;

    private static double? ParseNumber(string? text) =>
        SpecificationLimitParser.TryParse(text, out var value) ? value : null;

    partial void OnAppearanceChanged(GraphAppearanceOptions value) => OnSelectionChanged();

    partial void OnFilterChanged(RowFilter? value) => OnSelectionChanged();

    partial void OnBoxPlotChanged(BoxPlotOptions value) => OnSelectionChanged();

    partial void OnSelectedYScaleChanged(SetupChoice<HistogramYScale> value) => OnSelectionChanged();

    partial void OnSelectedBinningChanged(SetupChoice<HistogramBinningMode> value) => OnSelectionChanged();

    partial void OnBinCountTextChanged(string value) => OnSelectionChanged();

    partial void OnBinWidthTextChanged(string value) => OnSelectionChanged();

    partial void OnBinStartTextChanged(string value) => OnSelectionChanged();

    private void OnSelectionChanged()
    {
        // The constructor sets the histogram choices and the labels after other properties whose change handlers land
        // here.
        if (SelectedYScale is null || SelectedBinning is null || Labels is null || Axes is null || Statistics is null)
        {
            return;
        }

        // Checked as it is edited, and said while it cannot be confirmed (Task #048): OK is unavailable then, so this is
        // the only place the user learns why. The same rules and words as Confirm, which checks once more.
        var result = Build().Result;
        CanConfirm = result.IsValid;
        OnPropertyChanged(nameof(IsLayoutEnabled));
        OnPropertyChanged(nameof(LabelsSummary));
        OnPropertyChanged(nameof(IsLabelsCustomized));
        OnPropertyChanged(nameof(AxesSummary));
        OnPropertyChanged(nameof(IsAxesCustomized));
        OnPropertyChanged(nameof(LegendAndStatisticsSummary));
        OnPropertyChanged(nameof(IsLegendOrStatisticsCustomized));
        ValidationMessage = GraphValidationMessages.For(result, _definition);
    }

    private static GraphColumnOption Option(WorksheetColumn column) => new(column.Id, column.Name, column.DataType.ToString());
}
