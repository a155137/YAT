namespace YAT.Application.Abstractions.Persistence;

// Result returned after one worksheet and all of its owned storage are atomically deleted.
public sealed record DeletedWorksheetResult(
    Guid ProjectId,
    Guid WorksheetId,
    string WorksheetName,
    DateTimeOffset DeletedAt);

// Deletes one entire worksheet atomically (owned physical raw block tables, raw_block and raw_column
// catalog entries, worksheet_column metadata, worksheet record, and project updated_at) in one transaction.
public interface IAtomicWorksheetDeleter
{
    Task<DeletedWorksheetResult> DeleteWorksheetAsync(
        Guid projectId,
        Guid worksheetId,
        CancellationToken cancellationToken = default);
}
