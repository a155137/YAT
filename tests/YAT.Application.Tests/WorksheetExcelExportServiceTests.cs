using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class WorksheetExcelExportServiceTests
{
    [Fact]
    public void SheetNameAllocator_SanitizesTruncatesAndGuaranteesCaseInsensitiveUniqueness()
    {
        var allocator = new ExcelSheetNameAllocator();

        Assert.Equal("Sheet", allocator.Allocate("   "));
        Assert.Equal("History_", allocator.Allocate("History"));
        Assert.Equal("History__2", allocator.Allocate("history"));
        Assert.Equal("A_B_C_D_E_F_G_", allocator.Allocate("A\\B/C?D*E[F]G:  "));

        var longName = new string('X', 40);
        var s1 = allocator.Allocate(longName, 1);
        var s2 = allocator.Allocate(longName, 2);
        Assert.Equal(31, s1.Length);
        Assert.Equal(31, s2.Length);
        Assert.EndsWith("_2", s2, StringComparison.Ordinal);
        Assert.NotEqual(s1, s2, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExportAsync_RejectsZeroWorksheets_AndExceeding16384Columns_BeforeCallingWriter()
    {
        var writer = new RecordingWriter();

        var emptyReader = new StubExportReader([]);
        var emptyService = new WorksheetExcelExportService(emptyReader, writer);
        await Assert.ThrowsAsync<ValidationException>(() =>
            emptyService.ExportAsync(new ExcelExportRequest(Guid.NewGuid(), ExcelExportScope.AllWorksheets, null, "out.xlsx"), cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(writer.Called);

        var pid = Guid.NewGuid();
        var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "TooWide", RowCount = 0, ColumnCount = 16_385, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var cols = Enumerable.Range(0, 16_385)
            .Select(i => new WorksheetColumn { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = i, Name = $"C{i}", DataType = WorksheetDataType.Numeric })
            .ToArray();
        var wideService = new WorksheetExcelExportService(new StubExportReader([new WorksheetExportSnapshot(ws, cols, 0)]), writer);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            wideService.ExportAsync(new ExcelExportRequest(pid, ExcelExportScope.CurrentWorksheet, ws.Id, "out.xlsx"), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("16385", ex.Message);
        Assert.Contains("TooWide", ex.Message);
        Assert.False(writer.Called);
    }

    private sealed class RecordingWriter : IExcelWorkbookWriter
    {
        public bool Called { get; private set; }

        public ExcelExportResult WriteWorkbook(string destinationPath, IWorksheetExportReadSession readSession, IProgress<ExcelExportProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Called = true;
            return new ExcelExportResult(destinationPath, readSession.Worksheets.Count, readSession.Worksheets.Count, 0);
        }
    }

    private sealed class StubExportReader(IReadOnlyList<WorksheetExportSnapshot> snapshots) : IWorksheetExportReader
    {
        public Task<TResult> ExecuteReadAsync<TResult>(
            Guid projectId,
            ExcelExportScope scope,
            Guid? worksheetId,
            Func<IWorksheetExportReadSession, CancellationToken, TResult> action,
            CancellationToken cancellationToken = default)
        {
            using var session = new StubSession(snapshots);
            return Task.FromResult(action(session, cancellationToken));
        }

        private sealed class StubSession(IReadOnlyList<WorksheetExportSnapshot> snapshots) : IWorksheetExportReadSession
        {
            public IReadOnlyList<WorksheetExportSnapshot> Worksheets => snapshots;
            public IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public void Dispose() { }
        }
    }
}
