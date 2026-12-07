using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Ingestion;
using YAT.app.Composition;
using YAT.app.Lifecycle;
using YAT.app.ViewModels;
using YAT.app.Views.WorksheetGrid;
using YAT.Domain.Entities;

namespace YAT.App.Tests;

[Collection(AvaloniaDispatcherCollection.Name)]
public sealed class Ar11bSafetyTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task F03b_DisposalFailureDuringRetire_IsIsolated_AndDoesNotDeleteTemporaryStorage()
    {
        using var dir = new TemporaryDirectory();
        var root = new CompositionRoot(new FixedTimeProvider(Now), dir.File("temp"));
        var workspace = root.CreateProjectWorkspace();
        var session = await workspace.CreateTemporaryProjectAsync(Token);
        var realDb = session.Database!;
        var throwingDb = new ThrowingDisposeDatabase(realDb);
        var wrappedSession = new ProjectSession(
            session.Projects,
            session.Worksheets,
            session.WorksheetColumns,
            session.RawDataStore,
            session.PasteExecution,
            throwingDb,
            session.AtomicWorksheetCreator,
            session.AtomicWorksheetColumnDeleter,
            session.AtomicWorksheetPasteExecutor)
        {
            ProjectId = session.ProjectId
        };

        var exception = Record.Exception(() => ProjectWorkspace.Retire(wrappedSession));

        Assert.Null(exception);
        Assert.Equal(1, throwingDb.DisposeCalls);
        Assert.Equal(0, throwingDb.DeleteTempCalls);
        Assert.True(File.Exists(realDb.FilePath));

        workspace.Dispose();
    }

    [Fact]
    public async Task F03b_FailedActivation_PreservesOldSession_AndRetiresNewSession()
    {
        using var dir = new TemporaryDirectory();
        var root = new CompositionRoot(new FixedTimeProvider(Now), dir.File("temp"));
        using var workspace = root.CreateProjectWorkspace();

        var original = await workspace.CreateTemporaryProjectAsync(Token);
        var targetPath = dir.File("failed-open.yat");
        await workspace.SaveAsAsync(targetPath, Token);
        var saved = workspace.CurrentSession!;
        Assert.NotSame(original, saved);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            workspace.CreateTemporaryProjectAsync(Token, _ => throw new InvalidOperationException("Simulated activation failure.")));

        Assert.Same(saved, workspace.CurrentSession);
        Assert.False(workspace.IsTemporaryProject);
        var project = await saved.Projects.GetByIdAsync(saved.ProjectId!.Value, Token);
        Assert.NotNull(project);
    }

    [Fact]
    public async Task F03b_QueuedOperation_AgainstRetiredSession_ThrowsProjectSessionClosedException()
    {
        using var dir = new TemporaryDirectory();
        var root = new CompositionRoot(new FixedTimeProvider(Now));
        using var projectSession = root.CreateProjectSession(":memory:");
        var clipboard = new FakeClipboard();
        var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);

        await session.SuspendAsync(Token);
        var queued = session.LoadWorksheetRowCountAsync(Guid.NewGuid(), Token);
        Assert.False(queued.IsCompleted);

        session.Retire();

        await Assert.ThrowsAsync<ProjectSessionClosedException>(() => queued);
    }

    [Fact]
    public async Task F03a_Paste_WhenProjectModifiedSubscriberThrows_PreservesCommittedData_AndRunsLaterSubscribers()
    {
        using var dir = new TemporaryDirectory();
        var root = new CompositionRoot(new FixedTimeProvider(Now), dir.File("temp"));
        using var workspace = root.CreateProjectWorkspace();
        var clipboard = new FakeClipboard();
        var dialogs = new StubLifecycleDialogs();
        var controller = root.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        Assert.True(await controller.StartAsync());
        var viewModel = controller.Project!;
        var session = controller.CurrentSession!;
        var coordinator = new WorksheetViewportDataCoordinator(session);
        using var bridge = new WorksheetViewportSessionBridge(viewModel, session, coordinator);
        await viewModel.GridLoadTask;

        var secondSubscriberRan = false;
        session.ProjectModified += (_, _) => throw new InvalidOperationException("Simulated subscriber failure.");
        session.ProjectModified += (_, _) => secondSubscriberRan = true;

        clipboard.Text = "Vth\tIdsat\n0.45\t120.5\n0.46\t121.0";
        await viewModel.PasteCommand.ExecuteAsync(null);

        Assert.Null(viewModel.ErrorMessage);
        Assert.True(secondSubscriberRan);
        Assert.True(controller.HasMeaningfulChanges);
        Assert.Equal(2, viewModel.SelectedWorksheetColumns!.Count);

        var storedCols = await workspace.CurrentSession!.WorksheetColumns.GetByWorksheetIdAsync(viewModel.SelectedWorksheet!.Id, Token);
        Assert.Equal(2, storedCols.Count);
        coordinator.Dispose();
    }

    [Fact]
    public async Task F03a_DeleteColumns_WhenProjectModifiedSubscriberThrows_PreservesCommittedData_AndRunsLaterSubscribers()
    {
        using var dir = new TemporaryDirectory();
        var root = new CompositionRoot(new FixedTimeProvider(Now), dir.File("temp"));
        using var workspace = root.CreateProjectWorkspace();
        var clipboard = new FakeClipboard();
        var dialogs = new StubLifecycleDialogs();
        var controller = root.CreateProjectLifecycle(workspace, clipboard, clipboard, dialogs);

        Assert.True(await controller.StartAsync());
        var viewModel = controller.Project!;
        var session = controller.CurrentSession!;
        await viewModel.GridLoadTask;

        clipboard.Text = "A\tB\n1\t2\n3\t4";
        await viewModel.PasteCommand.ExecuteAsync(null);
        Assert.Equal(2, viewModel.SelectedWorksheetColumns!.Count);

        var secondSubscriberRan = false;
        session.ProjectModified += (_, _) => throw new InvalidOperationException("Simulated delete subscriber failure.");
        session.ProjectModified += (_, _) => secondSubscriberRan = true;

        viewModel.SelectColumn(viewModel.SelectedWorksheetColumns[0].Id);
        await viewModel.DeleteSelectedColumnsCommand.ExecuteAsync(null);

        Assert.Null(viewModel.ErrorMessage);
        Assert.True(secondSubscriberRan);
        Assert.Single(viewModel.SelectedWorksheetColumns);
        Assert.Equal("B", viewModel.SelectedWorksheetColumns[0].Name);

        var storedCols = await workspace.CurrentSession!.WorksheetColumns.GetByWorksheetIdAsync(viewModel.SelectedWorksheet!.Id, Token);
        Assert.Single(storedCols);
        Assert.Equal("B", storedCols[0].Name);
    }

    [Fact]
    public async Task F03a_DeleteColumns_PostCommitRefreshFailure_ClearsGridMetadata_AndReportsCommitted()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now));
        using var innerSession = root.CreateProjectSession(":memory:");
        var rawStore = new FailOnNextRowCountStore(innerSession.RawDataStore);
        var projectSession = new ProjectSession(
            innerSession.Projects,
            innerSession.Worksheets,
            innerSession.WorksheetColumns,
            rawStore,
            innerSession.PasteExecution,
            innerSession.Database,
            innerSession.AtomicWorksheetCreator,
            innerSession.AtomicWorksheetColumnDeleter,
            innerSession.AtomicWorksheetPasteExecutor)
        {
            ProjectId = innerSession.ProjectId
        };
        var clipboard = new FakeClipboard();
        var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);
        var viewModel = root.CreateMainWindowViewModel(session);

        await viewModel.CreateDefaultWorkspaceAsync();
        await viewModel.GridLoadTask;

        clipboard.Text = "A\tB\n1\t2\n3\t4";
        await viewModel.PasteCommand.ExecuteAsync(null);
        Assert.Equal(2, viewModel.SelectedWorksheetColumns!.Count);

        viewModel.SelectColumn(viewModel.SelectedWorksheetColumns[0].Id);
        rawStore.FailNextRowCount = true;

        await viewModel.DeleteSelectedColumnsCommand.ExecuteAsync(Token);

        Assert.Equal("The column was deleted, but the worksheet view could not be refreshed.", viewModel.ErrorMessage);
        Assert.Empty(viewModel.GridColumns);
        Assert.Equal(0, viewModel.TotalRowCount);
        Assert.Single(viewModel.SelectedWorksheetColumns);
    }

    [Fact]
    public async Task F01_VirtualizedWorksheetControl_DisposeOffThread_IsIdempotent_AndUnsubscribesEvents()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now));
        using var projectSession = root.CreateProjectSession(":memory:");
        var clipboard = new FakeClipboard();
        var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);
        var viewModel = root.CreateMainWindowViewModel(session);
        using var coordinator = new WorksheetViewportDataCoordinator(session);
        var control = new VirtualizedWorksheetControl();

        control.Attach(viewModel, coordinator);

        await Task.Run(() =>
        {
            control.Dispose();
            control.Dispose();
        }, Token);

        // Mutating ViewModel/Coordinator after disposal must not throw or re-enter disposed canvas.
        await viewModel.CreateDefaultWorkspaceAsync();
        await viewModel.GridLoadTask;
    }

    private sealed class ThrowingDisposeDatabase(IProjectDatabase inner) : IProjectDatabase
    {
        public int DisposeCalls { get; private set; }
        public int DeleteTempCalls { get; private set; }
        public string FilePath => inner.FilePath;
        public bool IsTemporary => inner.IsTemporary;
        public Task CheckpointAsync(CancellationToken cancellationToken) => inner.CheckpointAsync(cancellationToken);
        public Task SaveCopyAsync(string destinationPath, CancellationToken cancellationToken) => inner.SaveCopyAsync(destinationPath, cancellationToken);
        public Task SaveCopyAsync(string destinationPath, bool overwrite, CancellationToken cancellationToken) => inner.SaveCopyAsync(destinationPath, overwrite, cancellationToken);

        public void DeleteTemporaryStorage()
        {
            DeleteTempCalls++;
            inner.DeleteTemporaryStorage();
        }

        public void Dispose()
        {
            DisposeCalls++;
            throw new IOException("Simulated disposal failure.");
        }
    }

    private sealed class FailOnNextRowCountStore(IWorksheetRawDataStore inner) : IWorksheetRawDataStore
    {
        public bool FailNextRowCount { get; set; }

        public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken)
        {
            if (FailNextRowCount)
            {
                FailNextRowCount = false;
                throw new RawDataStorageException("Simulated post-commit refresh failure.");
            }

            return inner.GetWorksheetRowCountAsync(worksheetId, cancellationToken);
        }

        public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken) =>
            inner.WriteColumnsAsync(worksheetId, block, cancellationToken);

        public Task WriteColumnsAsync(Guid worksheetId, IReadOnlyList<RawColumnSchema> columns, Action<IRawDataRowWriter> writeRows, CancellationToken cancellationToken) =>
            inner.WriteColumnsAsync(worksheetId, columns, writeRows, cancellationToken);

        public Task<RawDataBlock> ReadColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, long rowOffset, int rowCount, CancellationToken cancellationToken) =>
            inner.ReadColumnsAsync(worksheetId, columnIds, rowOffset, rowCount, cancellationToken);

        public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken) =>
            inner.GetStoredColumnIdsAsync(worksheetId, cancellationToken);

        public Task<RawDistinctValues> GetDistinctValuesAsync(Guid worksheetId, Guid columnId, int limit, CancellationToken cancellationToken) =>
            inner.GetDistinctValuesAsync(worksheetId, columnId, limit, cancellationToken);

        public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken) =>
            inner.DeleteColumnsAsync(worksheetId, columnIds, cancellationToken);
    }

    private sealed class StubLifecycleDialogs : IProjectLifecycleDialogs
    {
        public Task<SaveChangesChoice> AskSaveChangesAsync(string projectName, bool closing) => Task.FromResult(SaveChangesChoice.Discard);
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickSaveLocationAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public Task<bool> ConfirmOverwriteAsync(string filePath) => Task.FromResult(false);
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
    }
}
