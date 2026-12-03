using System.IO.Compression;
using System.Text;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class ReservedHeaderHandlingTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DatalogStructureScanner _scanner = new();
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly DatalogRowParser _parser = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ReservedHeaderHandlingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e01g-tests", Guid.NewGuid().ToString("N"));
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

    private static ImportProfile CreateProfile(
        ColumnSelector? binColumn = null,
        ColumnSelector? siteColumn = null,
        IReadOnlyList<CompositeFieldRule>? composites = null,
        IReadOnlyList<ColumnSelector>? ignored = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E01G_Test",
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
            IgnoredColumns = ignored ?? [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
        },
        BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = ["2"] },
        MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
    };

    private string WriteCsv(string fileName, params string[] lines)
    {
        var path = Path.Combine(_tempRoot, fileName);
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        return path;
    }

    private string WriteZip(string fileName, params string[] lines)
    {
        var path = Path.Combine(_tempRoot, fileName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("data.csv");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(string.Join("\n", lines) + "\n");
        return path;
    }

    [Fact]
    public void Scan_MultipleReservedMinusOneHeadersWithWhitespaceAndPositions_AreIgnoredPreservingIndices()
    {
        var profile = CreateProfile();
        const string csv =
            "-1,UNIT_ID,-1        ,SOFT_BIN,SITE_NUM,V1,    -1,Reg_-1,Reg_001,-10,-1.0,  -1  \n" +
            "999,U1,888,1,0,12.5,777,-1.0,34.25,-100.5,-0.5,666\n";

        using var reader = new StringReader(csv);
        var scan = _scanner.Scan(profile, reader, Token);

        Assert.True(scan.IsSuccess, string.Join("; ", scan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(4, scan.ReservedIgnoredColumns.Count);
        Assert.Equal([0, 2, 6, 11], scan.ReservedIgnoredColumns.Select(c => c.ColumnIndex).ToArray());

        // Normal headers containing '-' or '-1' are retained with exact original physical indices.
        Assert.Equal(["V1", "Reg_-1", "Reg_001", "-10", "-1.0"], scan.AvailableTestHeaders.Select(h => h.Name).ToArray());
        Assert.Equal([5, 7, 8, 9, 10], scan.AvailableTestHeaders.Select(h => h.ColumnIndex).ToArray());
        Assert.Equal(3, scan.BinColumn!.ColumnIndex);
        Assert.Equal(4, scan.SiteColumn!.ColumnIndex);

        var parsedRows = new List<(string Bin, string? Site, double?[] Meas)>();
        using var sr = new StringReader(csv);
        var parseRes = _parser.ParseReader(
            sr,
            "01_LOTA_F1_1.csv",
            profile,
            scan,
            ["V1", "Reg_-1", "Reg_001", "-10", "-1.0"],
            row => parsedRows.Add((row.Bin, row.Site, row.Measurements.ToArray())),
            cancellationToken: Token);

        Assert.True(parseRes.IsSuccess);
        var row0 = Assert.Single(parsedRows);
        Assert.Equal("1", row0.Bin);
        Assert.Equal("0", row0.Site);
        Assert.Equal([12.5, -1.0, 34.25, -100.5, -0.5], row0.Meas);
    }

    [Fact]
    public void Scan_NonReservedDuplicateHeaders_ReceiveUniqueIdentities_WhileGeneratedCollisionIsRejected()
    {
        var profile = CreateProfile();
        const string csv = "UNIT_ID,SOFT_BIN,SITE_NUM,-1,-1,V1,V1\nU1,1,0,0,0,1.0,2.0\n";

        using (var reader = new StringReader(csv))
        {
            var scan = _scanner.Scan(profile, reader, Token);
            Assert.True(scan.IsSuccess);
            Assert.Equal(["V1", "V1__2"], scan.AvailableTestHeaders.Select(c => c.Name).ToArray());
        }

        const string collisionCsv = "UNIT_ID,SOFT_BIN,SITE_NUM,-1,-1,V1,V1,V1__2\nU1,1,0,0,0,1.0,2.0,3.0\n";
        using (var reader2 = new StringReader(collisionCsv))
        {
            var scan2 = _scanner.Scan(profile, reader2, Token);
            Assert.False(scan2.IsSuccess);
            var diag = Assert.Single(scan2.Diagnostics);
            Assert.Equal(DatalogScanErrorCode.DuplicateHeader, diag.Code);
            Assert.Contains("V1__2", diag.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Bin")]
    [InlineData("Site")]
    [InlineData("Composite")]
    public void Scan_ReservedHeaderConfiguredAsRequiredRoleOrComposite_IsRejected(string conflictKind)
    {
        var profile = conflictKind switch
        {
            "Bin" => CreateProfile(binColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 0 }),
            "Site" => CreateProfile(siteColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 0 }),
            _ => CreateProfile(composites: [new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 0 }, "_", ["A", "B"])])
        };

        const string csv = "-1,UNIT_ID,SOFT_BIN,SITE_NUM,V1\n0,U1,1,0,5.0\n";
        using var reader = new StringReader(csv);
        var scan = _scanner.Scan(profile, reader, Token);

        Assert.False(scan.IsSuccess);
        Assert.Contains("-1", scan.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanUnionSchema_MultiLotFilePartsRetestAndExternalHeaders_EmitsBoundedWarningsAndExcludesReserved()
    {
        var profile = CreateProfile();

        // File 1: Original Part 1 (CSV), 2 reserved '-1' columns
        WriteCsv("01_LOTA_F1_1.csv",
            "UNIT_ID,-1,SOFT_BIN,SITE_NUM,V1,-1   ,V2",
            "U1,999,1,0,10.25,888,20.5");

        // File 2: Original Part 2 (.Reg.zip), 12 reserved '-1' columns (tests bounded index display!)
        var manyReservedHeaders = string.Join(",", Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? "-1" : " -1 "));
        var manyReservedValues = string.Join(",", Enumerable.Range(0, 12).Select(_ => "777"));
        WriteZip("01_LOTA_F1_2.Reg.zip",
            $"UNIT_ID,SOFT_BIN,SITE_NUM,{manyReservedHeaders},V1,V2",
            $"U2,1,1,{manyReservedValues},30.25,40.5");

        // File 3: Retest (.Reg.zip), different reserved positions and different Lot (LOTB) with no V2
        WriteZip("01_LOTB_F1R1_1.Reg.zip",
            "-1,UNIT_ID,SOFT_BIN,SITE_NUM,V1,-1",
            "111,U3,1,2,50.25,222");

        var discovery = _discovery.DiscoverFolder(profile, _tempRoot, Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid, string.Join("; ", plan.Errors.Select(e => e.Message)));

        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join("; ", scan.Errors.Select(e => e.Message)));
        Assert.Equal(["V1", "V2"], scan.UnionSchema!.UnionMeasurementHeaders);

        // One non-blocking ReservedHeadersIgnored warning per affected file (3 files)
        var reservedWarnings = scan.Warnings.Where(w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored).ToArray();
        Assert.Equal(3, reservedWarnings.Length);
        Assert.All(reservedWarnings, w => Assert.Equal(FtImportDiagnosticSeverity.Warning, w.Severity));

        var file1Warn = reservedWarnings.Single(w => w.Message.Contains("01_LOTA_F1_1.csv", StringComparison.Ordinal));
        Assert.Contains("2 columns named '-1'", file1Warn.Message, StringComparison.Ordinal);
        Assert.Contains("2, 6", file1Warn.Message, StringComparison.Ordinal);

        var file2Warn = reservedWarnings.Single(w => w.Message.Contains("01_LOTA_F1_2.Reg.zip", StringComparison.Ordinal));
        Assert.Contains("12 columns named '-1'", file2Warn.Message, StringComparison.Ordinal);
        Assert.Contains("first 10 1-based columns", file2Warn.Message, StringComparison.Ordinal);

        // External Header Mapping works without conflict from '-1' columns
        var extSpec = new ExternalHeaderTableParser().ParseCsv("Voltage_1,\nV1,V2\n");
        Assert.True(extSpec.IsSuccess);
        var prep = _schemaPrep.PrepareImportPlan(
            scan.UnionSchema!,
            scan.UnionSchema.UnionMeasurementHeaders,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, extSpec.Spec!),
            Token);
        Assert.True(prep.IsValid, string.Join("; ", prep.Errors.Select(e => e.Message)));
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "Voltage_1", "V2"], prep.Plan!.OutputColumns.Select(c => c.Name).ToArray());
    }

    [Theory]
    [InlineData(0)] // none of the 3 reserved '-1' columns explicitly ignored
    [InlineData(1)] // 1 of the 3 reserved '-1' columns explicitly ignored by physical index
    [InlineData(3)] // all 3 reserved '-1' columns explicitly ignored by physical index
    public void ScanUnionSchema_ThreeReservedHeadersWithExplicitIgnoredColumns_ReportsAllThreeWithoutDuplicates(int explicitReservedIgnoreCount)
    {
        // Physical columns (1-based): 1=UNIT_ID, 2=-1, 3=SOFT_BIN, 4=SITE_NUM, 5=-1, 6=V1, 7=-1
        var ignored = new List<ColumnSelector>
        {
            new() { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }
        };
        int[] reservedZeroBased = [1, 4, 6];
        for (var i = 0; i < explicitReservedIgnoreCount; i++)
        {
            ignored.Add(new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = reservedZeroBased[i] });
        }

        var profile = CreateProfile(ignored: ignored);
        WriteCsv("01_LOTA_F1_1.csv",
            "UNIT_ID,-1,SOFT_BIN,SITE_NUM,-1   ,V1,  -1",
            "U1,901,1,0,902,15.5,903");

        var discovery = _discovery.DiscoverFolder(profile, _tempRoot, Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid, string.Join("; ", plan.Errors.Select(e => e.Message)));

        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join("; ", scan.Errors.Select(e => e.Message)));
        Assert.Equal(["V1"], scan.UnionSchema!.UnionMeasurementHeaders);

        var warning = Assert.Single(scan.Warnings, w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored);
        Assert.Contains("3 columns named '-1'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("1-based columns 2, 5, 7", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_CompositeFieldsWithPhysicalReservedHeaders_PreservesBoundaryAndDuplicateValidation()
    {
        // 1. Normal CompositeField + physical '-1' columns: physical '-1' index is accurate and measurement values align.
        var compProfile = CreateProfile(
            binColumn: new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
            siteColumn: new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
            composites: [new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_BIN" }, "_", ["SITE_NUM", "SOFT_BIN"])]);

        const string csv1 =
            "UNIT_ID,SITE_BIN,-1,V1,-1\n" +
            "U1,2_1,999,42.25,888\n";
        using (var r1 = new StringReader(csv1))
        {
            var scan1 = _scanner.Scan(compProfile, r1, Token);
            Assert.True(scan1.IsSuccess, string.Join("; ", scan1.Diagnostics.Select(d => d.Message)));
            // Physical 0-based indices of '-1' in rawHeaderFields are 2 and 4 (1-based: 3 and 5).
            Assert.Equal([2, 4], scan1.ReservedIgnoredColumns.Select(c => c.ColumnIndex).ToArray());
            var v1Col = Assert.Single(scan1.AvailableTestHeaders);
            Assert.Equal("V1", v1Col.Name);
        }

        // 2. Duplicate user-defined Composite output names across composite fields (even if named '-1') are NOT exempted by physical '-1' filter.
        var dupCompProfile = CreateProfile(
            composites:
            [
                new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "META1" }, "_", ["-1", "A"]),
                new CompositeFieldRule(new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "META2" }, "_", ["-1", "B"])
            ]);
        const string csv2 =
            "UNIT_ID,SOFT_BIN,SITE_NUM,META1,META2,V1\n" +
            "U1,1,0,1_2,3_4,10.0\n";
        using (var r2 = new StringReader(csv2))
        {
            var scan2 = _scanner.Scan(dupCompProfile, r2, Token);
            Assert.False(scan2.IsSuccess);
            Assert.Equal(DatalogScanErrorCode.DuplicateHeader, scan2.Diagnostics[0].Code);
        }
    }

    [Fact]
    public void ScanUnionSchema_ExplicitIgnoredColumnsByReservedHeaderName_SucceedsWithoutAmbiguity()
    {
        var profile = CreateProfile(ignored:
        [
            new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" },
            new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "-1" }
        ]);

        WriteCsv("01_LOTA_F1_1.csv",
            "UNIT_ID,-1,SOFT_BIN,SITE_NUM,-1   ,V1,  -1",
            "U1,901,1,0,902,15.5,903");

        var discovery = _discovery.DiscoverFolder(profile, _tempRoot, Token);
        var sel = new FtImportSelectionModel(discovery);
        sel.SelectAll();
        var plan = sel.BuildImportPlan();
        Assert.True(plan.IsValid, string.Join("; ", plan.Errors.Select(e => e.Message)));

        var scan = _schemaPrep.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join("; ", scan.Errors.Select(e => e.Message)));
        Assert.Equal(["V1"], scan.UnionSchema!.UnionMeasurementHeaders);

        var warning = Assert.Single(scan.Warnings, w => w.Code == FtImportDiagnosticCode.ReservedHeadersIgnored);
        Assert.Contains("3 columns named '-1'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("1-based columns 2, 5, 7", warning.Message, StringComparison.Ordinal);
    }
}
