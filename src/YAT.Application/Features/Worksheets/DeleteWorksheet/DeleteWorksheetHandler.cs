using YAT.Application.Abstractions.Persistence;

namespace YAT.Application.Features.Worksheets.DeleteWorksheet;

// Validates and delegates deletion of one entire worksheet by stable WorksheetId to IAtomicWorksheetDeleter.
public sealed class DeleteWorksheetHandler
{
    private readonly IAtomicWorksheetDeleter _atomicDeleter;

    public DeleteWorksheetHandler(IAtomicWorksheetDeleter atomicDeleter)
    {
        ArgumentNullException.ThrowIfNull(atomicDeleter);
        _atomicDeleter = atomicDeleter;
    }

    public Task<DeletedWorksheetResult> HandleAsync(
        DeleteWorksheetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.ProjectId == Guid.Empty)
        {
            throw new ArgumentException("ProjectId must not be empty.", nameof(command));
        }

        if (command.WorksheetId == Guid.Empty)
        {
            throw new ArgumentException("WorksheetId must not be empty.", nameof(command));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return _atomicDeleter.DeleteWorksheetAsync(command.ProjectId, command.WorksheetId, cancellationToken);
    }
}
