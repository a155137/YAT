namespace YAT.app.Export;

public interface IWorksheetExcelExportDialogs
{
    Task<string?> PickExcelAsync(string suggestedFileName);

    Task<bool> ConfirmOverwriteAsync(string destinationPath);

    Task ShowErrorAsync(string message);

    void OpenFile(string path);
}
