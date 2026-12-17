using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using YAT.Application.Graphs;
using YAT.app.Graphs;

namespace YAT.app.Views;

internal sealed class GraphFontSizeWindow : Window
{
    private GraphFontSizeWindow(GraphFontElement element, float currentSize)
    {
        var label = ElementLabel(element);
        Title = $"Edit {label} Font Size";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var box = new NumericUpDown
        {
            Name = "FontSizeInput",
            Value = (decimal)currentSize,
            Minimum = (decimal)GraphFontSizes.MinimumSize,
            Maximum = (decimal)GraphFontSizes.MaximumSize,
            Increment = (decimal)GraphFontSizes.Step,
            FormatString = "0.#",
            Width = 140,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var validation = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 300,
                IsVisible = false
            },
            SetupDialogChrome.DangerBrushKey);

        var confirm = new Button
        {
            Name = "ConfirmFontSize",
            Content = "OK",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true
        };
        confirm.Classes.Add("accent");

        var cancel = new Button
        {
            Name = "CancelFontSize",
            Content = "Cancel",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true
        };
        cancel.Click += (_, _) => Close(null);

        float? CurrentValue() => box.Value is { } value ? (float)value : null;

        void UpdateValidity()
        {
            var value = CurrentValue();
            var valid = value is { } size && GraphFontSizes.IsValidSize(size);
            confirm.IsEnabled = valid;
            validation.Text = valid
                ? null
                : $"Enter a font size from {GraphFontSizes.MinimumSize} to {GraphFontSizes.MaximumSize} in steps of {GraphFontSizes.Step}.";
            validation.IsVisible = !valid;
        }

        box.ValueChanged += (_, _) => UpdateValidity();
        confirm.Click += (_, _) =>
        {
            if (CurrentValue() is { } size && GraphFontSizes.IsValidSize(size))
            {
                Close(size);
            }
        };
        UpdateValidity();

        Content = new StackPanel
        {
            Margin = new Thickness(20, 18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = $"{label} font size ({GraphFontSizes.MinimumSize}–{GraphFontSizes.MaximumSize})" },
                box,
                validation,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { confirm, cancel }
                }
            }
        };

        Opened += (_, _) => Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Loaded);
    }

    public static Task<float?> ShowAsync(Window owner, GraphFontElement element, float currentSize) =>
        new GraphFontSizeWindow(element, currentSize).ShowDialog<float?>(owner);

    internal static string ElementLabel(GraphFontElement element) => element switch
    {
        GraphFontElement.Title => "Graph Title",
        GraphFontElement.XAxisTitle => "X Axis Title",
        GraphFontElement.YAxisTitle => "Y Axis Title",
        GraphFontElement.XTickLabel => "X Tick Labels",
        GraphFontElement.YTickLabel => "Y Tick Labels",
        GraphFontElement.Legend => "Legend",
        GraphFontElement.Statistics => "Statistics",
        GraphFontElement.PanelTitle => "Panel Title",
        GraphFontElement.ReferenceLineLabel => "Reference Line Labels",
        _ => "Font"
    };
}

internal sealed class AvaloniaGraphFontSizeDialog : IGraphFontSizeDialog
{
    private readonly Window _owner;

    public AvaloniaGraphFontSizeDialog(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
    }

    public Task<float?> EditAsync(GraphTypeDefinition definition, GraphFontElement element, float currentSize) =>
        GraphFontSizeWindow.ShowAsync(_owner, element, currentSize);
}
