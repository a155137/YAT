using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using YAT.app.Graphs.Export;

namespace YAT.app.Views;

public partial class BatchPowerPointExportWindow : Window
{
    public BatchPowerPointExportWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is BatchPowerPointExportViewModel vm)
        {
            vm.NotifyWindowClosing();
        }

        base.OnClosing(e);
    }

    internal sealed class DialogHost : IBatchPowerPointExportDialogs
    {
        private readonly Window _owner;

        public DialogHost(Window owner)
        {
            _owner = owner;
        }

        public async Task<string?> PickPowerPointAsync(string suggestedFileName)
        {
            var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export PowerPoint",
                SuggestedFileName = suggestedFileName,
                DefaultExtension = GraphExportController.PowerPointExtension,
                FileTypeChoices =
                [
                    new FilePickerFileType("PowerPoint Presentation")
                    {
                        Patterns = [$"*.{GraphExportController.PowerPointExtension}"]
                    }
                ]
            });

            return file?.TryGetLocalPath();
        }

        public Task ShowErrorAsync(string message) =>
            LifecycleMessageWindow.ShowErrorAsync(_owner, message);

        public void OpenFile(string path) =>
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
