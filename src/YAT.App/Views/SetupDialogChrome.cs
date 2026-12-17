using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace YAT.app.Views;

/// <summary>
/// Locally-scoped visual chrome helpers for redesigned setup dialogs.
/// Uses Avalonia FluentTheme dynamic resources so Light and Dark themes stay consistent
/// without modifying global styles for MainWindow or Worksheet.
/// </summary>
internal static class SetupDialogChrome
{
    public const string DangerBrushKey = "YatDangerBrush";
    public const string WarningBrushKey = "YatWarningBrush";
    public const string SuccessBrushKey = "YatSuccessBrush";
    public const string InfoBrushKey = "YatInfoBrush";
    public const string MutedTextBrushKey = "YatMutedTextBrush";

    public static T BindSemanticForeground<T>(T control, string resourceKey) where T : Control
    {
        control.Bind(TextBlock.ForegroundProperty, control.GetResourceObservable(resourceKey));
        return control;
    }

    public static Border BindSemanticBorder(Border border, string resourceKey)
    {
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable(resourceKey));
        return border;
    }

    public static Button StyleActionButton(Button button, bool isPrimary = false, bool isCancel = false)
    {
        button.MinWidth = Math.Max(button.MinWidth, 88);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        if (isPrimary)
        {
            button.IsDefault = true;
            if (!button.Classes.Contains("accent"))
            {
                button.Classes.Add("accent");
            }
        }

        if (isCancel)
        {
            button.IsCancel = true;
        }

        return button;
    }

    public static Border CreateCard(Control child, string? name = null, Thickness? padding = null)
    {
        var border = new Border
        {
            Name = name,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(12, 10),
            Child = child
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("SystemControlBackgroundChromeMediumLowBrush"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return border;
    }

    public static Border CreateBadge(TextBlock textBlock, bool isActive = false)
    {
        textBlock.FontSize = 11;
        textBlock.VerticalAlignment = VerticalAlignment.Center;

        var badge = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = textBlock
        };
        UpdateBadgeStyle(badge, isActive);
        return badge;
    }

    public static void UpdateBadgeStyle(Border badge, bool isActive)
    {
        if (isActive)
        {
            badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable("SystemControlHighlightAccentBrush"));
            badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        }
        else
        {
            badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
            badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("SystemControlBackgroundBaseLowBrush"));
        }
    }

    public static Control CreateCollapsibleSection(
        string title,
        Border summaryBadge,
        Control content,
        string name,
        bool initiallyExpanded = false)
    {
        var chevron = new TextBlock
        {
            Text = initiallyExpanded ? "▾" : "▸",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };

        var titleText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto")
        };
        headerRow.Children.Add(chevron);
        Grid.SetColumn(titleText, 1);
        headerRow.Children.Add(titleText);
        Grid.SetColumn(summaryBadge, 2);
        headerRow.Children.Add(summaryBadge);

        var headerButton = new Button
        {
            Name = $"{name}Toggle",
            Content = headerRow,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };

        var bodyHost = new Border
        {
            Name = $"{name}Content",
            IsVisible = initiallyExpanded,
            Padding = new Thickness(12, 8, 12, 10),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = content
        };
        bodyHost.Bind(Border.BorderBrushProperty, bodyHost.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        bodyHost.Bind(Border.BackgroundProperty, bodyHost.GetResourceObservable("SystemControlBackgroundAltHighBrush"));

        headerButton.Click += (_, _) =>
        {
            bodyHost.IsVisible = !bodyHost.IsVisible;
            chevron.Text = bodyHost.IsVisible ? "▾" : "▸";
        };

        var container = new Border
        {
            Name = name,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children = { headerButton, bodyHost }
            }
        };
        container.Bind(Border.BackgroundProperty, container.GetResourceObservable("SystemControlBackgroundChromeMediumLowBrush"));
        container.Bind(Border.BorderBrushProperty, container.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        return container;
    }
}
