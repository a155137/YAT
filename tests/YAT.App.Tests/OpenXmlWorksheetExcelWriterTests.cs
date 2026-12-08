using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;
using YAT.app.Export;
using Worksheet = YAT.Domain.Entities.Worksheet;

namespace YAT.App.Tests;

public sealed class OpenXmlWorksheetExcelWriterTests : IDisposable
{
    private readonly string _tempDir;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public OpenXmlWorksheetExcelWriterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-e01b-writer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void WriteWorkbook_PreservesTypesLeadingZerosFormulasEscapesAndEmptySheets_VerifiedViaOpenXmlAndRawZipXml()
    {
        var pid = Guid.NewGuid();
        var ws1 = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "Main/Data:1", RowCount = 4, ColumnCount = 2, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var ws1Cols = new WorksheetColumn[]
        {
            new() { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 0, Name = "StrCol", DataType = WorksheetDataType.String },
            new() { Id = Guid.NewGuid(), WorksheetId = ws1.Id, Index = 1, Name = "NumCol", DataType = WorksheetDataType.Numeric }
        };
        var ws1Rows = new object?[][]
        {
            ["00123", 0.0],
            ["  =SUM(A1) & <tag> \"q\" _x0041_  ", 2.2250738585072014E-308],
            ["+1-2@foo 日本語 _x005F_x0041_", null],
            [null, -42.125]
        };

        var ws2Empty = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "Empty", RowCount = 0, ColumnCount = 0, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var ws3Meta = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "MetaOnly", RowCount = 0, ColumnCount = 1, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var ws3Cols = new WorksheetColumn[] { new() { Id = Guid.NewGuid(), WorksheetId = ws3Meta.Id, Index = 0, Name = "HeaderOnly", DataType = WorksheetDataType.Numeric } };

        using var session = new InMemoryReadSession(
            [
                (new WorksheetExportSnapshot(ws1, ws1Cols, 4), ws1Rows),
                (new WorksheetExportSnapshot(ws2Empty, [], 0), []),
                (new WorksheetExportSnapshot(ws3Meta, ws3Cols, 0), [])
            ]);

        var outPath = Path.Combine(_tempDir, "export.xlsx");
        var writer = new OpenXmlWorksheetExcelWriter();
        var progressList = new List<ExcelExportProgress>();
        var result = writer.WriteWorkbook(outPath, session, new Progress<ExcelExportProgress>(p => progressList.Add(p)), Token);

        Assert.Equal(3, result.ExportedWorksheetCount);
        Assert.Equal(3, result.GeneratedSheetCount);
        Assert.Equal(4, result.ExportedDataRows);

        // 1. Inspect raw ZIP & XML independently (no sharedStrings.xml, inlineStr & numeric XML intact)
        using (var zip = ZipFile.OpenRead(outPath))
        {
            Assert.Null(zip.GetEntry("xl/sharedStrings.xml"));
            var sheet1Entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            using var s = sheet1Entry.Open();
            var xdoc = XDocument.Load(s);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = xdoc.Descendants(ns + "row").ToList();
            Assert.Equal(5, rows.Count); // 1 header + 4 data rows

            var r2Cells = rows[1].Elements(ns + "c").ToList();
            Assert.Equal("inlineStr", r2Cells[0].Attribute("t")?.Value);
            Assert.Equal("00123", r2Cells[0].Descendants(ns + "t").Single().Value);
            Assert.Equal("n", r2Cells[1].Attribute("t")?.Value);
            Assert.Equal("0", r2Cells[1].Element(ns + "v")?.Value);

            var r3Cells = rows[2].Elements(ns + "c").ToList();
            Assert.Equal("  =SUM(A1) & <tag> \"q\" _x0041_  ", DecodeOoXmlXstring(r3Cells[0].Descendants(ns + "t").Single().Value));
            Assert.Equal("preserve", r3Cells[0].Descendants(ns + "t").Single().Attribute(XNamespace.Xml + "space")?.Value);

            var r4Cells = rows[3].Elements(ns + "c").ToList();
            Assert.Single(r4Cells); // NULL omitted
            Assert.Equal("+1-2@foo 日本語 _x005F_x0041_", DecodeOoXmlXstring(r4Cells[0].Descendants(ns + "t").Single().Value));

            var r5Cells = rows[4].Elements(ns + "c").ToList();
            Assert.Single(r5Cells); // NULL in col 0 omitted
            Assert.Equal("B5", r5Cells[0].Attribute("r")?.Value);
            Assert.Equal("-42.125", r5Cells[0].Element(ns + "v")?.Value);
        }

        // 2. Verify via SpreadsheetDocument OpenXmlReader & OpenXmlValidator
        using var doc = SpreadsheetDocument.Open(outPath, false);
        var validator = new DocumentFormat.OpenXml.Validation.OpenXmlValidator();
        Assert.Empty(validator.Validate(doc, Token));
        var sheets = doc.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().ToList();
        Assert.Equal(["Main_Data_1", "Empty", "MetaOnly"], sheets.Select(s => s.Name!.Value));
    }

