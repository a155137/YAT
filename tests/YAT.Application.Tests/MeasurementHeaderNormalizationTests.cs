using System.IO.Compression;
using System.Text;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class MeasurementHeaderNormalizationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FtSchemaPreparationService _service = new();
    private readonly DatalogStructureScanner _scanner = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public MeasurementHeaderNormalizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-fte01h-tests-" + Guid.NewGuid().ToString("N"));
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
            // Ignore cleanup errors on temp files.
        }
    }

    [Fact]
    public void Scan_NormalizesLeadingTrailingAndBothWhitespace_WhilePreservingInternalWhitespaceCaseAndUnderscores()
    {
        var profile = CreateProfile();
        var path = WritePlain("norm_basic", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,R481_ALS0_GC     ,    PS_OFFSET,  ALS Gain  ,Reg_001,  Reg_-1  ",
            "1,01,0,10.1,20.2,30.3,40.4,50.5");

        using var reader = File.OpenText(path);
        var scan = _scanner.Scan(profile, reader, Token);

        Assert.True(scan.IsSuccess);
        Assert.Equal(
            ["R481_ALS0_GC", "PS_OFFSET", "ALS Gain", "Reg_001", "Reg_-1"],
            scan.AvailableTestHeaders.Select(c => c.Name).ToArray());
        Assert.Equal([3, 4, 5, 6, 7], scan.AvailableTestHeaders.Select(c => c.ColumnIndex).ToArray());
        Assert.Equal(4, scan.NormalizedMeasurementHeaders.Count);
        Assert.Equal("R481_ALS0_GC     ", scan.NormalizedMeasurementHeaders[0].OriginalName);
        Assert.Equal("R481_ALS0_GC", scan.NormalizedMeasurementHeaders[0].NormalizedName);
        Assert.Equal(3, scan.NormalizedMeasurementHeaders[0].PhysicalColumnIndex);

        var parsed = new List<double?[]>();
        var parser = new DatalogRowParser();
        var parseRes = parser.ParseFile(
            path,
            profile,
            scan,
            ["R481_ALS0_GC", "PS_OFFSET", "ALS Gain", "Reg_001", "Reg_-1"],
            row => parsed.Add(row.Measurements.ToArray()),
            cancellationToken: Token);

        Assert.True(parseRes.IsSuccess);
        Assert.Equal([10.1, 20.2, 30.3, 40.4, 50.5], Assert.Single(parsed));
    }

    [Fact]
    public void ScanUnionSchema_MultiFileMultiLotWithDifferentPadding_UnifiesWithoutFalseZeroFill()
    {
        var profile = CreateProfile();
        WritePlain("multi", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001,  ALS Gain  ",
            "1,01,0,11.1,12.2");
        WriteZip("multi", "02_LOTA_F1_2.Reg.zip", "part2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001   ,ALS Gain",
            "2,01,1,21.1,22.2");
        WriteZip("multi", "03_LOTA_F1R1_1.Reg.zip", "rt.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,   Reg001,ALS Gain   ",
            "3,01,0,31.1,32.2");
        WritePlain("multi", "04_LOTB_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,  Reg001  ",
            "4,01,1,41.1");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "multi"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid);

        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);
        Assert.Equal(4, scanResult.UnionSchema!.ScannedFiles.Count);
        Assert.Equal(["Reg001", "ALS Gain"], scanResult.UnionSchema.UnionMeasurementHeaders);

        // One aggregated warning per affected file (all 4 files had padded headers).
        var normWarnings = scanResult.Warnings.Where(w => w.Code == FtImportDiagnosticCode.MeasurementHeadersNormalized).ToList();
        Assert.Equal(4, normWarnings.Count);
        Assert.Contains("[2 leading spaces]ALS Gain[2 trailing spaces] -> ALS Gain (col 5)", normWarnings[0].Message, StringComparison.Ordinal);

        var prep = _service.PrepareImportPlan(scanResult.UnionSchema, ["Reg001", "ALS Gain"], Token);
        Assert.True(prep.IsValid);

        // LOTA files (0..2) must have ZERO absent columns; LOTB (3) genuinely lacks ALS Gain only.
        for (var i = 0; i < 3; i++)
        {
            Assert.Empty(prep.Plan!.Sources[i].MeasurementMapping.AbsentHeaders);
        }

        Assert.Equal(["ALS Gain"], prep.Plan!.Sources[3].MeasurementMapping.AbsentHeaders);
    }

    [Fact]
    public void ScanUnionSchema_SameSourceNormalizedDuplicate_AssignsUniqueSuffixWithBothWarnings()
    {
        var profile = CreateProfile();
        WritePlain("dup", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001,Reg001   ",
            "1,01,0,1.0,2.0");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "dup"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();

        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);
        Assert.Equal(["Reg001", "Reg001__2"], scanResult.UnionSchema!.UnionMeasurementHeaders);
        Assert.Contains(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.MeasurementHeadersNormalized);
        Assert.Contains(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.DuplicateMeasurementHeadersRenamed);
    }

    [Fact]
    public void ScanUnionSchema_CaseOnlyDifferenceIsPreserved_AndProtectedNameAfterNormalizationIsRejected()
    {
        var profile = CreateProfile();
        WritePlain("case_prot", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,Reg001,reg001   ,  Lot_ID  ",
            "1,01,0,1.0,2.0,3.0");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "case_prot"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();

        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);
        Assert.Equal(["Reg001", "reg001", "Lot_ID"], scanResult.UnionSchema!.UnionMeasurementHeaders);

        var prep = _service.PrepareImportPlan(scanResult.UnionSchema, ["Reg001", "reg001", "Lot_ID"], Token);
        Assert.False(prep.IsValid);
        Assert.Contains(prep.Errors, e => e.Code == FtImportDiagnosticCode.ReservedColumnNameConflict);

        var okPrep = _service.PrepareImportPlan(scanResult.UnionSchema, ["Reg001", "reg001"], Token);
        Assert.True(okPrep.IsValid);
    }

    [Fact]
    public void ScanAndPrepare_WhitespaceOnlyPhysicalHeaderIsAutoIgnored_WhileManualBlankSelectionRemainsInvalid()
    {
        var profile = CreateProfile();
        WritePlain("ws_only", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,   ,IDD",
            "1,01,0,9.9,1.2");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "ws_only"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();

        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);
        Assert.Equal(["IDD"], scanResult.UnionSchema!.UnionMeasurementHeaders);
        Assert.Contains(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored);

        var manualUnion = scanResult.UnionSchema with
        {
            UnionMeasurementHeaders = Array.AsReadOnly(new[] { "", "IDD" })
        };
        var prep = _service.PrepareImportPlan(manualUnion, ["", "IDD"], Token);
        Assert.False(prep.IsValid);
        Assert.Contains(prep.Errors, e => e.Code == FtImportDiagnosticCode.IncompatibleWorksheetColumnName);
    }

    [Fact]
    public void ScanUnionSchema_PreservesReservedMinusOneAndExistingProfileSelectorsWithWhitespaceFallback()
    {
        var profile = CreateProfile(
            binHeader: "SOFT_BIN",
            siteHeader: "SITE_NUM",
            ignoredHeaders: ["  UNIT_ID  ", " -1 "],
            compositeRules:
            [
                new CompositeFieldRule(
                    new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "META" },
                    ":",
                    ["PART_CODE", "  SUB_MEAS  "],
                    CompositeSplitMode.Literal)
            ]);

        WritePlain("compat", "01_LOTA_F1_1.csv",
            "UNIT_ID,-1,  META  ,  SOFT_BIN  ,SITE_NUM   , -1 ,  R481_ALS0_GC   ",
            "1,999,A:7.5,01,0,888,12.25");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "compat"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();

        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);
        Assert.Equal(["PART_CODE", "SUB_MEAS", "R481_ALS0_GC"], scanResult.UnionSchema!.UnionMeasurementHeaders);
        Assert.Contains(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored);
        Assert.Contains(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.MeasurementHeadersNormalized);

        var reservedWarning = Assert.Single(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored);
        Assert.Contains("2 columns named '-1'", reservedWarning.Message, StringComparison.Ordinal);

        var normWarning = Assert.Single(scanResult.Warnings, w => w.Code == FtImportDiagnosticCode.MeasurementHeadersNormalized);
        Assert.Contains("2 measurement headers", normWarning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExternalHeaderMapping_SupportsRawPaddedAndNormalizedKeys_AndRejectsAmbiguousNormalizedMappings()
    {
        var profile = CreateProfile();
        WritePlain("ext", "01_LOTA_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,R481_ALS0_GC   ,  PS_OFFSET",
            "1,01,0,1.25,2.50");

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, Path.Combine(_tempRoot, "ext"), Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        var scanResult = _service.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scanResult.IsSuccess);

        var parser = new ExternalHeaderTableParser();
        // Raw padded original header for first item, normalized header for second item.
        var specRes = parser.ParseCsv("Gain_Ch0,Offset_Mv\nR481_ALS0_GC   ,PS_OFFSET\n");
        Assert.True(specRes.IsSuccess);

        var replacePrep = _service.PrepareImportPlan(
            scanResult.UnionSchema!,
            ["R481_ALS0_GC", "PS_OFFSET"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, specRes.Spec),
            Token);
        Assert.True(replacePrep.IsValid);
        Assert.Equal(
            ["Lot_ID", "Bin", "Site", "Test_Role", "Gain_Ch0", "Offset_Mv"],
            replacePrep.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        var combinePrep = _service.PrepareImportPlan(
            scanResult.UnionSchema!,
            ["R481_ALS0_GC", "PS_OFFSET"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Combine, specRes.Spec),
            Token);
        Assert.True(combinePrep.IsValid);
        Assert.Equal(
            ["Lot_ID", "Bin", "Site", "Test_Role", "R481_ALS0_GC_Gain_Ch0", "PS_OFFSET_Offset_Mv"],
            combinePrep.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        // Ambiguous normalized external mapping must be rejected.
        var ambigSpec = parser.ParseCsv("NewA,NewB\nR481_ALS0_GC,R481_ALS0_GC   \n");
        Assert.True(ambigSpec.IsSuccess);
        var ambigPrep = _service.PrepareImportPlan(
            scanResult.UnionSchema!,
            ["R481_ALS0_GC", "PS_OFFSET"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, ambigSpec.Spec),
            Token);
        Assert.False(ambigPrep.IsValid);
        Assert.Contains(ambigPrep.Errors, e => e.Code == FtImportDiagnosticCode.ExternalHeaderMappingInvalid);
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
        string binHeader = "SOFT_BIN",
        string siteHeader = "SITE_NUM",
        IReadOnlyList<string>? ignoredHeaders = null,
        IReadOnlyList<CompositeFieldRule>? compositeRules = null)
    {
        var ignored = (ignoredHeaders ?? ["UNIT_ID"])
            .Select(h => new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = h })
            .ToArray();

        return new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "E01H_Profile",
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
                CompositeFields = compositeRules ?? [],
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = binHeader },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = siteHeader },
                IgnoredColumns = ignored
            },
            BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["02"] },
            MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
        };
    }
}
