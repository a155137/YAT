using System.Text;
using YAT.App.Tests.TestDoubles;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Ingestion;
using YAT.app.Composition;
using YAT.app.ViewModels;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.App.Tests;

public sealed class AtomicClipboardPasteSessionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public AtomicClipboardPasteSessionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ar06-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task ProductionCompositionPaths_AllWireAtomicPasteExecutor_WhileLegacyInMemoryDoesNot()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now), Path.Combine(_tempRoot, "temp-projects"));

        // 1. Legacy in-memory test composition has null atomic paste executor.
        using (var legacy = root.CreateProjectSession(":memory:"))
        {
            Assert.Null(legacy.AtomicWorksheetPasteExecutor);
        }

        // 2. Temporary persistent project session wires DuckDbAtomicWorksheetPasteExecutor.
        using (var tempSession = root.CreateTemporaryProjectSession())
        {
            Assert.IsType<DuckDbAtomicWorksheetPasteExecutor>(tempSession.AtomicWorksheetPasteExecutor);
        }

        // 3. New project file session & Open existing project file session wire DuckDbAtomicWorksheetPasteExecutor.
        var filePath = Path.Combine(_tempRoot, "prod_comp.yat");
        using (var fileSession = root.CreateProjectFileSession(filePath))
        {
            Assert.IsType<DuckDbAtomicWorksheetPasteExecutor>(fileSession.AtomicWorksheetPasteExecutor);
            var project = new Project { Id = Guid.NewGuid(), Name = "ProdComp", CreatedAt = Now, UpdatedAt = Now };
            await fileSession.Projects.AddAsync(project, Token);
        }

        using (var reopened = await root.OpenProjectFileSessionAsync(filePath, Token))
        {
            Assert.IsType<DuckDbAtomicWorksheetPasteExecutor>(reopened.AtomicWorksheetPasteExecutor);
        }
    }

    [Fact]
    public async Task ClipboardPaste_SaveReopenAndSaveAs_PreservesCommittedDataAndMetadata()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now), Path.Combine(_tempRoot, "temp-projects"));
        using var workspace = root.CreateProjectWorkspace();
        var clipboard = new FakeClipboard();

        var session1 = await workspace.CreateTemporaryProjectAsync(Token);
        var mw1 = root.CreateMainWindowSession(session1, clipboard, clipboard);
        var vm1 = root.CreateMainWindowViewModel(mw1);
        await vm1.LoadProjectAsync();

        vm1.WorksheetName = "PasteWS";
        await vm1.CreateWorksheetCommand.ExecuteAsync(null);
        Assert.NotNull(vm1.SelectedWorksheet);
        var wsId = vm1.SelectedWorksheet.Id;

        clipboard.Text = "Die\tLot\tVth\n1\tL1\t0.41\n2\t\t0.42\n3\tL3\t\n";
        await vm1.PasteCommand.ExecuteAsync(null);

        Assert.Null(vm1.ErrorMessage);
        Assert.Equal(3, vm1.TotalRowCount);
        Assert.Equal(["Die", "Lot", "Vth"], vm1.SelectedWorksheetColumns!.Select(c => c.Name).ToArray());

        // Save As to file A, perform an overwrite paste, then Save As to file B and reopen.
        var fileA = Path.Combine(_tempRoot, "saved_a.yat");
        var fileB = Path.Combine(_tempRoot, "saved_b.yat");
        var sessionA = await workspace.SaveAsAsync(fileA, Token);
        Assert.IsType<DuckDbAtomicWorksheetPasteExecutor>(sessionA.AtomicWorksheetPasteExecutor);

        var mwA = root.CreateMainWindowSession(sessionA, clipboard, clipboard);
        var vmA = root.CreateMainWindowViewModel(mwA);
        await vmA.LoadProjectAsync();
        vmA.SelectedWorksheet = vmA.Worksheets.Single(w => w.Id == wsId);
        await vmA.GridLoadTask!;
        vmA.SelectColumn(vmA.SelectedWorksheetColumns![1].Id);
        clipboard.Text = "Bin\n10\n20\n30\n40\n";
        await vmA.PasteCommand.ExecuteAsync(null);
        Assert.Null(vmA.ErrorMessage);

        await workspace.SaveAsAsync(fileB, Token);
        workspace.Dispose();

        using var workspace2 = root.CreateProjectWorkspace();
        var reopened = await workspace2.OpenProjectAsync(fileB, Token);
        Assert.IsType<DuckDbAtomicWorksheetPasteExecutor>(reopened.AtomicWorksheetPasteExecutor);

        var cols = await reopened.WorksheetColumns.GetByWorksheetIdAsync(wsId, Token);
        Assert.Equal(["Die", "Bin", "Vth"], cols.Select(c => c.Name).ToArray());
        var ws = await reopened.Worksheets.GetByIdAsync(wsId, Token);
        Assert.NotNull(ws);
        Assert.Equal(4, ws.RowCount);
        Assert.Equal(3, ws.ColumnCount);

        var block = await reopened.RawDataStore.ReadColumnsAsync(
            wsId, cols.Select(c => c.Id).ToArray(), 0, 10, Token);
        Assert.Equal([1.0, 2.0, 3.0, null], Assert.IsType<NumericRawDataColumn>(block.Columns[0]).Values);
        Assert.Equal([10.0, 20.0, 30.0, 40.0], Assert.IsType<NumericRawDataColumn>(block.Columns[1]).Values);
        Assert.Equal([0.41, 0.42, null, null], Assert.IsType<NumericRawDataColumn>(block.Columns[2]).Values);
    }

    [Fact]
    public async Task ClipboardPaste_AcrossViewportPageBoundaries_UpdatesRowCountAndLoadsBothPages()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now), Path.Combine(_tempRoot, "temp-projects"));
        using var workspace = root.CreateProjectWorkspace();
        var clipboard = new FakeClipboard();

        var projectSession = await workspace.CreateTemporaryProjectAsync(Token);
        var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);
        var vm = root.CreateMainWindowViewModel(session);
        await vm.LoadProjectAsync();

        vm.WorksheetName = "PagedWS";
        await vm.CreateWorksheetCommand.ExecuteAsync(null);

        var totalRows = MainWindowSession.GridPageSize + 25;
        var sb = new StringBuilder();
        sb.Append("RowId\tVal\n");
        for (var i = 0; i < totalRows; i++)
        {
            sb.Append(i).Append('\t').Append(i * 2.0).Append('\n');
        }

        clipboard.Text = sb.ToString();
        await vm.PasteCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.Equal(totalRows, vm.TotalRowCount);
        Assert.Equal(MainWindowSession.GridPageSize, vm.GridPageRowCount);
        Assert.Equal(0, vm.GridRowOffset);

        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(MainWindowSession.GridPageSize, vm.GridRowOffset);
        Assert.Equal(25, vm.GridPageRowCount);
    }

    [Fact]
    public async Task PreCommitFailure_PreservesUiStateAndDoesNotRaiseProjectModified()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now), Path.Combine(_tempRoot, "temp-projects"));
        var dbPath = Path.Combine(_tempRoot, "pre_commit_ui.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(Now);
        var clipboard = new FakeClipboard();

        using var db = storage.Create(dbPath);
        var projects = new DuckDbProjectRepository(db);
        var worksheets = new DuckDbWorksheetRepository(db);
        var columns = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);
        var realExecutor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
        var hookExecutor = new HookedPasteExecutor(realExecutor);
        var pasteExecution = new PasteExecutionService(worksheets, columns, rawStore, hookExecutor);

        var project = new Project { Id = Guid.NewGuid(), Name = "UiRollbackProj", CreatedAt = Now, UpdatedAt = Now };
        await projects.AddAsync(project, Token);
        var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "UiRollbackWS", CreatedAt = Now, UpdatedAt = Now };
        await worksheets.AddAsync(ws, Token);

        using var projectSession = new ProjectSession(
            projects, worksheets, columns, rawStore, pasteExecution, db,
            new DuckDbAtomicWorksheetCreator(db, tp),
            new DuckDbAtomicWorksheetColumnDeleter(db, tp),
            hookExecutor)
        {
            ProjectId = project.Id
        };

        var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);
        var vm = root.CreateMainWindowViewModel(session);
        await vm.LoadProjectAsync();
        await vm.GridLoadTask!;

        clipboard.Text = "A\tB\n1\t2\n3\t4\n";
        await vm.PasteCommand.ExecuteAsync(null);
        var originalCols = vm.SelectedWorksheetColumns!.Select(c => (c.Id, c.Name, c.Index)).ToArray();
        var originalRowCount = vm.TotalRowCount;
        vm.SelectColumn(vm.SelectedWorksheetColumns![0].Id);

        hookExecutor.BeforeExecute = () => throw new RawDataStorageException("Injected pre-commit failure.");

        var modifiedRaised = false;
        session.ProjectModified += (_, _) => modifiedRaised = true;

        clipboard.Text = "X\tY\tZ\n10\t20\t30\n";
        await vm.PasteCommand.ExecuteAsync(null);

        Assert.False(modifiedRaised);
        Assert.Equal("The pasted data could not be stored.", vm.ErrorMessage);
        Assert.Equal(originalCols, vm.SelectedWorksheetColumns!.Select(c => (c.Id, c.Name, c.Index)).ToArray());
        Assert.Equal(originalRowCount, vm.TotalRowCount);
        Assert.Equal(originalCols[0].Id, vm.ActiveColumn?.Id);
    }

    [Fact]
    public async Task PostCommitRefreshFailure_DistinguishesCommittedPasteAndClearsStaleGridMetadata()
    {
        var root = new CompositionRoot(new FixedTimeProvider(Now), Path.Combine(_tempRoot, "temp-projects"));
        var dbPath = Path.Combine(_tempRoot, "post_commit_ui.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = new FixedTimeProvider(Now);
        var clipboard = new FakeClipboard();

        Guid wsId;
        Guid otherWsId;
        using (var db = storage.Create(dbPath))
        {
            var projects = new DuckDbProjectRepository(db);
            var worksheets = new DuckDbWorksheetRepository(db);
            var columns = new DuckDbWorksheetColumnRepository(db, tp);
            var rawStore = new FaultingRowCountRawDataStore(new DuckDbWorksheetRawDataStore(db));
            var realExecutor = new DuckDbAtomicWorksheetPasteExecutor(db, tp);
            var hookExecutor = new HookedPasteExecutor(realExecutor);
            var pasteExecution = new PasteExecutionService(worksheets, columns, rawStore, hookExecutor);

            var project = new Project { Id = Guid.NewGuid(), Name = "PostCommitProj", CreatedAt = Now, UpdatedAt = Now };
            await projects.AddAsync(project, Token);
            var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "PostCommitWS", CreatedAt = Now, UpdatedAt = Now };
            var otherWs = new Worksheet { Id = Guid.NewGuid(), ProjectId = project.Id, Name = "OtherWS", CreatedAt = Now, UpdatedAt = Now };
            await worksheets.AddAsync(ws, Token);
            await worksheets.AddAsync(otherWs, Token);
            wsId = ws.Id;
            otherWsId = otherWs.Id;

            using var projectSession = new ProjectSession(
                projects, worksheets, columns, rawStore, pasteExecution, db,
                new DuckDbAtomicWorksheetCreator(db, tp),
                new DuckDbAtomicWorksheetColumnDeleter(db, tp),
                hookExecutor)
            {
                ProjectId = project.Id
            };

            var session = root.CreateMainWindowSession(projectSession, clipboard, clipboard);
            var vm = root.CreateMainWindowViewModel(session);
            await vm.LoadProjectAsync();
            await vm.GridLoadTask!;

            clipboard.Text = "A\n1\n2\n";
            await vm.PasteCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.TotalRowCount);
            Assert.Single(vm.GridColumns);

            // Fail post-commit grid metadata refresh AFTER the paste transaction commits.
            var modifiedRaised = false;
            session.ProjectModified += (_, _) => modifiedRaised = true;
            hookExecutor.AfterCommit = () => rawStore.FailRowCount = true;

            clipboard.Text = "B\tC\n10\t20\n30\t40\n50\t60\n";
            await vm.PasteCommand.ExecuteAsync(null);

            // ProjectModified must be raised on commit and NOT suppressed by post-commit refresh failure.
            Assert.True(modifiedRaised);

            // Must report post-commit refresh failure (NOT claim the paste failed/rolled back) and clear stale grid metadata.
            Assert.Equal("The data was pasted, but the worksheet view could not be refreshed.", vm.ErrorMessage);
            Assert.Empty(vm.GridColumns);
            Assert.Equal(0, vm.TotalRowCount);
            Assert.Equal(0, vm.GridPageRowCount);
        }

        // Reopening the .yat file recovers the committed paste completely and leaves unrelated worksheets untouched.
        using var reopened = await root.OpenProjectFileSessionAsync(dbPath, Token);
        var persistedCols = await reopened.WorksheetColumns.GetByWorksheetIdAsync(wsId, Token);
        Assert.Equal(["A", "B", "C"], persistedCols.Select(c => c.Name).ToArray());
        var persistedWs = await reopened.Worksheets.GetByIdAsync(wsId, Token);
        Assert.Equal(3, persistedWs!.RowCount);
        Assert.Equal(3, persistedWs.ColumnCount);
        var persistedOtherCols = await reopened.WorksheetColumns.GetByWorksheetIdAsync(otherWsId, Token);
        Assert.Empty(persistedOtherCols);
    }

    private sealed class HookedPasteExecutor(IAtomicWorksheetPasteExecutor inner) : IAtomicWorksheetPasteExecutor
    {
        public Action? BeforeExecute { get; set; }
        public Action? AfterCommit { get; set; }

        public async Task<int> ExecuteBlockAsync(
            Guid worksheetId,
            Func<IReadOnlyList<WorksheetColumn>, (AtomicWorksheetPasteMutation Mutation, RawDataBlock Block)> prepare,
            CancellationToken cancellationToken = default)
        {
            BeforeExecute?.Invoke();
            var rows = await inner.ExecuteBlockAsync(worksheetId, prepare, cancellationToken);
            AfterCommit?.Invoke();
            return rows;
        }

        public async Task<long> ExecuteStreamingAsync(
            Guid worksheetId,
            Func<IReadOnlyList<WorksheetColumn>, AtomicWorksheetPasteMutation> prepare,
            Action<IRawDataRowWriter> writeRows,
            CancellationToken cancellationToken = default)
        {
            BeforeExecute?.Invoke();
            var rows = await inner.ExecuteStreamingAsync(worksheetId, prepare, writeRows, cancellationToken);
            AfterCommit?.Invoke();
            return rows;
        }
    }

    private sealed class FaultingRowCountRawDataStore(IWorksheetRawDataStore inner) : IWorksheetRawDataStore
    {
        public bool FailRowCount { get; set; }

        public Task WriteColumnsAsync(Guid worksheetId, RawDataBlock block, CancellationToken cancellationToken) =>
            inner.WriteColumnsAsync(worksheetId, block, cancellationToken);

        public Task WriteColumnsAsync(Guid worksheetId, IReadOnlyList<RawColumnSchema> columns, Action<IRawDataRowWriter> writeRows, CancellationToken cancellationToken) =>
            inner.WriteColumnsAsync(worksheetId, columns, writeRows, cancellationToken);

        public Task<RawDataBlock> ReadColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, long rowOffset, int rowCount, CancellationToken cancellationToken) =>
            inner.ReadColumnsAsync(worksheetId, columnIds, rowOffset, rowCount, cancellationToken);

        public Task<long> GetWorksheetRowCountAsync(Guid worksheetId, CancellationToken cancellationToken) =>
            FailRowCount
                ? Task.FromException<long>(new RawDataStorageException("Simulated post-commit refresh failure."))
                : inner.GetWorksheetRowCountAsync(worksheetId, cancellationToken);

        public Task<IReadOnlySet<Guid>> GetStoredColumnIdsAsync(Guid worksheetId, CancellationToken cancellationToken) =>
            inner.GetStoredColumnIdsAsync(worksheetId, cancellationToken);

        public Task<RawDistinctValues> GetDistinctValuesAsync(Guid worksheetId, Guid columnId, int limit, CancellationToken cancellationToken) =>
            inner.GetDistinctValuesAsync(worksheetId, columnId, limit, cancellationToken);

        public Task DeleteColumnsAsync(Guid worksheetId, IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken) =>
            inner.DeleteColumnsAsync(worksheetId, columnIds, cancellationToken);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