    [Fact]
    public void WriteWorkbook_SplitsAtRowLimitAndRepeatsHeaders_IncludingReal1048576RowBoundary()
    {
        var pid = Guid.NewGuid();
        var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "Big", RowCount = ExcelLimits.MaxDataRowsPerSheet + 1, ColumnCount = 1, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var cols = new WorksheetColumn[] { new() { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 0, Name = "Idx", DataType = WorksheetDataType.Numeric } };

        using var session = new GeneratedNumericReadSession(ws, cols, ExcelLimits.MaxDataRowsPerSheet + 1);
        var outPath = Path.Combine(_tempDir, "split_real_limit.xlsx");
        var writer = new OpenXmlWorksheetExcelWriter();
        var result = writer.WriteWorkbook(outPath, session, cancellationToken: Token);

        Assert.Equal(1, result.ExportedWorksheetCount);
        Assert.Equal(2, result.GeneratedSheetCount);
        Assert.Equal(ExcelLimits.MaxDataRowsPerSheet + 1, result.ExportedDataRows);

        using var doc = SpreadsheetDocument.Open(outPath, false);
        var sheets = doc.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().ToList();
        Assert.Equal(["Big", "Big_2"], sheets.Select(s => s.Name!.Value));

        var part2 = (WorksheetPart)doc.WorkbookPart.GetPartById(sheets[1].Id!);
        using var reader2 = OpenXmlReader.Create(part2);
        var rowCount2 = 0;
        while (reader2.Read())
        {
            if (reader2.ElementType == typeof(Row) && reader2.IsStartElement) rowCount2++;
        }
        Assert.Equal(2, rowCount2); // 1 repeated header + 1 overflow data row
    }

