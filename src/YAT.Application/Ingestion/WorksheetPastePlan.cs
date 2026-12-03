using YAT.Domain.Enums;

namespace YAT.Application.Ingestion;

// Internal column identity/schema snapshot captured at planning time so execution can reject stale plans
// inside the atomic paste transaction without expanding the public surface of WorksheetPastePlan.
internal sealed record PlannedColumnBaseline(
    Guid Id,
    int Index,
    string Name,
    WorksheetDataType DataType,
    ColumnSemanticType? SemanticType,
    string? Unit);

// Short-lived, metadata-only description of where one rectangular pasted block lands.
// It holds no cell values; the caller keeps the ParsedTabularData for the same operation.
public sealed class WorksheetPastePlan
{
    internal WorksheetPastePlan(
        Guid worksheetId,
        int startColumnIndex,
        int columnCount,
        int dataRowCount,
        IReadOnlyList<PlannedPasteColumn> columns,
        IReadOnlyList<PlannedColumnBaseline> plannedColumnsBaseline)
    {
        WorksheetId = worksheetId;
        StartColumnIndex = startColumnIndex;
        ColumnCount = columnCount;
        DataRowCount = dataRowCount;
        Columns = columns;
        PlannedColumnsBaseline = plannedColumnsBaseline;
    }

    public Guid WorksheetId { get; }

    public int StartColumnIndex { get; }

    public int ColumnCount { get; }

    public int DataRowCount { get; }

    public IReadOnlyList<PlannedPasteColumn> Columns { get; }

    internal IReadOnlyList<PlannedColumnBaseline> PlannedColumnsBaseline { get; }
}
