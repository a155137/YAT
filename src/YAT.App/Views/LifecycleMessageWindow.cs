using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YAT.app.Lifecycle;

namespace YAT.app.Views;

// A small modal message window for the project lifecycle: the Save / Discard / Cancel prompt, or an error with OK.
// Closing it without choosing returns SaveChangesChoice.Cancel.
internal sealed class LifecycleMessageWindow : Window
{
    private LifecycleMessageWindow(
        string title,
        string message,
        string? detail,
        params (string Text, SaveChangesChoice Choice, bool IsDefault, bool IsCancel, bool InitialFocus)[] buttons)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 360;
        MaxWidth = 520;

        var text = new StackPanel { Spacing = 6 };
        text.Children.Add(new TextBlock { Text = message, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (detail is not null)
        {
            text.Children.Add(new TextBlock { Text = detail, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        }

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        Button? initialFocusButton = null;
        foreach (var (buttonText, choice, isDefault, isCancel, initialFocus) in buttons)
        {
            var button = new Button
            {
                Content = buttonText,
                MinWidth = 80,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsDefault = isDefault,
                IsCancel = isCancel
            };
            if (isDefault)
            {
                button.Classes.Add("accent");
            }

            if (initialFocus)
            {
                initialFocusButton = button;
            }

            button.Click += (_, _) => Close(choice);
            buttonRow.Children.Add(button);
        }

        if (initialFocusButton is not null)
        {
            Opened += (_, _) => initialFocusButton.Focus();
        }

        Content = new StackPanel
        {
            Margin = new Thickness(20, 18),
            Spacing = 18,
            Children = { text, buttonRow }
        };
    }

    public static Task<SaveChangesChoice> AskSaveChangesAsync(Window owner, string projectName, bool closing) =>
        new LifecycleMessageWindow(
                "YAT",
                closing ? "Save this project before closing?" : "Save this project before continuing?",
                $"“{projectName}” has not been saved to a project file.",
                ("Save", SaveChangesChoice.Save, true, false, false),
                ("Discard", SaveChangesChoice.Discard, false, false, false),
                ("Cancel", SaveChangesChoice.Cancel, false, true, false))
            .ShowDialog<SaveChangesChoice>(owner);

    public static Task ShowErrorAsync(Window owner, string message) =>
        new LifecycleMessageWindow("YAT", message, null, ("OK", SaveChangesChoice.Cancel, true, true, false))
            .ShowDialog<SaveChangesChoice>(owner);

    // A message with OK (Task #051.C: "YAT has been updated to vX.Y.Z.").
    public static Task ShowInformationAsync(Window owner, string message) => ShowErrorAsync(owner, message);

    // A question with an accept button (the default) and Cancel; true when accepted (Task #051.C: Install Update).
    public static async Task<bool> ConfirmAsync(Window owner, string message, string detail, string accept) =>
        await new LifecycleMessageWindow(
                "YAT",
                message,
                detail,
                (accept, SaveChangesChoice.Save, true, false, false),
                ("Cancel", SaveChangesChoice.Cancel, false, true, false))
            .ShowDialog<SaveChangesChoice>(owner) == SaveChangesChoice.Save;

    // Mandatory confirmation for deleting one worksheet: Cancel is default/focused and Escape cancels.
    public static async Task<bool> ConfirmDeleteWorksheetAsync(
        Window owner,
        string worksheetName,
        long rowCount,
        int columnCount,
        int associatedGraphCount)
    {
        var rowLabel = rowCount == 1 ? "1 row" : $"{rowCount:N0} rows";
        var colLabel = columnCount == 1 ? "1 column" : $"{columnCount:N0} columns";
        var lines = new List<string> { $"Metadata: {rowLabel} · {colLabel}." };
        if (associatedGraphCount > 0)
        {
            lines.Add(associatedGraphCount == 1
                ? "1 open graph window associated with this worksheet will be closed."
                : $"{associatedGraphCount:N0} open graph windows associated with this worksheet will be closed.");
        }

        lines.Add("This action cannot be undone.");
        var dialog = new LifecycleMessageWindow(
            "Delete Worksheet",
            $"Delete worksheet “{worksheetName}”?",
            string.Join(Environment.NewLine, lines),
            ("Delete", SaveChangesChoice.Save, false, false, false),
            ("Cancel", SaveChangesChoice.Cancel, true, true, true));

        return await dialog.ShowDialog<SaveChangesChoice>(owner) == SaveChangesChoice.Save;
    }
}
