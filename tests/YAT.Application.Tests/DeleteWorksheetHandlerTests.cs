using YAT.Application.Abstractions.Persistence;
using YAT.Application.Features.Worksheets.DeleteWorksheet;

namespace YAT.Application.Tests;

public sealed class DeleteWorksheetHandlerTests
{
    [Fact]
    public async Task HandleAsync_ValidatesArgumentsAndPreCancelledToken()
    {
        var deleter = new RecordingDeleter();
        var handler = new DeleteWorksheetHandler(deleter);

        await Assert.ThrowsAsync<ArgumentNullException>(() => handler.HandleAsync(null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            handler.HandleAsync(new DeleteWorksheetCommand(Guid.Empty, Guid.NewGuid()), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            handler.HandleAsync(new DeleteWorksheetCommand(Guid.NewGuid(), Guid.Empty), TestContext.Current.CancellationToken));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.HandleAsync(new DeleteWorksheetCommand(Guid.NewGuid(), Guid.NewGuid()), cts.Token));
        Assert.Equal(0, deleter.Calls);
    }

    [Fact]
    public async Task HandleAsync_DelegatesByStableIdsAndReturnsResult()
    {
        var projectId = Guid.NewGuid();
        var worksheetId = Guid.NewGuid();
        var expected = new DeletedWorksheetResult(projectId, worksheetId, "WS_TARGET", DateTimeOffset.UtcNow);
        var deleter = new RecordingDeleter { NextResult = expected };
        var handler = new DeleteWorksheetHandler(deleter);

        var actual = await handler.HandleAsync(new DeleteWorksheetCommand(projectId, worksheetId), TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        Assert.Equal(1, deleter.Calls);
        Assert.Equal((projectId, worksheetId), deleter.LastIds);
    }

    private sealed class RecordingDeleter : IAtomicWorksheetDeleter
    {
        public int Calls { get; private set; }
        public (Guid ProjectId, Guid WorksheetId) LastIds { get; private set; }
        public DeletedWorksheetResult? NextResult { get; init; }

        public Task<DeletedWorksheetResult> DeleteWorksheetAsync(
            Guid projectId,
            Guid worksheetId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastIds = (projectId, worksheetId);
            return Task.FromResult(NextResult ?? new DeletedWorksheetResult(projectId, worksheetId, "WS", DateTimeOffset.UtcNow));
        }
    }
}
