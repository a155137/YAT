using YAT.Domain.Entities;

namespace YAT.Application.Abstractions.Persistence;

public sealed record WorksheetExportSnapshot(
    Worksheet Worksheet,
    IReadOnlyList<WorksheetColumn> Columns,
    long RowCount);

public interface IWorksheetExportRowCursor : IDisposable
{
    int ColumnCount { get; }

    long TotalRowCount { get; }

    long CurrentRowIndex { get; }

    bool MoveNext();

    bool IsNull(int columnIndex);

    double GetDouble(int columnIndex);

    string GetString(int columnIndex);
}

public interface IWorksheetExportReadSession : IDisposable
{
    IReadOnlyList<WorksheetExportSnapshot> Worksheets { get; }

    IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Provides a single consistent, bounded-memory read scope across one or all worksheets of a project.
/// Implementations acquire the underlying database gate once for the entire callback and must never
/// re-enter the gate from cursor operations.
/// </summary>
public interface IWorksheetExportReader
{
    Task<TResult> ExecuteReadAsync<TResult>(
        Guid projectId,
        YAT.Application.Export.ExcelExportScope scope,
        Guid? worksheetId,
        Func<IWorksheetExportReadSession, CancellationToken, TResult> action,
        CancellationToken cancellationToken = default);
}
