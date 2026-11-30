using YAT.Application.Abstractions.Persistence;
using YAT.Domain.Entities;

namespace YAT.Application.Queries;

// Values is typed by the stored raw column. A null value is an empty cell: a cell beyond a shorter column's length,
// or any cell of a column that has metadata but no stored raw values.
public sealed class WorksheetDataPageColumn
{
    internal WorksheetDataPageColumn(WorksheetColumn column, RawDataColumn values)
    {
        Column = column;
        Values = values;
    }

    public WorksheetColumn Column { get; }

    public RawDataColumn Values { get; }
}
