using System.IO.Compression;
using System.Text;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class BlankHeaderHandlingTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DatalogStructureScanner _scanner = new();
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly DatalogRowParser _parser = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public BlankHeaderHandlingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-fte01i-tests-" + Guid.NewGuid().ToString("N"));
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
    public void Scan_SingleAndMultipleBlankAndTabHeadersAtBeginningMiddleEnd_PreservesRowWidthAndValues()
    {
        var profile = CreateProfile();
        var path = WritePlain("blank_positions", "01_LOTA_F1_1.csv",
            ",UNIT_ID,   ,SOFT_BIN,\t,SITE_NUM,Reg001   ,  ,  ALS Gain  ,Reg_-1,",
            "901,U1,902,01,903,0,11.25,904,22.5,33.75,905");

        using var reader = File.OpenText(path);
        var scan = _scanner.Scan(profile, reader, Token);
        Assert.True(scan.IsSuccess);
        Assert.Equal(11, scan.RawHeaders.Count);
        Assert.Equal(["Reg001", "ALS Gain", "Reg_-1"], scan.AvailableTestHeaders.Select(c => c.Name).ToArray());
        Assert.Equal([6, 8, 9], scan.AvailableTestHeaders.Select(c => c.ColumnIndex).ToArray());
        Assert.Equal([0, 2, 4, 7, 10], scan.ReservedIgnoredColumns.Select(c => c.ColumnIndex).ToArray());

        var rows = new List<double?[]>();
        var parse = _parser.ParseFile(path, profile, scan, ["Reg001", "ALS Gain", "Reg_-1"], row => rows.Add(row.Measurements.ToArray()), cancellationToken: Token);
        Assert.True(parse.IsSuccess);
        Assert.Equal([11.25, 22.5, 33.75], Assert.Single(rows));
    }

    [Fact]
    public void ScanUnionSchema_BlankCombinedWithMinusOne_DistinguishesCountsAndPositionsAcrossMultiFileMultiLot()
    {
        var profile = CreateProfile();
        WritePlain("multi", "01_LOTA_F1_1.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,   ,Reg001   ,-1   ,  ALS Gain  ,",
            "901,U1,801,01,0,902,10.1,802,20.2,903");
        WriteZip("multi", "01_LOTA_F1_2.Reg.zip", "p2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001,  ,ALS Gain,-1",
            "U2,01,1,30.1,904,40.2,803");
        WriteZip("multi", "01_LOTA_F1R1_1.Reg.zip", "rt.csv",
            "   ,UNIT_ID,SOFT_BIN,SITE_NUM,   Reg001,ALS Gain   ",
            "905,U1,01,0,50.1,60.2");
        WritePlain("multi", "02_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001  ,  ALS Gain",
            "B1,01,2,70.1,80.2");

        var discovery = _discovery.DiscoverFolder(profile, Path.Combine(_tempRoot, "multi"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid);

        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess);
        Assert.Equal(["Reg001", "ALS Gain"], scan.UnionSchema!.UnionMeasurementHeaders);

        var file1Warning = Assert.Single(scan.Warnings, w =>
            w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored &&
            w.Message.Contains("01_LOTA_F1_1.csv", StringComparison.Ordinal));
        Assert.Contains("Automatically ignored 5 reserved columns: 3 blank headers (1-based columns 1, 6, 10) and 2 '-1' headers (1-based columns 3, 8)", file1Warning.Message, StringComparison.Ordinal);

        var prep = _schemaPrep.PrepareImportPlan(scan.UnionSchema, ["Reg001", "ALS Gain"], Token);
        Assert.True(prep.IsValid);
        foreach (var src in prep.Plan!.Sources)
        {
            Assert.Empty(src.MeasurementMapping.AbsentHeaders);
        }
    }

    [Fact]
    public void Scan_CompositeFieldBeforeBlankHeader_AndRequiredColumnsTargetingBlank_BehaveSafely()
    {
        // 1. Composite field before blank header preserves physical & expanded indices.
        var compProfile = CreateProfile(composites:
        [
            new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "META" }, ":", ["BIN_PART", "MEAS_PART"])
        ], binColumn: new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN_PART" });

        var compPath = WritePlain("comp", "01_LOTA_F1_1.csv",
            "UNIT_ID,META,SITE_NUM,   ,V1",
            "U1,01:12.5,0,999,24.5");
        using (var sr = File.OpenText(compPath))
        {
            var scan = _scanner.Scan(compProfile, sr, Token);
            Assert.True(scan.IsSuccess);
            // Physical col 3 (0-based) is blank, expanded index is 4
            Assert.Equal([3], scan.ReservedIgnoredColumns.Select(c => c.ColumnIndex).ToArray());
            Assert.Equal(["MEAS_PART", "V1"], scan.AvailableTestHeaders.Select(c => c.Name).ToArray());
            Assert.Equal([2, 5], scan.AvailableTestHeaders.Select(c => c.ColumnIndex).ToArray());
        }

        // 2. Required Bin, Site, and Composite targeting blank headers are rejected with clear diagnostics.
        var binBlankProfile = CreateProfile(binColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 1 });
        using (var sr = new StringReader("UNIT_ID,,SITE_NUM,V1\nU1,01,0,1.0\n"))
        {
            var scan = _scanner.Scan(binBlankProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.MissingBinColumn, scan.Diagnostics[0].Code);
            Assert.Contains("blank header", scan.Diagnostics[0].Message, StringComparison.Ordinal);
        }

        var siteBlankProfile = CreateProfile(siteColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 2 });
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,   ,V1\nU1,01,0,1.0\n"))
        {
            var scan = _scanner.Scan(siteBlankProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.MissingSiteColumn, scan.Diagnostics[0].Code);
            Assert.Contains("blank header", scan.Diagnostics[0].Message, StringComparison.Ordinal);
        }

        var compBlankProfile = CreateProfile(composites:
        [
            new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 3 }, ":", ["A", "B"])
        ]);
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,SITE_NUM,  ,V1\nU1,01,0,1:2,3.0\n"))
        {
            var scan = _scanner.Scan(compBlankProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.InvalidCompositeField, scan.Diagnostics[0].Code);
            Assert.Contains("blank header", scan.Diagnostics[0].Message, StringComparison.Ordinal);
        }

        // 3. Generated duplicate collision remains rejected.
        var normalProfile = CreateProfile();
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,SITE_NUM,,V1,V1,V1__2\nU1,01,0,999,1.0,2.0,3.0\n"))
        {
            var scan = _scanner.Scan(normalProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.DuplicateHeader, scan.Diagnostics[0].Code);
        }
    }

    [Fact]
    public void ParseFile_EmptyMeasurementCellsUnderValidNamedHeaders_RetainMissingValuePolicy()
    {
        var useMissingProfile = CreateProfile(missingPolicy: MissingValuePolicy.UseMissing);
        var replaceZeroProfile = CreateProfile(missingPolicy: MissingValuePolicy.ReplaceWithZero);
        var path = WritePlain("missing", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,,V1,V2",
            "U1,01,0,999,,12.5");

        using var sr1 = File.OpenText(path);
        var scan1 = _scanner.Scan(useMissingProfile, sr1, Token);
        Assert.True(scan1.IsSuccess);
        var rows1 = new List<double?[]>();
        var res1 = _parser.ParseFile(path, useMissingProfile, scan1, ["V1", "V2"], r => rows1.Add(r.Measurements.ToArray()), cancellationToken: Token);
        Assert.True(res1.IsSuccess);
        Assert.Equal([null, 12.5], Assert.Single(rows1));

        using var sr2 = File.OpenText(path);
        var scan2 = _scanner.Scan(replaceZeroProfile, sr2, Token);
        Assert.True(scan2.IsSuccess);
        var rows2 = new List<double?[]>();
        var res2 = _parser.ParseFile(path, replaceZeroProfile, scan2, ["V1", "V2"], r => rows2.Add(r.Measurements.ToArray()), cancellationToken: Token);
        Assert.True(res2.IsSuccess);
        Assert.Equal([0.0, 12.5], Assert.Single(rows2));
    }

    private string WritePlain(string folder, string fileName, params string[] lines)
    {
        var dir = Path.Combine(_tempRoot, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
        return path;
    }

    private string WriteZip(string folder, string fileName, string entryName, params string[] lines)
    {
        var dir = Path.Combine(_tempRoot, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        foreach (var line in lines)
        {
            writer.WriteLine(line);
        }

        return path;
    }

    private static ImportProfile CreateProfile(
        ColumnSelector? binColumn = null,
        ColumnSelector? siteColumn = null,
        IReadOnlyList<CompositeFieldRule>? composites = null,
        MissingValuePolicy missingPolicy = MissingValuePolicy.UseMissing) => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E01I_Test",
        SchemaVersion = ImportProfile.SchemaVersionV2,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv", ".Reg.zip"],
            Mode = FilenameRuleMode.Structured,
            SegmentDelimiters = ['.', '_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.FixedRange, SegmentIndex = 2, StartIndex = 0, Length = 2 },
            Retest = new FilenameRetestRule
            {
                RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                RetestMarker = "R",
                RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 2, Marker = "R" }
            },
            FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 3 }
        },
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            CompositeFields = composites ?? [],
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = binColumn ?? new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = siteColumn ?? new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["02"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = missingPolicy }
    };
}
