using YAT.Application.Abstractions.Persistence;

namespace YAT.Application.Export;

public interface IExcelWorkbookWriter
{
    ExcelExportResult WriteWorkbook(
        string destinationPath,
        IWorksheetExportReadSession readSession,
        IProgress<ExcelExportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
