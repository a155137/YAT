using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using YAT.Application.FtImport;
using YAT.app.FtImport;
using YAT.app.ViewModels;

namespace YAT.app.Views;

internal sealed class AvaloniaFtImportWizardDialogs : IFtImportWizardDialogs
{
    private static readonly FilePickerFileType DefaultDatalogFileType = new("FT Datalog Files")
    {
        Patterns = ["*.csv", "*.txt", "*.tsv", "*.dat", "*.zip", "*.Reg.zip"]
    };

    private readonly Func<Window> _ownerProvider;

    public AvaloniaFtImportWizardDialogs(Func<Window> ownerProvider)
    {
        ArgumentNullException.ThrowIfNull(ownerProvider);
        _ownerProvider = ownerProvider;
    }

    internal static IReadOnlyList<string> BuildPatterns(IReadOnlyList<string>? acceptedExtensions)
    {
        if (acceptedExtensions is null || acceptedExtensions.Count == 0)
        {
            return [];
        }

        var patterns = new List<string>(acceptedExtensions.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawExtension in acceptedExtensions)
        {
            if (string.IsNullOrWhiteSpace(rawExtension))
            {
                continue;
            }

            var trimmed = rawExtension.Trim();
            string pattern;
            if (trimmed.StartsWith("*.", StringComparison.Ordinal))
            {
                pattern = trimmed;
            }
            else if (trimmed.StartsWith('.'))
            {
                pattern = $"*{trimmed}";
            }
            else
            {
                var stripped = trimmed.TrimStart('*');
                if (string.IsNullOrWhiteSpace(stripped))
                {
                    continue;
                }

                pattern = stripped.StartsWith('.') ? $"*{stripped}" : $"*.{stripped}";
            }

            if (pattern.Length <= 2 || !seen.Add(pattern))
            {
                continue;
            }

            patterns.Add(pattern);
        }

        return patterns;
    }

    internal static IReadOnlyList<FilePickerFileType> BuildFileTypeFilter(IReadOnlyList<string>? acceptedExtensions)
    {
        var patterns = BuildPatterns(acceptedExtensions);
        var primaryType = patterns.Count > 0
            ? new FilePickerFileType("Profile Datalog Files") { Patterns = patterns }
            : DefaultDatalogFileType;

        return [primaryType, FilePickerFileTypes.All];
    }

    public async Task<IReadOnlyList<string>> PickDatalogFilesAsync(IReadOnlyList<string>? acceptedExtensions = null)
    {
        var owner = _ownerProvider();
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select FT Datalog Files",
            AllowMultiple = true,
            FileTypeFilter = BuildFileTypeFilter(acceptedExtensions)
        });

        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is { } localPath && !string.IsNullOrWhiteSpace(localPath))
            {
                paths.Add(localPath);
            }
        }

        return paths;
    }

    public async Task<string?> PickDatalogFolderAsync()
    {
        var owner = _ownerProvider();
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select FT Datalog Folder (Non-Recursive)",
            AllowMultiple = false
        });

        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    public async Task<string?> PickExternalHeaderCsvAsync()
    {
        var owner = _ownerProvider();
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select External Header CSV",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV Files") { Patterns = ["*.csv"] },
                FilePickerFileTypes.All
            ]
        });

        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    public async Task<string?> ReadClipboardTextAsync()
    {
        var owner = _ownerProvider();
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard)
        {
            return null;
        }

        return await clipboard.TryGetTextAsync();
    }

    public async Task WriteClipboardTextAsync(string text)
    {
        var owner = _ownerProvider();
        if (TopLevel.GetTopLevel(owner)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(text);
    }

    public async Task<string?> PickDiagnosticExcelSavePathAsync(string suggestedFileName)
    {
        var storage = TopLevel.GetTopLevel(_ownerProvider())?.StorageProvider;
        if (storage is null)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export FT Import Diagnostic Report to Excel",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "xlsx",
            ShowOverwritePrompt = false,
            FileTypeChoices =
            [
                new FilePickerFileType("Excel Workbook (*.xlsx)")
                {
                    Patterns = ["*.xlsx"]
                }
            ]
        });

        return file?.TryGetLocalPath();
    }

    public Task<bool> ConfirmDiagnosticExcelOverwriteAsync(string destinationPath) =>
        LifecycleMessageWindow.ConfirmAsync(
            _ownerProvider(),
            $"Replace “{Path.GetFileName(destinationPath)}”?",
            $"“{destinationPath}” already exists. Replacing it will overwrite its contents.",
            "Replace");

    public void OpenDiagnosticExcelFile(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });

    public async Task ShowDiagnosticReportAsync(FtImportDiagnosticReportViewModel viewModel)
    {
        var dialog = new FtImportDiagnosticReportWindow(viewModel);
        await dialog.ShowDialog(_ownerProvider());
    }
}

internal sealed class AvaloniaFtImportWizardPresenter : IFtImportWizardPresenter
{
    private readonly Window _owner;

    public AvaloniaFtImportWizardPresenter(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
    }

    internal Window? ActiveWindow { get; private set; }

    public async Task<FtStreamingImportResult?> ShowAsync(FtImportWizardViewModel viewModel)
    {
        var window = new FtImportWizardWindow(viewModel);
        ActiveWindow = window;
        try
        {
            return await window.ShowDialog<FtStreamingImportResult?>(_owner) ?? viewModel.CommittedResult;
        }
        finally
        {
            ActiveWindow = null;
        }
    }
}
