using System.Diagnostics;
using System.Globalization;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Application.Queries;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class FtExternalHeaderStreamingImportTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string _tempRoot;
    private readonly DuckDbProjectStorage _storage;
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly FtStreamingImportService _importer = new();
    private readonly ExternalHeaderTableParser _headerParser = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtExternalHeaderStreamingImportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ext-hdr-e2e", Guid.NewGuid().ToString("N"));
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static ImportProfile CreateProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_ExternalHeader_E2E",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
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
            GoodBins = ["1"],
            NonRetestFailBins = ["2"]
        },
        MissingValueRules = new MissingValueRuleSet
        {
            Markers = ["", "N/A"],
            Policy = MissingValuePolicy.UseMissing
        }
    };

    private static string NameOf(string lot, string stageSeg, int part = 1) =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stageSeg}_{part}_20261122171516_20261123110911.csv";

    private string WriteCsv(string name, params string[] lines)
    {
        var dir = Path.Combine(_tempRoot, "datalogs");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllLines(path, lines, Encoding.UTF8);
        return path;
    }

    [Fact]
    public async Task StreamingImport_WithExternalHeaderMapping_ProducesIdenticalNumericDataAndAtomicColumns()
    {
        var tp = new FixedTimeProvider(BaseTime);
        using var db = _storage.CreateTemporary();
        var projectRepo = new DuckDbProjectRepository(db);
        var worksheetRepo = new DuckDbWorksheetRepository(db);
        var columnRepo = new DuckDbWorksheetColumnRepository(db, tp);
        var rawStore = new DuckDbWorksheetRawDataStore(db);

        var project = new Project { Id = Guid.NewGuid(), Name = "ExtHdrProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await projectRepo.AddAsync(project, Token);

        var profile = CreateProfile();
        var f1 = WriteCsv(NameOf("LOT1", "FT1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM003",
            "U1,1,1,1.25,2.50,3.75",
            "U2,9,1,9.99,9.99,9.99"); // Bin 9 filtered out because RT1 exists
        var f2 = WriteCsv(NameOf("LOT1", "FT1R1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM003",
            "U2,1,2,4.25,5.50,6.75");
        var f3 = WriteCsv(NameOf("LOT2", "FT1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM003",
            "U3,1,1,7.25,8.75"); // PARM002 absent -> zero-fill 0.0

        var discovery = _discovery.DiscoverFiles(profile, [f1, f2, f3], Token);
        var fileSelection = new FtImportSelectionModel(discovery);
        var importPlan = fileSelection.BuildImportPlan();
        Assert.True(importPlan.IsValid, string.Join("; ", importPlan.Errors.Select(e => e.Message)));

        var scan = _schemaPrep.ScanUnionSchema(importPlan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join("; ", scan.Errors.Select(e => e.Message)));

        var creator = new DuckDbAtomicWorksheetCreator(db, tp);
        var queryService = new WorksheetDataQueryService(worksheetRepo, columnRepo, rawStore);

        // 1. Unmapped (Disabled) import
        var unmappedPrep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            scan.UnionSchema!.UnionMeasurementHeaders,
            ExternalHeaderMappingOptions.Disabled,
            Token);
        Assert.True(unmappedPrep.IsValid);

        var unmappedImport = await _importer.ImportAsync(creator, project.Id, "UnmappedSheet", unmappedPrep.Plan!, cancellationToken: Token);
        Assert.True(unmappedImport.IsSuccess);

        // 2. Mapped (Replace) import
        var parsedMapping = _headerParser.ParseCsv("Dark Current,\r\nPARM001,PARM002\r\n");
        Assert.True(parsedMapping.IsSuccess);

        var mappedPrep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            scan.UnionSchema!.UnionMeasurementHeaders,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parsedMapping.Spec),
            Token);
        Assert.True(mappedPrep.IsValid);

        var mappedImport = await _importer.ImportAsync(creator, project.Id, "MappedSheet", mappedPrep.Plan!, cancellationToken: Token);
        Assert.True(mappedImport.IsSuccess);

        Assert.Equal(
            ["Lot_ID", "Bin", "Site", "Test_Role", "Dark Current", "PARM002", "PARM003"],
            mappedImport.Columns.Select(c => c.Name).ToArray());

        var unmappedWindow = await queryService.GetColumnWindowAsync(
            unmappedImport.Worksheet!.Id,
            0,
            10,
            unmappedImport.Columns.Select(c => c.Id).ToArray(),
            Token);
        var mappedWindow = await queryService.GetColumnWindowAsync(
            mappedImport.Worksheet!.Id,
            0,
            10,
            mappedImport.Columns.Select(c => c.Id).ToArray(),
            Token);

        Assert.Equal(3, mappedWindow.RowCount);
        Assert.Equal(unmappedWindow.RowCount, mappedWindow.RowCount);

        for (var colIdx = 0; colIdx < mappedWindow.Columns.Count; colIdx++)
        {
            var uVals = unmappedWindow.Columns[colIdx].Values;
            var mVals = mappedWindow.Columns[colIdx].Values;
            if (uVals is NumericRawDataColumn uNum && mVals is NumericRawDataColumn mNum)
            {
                Assert.Equal(uNum.Values, mNum.Values);
            }
            else if (uVals is StringRawDataColumn uStr && mVals is StringRawDataColumn mStr)
            {
                Assert.Equal(uStr.Values, mStr.Values);
            }
            else
            {
                Assert.Fail($"Column {colIdx} raw data type mismatch.");
            }
        }

        // Verify Lot2 PARM002 zero-fill at row 2 (column index 5).
        var parm2Col = Assert.IsType<NumericRawDataColumn>(mappedWindow.Columns[5].Values);
        Assert.Equal(0.0, parm2Col.Values[2]);
    }

    [Fact]
    public async Task MappingFailure_PreventsWorksheetCreationAndDatabaseModification()
    {
        var tp = new FixedTimeProvider(BaseTime);
        using var db = _storage.CreateTemporary();
        var projectRepo = new DuckDbProjectRepository(db);
        var worksheetRepo = new DuckDbWorksheetRepository(db);
        var project = new Project { Id = Guid.NewGuid(), Name = "FailBeforeTxProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await projectRepo.AddAsync(project, Token);

        var profile = CreateProfile();
        var f1 = WriteCsv(NameOf("LOT1", "FT1"),
            "UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002",
            "U1,1,1,1.0,2.0");

        var discovery = _discovery.DiscoverFiles(profile, [f1], Token);
        var plan = new FtImportSelectionModel(discovery).BuildImportPlan();
        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);

        var badMapping = _headerParser.ParseCsv("SameName,SameName\nPARM001,PARM002\n");
        var prep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            scan.UnionSchema!.UnionMeasurementHeaders,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, badMapping.Spec),
            Token);

        Assert.False(prep.IsValid);
        Assert.Null(prep.Plan);

        var worksheets = await worksheetRepo.GetByProjectIdAsync(project.Id, Token);
        Assert.Empty(worksheets);
    }

    [Fact(Explicit = true)]
    public async Task Benchmark_StreamingImport_EnabledVsDisabled_500Cols_10000Rows()
    {
        var tp = new FixedTimeProvider(BaseTime);
        using var db = _storage.CreateTemporary();
        var projectRepo = new DuckDbProjectRepository(db);
        var project = new Project { Id = Guid.NewGuid(), Name = "PerfProj", CreatedAt = BaseTime, UpdatedAt = BaseTime };
        await projectRepo.AddAsync(project, Token);

        const int colCount = 500;
        const int rowCount = 10_000;
        var origHeaders = Enumerable.Range(0, colCount).Select(i => $"PARM_{i:D4}").ToArray();
        var newHeaders = Enumerable.Range(0, colCount).Select(i => $"Renamed_{i:D4}").ToArray();

        var datalogPath = Path.Combine(_tempRoot, NameOf("LOT1", "FT1"));
        using (var sw = new StreamWriter(datalogPath, false, Encoding.UTF8))
        {
            sw.WriteLine("UNIT_ID,SOFT_BIN,SITE_NUM," + string.Join(",", origHeaders));
            var rowValues = string.Join(",", Enumerable.Range(0, colCount).Select(i => (i * 0.1).ToString("F1", CultureInfo.InvariantCulture)));
            for (var r = 0; r < rowCount; r++)
            {
                sw.WriteLine($"U{r},1,1,{rowValues}");
            }
        }

        var profile = CreateProfile();
        var discovery = _discovery.DiscoverFiles(profile, [datalogPath], Token);
        var plan = new FtImportSelectionModel(discovery).BuildImportPlan();
        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        var parsedMap = _headerParser.ParseCsv(string.Join(",", newHeaders) + "\n" + string.Join(",", origHeaders) + "\n");
        var creator = new DuckDbAtomicWorksheetCreator(db, tp);

        var prepDisabled = _schemaPrep.PrepareImportPlan(scan.UnionSchema!, scan.UnionSchema!.UnionMeasurementHeaders, ExternalHeaderMappingOptions.Disabled, Token);
        var prepEnabled = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            scan.UnionSchema!.UnionMeasurementHeaders,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parsedMap.Spec),
            Token);

        // Warm-up pair
        var warmDisabled = await _importer.ImportAsync(creator, project.Id, "WarmDisabled", prepDisabled.Plan!, cancellationToken: Token);
        Assert.True(warmDisabled.IsSuccess);
        var warmEnabled = await _importer.ImportAsync(creator, project.Id, "WarmEnabled", prepEnabled.Plan!, cancellationToken: Token);
        Assert.True(warmEnabled.IsSuccess);

        const int iterations = 5;
        var disabledMs = new double[iterations];
        var enabledMs = new double[iterations];
        var disabledKb = new double[iterations];
        var enabledKb = new double[iterations];

        async Task<(double Ms, double Kb)> MeasureAsync(string name, FtPreparedImportPlan p)
        {
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            var res = await _importer.ImportAsync(creator, project.Id, name, p, cancellationToken: Token);
            sw.Stop();
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(res.IsSuccess);
            return (sw.Elapsed.TotalMilliseconds, (allocAfter - allocBefore) / 1024.0);
        }

        for (var iter = 0; iter < iterations; iter++)
        {
            if (iter % 2 == 0)
            {
                (disabledMs[iter], disabledKb[iter]) = await MeasureAsync($"BenchDisabled_{iter}", prepDisabled.Plan!);
                (enabledMs[iter], enabledKb[iter]) = await MeasureAsync($"BenchEnabled_{iter}", prepEnabled.Plan!);
            }
            else
            {
                (enabledMs[iter], enabledKb[iter]) = await MeasureAsync($"BenchEnabled_{iter}", prepEnabled.Plan!);
                (disabledMs[iter], disabledKb[iter]) = await MeasureAsync($"BenchDisabled_{iter}", prepDisabled.Plan!);
            }
        }

        static double Median(double[] values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        Console.WriteLine(
            $"500 cols x 10,000 rows ({iterations} alternating runs): " +
            $"Disabled median={Median(disabledMs):F1}ms ({Median(disabledKb):F1} KB), " +
            $"Enabled median={Median(enabledMs):F1}ms ({Median(enabledKb):F1} KB)");
    }
}
