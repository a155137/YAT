using YAT.Domain.Entities;

namespace YAT.Application.Abstractions.Persistence;

// Describes the column-metadata and raw-schema mutations of a single planned paste, resolved against the
// worksheet's current columns inside the atomic paste transaction.
public sealed record AtomicWorksheetPasteMutation(
    IReadOnlyList<WorksheetColumn> AddedColumns,
    IReadOnlyList<WorksheetColumn> UpdatedColumns,
    IReadOnlyList<RawColumnSchema> RawSchema,
    int FinalColumnCount);

// Executes a planned column-oriented paste against an existing worksheet inside a single storage transaction:
// validates worksheet existence, prepares column metadata against the in-transaction column snapshot, writes
// the raw data block and catalog entries, retires replaced physical storage, persists column metadata, and
// updates worksheet row/column counts and UpdatedAt.
public interface IAtomicWorksheetPasteExecutor
{
    Task<int> ExecuteBlockAsync(
        Guid worksheetId,
        Func<IReadOnlyList<WorksheetColumn>, (AtomicWorksheetPasteMutation Mutation, RawDataBlock Block)> prepare,
        CancellationToken cancellationToken = default);

    Task<long> ExecuteStreamingAsync(
        Guid worksheetId,
        Func<IReadOnlyList<WorksheetColumn>, AtomicWorksheetPasteMutation> prepare,
        Action<IRawDataRowWriter> writeRows,
        CancellationToken cancellationToken = default);
}