    [Fact]
    public void WriteWorkbook_RejectsUnsupportedValues_AndPreservesDestinationOnCancelOrFinalizeFailure()
    {
        var pid = Guid.NewGuid();
        var ws = new Worksheet { Id = Guid.NewGuid(), ProjectId = pid, Name = "BadWS", RowCount = 1, ColumnCount = 2, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        var cols = new WorksheetColumn[]
        {
            new() { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 0, Name = "Text", DataType = WorksheetDataType.String },
            new() { Id = Guid.NewGuid(), WorksheetId = ws.Id, Index = 1, Name = "Num", DataType = WorksheetDataType.Numeric }
        };

        var outPath = Path.Combine(_tempDir, "existing.xlsx");
        File.WriteAllText(outPath, "ORIGINAL_CONTENT");

        var writer = new OpenXmlWorksheetExcelWriter();

        // 1. NaN rejected with worksheet/row/column context, existing file preserved
        using (var sNaN = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [["ok", double.NaN]])]))
        {
            var ex = Assert.Throws<ValidationException>(() => writer.WriteWorkbook(outPath, sNaN, cancellationToken: Token));
            Assert.Contains("BadWS", ex.Message);
            Assert.Contains("row 1", ex.Message);
            Assert.Contains("Num", ex.Message);
        }
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(outPath));

        // 1b. Nonzero subnormals (positive and negative) and out-of-range finite doubles rejected, destination preserved
        foreach (var badNum in new[] { double.Epsilon, -double.Epsilon, 1e-308, -1e-308, 1e308, -1e308, double.PositiveInfinity, double.NegativeInfinity })
        {
            using var sBad = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [["ok", badNum]])]);
            Assert.Throws<ValidationException>(() => writer.WriteWorkbook(outPath, sBad, cancellationToken: Token));
            Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(outPath));
        }

        // 1c. Boundary supported numbers (0, -0, smallest normal ±2.2250738585072014E-308, ±9.99999999999999E+307) succeed
        var boundaryOut = Path.Combine(_tempDir, "boundaries.xlsx");
        using (var sOkNums = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 5),
        [
            ["z", 0.0],
            ["nz", -0.0],
            ["sn+", 2.2250738585072014E-308],
            ["sn-", -2.2250738585072014E-308],
            ["max", ExcelLimits.MaxNumericMagnitude]
        ])]))
        {
            var res = writer.WriteWorkbook(boundaryOut, sOkNums, cancellationToken: Token);
            Assert.Equal(5, res.ExportedDataRows);
        }

        // 2. Control char rejected
        using (var sCtrl = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [["bad\x01char", 1.0]])]))
        {
            var ex = Assert.Throws<ValidationException>(() => writer.WriteWorkbook(outPath, sCtrl, cancellationToken: Token));
            Assert.Contains("Text", ex.Message);
        }

        // 3. Oversized string rejected
        using (var sLong = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [[new string('a', 32_768), 1.0]])]))
        {
            Assert.Throws<ValidationException>(() => writer.WriteWorkbook(outPath, sLong, cancellationToken: Token));
        }

        // 4. Finalize failure preserves existing file and cleans .tmp
        writer.BeforeFinalizeHook = () => throw new IOException("finalize-boom");
        using (var sOk = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [["ok", 1.0]])]))
        {
            Assert.Throws<IOException>(() => writer.WriteWorkbook(outPath, sOk, cancellationToken: Token));
        }
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(outPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        // 5. Cancellation before publication preserves existing file
        writer.BeforeFinalizeHook = null;
        using var cts = new CancellationTokenSource();
        writer.BeforeFinalizeHook = () => cts.Cancel();
        using (var sOk2 = new InMemoryReadSession([(new WorksheetExportSnapshot(ws, cols, 1), [["ok", 1.0]])]))
        {
            Assert.Throws<OperationCanceledException>(() => writer.WriteWorkbook(outPath, sOk2, cancellationToken: cts.Token));
        }
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(outPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact(Explicit = true)]
    public async Task StreamingFeasibilityBenchmark_10Kx20_And_50Kx100()
    {
        foreach (var (rows, cols) in new[] { (10_000, 20), (50_000, 100) })
        {
            var dbPath = Path.Combine(_tempDir, $"bench_{rows}x{cols}.yat");
            var storage = new DuckDbProjectStorage(Path.Combine(_tempDir, $"tmp_{rows}x{cols}"));
            using var db = storage.Create(dbPath);
            var projRepo = new DuckDbProjectRepository(db);
            var proj = new Project { Id = Guid.NewGuid(), Name = "Bench", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await projRepo.AddAsync(proj, Token);

            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            var defs = Enumerable.Range(0, cols)
                .Select(c => new WorksheetColumnDefinition($"C{c}", c % 5 == 0 ? WorksheetDataType.String : WorksheetDataType.Numeric))
                .ToArray();
            var created = await creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(proj.Id, $"WS_{rows}x{cols}", defs),
                w =>
                {
                    for (var r = 0; r < rows; r++)
                    {
                        w.BeginRow();
                        for (var c = 0; c < cols; c++)
                        {
                            if (c % 5 == 0) w.WriteString($"00{r}_{c}");
                            else w.WriteDouble(r * 0.1 + c);
                        }
                        w.EndRow();
                    }
                },
                Token);

            var service = new WorksheetExcelExportService(new DuckDbWorksheetExportReader(db), new OpenXmlWorksheetExcelWriter());
            var outPath = Path.Combine(_tempDir, $"out_{rows}x{cols}.xlsx");
            var sw = Stopwatch.StartNew();
            var res = await service.ExportAsync(
                new ExcelExportRequest(proj.Id, ExcelExportScope.CurrentWorksheet, created.Worksheet.Id, outPath),
                cancellationToken: Token);
            sw.Stop();

            var fileBytes = new FileInfo(outPath).Length;
            var peakMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
            Assert.Equal(rows, res.ExportedDataRows);
            var line = $"BENCH {rows}x{cols}: Elapsed={sw.ElapsedMilliseconds}ms, Output={fileBytes / 1024.0:F1}KB ({fileBytes} bytes), PeakWorkingSet={peakMb:F1}MB";
            Console.WriteLine(line);
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "yat-e01b-bench.txt"), line + Environment.NewLine);
        }
    }

    private sealed class InMemoryReadSession(IReadOnlyList<(WorksheetExportSnapshot Snap, object?[][] Rows)> items) : IWorksheetExportReadSession
    {
        public IReadOnlyList<WorksheetExportSnapshot> Worksheets { get; } = items.Select(x => x.Snap).ToArray();

        public IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default)
        {
            var entry = items.Single(x => x.Snap.Worksheet.Id == worksheetId);
            return new ArrayCursor(entry.Snap.Columns.Count, entry.Rows);
        }

        public void Dispose() { }

        private sealed class ArrayCursor(int colCount, object?[][] rows) : IWorksheetExportRowCursor
        {
            private int _idx = -1;
            public int ColumnCount => colCount;
            public long TotalRowCount => rows.Length;
            public long CurrentRowIndex => _idx;
            public bool MoveNext() => ++_idx < rows.Length;
            public bool IsNull(int columnIndex) => rows[_idx][columnIndex] is null;
            public double GetDouble(int columnIndex) => Convert.ToDouble(rows[_idx][columnIndex], CultureInfo.InvariantCulture);
            public string GetString(int columnIndex) => (string)rows[_idx][columnIndex]!;
            public void Dispose() { }
        }
    }

    private sealed class GeneratedNumericReadSession(YAT.Domain.Entities.Worksheet ws, IReadOnlyList<WorksheetColumn> cols, long totalRows) : IWorksheetExportReadSession
    {
        public IReadOnlyList<WorksheetExportSnapshot> Worksheets { get; } = [new(ws, cols, totalRows)];

        public IWorksheetExportRowCursor OpenRowCursor(Guid worksheetId, CancellationToken cancellationToken = default) =>
            new SeqCursor(totalRows);

        public void Dispose() { }

        private sealed class SeqCursor(long totalRows) : IWorksheetExportRowCursor
        {
            private long _idx = -1;
            public int ColumnCount => 1;
            public long TotalRowCount => totalRows;
            public long CurrentRowIndex => _idx;
            public bool MoveNext() => ++_idx < totalRows;
            public bool IsNull(int columnIndex) => false;
            public double GetDouble(int columnIndex) => _idx;
            public string GetString(int columnIndex) => throw new NotSupportedException();
            public void Dispose() { }
        }
    }

    // Independent Excel-compatible ST_Xstring decoder: decodes _xHHHH_ escape sequences left-to-right.
    private static string DecodeOoXmlXstring(string xmlText)
    {
        var sb = new System.Text.StringBuilder(xmlText.Length);
        for (var i = 0; i < xmlText.Length; i++)
        {
            if (i <= xmlText.Length - 7
                && xmlText[i] == '_'
                && xmlText[i + 1] == 'x'
                && xmlText[i + 6] == '_'
                && int.TryParse(xmlText.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += 6;
            }
            else
            {
                sb.Append(xmlText[i]);
            }
        }
        return sb.ToString();
    }
}
