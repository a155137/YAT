using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using YAT.Application.Graphs;
using YAT.app.ViewModels;

namespace YAT.app.Views;

// The graph setup dialog, shared by every graph type:
// - Scatter Plot uses a compact single-column layout without an Available Variables sidebar.
// - Multi-variable graph types (Histogram, Box Plot, Probability Plot, Empirical CDF) use a dual-region layout with
//   a searchable Available Variables sidebar, bulk selection controls, and synchronized role selectors.
internal sealed class GraphSetupWindow : Window
{
    private readonly GraphSetupViewModel _setup;
    private readonly TextBlock _validation;
    private readonly Button _confirm;

    internal GraphSetupWindow(GraphSetupViewModel setup)
    {
        _setup = setup;
        DataContext = setup;
        Title = $"{setup.Title} Setup";
        Width = setup.SupportsAvailableVariablesSidebar ? 900 : 640;
        MinWidth = setup.SupportsAvailableVariablesSidebar ? 780 : 520;
        MinHeight = 440;
        MaxHeight = 760;
        SizeToContent = SizeToContent.Height;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _validation = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "ValidationMessage",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            },
            SetupDialogChrome.DangerBrushKey);
        DockPanel.SetDock(_validation, Dock.Right);
        ShowValidation(setup.ValidationMessage);

        _confirm = new Button
        {
            Name = "CreateGraphButton",
            Content = "Create Graph",
            MinWidth = 108,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            IsEnabled = setup.CanConfirm
        };
        _confirm.Classes.Add("accent");
        _confirm.Click += (_, _) => Confirm();

        var cancel = new Button
        {
            Name = "CancelButton",
            Content = "Cancel",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true
        };
        cancel.Click += (_, _) => Close(null);

        var appearance = new Button
        {
            Name = "Appearance",
            Content = "Appearance...",
            MinWidth = 100,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsVisible = setup.SupportsAppearance
        };
        appearance.Click += async (_, _) =>
        {
            var edited = await GraphAppearanceWindow.ShowAsync(
                this,
                new GraphAppearanceEditorViewModel(GraphTypeDefinitions.For(setup.GraphType), setup.Appearance, setup.Palettes?.Choices, setup.Palettes),
                setup.Palettes);
            if (edited is not null)
            {
                setup.Appearance = edited;
            }
        };

        var boxPlot = new Button
        {
            Name = "BoxPlotOptions",
            Content = "Box Plot Options...",
            MinWidth = 120,
            Margin = new Thickness(8, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsVisible = setup.SupportsBoxPlotControls
        };
        boxPlot.Click += async (_, _) =>
        {
            var edited = await GraphBoxPlotWindow.ShowAsync(this, new GraphBoxPlotEditorViewModel(setup.BoxPlot));
            if (edited is not null)
            {
                setup.BoxPlot = edited;
            }
        };

        setup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphSetupViewModel.CanConfirm))
            {
                _confirm.IsEnabled = setup.CanConfirm;
            }
            else if (e.PropertyName == nameof(GraphSetupViewModel.ValidationMessage))
            {
                ShowValidation(setup.ValidationMessage);
            }
        };

        var header = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 2),
            Children =
            {
                _validation,
                new TextBlock
                {
                    Text = $"Worksheet: {setup.WorksheetName}",
                    FontWeight = FontWeight.SemiBold,
                    Opacity = 0.8,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };

        var body = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = BuildMainBody(setup, appearance, boxPlot)
        };

        var footer = new DockPanel
        {
            LastChildFill = false,
            Margin = new Thickness(0, 4, 0, 0),
            Children =
            {
                new TextBlock
                {
                    Text = "Creates an independent graph window.",
                    Opacity = 0.65,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Docked(
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children = { _confirm, cancel }
                    },
                    Dock.Right)
            }
        };

        var root = new Grid
        {
            Margin = new Thickness(18, 16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            RowSpacing = 12
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(body);
        root.Children.Add(footer);

        Content = root;
    }

    public static Task<GraphSetupRequest?> ShowAsync(Window owner, GraphSetupViewModel setup) =>
        new GraphSetupWindow(setup).ShowDialog<GraphSetupRequest?>(owner);

    private Control BuildMainBody(GraphSetupViewModel setup, Button appearance, Button boxPlot)
    {
        var rightColumn = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                BuildConfigurationCard(setup),
                BuildSecondaryOptions(setup, appearance, boxPlot)
            }
        };

        if (!setup.SupportsAvailableVariablesSidebar)
        {
            return rightColumn;
        }

        var dualRegion = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("245,14,*")
        };

        var sidebar = BuildAvailableVariablesSidebar(setup);
        Grid.SetColumn(sidebar, 0);
        Grid.SetColumn(rightColumn, 2);
        dualRegion.Children.Add(sidebar);
        dualRegion.Children.Add(rightColumn);
        return dualRegion;
    }

    private static Control BuildAvailableVariablesSidebar(GraphSetupViewModel setup)
    {
        var multiRole = setup.Roles.First(role => role.AllowsMultiple);
        var hasPanel = setup.Roles.Any(role => role.Role == GraphVariableRole.Panel);

        var colCountBadgeText = new TextBlock
        {
            Text = $"{setup.AvailableColumns.Count} cols"
        };
        var colCountBadge = SetupDialogChrome.CreateBadge(colCountBadgeText);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock
        {
            Text = "Available Variables",
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(colCountBadge, 1);
        header.Children.Add(colCountBadge);

        var searchBox = new TextBox
        {
            Name = "VariableSearchBox",
            PlaceholderText = "Search columns..."
        };
        searchBox.Bind(TextBox.TextProperty, new Binding(nameof(GraphSetupViewModel.VariableSearchText))
        {
            Source = setup,
            Mode = BindingMode.TwoWay
        });

        var selectAll = new Button
        {
            Name = "SelectAll",
            Content = "Select All",
            Padding = new Thickness(10, 4),
            FontSize = 11.5
        };
        selectAll.Click += (_, _) => setup.TrySelectAllMatchingVariables();

        var clearSelection = new Button
        {
            Name = "ClearSelection",
            Content = "Clear Selection",
            Padding = new Thickness(10, 4),
            FontSize = 11.5
        };
        clearSelection.Click += (_, _) => setup.ClearVariableSelection();

        var summaryText = new TextBlock
        {
            Name = "SelectionSummary",
            FontWeight = FontWeight.SemiBold
        };
        summaryText.Bind(TextBlock.TextProperty, new Binding(nameof(GraphRoleViewModel.SelectionSummary)) { Source = multiRole });
        var summaryBadge = SetupDialogChrome.CreateBadge(summaryText, isActive: true);

        var bulkRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4,
            Children = { selectAll, clearSelection, summaryBadge }
        };

        var availableList = new ListBox
        {
            Name = "AvailableVariablesList",
            ItemTemplate = ColumnTemplate(),
            Height = 220,
            SelectionMode = SelectionMode.Single
        };
        availableList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(GraphSetupViewModel.FilteredAvailableColumns))
        {
            Source = setup
        });

        availableList.DoubleTapped += (_, _) =>
        {
            if (availableList.SelectedItem is GraphColumnOption picked)
            {
                var targetRole = picked.DataTypeName == "Numeric"
                    ? GraphVariableRole.Variable
                    : GraphVariableRole.Group;
                setup.TryAssignColumnToRole(picked, targetRole);
            }
        };

        var addVariable = new Button
        {
            Name = "AddVariableButton",
            Content = "+ Add Variable",
            Padding = new Thickness(9, 4),
            FontSize = 11.5
        };
        addVariable.Click += (_, _) =>
        {
            if (availableList.SelectedItem is GraphColumnOption picked)
            {
                setup.TryAssignColumnToRole(picked, GraphVariableRole.Variable);
            }
        };

        var assignGroup = new Button
        {
            Name = "AssignGroupButton",
            Content = "→ Group",
            Padding = new Thickness(9, 4),
            FontSize = 11.5
        };
        assignGroup.Click += (_, _) =>
        {
            if (availableList.SelectedItem is GraphColumnOption picked)
            {
                setup.TryAssignColumnToRole(picked, GraphVariableRole.Group);
            }
        };

        var assignPanel = new Button
        {
            Name = "AssignPanelButton",
            Content = "→ Panel",
            Padding = new Thickness(9, 4),
            FontSize = 11.5,
            IsVisible = hasPanel
        };
        assignPanel.Click += (_, _) =>
        {
            if (availableList.SelectedItem is GraphColumnOption picked)
            {
                setup.TryAssignColumnToRole(picked, GraphVariableRole.Panel);
            }
        };

        var assignRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4,
            Children = { addVariable, assignGroup, assignPanel }
        };

        var bulkWarning = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                Name = "BulkSelectionMessage",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5
            },
            SetupDialogChrome.WarningBrushKey);
        bulkWarning.Bind(TextBlock.TextProperty, new Binding(nameof(GraphSetupViewModel.BulkSelectionMessage)) { Source = setup });
        bulkWarning.Bind(IsVisibleProperty, new Binding(nameof(GraphSetupViewModel.BulkSelectionMessage))
        {
            Source = setup,
            Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty
        });

        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                header,
                searchBox,
                bulkRow,
                availableList,
                assignRow,
                bulkWarning,
                new TextBlock
                {
                    Text = "Double-click or use buttons to assign; dropdowns on the right stay synced.",
                    Opacity = 0.65,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        return SetupDialogChrome.CreateCard(content, name: "AvailableVariablesPanel");
    }

    private static Control BuildConfigurationCard(GraphSetupViewModel setup)
    {
        var typeBadge = SetupDialogChrome.CreateBadge(new TextBlock { Text = setup.Title }, isActive: true);
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(new TextBlock
        {
            Text = "Graph Variables & Configuration",
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(typeBadge, 1);
        titleRow.Children.Add(typeBadge);

        var stack = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                titleRow,
                Roles(setup)
            }
        };

        var specific = GraphSpecificControls(setup);
        if (specific is not null)
        {
            stack.Children.Add(new Separator { Margin = new Thickness(0, 2) });
            stack.Children.Add(specific);
        }

        return SetupDialogChrome.CreateCard(stack, name: "GraphConfigurationCard");
    }

    private static Control? GraphSpecificControls(GraphSetupViewModel setup)
    {
        if (!setup.SupportsHistogramControls && !setup.SupportsFittedLine && !setup.SupportsSpecificationLines)
        {
            return null;
        }

        var panel = new StackPanel { Spacing = 8 };

        if (setup.SupportsHistogramControls)
        {
            panel.Children.Add(HistogramControls(setup));
            panel.Children.Add(Option(setup, "Show normal fit", nameof(GraphSetupViewModel.ShowNormalFit)));
        }

        if (setup.SupportsFittedLine)
        {
            panel.Children.Add(Option(setup, "Show fitted line", nameof(GraphSetupViewModel.ShowFittedLine)));
        }

        if (setup.SupportsSpecificationLines)
        {
            var specRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var specLabel = new TextBlock
            {
                Text = "Specification",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            var specFields = Specification(setup);
            Grid.SetColumn(specFields, 1);
            specRow.Children.Add(specLabel);
            specRow.Children.Add(specFields);
            panel.Children.Add(specRow);
        }

        return panel;
    }

    private static Control BuildSecondaryOptions(GraphSetupViewModel setup, Button appearance, Button boxPlot)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = "Secondary Options",
            FontWeight = FontWeight.SemiBold,
            FontSize = 12.5,
            Opacity = 0.85
        });

        if (setup.SupportsLabels)
        {
            var badgeText = new TextBlock { Name = "LabelsSummaryText" };
            badgeText.Bind(TextBlock.TextProperty, new Binding(nameof(GraphSetupViewModel.LabelsSummary)) { Source = setup });
            var badge = SetupDialogChrome.CreateBadge(badgeText, setup.IsLabelsCustomized);
            setup.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraphSetupViewModel.IsLabelsCustomized))
                {
                    SetupDialogChrome.UpdateBadgeStyle(badge, setup.IsLabelsCustomized);
                }
            };

            stack.Children.Add(SetupDialogChrome.CreateCollapsibleSection(
                "Labels",
                badge,
                GraphLabelsEditor.Create(setup.Labels),
                name: "LabelsSection"));
        }

        if (setup.SupportsAxisRanges)
        {
            var badgeText = new TextBlock { Name = "AxesSummaryText" };
            badgeText.Bind(TextBlock.TextProperty, new Binding(nameof(GraphSetupViewModel.AxesSummary)) { Source = setup });
            var badge = SetupDialogChrome.CreateBadge(badgeText, setup.IsAxesCustomized);
            setup.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraphSetupViewModel.IsAxesCustomized))
                {
                    SetupDialogChrome.UpdateBadgeStyle(badge, setup.IsAxesCustomized);
                }
            };

            stack.Children.Add(SetupDialogChrome.CreateCollapsibleSection(
                "Axes",
                badge,
                GraphAxesEditor.Create(setup.Axes),
                name: "AxesSection"));
        }

        if (setup.SupportsLegend || setup.SupportsStatisticsPanel)
        {
            var badgeText = new TextBlock { Name = "LegendStatisticsSummaryText" };
            badgeText.Bind(TextBlock.TextProperty, new Binding(nameof(GraphSetupViewModel.LegendAndStatisticsSummary)) { Source = setup });
            var badge = SetupDialogChrome.CreateBadge(badgeText, setup.IsLegendOrStatisticsCustomized);
            setup.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraphSetupViewModel.IsLegendOrStatisticsCustomized))
                {
                    SetupDialogChrome.UpdateBadgeStyle(badge, setup.IsLegendOrStatisticsCustomized);
                }
            };

            var content = new StackPanel { Spacing = 8 };
            if (setup.SupportsLegend)
            {
                content.Children.Add(new TextBlock { Text = "Legend", FontWeight = FontWeight.SemiBold, FontSize = 12 });
                content.Children.Add(GraphLegendEditor.Create(setup.Legend));
            }

            if (setup.SupportsStatisticsPanel)
            {
                content.Children.Add(new TextBlock { Text = "Statistics Panel", FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
                content.Children.Add(GraphStatisticsEditor.Create(setup.Statistics, compact: true));
            }

            var title = setup.SupportsLegend && setup.SupportsStatisticsPanel
                ? "Legend & Statistics"
                : setup.SupportsLegend ? "Legend" : "Statistics";

            stack.Children.Add(SetupDialogChrome.CreateCollapsibleSection(
                title,
                badge,
                content,
                name: "LegendStatisticsSection"));
        }

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 0),
            Children = { appearance, boxPlot }
        };
        stack.Children.Add(actionsRow);

        return stack;
    }

    private void ShowValidation(string? message)
    {
        _validation.Text = message;
        _validation.IsVisible = !string.IsNullOrEmpty(message);
        ToolTip.SetTip(_validation, message);
    }

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    private static Control Roles(GraphSetupViewModel setup)
    {
        var panel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = VerticalAlignment.Top
        };

        var row = 0;
        foreach (var role in setup.Roles)
        {
            var selector = role.AllowsMultiple ? MultipleSelector(role) : SingleSelector(role);
            AddRoleRow(panel, row++, role.DisplayName, selector);

            if (role.AllowsMultiple && setup.SupportsVariableLayout)
            {
                AddRoleRow(panel, row++, "Display", Display(setup));
            }
        }

        if (setup.SupportsFilter)
        {
            AddRoleRow(panel, row, "Filter", RowFilterSetupRow.Create(
                setup, nameof(GraphSetupViewModel.FilterSummary), setup.CreateFilterEditor, edited => setup.Filter = edited.Filter));
        }

        return panel;
    }

    private static void AddRoleRow(Grid panel, int row, string text, Control selector) =>
        AddRoleRow(
            panel,
            row,
            new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 165,
                TextWrapping = TextWrapping.Wrap
            },
            selector);

    private static void AddRoleRow(Grid panel, int row, Control label, Control selector)
    {
        panel.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        label.Margin = new Thickness(0, 5, 12, 5);
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        panel.Children.Add(label);

        selector.Margin = new Thickness(0, 5);
        Grid.SetRow(selector, row);
        Grid.SetColumn(selector, 1);
        panel.Children.Add(selector);
    }

    private static Control Display(GraphSetupViewModel setup)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var (text, property) in new[]
                 {
                     ("Together", nameof(GraphSetupViewModel.IsTogether)),
                     ("Separate", nameof(GraphSetupViewModel.IsSeparate))
                 })
        {
            var choice = new RadioButton { Content = text, GroupName = "Display", Name = property };
            choice.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Source = setup, Mode = BindingMode.TwoWay });
            choice.Bind(IsEnabledProperty, new Binding(nameof(GraphSetupViewModel.IsLayoutEnabled)) { Source = setup });
            row.Children.Add(choice);
        }

        return row;
    }

    private static CheckBox Option(GraphSetupViewModel setup, string text, string property)
    {
        var option = new CheckBox { Content = text, Name = property };
        option.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Source = setup, Mode = BindingMode.TwoWay });
        return option;
    }

    private static Control HistogramControls(GraphSetupViewModel setup)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };

        AddLabelled(grid, 0, "Y scale", Choice(setup, setup.YScaleChoices, nameof(GraphSetupViewModel.SelectedYScale)));
        AddLabelled(grid, 1, "Bins", Choice(setup, setup.BinningChoices, nameof(GraphSetupViewModel.SelectedBinning)));

        var fields = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 2) };
        AddField(fields, setup, "Number", nameof(GraphSetupViewModel.BinCountText),
            placeholder: "30", enabledProperty: nameof(GraphSetupViewModel.IsBinCountEnabled));
        AddField(fields, setup, "Width", nameof(GraphSetupViewModel.BinWidthText),
            placeholder: "100", enabledProperty: nameof(GraphSetupViewModel.IsBinWidthAndStartEnabled));
        AddField(fields, setup, "Start", nameof(GraphSetupViewModel.BinStartText),
            placeholder: "14000", enabledProperty: nameof(GraphSetupViewModel.IsBinWidthAndStartEnabled));
        Grid.SetRow(fields, 2);
        Grid.SetColumn(fields, 1);
        grid.Children.Add(fields);

        return grid;
    }

    private static void AddLabelled(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 12, 3) };
        Grid.SetRow(text, row);
        grid.Children.Add(text);

        control.Margin = new Thickness(0, 3);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
    }

    private static ComboBox Choice<T>(GraphSetupViewModel setup, IReadOnlyList<SetupChoice<T>> choices, string property)
    {
        var selector = new ComboBox { ItemsSource = choices, MinWidth = 180, Name = property };
        selector.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(property) { Source = setup, Mode = BindingMode.TwoWay });
        return selector;
    }

    private static Control Specification(GraphSetupViewModel setup)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        AddField(row, setup, "LSL", nameof(GraphSetupViewModel.LowerLimitText));
        AddField(row, setup, "Target", nameof(GraphSetupViewModel.TargetText));
        AddField(row, setup, "USL", nameof(GraphSetupViewModel.UpperLimitText));
        return row;
    }

    private static void AddField(
        Panel row,
        GraphSetupViewModel setup,
        string label,
        string property,
        string placeholder = "—",
        string? enabledProperty = null)
    {
        var editor = new TextBox
        {
            Width = 76,
            MinHeight = 0,
            Padding = new Thickness(6, 2),
            HorizontalContentAlignment = HorizontalAlignment.Right,
            PlaceholderText = placeholder
        };

        editor.Name = property;
        editor.Bind(TextBox.TextProperty, new Binding(property) { Source = setup, Mode = BindingMode.TwoWay });
        if (enabledProperty is not null)
        {
            editor.Bind(IsEnabledProperty, new Binding(enabledProperty) { Source = setup });
        }

        row.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 2, 12, 2),
            Children =
            {
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                editor
            }
        });
    }

    private static Control SingleSelector(GraphRoleViewModel role)
    {
        var selector = new ComboBox
        {
            ItemsSource = role.Options,
            ItemTemplate = ColumnTemplate(),
            MinWidth = 160,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = role.IsRequired ? "Select a column" : null
        };

        selector.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(GraphRoleViewModel.SelectedOption))
        {
            Source = role,
            Mode = BindingMode.TwoWay
        });

        return selector;
    }

    private static Control MultipleSelector(GraphRoleViewModel role)
    {
        var list = new ListBox
        {
            Name = "VariablesList",
            ItemsSource = role.Options,
            ItemTemplate = ColumnTemplate(),
            MinWidth = 200,
            MaxHeight = 132,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle
        };

        var mirroring = false;
        list.SelectionChanged += (_, _) =>
        {
            if (mirroring)
            {
                return;
            }

            mirroring = true;
            try
            {
                var selected = list.SelectedItems?.OfType<GraphColumnOption>().ToArray() ?? [];
                foreach (var option in role.SelectedOptions.Except(selected).ToArray())
                {
                    role.SelectedOptions.Remove(option);
                }

                foreach (var option in selected.Where(option => !role.SelectedOptions.Contains(option)))
                {
                    role.SelectedOptions.Add(option);
                }
            }
            finally
            {
                mirroring = false;
            }
        };

        role.SelectedOptions.CollectionChanged += (_, _) =>
        {
            if (mirroring || list.SelectedItems is not { } items)
            {
                return;
            }

            mirroring = true;
            try
            {
                foreach (var option in items.OfType<GraphColumnOption>().Except(role.SelectedOptions).ToArray())
                {
                    items.Remove(option);
                }

                foreach (var option in role.SelectedOptions.Where(option => !items.Contains(option)))
                {
                    items.Add(option);
                }
            }
            finally
            {
                mirroring = false;
            }
        };

        return list;
    }

    private static IDataTemplate ColumnTemplate() =>
        new FuncDataTemplate<GraphColumnOption>((option, _) => option is null
            ? null
            : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = option.Name },
                    new TextBlock { Text = option.DataTypeName, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 }
                }
            });

    private void Confirm()
    {
        if (_setup.ConfirmRequest() is { } request)
        {
            Close(request);
        }
    }
}
