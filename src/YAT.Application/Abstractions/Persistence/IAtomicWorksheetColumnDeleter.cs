using YAT.Domain.Entities;

namespace YAT.Application.Abstractions.Persistence;

// Deletes one or more worksheet columns atomically (physical raw storage, raw catalog, worksheet column
// metadata, surviving column reindexing, and worksheet column/row counts) in a single database transaction.
public interface IAtomicWorksheetColumnDeleter
{
    Task<IReadOnlyList<WorksheetColumn>> DeleteColumnsAsync(
        Guid worksheetId,
        IReadOnlyList<Guid> columnIds,
        CancellationToken cancellationToken = default);
}
