using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

// Preliminary controlled OFF/ON benchmarks for FT-E04C pre-commit verification.
// Explicit - run directly:
//     dotnet test tests/YAT.Infrastructure.Tests/YAT.Infrastructure.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~FtPreCommitVerificationBenchmarkTests" -- --filter-not-explicit false
// Or via xUnit v3 exe:
//     tests\YAT.Infrastructure.Tests\bin\Release\net10.0\win-x64\YAT.Infrastructure.Tests.exe -explicit only -class YAT.Infrastructure.Tests.FtPreCommitVerificationBenchmarkTests
public sealed class FtPreCommitVerificationBenchmarkTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DuckDbProjectStorage _storage;
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly FtStreamingImportService _importer = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtPreCommitVerificationBenchmarkTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e04c-bench", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "storage"));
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        Console.WriteLine(line);
    }

    [Fact(Explicit = true)]
    public async Task Benchmark_B01_B02_B03_And_VerificationCancellation()
    {
        Report("=== YAT FT-E04C Preliminary OFF/ON Verification Benchmarks ===");
        Report($"OS={Environment.OSVersion.VersionString} | Runtime={Environment.Version} | Cores={Environment.ProcessorCount} | 64Bit={Environment.Is64BitProcess}");

        // B01 Small: 10,000 source rows x 20 measurement cols (CSV, multi-lot, retest, missing-col zero fill)
        await RunWorkloadAsync("B01_Small_10k_x_20_CSV", totalSourceRows: 10_000, measCols: 20, asZip: false, multiLotRetestZeroFill: true, repetitions: 3);

        // B02 Medium (CSV): 50,000 source rows x 100 measurement cols (multi-lot, retest, missing-col zero fill)
        var b02CsvDir = await RunWorkloadAsync("B02_Medium_50k_x_100_CSV", totalSourceRows: 50_000, measCols: 100, asZip: false, multiLotRetestZeroFill: true, repetitions: 3);

        // B02 Medium (REG.ZIP): 50,000 source rows x 100 measurement cols
        await RunWorkloadAsync("B02_Medium_50k_x_100_RegZip", totalSourceRows: 50_000, measCols: 100, asZip: true, multiLotRetestZeroFill: true, repetitions: 3);

        // Cancellation responsiveness during verification on B02 Medium CSV
        await RunVerificationCancellationBenchmarkAsync("B02_Cancel_During_Verification", b02CsvDir);

        // B03 Wide: 250,000 source rows x 500 measurement cols (CSV)
        await RunWorkloadAsync("B03_Wide_250k_x_500_CSV", totalSourceRows: 250_000, measCols: 500, asZip: false, multiLotRetestZeroFill: false, repetitions: 3);
    }

    [Fact(Explicit = true)]
    public async Task Benchmark_Wide_IsolatedProcess_MemoryAttribution()
    {
        var mode = Environment.GetEnvironmentVariable("YAT_E04C_ISOLATED_MODE") ?? "OFF";
        var dir = Environment.GetEnvironmentVariable("YAT_E04C_ISOLATED_DIR");
        var cleanupDir = false;
        if (string.IsNullOrWhiteSpace(dir))
        {
            dir = Path.Combine(_tempRoot, "Wide_Isolated_250k_x_500");
            Directory.CreateDirectory(dir);
            GenerateDataset(dir, totalSourceRows: 250_000, measCols: 500, asZip: false, multiLotRetestZeroFill: false);
            cleanupDir = true;
        }

        try
        {
            var verify = !string.Equals(mode, "OFF", StringComparison.OrdinalIgnoreCase);
            long? memLimitBytes = string.Equals(mode, "CONSTRAINED_ON", StringComparison.OrdinalIgnoreCase)
                ? 512L * 1024 * 1024
                : null;

            var profile = CreateBenchProfile();
            var discovery = _discovery.DiscoverFolder(profile, dir, Token);
            var plan = new FtImportSelectionModel(discovery).BuildImportPlan().Plan!;
            var union = _schemaPrep.ScanUnionSchema(plan, Token).UnionSchema!;
            var prepared = _schemaPrep.PrepareImportPlan(union, union.UnionMeasurementHeaders, Token).Plan!;

            var dbPath = Path.Combine(_tempRoot, $"isolated_{mode}.yat");
            var storage = memLimitBytes.HasValue
                ? new DuckDbProjectStorage(Path.Combine(_tempRoot, "storage"), memoryLimitBytes: memLimitBytes.Value)
                : _storage;
            using var db = storage.Create(dbPath);
            var project = new Project { Id = Guid.NewGuid(), Name = mode, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await new DuckDbProjectRepository(db).AddAsync(project, Token);
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            var spillDir = Path.Combine(_tempRoot, "storage");
            (double WsMb, double PeakWsMb, double ManagedMb) afterAppender = default;
            (double WsMb, double PeakWsMb, double ManagedMb) afterVerification = default;
            long spillBytesAfterAppender = 0;
            long spillBytesAfterVerification = 0;

            creator.PhaseHook = phase =>
            {
                using var p = Process.GetCurrentProcess();
                p.Refresh();
                var snap = (p.WorkingSet64 / (1024.0 * 1024.0), p.PeakWorkingSet64 / (1024.0 * 1024.0), GC.GetTotalMemory(false) / (1024.0 * 1024.0));
                if (phase == DuckDbAtomicWorksheetPhase.AfterWorksheetFinalize)
                {
                    afterAppender = snap;
                    spillBytesAfterAppender = GetSpillBytes(spillDir);
                }
                else if (phase == DuckDbAtomicWorksheetPhase.AfterVerification)
                {
                    afterVerification = snap;
                    spillBytesAfterVerification = GetSpillBytes(spillDir);
                }
            };

            var allocBefore = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            var res = await _importer.ImportAsync(creator, project.Id, $"WS_{mode}", prepared, cancellationToken: Token, verifyImportedData: verify);
            sw.Stop();

            var allocAfter = GC.GetTotalAllocatedBytes(true);
            var duckDbMemMb = QueryDuckDbMemoryMb(db);
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var peakWsMb = proc.PeakWorkingSet64 / (1024.0 * 1024.0);
            var finalWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            var managedAfterMb = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
            var totalCols = prepared.OutputColumns.Count;
            var windowRows = DuckDbTransactionWorksheetVerificationReader.ComputeWindowRows(totalCols);
            var windowCount = verify && res.IsSuccess ? (int)Math.Ceiling((double)res.TotalRetainedRowCount / windowRows) : 0;
            var maxCellsPerWindow = verify && res.IsSuccess ? Math.Min(res.TotalRetainedRowCount, windowRows) * (long)totalCols : 0L;

            Report($"=== [ISOLATED {mode}] memLimit={(memLimitBytes.HasValue ? $"{memLimitBytes.Value / 1024 / 1024}MB" : "default")} ===");
            Report($"  isSuccess={res.IsSuccess} | totalMs={sw.Elapsed.TotalMilliseconds:F1} | verifMs={res.VerificationResult?.Metrics.Duration.TotalMilliseconds ?? 0:F1} | retained={res.TotalRetainedRowCount:N0}");
            if (verify && res.IsSuccess)
            {
                Report($"  windows={windowCount} | windowSizeRows={windowRows} | maxCellsPerWindow={maxCellsPerWindow:N0} ({totalCols} cols)");
            }
            if (!res.IsSuccess)
            {
                Report($"  error={res.Errors.FirstOrDefault()?.Message}");
            }
            Report($"  peakProcessWS={peakWsMb:F1} MB | finalWS={finalWsMb:F1} MB | managedAfterFullGC={managedAfterMb:F1} MB | cumulativeAlloc={(allocAfter - allocBefore) / (1024.0 * 1024.0):F1} MB");
            Report($"  afterAppender : ws={afterAppender.WsMb:F1} MB, peakWS={afterAppender.PeakWsMb:F1} MB, managed={afterAppender.ManagedMb:F1} MB, spill={spillBytesAfterAppender / (1024.0 * 1024.0):F1} MB");
            if (verify)
            {
                Report($"  afterVerif    : ws={afterVerification.WsMb:F1} MB, peakWS={afterVerification.PeakWsMb:F1} MB, managed={afterVerification.ManagedMb:F1} MB, spill={spillBytesAfterVerification / (1024.0 * 1024.0):F1} MB");
            }
            Report($"  duckdb_memory : {duckDbMemMb:F1} MB");

            if (res.IsSuccess)
            {
                var wsId = res.Worksheet!.Id;
                await db.CheckpointAsync(Token);
                db.Dispose();

                using var reopened = storage.Open(dbPath);
                var wsMeta = await new DuckDbWorksheetRepository(reopened).GetByIdAsync(wsId, Token);
                var reopenedCols = await new DuckDbWorksheetColumnRepository(reopened, TimeProvider.System).GetByWorksheetIdAsync(wsId, Token);
                var rawStore = new DuckDbWorksheetRawDataStore(reopened);
                var persistedRows = await rawStore.GetWorksheetRowCountAsync(wsId, Token);
                var firstRowBlock = await rawStore.ReadColumnsAsync(wsId, [reopenedCols[0].Id, reopenedCols[1].Id, reopenedCols[4].Id, reopenedCols[^1].Id], 0, 1, Token);
                var boundaryBlock = await rawStore.ReadColumnsAsync(wsId, [reopenedCols[0].Id, reopenedCols[4].Id, reopenedCols[^1].Id], 4096, 1, Token);
                var lastRowBlock = await rawStore.ReadColumnsAsync(wsId, [reopenedCols[0].Id, reopenedCols[4].Id, reopenedCols[^1].Id], persistedRows - 1, 1, Token);

                Assert.NotNull(wsMeta);
                Assert.Equal(res.TotalRetainedRowCount, wsMeta!.RowCount);
                Assert.Equal(res.TotalRetainedRowCount, persistedRows);
                Assert.Equal(totalCols, reopenedCols.Count);
                Assert.Equal("LOT01", ((StringRawDataColumn)firstRowBlock.Columns[0]).Values[0]);
                Assert.Equal("01", ((StringRawDataColumn)firstRowBlock.Columns[1]).Values[0]);
                Assert.Equal(0.0, ((NumericRawDataColumn)firstRowBlock.Columns[2]).Values[0]);
                Assert.Equal(4.99, ((NumericRawDataColumn)firstRowBlock.Columns[3]).Values[0]);
                Assert.Equal("LOT01", ((StringRawDataColumn)boundaryBlock.Columns[0]).Values[0]);
                Assert.Equal(0.0, ((NumericRawDataColumn)boundaryBlock.Columns[1]).Values[0]);
                Assert.Equal(4.99, ((NumericRawDataColumn)boundaryBlock.Columns[2]).Values[0]);
                Assert.Equal("LOT01", ((StringRawDataColumn)lastRowBlock.Columns[0]).Values[0]);
                Assert.Equal(0.0, ((NumericRawDataColumn)lastRowBlock.Columns[1]).Values[0]);
                Assert.Equal(4.99, ((NumericRawDataColumn)lastRowBlock.Columns[2]).Values[0]);
                Report($"  reopenCheck   : PASSED (rowCount={persistedRows:N0}, cols={reopenedCols.Count}, verified row 0 / 4096 / {persistedRows - 1})");
            }
        }
        finally
        {
            if (cleanupDir && Directory.Exists(dir))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }

    private static long GetSpillBytes(string rootDir)
    {
        if (!Directory.Exists(rootDir))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            if (file.Contains("spill", StringComparison.OrdinalIgnoreCase))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }

        return total;
    }

    private static double QueryDuckDbMemoryMb(DuckDbProjectDatabase db)
    {
        return db.Execute(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT CAST(COALESCE(SUM(memory_usage_bytes), 0) AS BIGINT) FROM duckdb_memory()";
            var val = cmd.ExecuteScalar();
            return Convert.ToDouble(val, CultureInfo.InvariantCulture) / (1024.0 * 1024.0);
        }, CancellationToken.None);
    }

    private async Task<string> RunWorkloadAsync(
        string label,
        int totalSourceRows,
        int measCols,
        bool asZip,
        bool multiLotRetestZeroFill,
        int repetitions)
    {
        var dir = Path.Combine(_tempRoot, label);
        Directory.CreateDirectory(dir);
        GenerateDataset(dir, totalSourceRows, measCols, asZip, multiLotRetestZeroFill);

        var profile = CreateBenchProfile();
        var discovery = _discovery.DiscoverFolder(profile, dir, Token);
        var plan = new FtImportSelectionModel(discovery).BuildImportPlan().Plan!;
        var union = _schemaPrep.ScanUnionSchema(plan, Token).UnionSchema!;
        var prepared = _schemaPrep.PrepareImportPlan(union, union.UnionMeasurementHeaders, Token).Plan!;

        // 1 warmup pass for OFF and ON (excluded from measurements).
        _ = await RunSingleImportAsync($"{label}_warm_off", prepared, verify: false);
        _ = await RunSingleImportAsync($"{label}_warm_on", prepared, verify: true);

        var offRuns = new List<RunSample>(repetitions);
        var onRuns = new List<RunSample>(repetitions);

        for (var r = 0; r < repetitions; r++)
        {
            offRuns.Add(await RunSingleImportAsync($"{label}_off_{r}", prepared, verify: false));
            onRuns.Add(await RunSingleImportAsync($"{label}_on_{r}", prepared, verify: true));
        }

        var medOffMs = Median(offRuns.Select(x => x.TotalMs));
        var medOnMs = Median(onRuns.Select(x => x.TotalMs));
        var medVerMs = Median(onRuns.Select(x => x.VerificationMs));
        var absDeltaMs = medOnMs - medOffMs;
        var pctOverhead = medOffMs > 0 ? (absDeltaMs / medOffMs) * 100.0 : 0.0;
        var medOffAllocMb = Median(offRuns.Select(x => x.TotalAllocMb));
        var medOnAllocMb = Median(onRuns.Select(x => x.TotalAllocMb));
        var peakWsMb = Math.Max(offRuns.Max(x => x.PeakWorkingSetMb), onRuns.Max(x => x.PeakWorkingSetMb));
        var medDbMb = Median(onRuns.Select(x => x.DbFileMb));

        Report($"--- [{label}] sourceRows={onRuns[0].SourceRows:N0}, retainedRows={onRuns[0].RetainedRows:N0}, measCols={measCols} ---");
        Report($"  OFF raw ms : {string.Join(", ", offRuns.Select(x => x.TotalMs.ToString("F1", CultureInfo.InvariantCulture)))} | median={medOffMs:F1} ms");
        Report($"  ON  raw ms : {string.Join(", ", onRuns.Select(x => x.TotalMs.ToString("F1", CultureInfo.InvariantCulture)))} | median={medOnMs:F1} ms");
        Report($"  Verif raw  : {string.Join(", ", onRuns.Select(x => x.VerificationMs.ToString("F1", CultureInfo.InvariantCulture)))} | median={medVerMs:F1} ms");
        Report($"  Overhead   : +{absDeltaMs:F1} ms (+{pctOverhead:F1}%)");
        Report($"  Memory/DB  : peakWS={peakWsMb:F1} MB | allocOFF={medOffAllocMb:F1} MB | allocON={medOnAllocMb:F1} MB | dbSize={medDbMb:F1} MB");

        return dir;
    }

    private async Task<RunSample> RunSingleImportAsync(string runId, FtPreparedImportPlan prepared, bool verify)
    {
        var dbPath = Path.Combine(_tempRoot, $"{runId}.yat");
        using var db = _storage.Create(dbPath);
        var project = new Project { Id = Guid.NewGuid(), Name = runId, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);
        var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var allocBefore = GC.GetTotalAllocatedBytes(true);

        var sw = Stopwatch.StartNew();
        var res = await _importer.ImportAsync(creator, project.Id, $"WS_{runId}", prepared, cancellationToken: Token, verifyImportedData: verify);
        sw.Stop();

        Assert.True(res.IsSuccess, string.Join("; ", res.Errors.Select(e => e.Message)));
        if (verify)
        {
            Assert.Equal(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
        }

        var allocAfter = GC.GetTotalAllocatedBytes(true);
        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var dbBytes = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
        var walPath = dbPath + ".wal";
        var walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;

        return new RunSample(
            SourceRows: res.TotalProcessedRowCount,
            RetainedRows: res.TotalRetainedRowCount,
            TotalMs: sw.Elapsed.TotalMilliseconds,
            VerificationMs: res.VerificationResult?.Metrics.Duration.TotalMilliseconds ?? 0.0,
            TotalAllocMb: (allocAfter - allocBefore) / (1024.0 * 1024.0),
            PeakWorkingSetMb: proc.PeakWorkingSet64 / (1024.0 * 1024.0),
            DbFileMb: (dbBytes + walBytes) / (1024.0 * 1024.0));
    }

    private async Task RunVerificationCancellationBenchmarkAsync(string label, string dataDir)
    {
        var profile = CreateBenchProfile();
        var plan = new FtImportSelectionModel(_discovery.DiscoverFolder(profile, dataDir, Token)).BuildImportPlan().Plan!;
        var union = _schemaPrep.ScanUnionSchema(plan, Token).UnionSchema!;
        var prepared = _schemaPrep.PrepareImportPlan(union, union.UnionMeasurementHeaders, Token).Plan!;

        var dbPath = Path.Combine(_tempRoot, $"{label}.yat");
        using var db = _storage.Create(dbPath);
        var project = new Project { Id = Guid.NewGuid(), Name = label, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);
        var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

        using var cts = new CancellationTokenSource();
        long cancelStartTick = 0;
        var progress = new InlineProgress<FtImportProgress>(p =>
        {
            if (p.Phase == FtImportProgressPhase.Verifying && Interlocked.CompareExchange(ref cancelStartTick, Stopwatch.GetTimestamp(), 0) == 0)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _importer.ImportAsync(creator, project.Id, "CancelVerif", prepared, progress: progress, cancellationToken: cts.Token, verifyImportedData: true));

        var cancelToReturnMs = cancelStartTick > 0 ? Stopwatch.GetElapsedTime(cancelStartTick).TotalMilliseconds : 0.0;
        var wsCount = (await new DuckDbWorksheetRepository(db).GetByProjectIdAsync(project.Id, Token)).Count;
        Assert.Equal(0, wsCount);
        Report($"--- [{label}] cancelToReturn={cancelToReturnMs:F1} ms | remainingWorksheets={wsCount} ---");
    }

    private static void GenerateDataset(string dir, int totalSourceRows, int measCols, bool asZip, bool multiLotRetestZeroFill)
    {
        var ext = asZip ? ".Reg.zip" : ".csv";
        if (!multiLotRetestZeroFill)
        {
            WriteBenchFile(dir, $"E320.2026.LOT01_T_F1_1{ext}", asZip, totalSourceRows, measCols, includeAllCols: true, retestFailRatio: 0);
            return;
        }

        // Split across 3 files: LOT01 Orig (45%, 20% RetestFail dropped), LOT01 R1 (15%, all kept), LOT02 Orig (40%, last 2 cols absent -> zero fill)
        var lot1Orig = (int)(totalSourceRows * 0.45);
        var lot1R1 = (int)(totalSourceRows * 0.15);
        var lot2Orig = totalSourceRows - lot1Orig - lot1R1;

        WriteBenchFile(dir, $"E320.2026.LOT01_T_F1_1{ext}", asZip, lot1Orig, measCols, includeAllCols: true, retestFailRatio: 5);
        WriteBenchFile(dir, $"E320.2026.LOT01_T_F1R1_1{ext}", asZip, lot1R1, measCols, includeAllCols: true, retestFailRatio: 0);
        WriteBenchFile(dir, $"E320.2026.LOT02_T_F1_1{ext}", asZip, lot2Orig, Math.Max(1, measCols - 2), includeAllCols: false, retestFailRatio: 0);
    }

    private static void WriteBenchFile(string dir, string fileName, bool asZip, int rows, int colCount, bool includeAllCols, int retestFailRatio)
    {
        var path = Path.Combine(dir, fileName);
        var headerSb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM");
        for (var c = 0; c < colCount; c++)
        {
            headerSb.Append($",M_{c:D3}");
        }

        var header = headerSb.ToString();
        void WriteContent(TextWriter writer)
        {
            writer.WriteLine(header);
            var sb = new StringBuilder(colCount * 10 + 32);
            for (var r = 0; r < rows; r++)
            {
                sb.Clear();
                var bin = retestFailRatio > 0 && (r % retestFailRatio == 0) ? "05" : (r % 25 == 0 ? "99" : "01");
                sb.Append($"U{r:D6},{bin},{(r % 4) + 1}");
                for (var c = 0; c < colCount; c++)
                {
                    sb.Append(',');
                    if (includeAllCols && c == 0 && r % 50 == 0)
                    {
                        sb.Append("N/A");
                    }
                    else
                    {
                        sb.Append((((r % 1000) * 0.001) + (c * 0.01)).ToString("F4", CultureInfo.InvariantCulture));
                    }
                }

                writer.WriteLine(sb.ToString());
            }
        }

        if (asZip)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65_536);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
            var entry = archive.CreateEntry(Path.GetFileNameWithoutExtension(fileName), CompressionLevel.Fastest);
            using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false), 65_536);
            WriteContent(sw);
        }
        else
        {
            using var sw = new StreamWriter(path, false, new UTF8Encoding(false), 65_536);
            WriteContent(sw);
        }
    }

    private static double Median(IEnumerable<double> values)
    {
        var arr = values.OrderBy(v => v).ToArray();
        return arr.Length % 2 == 1 ? arr[arr.Length / 2] : (arr[(arr.Length / 2) - 1] + arr[arr.Length / 2]) / 2.0;
    }

    private static ImportProfile CreateBenchProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E04C_Bench",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv", ".Reg.zip"],
            Mode = FilenameRuleMode.Structured,
            SegmentDelimiters = ['.', '_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.FixedRange, SegmentIndex = 4, StartIndex = 0, Length = 2 },
            Retest = new FilenameRetestRule
            {
                RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 4 },
                RetestMarker = "R",
                RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 4, Marker = "R" }
            },
            FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 5 }
        },
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            CompositeFields = [],
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet
        {
            GoodBins = ["01"],
            NonRetestFailBins = ["99"]
        },
        MissingValueRules = new MissingValueRuleSet
        {
            Markers = ["", "N/A"],
            Policy = MissingValuePolicy.UseMissing
        }
    };

    private sealed record RunSample(
        long SourceRows,
        long RetainedRows,
        double TotalMs,
        double VerificationMs,
        double TotalAllocMb,
        double PeakWorkingSetMb,
        double DbFileMb);

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
