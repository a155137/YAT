using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;

namespace YAT.Application.Export;

public sealed class WorksheetExcelExportService
{
    private readonly IWorksheetExportReader _reader;
    private readonly IExcelWorkbookWriter _writer;

    public WorksheetExcelExportService(
        IWorksheetExportReader reader,
        IExcelWorkbookWriter writer)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        _reader = reader;
        _writer = writer;
    }

    public Task<ExcelExportResult> ExportAsync(
        ExcelExportRequest request,
        IProgress<ExcelExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DestinationPath))
        {
            throw new ValidationException("Destination file path must be specified.");
        }

        if (request.Scope == ExcelExportScope.CurrentWorksheet && request.WorksheetId is null)
        {
            throw new ValidationException("Select a worksheet before exporting.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        return _reader.ExecuteReadAsync(
            request.ProjectId,
            request.Scope,
            request.WorksheetId,
            (session, ct) =>
            {
                if (session.Worksheets.Count == 0)
                {
                    throw new ValidationException("There are no worksheets to export.");
                }

                foreach (var ws in session.Worksheets)
                {
                    if (ws.Columns.Count > ExcelLimits.MaxColumnsPerSheet)
                    {
                        throw new ValidationException(
                            $"Worksheet '{ws.Worksheet.Name}' has {ws.Columns.Count} columns, exceeding Excel's limit of {ExcelLimits.MaxColumnsPerSheet} columns.");
                    }
                }

                return _writer.WriteWorkbook(request.DestinationPath, session, progress, ct);
            },
            cancellationToken);
    }
}
