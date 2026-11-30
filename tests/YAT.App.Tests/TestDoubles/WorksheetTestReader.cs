using System.Globalization;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Queries;
using YAT.app.Composition;
using YAT.app.ViewModels;

namespace YAT.App.Tests.TestDoubles;

internal static class WorksheetTestReader
{
    public static Task<string[][]> ReadFormattedRowsAsync(
        MainWindowViewModel viewModel,
        CancellationToken cancellationToken = default) =>
        ReadFormattedRowsAsync(viewModel.Session, viewModel, cancellationToken);

    public static async Task<string[][]> ReadFormattedRowsAsync(
        MainWindowSession session,
        MainWindowViewModel viewModel,
        CancellationToken cancellationToken = default)
    {
        if (viewModel.SelectedWorksheet is not { } worksheet || viewModel.GridColumns.Count == 0 || viewModel.GridPageRowCount == 0)
        {
            return [];
        }

        var columnIds = viewModel.GridColumns.Select(c => c.ColumnId).ToArray();
        var columnWindows = new List<WorksheetDataPageColumn>(columnIds.Length);
        for (var i = 0; i < columnIds.Length; i += MainWindowSession.MaxWindowColumnCount)
        {
            var chunk = columnIds.Skip(i).Take(MainWindowSession.MaxWindowColumnCount).ToArray();
            var window = await session.LoadWorksheetColumnWindowAsync(worksheet.Id, viewModel.GridRowOffset, chunk, cancellationToken);
            columnWindows.AddRange(window.Columns);
        }

        var rowCount = viewModel.GridPageRowCount;
        var rows = new string[rowCount][];
        for (var r = 0; r < rowCount; r++)
        {
            var cells = new string[columnWindows.Count];
            for (var c = 0; c < columnWindows.Count; c++)
            {
                cells[c] = FormatCell(columnWindows[c].Values, r);
            }
            rows[r] = cells;
        }

        return rows;
    }

    public static async Task<string[][]> ReadFormattedRowsAsync(
        MainWindowSession session,
        Guid worksheetId,
        long rowOffset = 0,
        CancellationToken cancellationToken = default)
    {
        var metadata = await session.LoadWorksheetPageMetadataAsync(worksheetId, rowOffset, cancellationToken);
        if (metadata.Columns.Count == 0 || metadata.RowCount == 0)
        {
            return [];
        }

        var columnIds = metadata.Columns.Select(c => c.Id).ToArray();
        var window = await session.LoadWorksheetColumnWindowAsync(worksheetId, rowOffset, columnIds, cancellationToken);
        var rows = new string[window.RowCount][];
        for (var r = 0; r < window.RowCount; r++)
        {
            var cells = new string[window.Columns.Count];
            for (var c = 0; c < window.Columns.Count; c++)
            {
                cells[c] = FormatCell(window.Columns[c].Values, r);
            }
            rows[r] = cells;
        }

        return rows;
    }

    private static string FormatCell(RawDataColumn column, int row) => column switch
    {
        NumericRawDataColumn numeric => numeric.Values[row]?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        StringRawDataColumn text => text.Values[row] ?? string.Empty,
        _ => string.Empty
    };
}
