using YAT.Domain.Entities;

namespace YAT.Application.Abstractions.Persistence;

/// <summary>
/// Persisted metadata and physical column correspondence of a worksheet undergoing verification.
/// Populated inside the active worksheet creation transaction without exposing storage-specific types.
/// </summary>
public sealed record WorksheetVerificationSnapshot(
    Worksheet Worksheet,
    IReadOnlyList<WorksheetColumn> Columns,
    long PhysicalRowCount,
    IReadOnlyList<Guid> PhysicalColumnIds);

/// <summary>
/// Sequential typed forward-only cursor over persisted worksheet rows ordered by physical row index.
/// Implementations must surface actual stored row_index values verbatim (including missing, duplicate,
/// negative, discontinuous, or unexpected trailing indices) without masking them via synthetic range joins.
/// </summary>
public interface IWorksheetVerificationRowCursor : IDisposable
{
    int ColumnCount { get; }

    bool MoveNext();

    long CurrentRowIndex { get; }

    bool IsNull(int columnIndex);

    string GetString(int columnIndex);

    double GetDouble(int columnIndex);
}

/// <summary>
/// Read-only transaction-scoped reader for independent worksheet data verification.
/// Future Infrastructure implementations must operate within the already-acquired database gate
/// and active transaction without recursively acquiring the gate.
/// </summary>
public interface IWorksheetVerificationReader
{
    WorksheetVerificationSnapshot GetSnapshot(CancellationToken cancellationToken = default);

    IWorksheetVerificationRowCursor OpenRowCursor(
        IReadOnlyList<Guid> columnIds,
        CancellationToken cancellationToken = default);
}
