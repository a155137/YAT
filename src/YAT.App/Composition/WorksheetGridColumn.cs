using YAT.Domain.Enums;

namespace YAT.app.Composition;

public sealed record WorksheetGridColumn(Guid ColumnId, int Index, string Name, WorksheetDataType DataType);
