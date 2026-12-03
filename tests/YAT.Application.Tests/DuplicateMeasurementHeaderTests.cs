using System.IO.Compression;
using System.Text;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class DuplicateMeasurementHeaderTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DatalogStructureScanner _scanner = new();
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly DatalogRowParser _parser = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuplicateMeasurementHeaderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-fte01j-tests-" + Guid.NewGuid().ToString("N"));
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
    public void Scan_DuplicateNaming_TwoThreeMultipleGroupsAdjacentNonAdjacentAndNormalized_AreDeterministic()
    {
        var profile = CreateProfile();
        var path = WritePlain("naming", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K_0810_default,MID_A,OSC20K_0810_default,  OSC20K_0810_default  ,GAIN,GAIN,END_B",
            "U1,01,0,10.1,20.2,30.3,40.4,50.5,60.6,70.7");

        using var sr = File.OpenText(path);
        var scan = _scanner.Scan(profile, sr, Token);
        Assert.True(scan.IsSuccess);
        Assert.Equal(
            [
                "OSC20K_0810_default",
                "MID_A",
                "OSC20K_0810_default__2",
                "OSC20K_0810_default__3",
                "GAIN",
                "GAIN__2",
                "END_B"
            ],
            scan.AvailableTestHeaders.Select(c => c.Name).ToArray());

        Assert.Equal(3, scan.RenamedDuplicateMeasurementHeaders.Count);
        Assert.Equal("OSC20K_0810_default__2", scan.RenamedDuplicateMeasurementHeaders[0].UniqueIdentity);
        Assert.Equal(5, scan.RenamedDuplicateMeasurementHeaders[0].PhysicalColumnIndex);
        Assert.Equal("OSC20K_0810_default__3", scan.RenamedDuplicateMeasurementHeaders[1].UniqueIdentity);
        Assert.Equal("GAIN__2", scan.RenamedDuplicateMeasurementHeaders[2].UniqueIdentity);

        var rows = new List<double?[]>();
        var parseRes = _parser.ParseFile(
            path,
            profile,
            scan,
            scan.AvailableTestHeaders.Select(c => c.Name).ToArray(),
            r => rows.Add(r.Measurements.ToArray()),
            cancellationToken: Token);
        Assert.True(parseRes.IsSuccess);
        Assert.Equal([10.1, 20.2, 30.3, 40.4, 50.5, 60.6, 70.7], Assert.Single(rows));
    }

    [Fact]
    public void ScanUnionSchema_ConsistentDuplicatesAcrossMultiPartRetestRoundsAndMultiLot_SucceedsWithAggregatedWarning()
    {
        var profile = CreateProfile();
        WritePlain("consistent", "01_LOTA_F1_1.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,OSC20K_0810_default,V_MID,OSC20K_0810_default   ,V_END",
            "901,U1,801,01,0,11.1,12.2,13.3,14.4");
        WriteZip("consistent", "01_LOTA_F1_2.Reg.zip", "p2.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,  OSC20K_0810_default,V_MID,OSC20K_0810_default,V_END",
            "902,U2,802,01,1,21.1,22.2,23.3,24.4");
        WriteZip("consistent", "01_LOTA_F1R1_1.Reg.zip", "rt1.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,OSC20K_0810_default,V_MID,OSC20K_0810_default,V_END",
            "903,U1,803,01,0,31.1,32.2,33.3,34.4");
        WriteZip("consistent", "01_LOTA_F1R2_1.Reg.zip", "rt2.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,OSC20K_0810_default,V_MID,OSC20K_0810_default,V_END",
            "904,U1,804,01,0,41.1,42.2,43.3,44.4");
        WritePlain("consistent", "02_LOTB_F1_1.csv",
            ",UNIT_ID,-1,SOFT_BIN,SITE_NUM,OSC20K_0810_default,V_MID,OSC20K_0810_default",
            "905,B1,805,01,0,51.1,52.2,53.3");

        var discovery = _discovery.DiscoverFolder(profile, Path.Combine(_tempRoot, "consistent"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid);

        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join(" | ", scan.Errors.Select(e => e.Message)));
        Assert.Equal(["OSC20K_0810_default", "V_MID", "OSC20K_0810_default__2", "V_END"], scan.UnionSchema!.UnionMeasurementHeaders);

        var dupWarnings = scan.Warnings.Where(w => w.Code == FtImportDiagnosticCode.DuplicateMeasurementHeadersRenamed).ToList();
        Assert.Equal(5, dupWarnings.Count);
        Assert.Contains("OSC20K_0810_default (column 8) -> OSC20K_0810_default__2", dupWarnings[0].Message, StringComparison.Ordinal);

        var prep = _schemaPrep.PrepareImportPlan(scan.UnionSchema, scan.UnionSchema.UnionMeasurementHeaders, Token);
        Assert.True(prep.IsValid);
        Assert.Equal(["V_END"], prep.Plan!.Sources[4].MeasurementMapping.AbsentHeaders);
    }

    [Fact]
    public void ScanUnionSchema_RejectsInconsistentDuplicateCountsPositionsAndPartialGroups()
    {
        var profile = CreateProfile();

        // 1. Different occurrence counts (2 vs 3)
        WritePlain("diff_count", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC,OSC",
            "U1,01,0,1.0,2.0");
        WritePlain("diff_count", "01_LOTA_F1_2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC,OSC,OSC",
            "U2,01,0,3.0,4.0,5.0");
        var resCount = ScanFolder(profile, "diff_count");
        Assert.False(resCount.IsSuccess);
        Assert.Contains(resCount.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader && e.Message.Contains("Inconsistent duplicate measurement count", StringComparison.Ordinal));

        // 2. Different physical positions
        WritePlain("diff_pos", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC,V1,OSC",
            "U1,01,0,1.0,2.0,3.0");
        WritePlain("diff_pos", "01_LOTA_F1_2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,V1,OSC,OSC",
            "U2,01,0,4.0,5.0,6.0");
        var resPos = ScanFolder(profile, "diff_pos");
        Assert.False(resPos.IsSuccess);
        Assert.Contains(resPos.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader && e.Message.Contains("Inconsistent duplicate measurement column positions", StringComparison.Ordinal));

        // 3. Partial duplicate group (2 vs 1)
        WritePlain("partial", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC,OSC",
            "U1,01,0,1.0,2.0");
        WritePlain("partial", "02_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC",
            "B1,01,0,3.0");
        var resPartial = ScanFolder(profile, "partial");
        Assert.False(resPartial.IsSuccess);
        Assert.Contains(resPartial.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader);
    }

    [Fact]
    public void Scan_RejectsAmbiguousRequiredSelectorsAndCompositeOutputCollisions()
    {
        var profile = CreateProfile();

        // Ambiguous BIN selector
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,SOFT_BIN,SITE_NUM,V1\nU1,01,01,0,1.0\n"))
        {
            var scan = _scanner.Scan(profile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.AmbiguousColumnReference, scan.Diagnostics[0].Code);
        }

        // Ambiguous Composite source selector
        var compProfile = CreateProfile(composites:
        [
            new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "META" }, ":", ["A", "B"])
        ]);
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,SITE_NUM,META,META,V1\nU1,01,0,1:2,3:4,5.0\n"))
        {
            var scan = _scanner.Scan(compProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.AmbiguousColumnReference, scan.Diagnostics[0].Code);
        }

        // Composite output colliding with physical measurement column
        using (var sr = new StringReader("UNIT_ID,SOFT_BIN,SITE_NUM,META,A\nU1,01,0,1:2,3.0\n"))
        {
            var scan = _scanner.Scan(compProfile, sr, Token);
            Assert.False(scan.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.DuplicateHeader, scan.Diagnostics[0].Code);
        }
    }

    [Fact]
    public void ExternalHeaderMapping_MapsFirstAndSecondDuplicateIndependently_AndRejectsOutputCollisions()
    {
        var profile = CreateProfile();
        WritePlain("ext_dup", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC,OSC",
            "U1,01,0,11.1,22.2");

        var scan = ScanFolder(profile, "ext_dup");
        Assert.True(scan.IsSuccess);

        var parser = new ExternalHeaderTableParser();
        // Mapping only 'OSC' maps ONLY the first occurrence, not OSC__2.
        var singleSpec = parser.ParseCsv("OSC_CH1\nOSC\n");
        Assert.True(singleSpec.IsSuccess);
        var replacePrep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            ["OSC", "OSC__2"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, singleSpec.Spec),
            Token);
        Assert.True(replacePrep.IsValid);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "OSC_CH1", "OSC__2"], replacePrep.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        // Mapping both 'OSC' and 'OSC__2' in Combine mode.
        var bothSpec = parser.ParseCsv("CH1,CH2\nOSC,OSC__2\n");
        Assert.True(bothSpec.IsSuccess);
        var combinePrep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            ["OSC", "OSC__2"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Combine, bothSpec.Spec),
            Token);
        Assert.True(combinePrep.IsValid);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "OSC_CH1", "OSC__2_CH2"], combinePrep.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        // Case-insensitive output collision after External Header Mapping must fail.
        var collideSpec = parser.ParseCsv("SAME,same\nOSC,OSC__2\n");
        Assert.True(collideSpec.IsSuccess);
        var collidePrep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            ["OSC", "OSC__2"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, collideSpec.Spec),
            Token);
        Assert.False(collidePrep.IsValid);
        Assert.Contains(collidePrep.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateFinalColumnName);
    }

    [Fact]
    public void ScanUnionSchema_CrossFileGeneratedIdentityCollision_RejectsRegardlessOfFileOrder_AndWithWhitespaceNormalization()
    {
        var profile = CreateProfile();

        // Order 1: File A (OSC20K, OSC20K) then File B (OSC20K__2)
        WritePlain("cf_order1", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K,OSC20K",
            "U1,01,0,1.0,2.0");
        WritePlain("cf_order1", "02_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K__2",
            "B1,01,0,3.0");
        var res1 = ScanFolder(profile, "cf_order1");
        Assert.False(res1.IsSuccess);
        Assert.Contains(res1.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader && e.Message.Contains("OSC20K__2", StringComparison.Ordinal));

        // Order 2: File B (OSC20K__2) then File A (OSC20K, OSC20K)
        WritePlain("cf_order2", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K__2",
            "U1,01,0,3.0");
        WritePlain("cf_order2", "02_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K,OSC20K",
            "B1,01,0,1.0,2.0");
        var res2 = ScanFolder(profile, "cf_order2");
        Assert.False(res2.IsSuccess);
        Assert.Contains(res2.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader && e.Message.Contains("OSC20K__2", StringComparison.Ordinal));

        // Whitespace-normalized actual header in File B (  OSC20K__2  ) colliding with generated identity from File A
        WritePlain("cf_ws", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,OSC20K,OSC20K,OSC20K",
            "U1,01,0,1.0,2.0,3.0");
        WritePlain("cf_ws", "02_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,  OSC20K__3  ",
            "B1,01,0,4.0");
        var res3 = ScanFolder(profile, "cf_ws");
        Assert.False(res3.IsSuccess);
        Assert.Contains(res3.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateMeasurementHeader && e.Message.Contains("OSC20K__3", StringComparison.Ordinal));
    }

    private FtSchemaScanResult ScanFolder(ImportProfile profile, string folder)
    {
        var discovery = _discovery.DiscoverFolder(profile, Path.Combine(_tempRoot, folder), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid);
        return _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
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

    private static ImportProfile CreateProfile(IReadOnlyList<CompositeFieldRule>? composites = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E01J_Test",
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
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["02"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };
}
