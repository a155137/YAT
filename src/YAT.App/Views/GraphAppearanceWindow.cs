using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using YAT.Application.Graphs;
using YAT.app.Graphs;
using YAT.app.ViewModels;

namespace YAT.app.Views;

// The appearance dialog (Task #046): the graph setup's Appearance... and a graph window's Edit Appearance... are this
// one dialog, with the one appearance editor, OK and Cancel. OK is available only while the appearance is valid - every
// colour "#RRGGBB", a custom palette of one to sixteen colours - and the dialog says why when it is not. Modal to the
// window it was opened from.
internal sealed class GraphAppearanceWindow : Window
{
    private GraphAppearanceWindow(GraphAppearanceEditorViewModel appearance, IGraphPaletteLibraryAccess? palettes)
    {
        Title = "Appearance";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var validation = SetupDialogChrome.BindSemanticForeground(
            new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 480
            },
            SetupDialogChrome.DangerBrushKey);

        var confirm = new Button
        {
            Content = "OK",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true
        };
        confirm.Classes.Add("accent");
        confirm.Click += (_, _) =>
        {
            if (appearance.IsValid && appearance.Options is { } options)
            {
                Close(options);
            }
        };

        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true
        };
        cancel.Click += (_, _) => Close(null);

        // Why OK is not available: shown only while the appearance cannot be confirmed.
        void ShowValidity()
        {
            var message = appearance.ValidationMessage;
            confirm.IsEnabled = message is null;
            validation.Text = message;
            validation.IsVisible = message is not null;
        }

        appearance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphAppearanceEditorViewModel.ValidationMessage))
            {
                ShowValidity();
            }
        };
        ShowValidity();

        // Manage... opens the Palette Manager over this dialog. Whatever it saved is offered from then on; the colours being
        // edited here stay exactly as they were (Task #050).
        Func<Task>? manage = palettes is null
            ? null
            : async () =>
            {
                await GraphPaletteManagerWindow.ShowAsync(this, palettes.CreateManager());
                appearance.UpdateChoices(palettes.Choices);
            };

        var editor = GraphAppearanceEditor.Create(appearance, manage);
        Content = new StackPanel
        {
            Margin = new Thickness(20, 18),
            Spacing = 14,
            Children =
            {
                editor,
                validation,
                new TextBlock
                {
                    Text = GraphAppearanceEditorViewModel.Note,
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 420
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { confirm, cancel }
                }
            }
        };

        // Once the dialog is on screen and laid out: onto the first list.
        Opened += (_, _) => Dispatcher.UIThread.Post(
            () => editor.GetLogicalDescendants().OfType<ComboBox>().FirstOrDefault()?.Focus(),
            DispatcherPriority.Loaded);
    }

    // Shows the dialog over its owner and returns the confirmed appearance, or null when it was cancelled. palettes: the
    // user's palette library, for Manage...; without it the dialog offers no Manage... (the palettes it was given are
    // still offered).
    public static Task<GraphAppearanceOptions?> ShowAsync(
        Window owner,
        GraphAppearanceEditorViewModel appearance,
        IGraphPaletteLibraryAccess? palettes = null) =>
        new GraphAppearanceWindow(appearance, palettes).ShowDialog<GraphAppearanceOptions?>(owner);
}

// The Edit Appearance dialog of one graph window, owned by it.
internal sealed class AvaloniaGraphAppearanceDialog : IGraphAppearanceDialog
{
    private readonly Window _owner;
    private readonly IGraphPaletteLibraryAccess? _palettes;

    // palettes: the user's palettes to offer, and the Palette Manager (Task #050); none without them.
    public AvaloniaGraphAppearanceDialog(Window owner, IGraphPaletteLibraryAccess? palettes = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        _palettes = palettes;
    }

    public Task<GraphAppearanceOptions?> EditAsync(GraphTypeDefinition definition, GraphAppearanceOptions current) =>
        GraphAppearanceWindow.ShowAsync(
            _owner,
            new GraphAppearanceEditorViewModel(definition, current, _palettes?.Choices, _palettes),
            _palettes);
}
