using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using YAT.app.Export;

namespace YAT.app.Views;

public partial class WorksheetExcelExportWindow : Window
{
    public WorksheetExcelExportWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is WorksheetExcelExportViewModel vm)
        {
            vm.NotifyWindowClosing();
        }

        base.OnClosing(e);
    }

    internal sealed class DialogHost(Window owner) : IWorksheetExcelExportDialogs
    {
        public async Task<string?> PickExcelAsync(string suggestedFileName)
        {
            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export to Excel",
                SuggestedFileName = suggestedFileName,
                DefaultExtension = "xlsx",
                FileTypeChoices =
                [
                    new FilePickerFileType("Excel Workbook")
                    {
                        Patterns = ["*.xlsx"]
                    }
                ]
            });

            return file?.TryGetLocalPath();
        }

        public Task<bool> ConfirmOverwriteAsync(string destinationPath) =>
            LifecycleMessageWindow.ConfirmAsync(
                owner,
                $"Replace “{Path.GetFileName(destinationPath)}”?",
                $"“{destinationPath}” already exists. Replacing it will overwrite its contents.",
                "Replace");

        public Task ShowErrorAsync(string message) =>
            LifecycleMessageWindow.ShowErrorAsync(owner, message);

        public void OpenFile(string path) =>
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
