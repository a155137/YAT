using YAT.Application.Abstractions.Persistence;
using YAT.Application.Export;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class DuckDbWorksheetExportReaderTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuckDbWorksheetExportReaderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-e01b-reader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    [Fact]
    public async Task ExportReader_PreservesOrdering_MultiBlockNullPadding_MultiWindowPaging_AndCursorLifetime()
    {
        var dbPath = Path.Combine(_tempRoot, "reader.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp"));
        var tp = TimeProvider.System;

        using var db = storage.Create(dbPath);
        var projRepo = new DuckDbProjectRepository(db);
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var proj = new Project { Id = Guid.NewGuid(), Name = "ExportReaderProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await projRepo.AddAsync(proj, Token);

        // WS1: multi-block with unequal lengths (Block1: 10 rows, Block2: 4 rows) + metadata-only column
        var ws1 = new Worksheet { Id = Guid.NewGuid(), ProjectId = proj.Id, Name = "WS_First", RowCount = 10, ColumnCount = 3, CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await wsRepo.AddAsync(ws1, Token);
        var c0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 0, Name = "Num", DataType = WorksheetDataType.Numeric };
        var c1 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 1, Name = "Code", DataType = WorksheetDataType.String };
        var c2 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 2, Name = "MetaOnly", DataType = WorksheetDataType.String };
        await colRepo.AddAsync(c0, Token);
        await colRepo.AddAsync(c1, Token);
        await colRepo.AddAsync(c2, Token);

        var nums = Enumerable.Range(0, 10).Select(i => (double?)(i == 0 ? 0.0 : i * 1.5)).ToArray();
        await rawStore.WriteColumnsAsync(ws1.Id, new RawDataBlock([new NumericRawDataColumn(c0.Id, nums)]), Token);
        await rawStore.WriteColumnsAsync(ws1.Id, new RawDataBlock([new StringRawDataColumn(c1.Id, ["001", "002", null, "004"])]), Token);

        // WS2: empty worksheet (position 1)
        var ws2 = new Worksheet { Id = Guid.NewGuid(), ProjectId = proj.Id, Name = "WS_Empty", RowCount = 0, ColumnCount = 0, CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await wsRepo.AddAsync(ws2, Token);

        // Window size 3 forces 4 windows across 10 rows
        var reader = new DuckDbWorksheetExportReader(db, windowRowsOverride: 3);
        IWorksheetExportRowCursor? leakedCursor = null;

        await reader.ExecuteReadAsync(
            proj.Id,
            ExcelExportScope.AllWorksheets,
            null,
            (session, ct) =>
            {
                Assert.Equal(["WS_First", "WS_Empty"], session.Worksheets.Select(w => w.Worksheet.Name));
                Assert.Equal(10, session.Worksheets[0].RowCount);
                Assert.Equal(0, session.Worksheets[1].RowCount);

                using var cursor = session.OpenRowCursor(ws1.Id, ct);
                leakedCursor = cursor;
                var rows = new List<(long RowIdx, double? Num, string? Code, bool MetaNull)>();
                while (cursor.MoveNext())
                {
                    rows.Add((
                        cursor.CurrentRowIndex,
                        cursor.IsNull(0) ? null : cursor.GetDouble(0),
                        cursor.IsNull(1) ? null : cursor.GetString(1),
                        cursor.IsNull(2)));
                }

                Assert.Equal(10, rows.Count);
                Assert.Equal(0.0, rows[0].Num);
                Assert.Equal("001", rows[0].Code);
                Assert.Null(rows[2].Code);
                Assert.Equal("004", rows[3].Code);
                for (var i = 4; i < 10; i++)
                {
                    Assert.Null(rows[i].Code); // Shorter block NULL-padded
                }
                Assert.All(rows, r => Assert.True(r.MetaNull));
                return true;
            },
            Token);

        Assert.NotNull(leakedCursor);
        Assert.Throws<ObjectDisposedException>(() => leakedCursor!.MoveNext());
    }

    [Fact]
    public async Task ExportReader_EnforcesHardMaxWindowCellsLimit_HoldsConsistentGate_AndSupportsCancellation()
    {
        // Hard limit check at max Excel width (16,384 columns) and beyond
        var rowsAtMaxCols = DuckDbWorksheetExportReader.ComputeWindowRows(16_384);
        Assert.True((long)rowsAtMaxCols * 16_384 <= DuckDbWorksheetExportReader.MaxWindowCells);
        Assert.Equal(128, rowsAtMaxCols);
        Assert.Equal(1, DuckDbWorksheetExportReader.ComputeWindowRows(DuckDbWorksheetExportReader.MaxWindowCells + 10));

        var dbPath = Path.Combine(_tempRoot, "gate_cancel.yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "tmp2"));
        var tp = TimeProvider.System;
        using var db = storage.Create(dbPath);
        var projRepo = new DuckDbProjectRepository(db);
        var wsRepo = new DuckDbWorksheetRepository(db);
        var colRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var proj = new Project { Id = Guid.NewGuid(), Name = "GateProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await projRepo.AddAsync(proj, Token);
        var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = proj.Id, Name = "WS", RowCount = 5, ColumnCount = 1, CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await wsRepo.AddAsync(ws, Token);
        var c0 = new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 0, Name = "V", DataType = WorksheetDataType.Numeric };
        await colRepo.AddAsync(c0, Token);
        await rawStore.WriteColumnsAsync(ws.Id, new RawDataBlock([new NumericRawDataColumn(c0.Id, [1, 2, 3, 4, 5])]), Token);

        var reader = new DuckDbWorksheetExportReader(db, windowRowsOverride: 2);

        // 1. Escaped ReadSession cannot open cursor after ExecuteReadAsync completes
        IWorksheetExportReadSession? escapedSession = null;
        await reader.ExecuteReadAsync(proj.Id, ExcelExportScope.AllWorksheets, null, (s, _) =>
        {
            escapedSession = s;
            return true;
        }, Token);
        Assert.Throws<ObjectDisposedException>(() => escapedSession!.OpenRowCursor(ws.Id, Token));

        // 2. Consistent read scope: concurrent write waits while ExecuteReadAsync is active
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReadFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readTask = reader.ExecuteReadAsync(proj.Id, ExcelExportScope.AllWorksheets, null, (s, _) =>
        {
            enteredRead.TrySetResult();
            allowReadFinish.Task.GetAwaiter().GetResult();
            return s.Worksheets.Count;
        }, Token);
        await enteredRead.Task;

        var concurrentWriteTask = Task.Run(() => wsRepo.AddAsync(
            new Worksheet { Id = Guid.NewGuid(), ProjectId = proj.Id, Name = "WS_Concurrent", RowCount = 0, ColumnCount = 0, CreatedAt = BaseTime, UpdatedAt = BaseTime },
            Token), Token);
        await Task.Delay(50, Token);
        Assert.False(concurrentWriteTask.IsCompleted);
        allowReadFinish.TrySetResult();
        Assert.Equal(1, await readTask);
        await concurrentWriteTask;

        // 3. Cancellation during cursor iteration
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            reader.ExecuteReadAsync(proj.Id, ExcelExportScope.CurrentWorksheet, ws.Id, (s, ct) =>
            {
                using var cursor = s.OpenRowCursor(ws.Id, ct);
                Assert.True(cursor.MoveNext());
                cts.Cancel();
                while (cursor.MoveNext()) { }
                return true;
            }, cts.Token));
    }
}
