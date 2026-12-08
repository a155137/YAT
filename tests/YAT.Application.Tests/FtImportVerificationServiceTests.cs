using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.Tests;

public sealed class FtImportVerificationServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly FtImportVerificationService _service = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FtImportVerificationResult Verify(FtImportVerificationRequest request, IWorksheetVerificationReader reader) =>
        _service.Verify(request, reader, cancellationToken: Token);

    public FtImportVerificationServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e04b-tests", Guid.NewGuid().ToString("N"));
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
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // =========================================================================
    // Section 10: Focused Functional Tests (Independently Authored Fixtures)
    // =========================================================================

    [Fact]
    public void Verify_Disabled_PerformsZeroIoAndZeroReaderCalls()
    {
        var profile = CreateStandardCsvProfile();
        var missingPath = Path.Combine(_tempRoot, "does_not_exist.csv");
        var source = new FtImportVerificationSourceInput(
            SourcePath: missingPath,
            FileName: "does_not_exist.csv",
            LotId: "LOT01",
            TestStage: "FT1",
            TestRole: FtTestRole.Original,
            RetestRound: null,
            ExpectedFileStamp: new FtSourceFileStamp(0, DateTime.UnixEpoch));

        var reader = new FakeVerificationReader("WS", [], []);
        var request = new FtImportVerificationRequest(
            ExpectedWorksheetName: "WS",
            Profile: profile,
            SelectedMeasurementIdentities: ["VDD"],
            ExternalHeaderMapping: ExternalHeaderMappingOptions.Disabled,
            Sources: [source],
            IsEnabled: false);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Disabled, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.None, result.FailureKind);
        Assert.True(result.IsComplete);
        Assert.Equal(0, result.CheckedSourceFileCount);
        Assert.Equal(0, reader.GetSnapshotCalls);
        Assert.Equal(0, reader.OpenCursorCalls);
    }

    [Fact]
    public void Verify_Csv_MultiLot_OriginalAndNumberedRetest_Multipart_ZeroFill_MissingNull_LeadingZeros_Passes()
    {
        var profile = CreateStandardCsvProfile();

        // LOT01 FT1 Original part 1 (has R1 -> retain Good "01" and NonRetestFail "99", drop RetestFail "05")
        var f1 = WritePlainFile("LOT01_FT1_P1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,01,1.25,0.000001\n" +
            "U2,05,02,1.10,0.000002\n" +
            "U3,99,,1.30,N/A\n");

        // LOT01 FT1 Original part 2 (same policy)
        var f2 = WritePlainFile("LOT01_FT1_P2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U4,01,03,1.20,\n");

        // LOT01 FT1 R1 (latest round -> retain ALL bins including "05")
        var f3 = WritePlainFile("LOT01_FT1R1_P1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U2,05,02,1.11,0.000003\n" +
            "U5,01,04,1.26,0.000004\n");

        // LOT02 FT1 Original only (no retest -> retain ALL bins; lacks IDD column -> zero fill 0.0)
        var f4 = WritePlainFile("LOT02_FT1_P1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,05,01,1.18\n" +
            "U2,01,02,1.22\n");

        var sources = new[]
        {
            MakeSource(f1, "LOT01", "FT1", FtTestRole.Original, null, includeDigest: true),
            MakeSource(f2, "LOT01", "FT1", FtTestRole.Original, null, includeDigest: true),
            MakeSource(f3, "LOT01", "FT1", FtTestRole.Retest, 1, includeDigest: true),
            MakeSource(f4, "LOT02", "FT1", FtTestRole.Original, null, includeDigest: true)
        };

        var columns = BuildStandardColumns("VDD", "IDD");
        var actualRows = new FakeRow[]
        {
            // LOT01 Orig P1: U1 (01), U3 (99, empty site -> null, N/A -> null)
            new(0, ["LOT01", "01", "01", "Original", 1.25, 0.000001]),
            new(1, ["LOT01", "99", null, "Original", 1.30, null]),
            // LOT01 Orig P2: U4 (01, empty IDD -> null)
            new(2, ["LOT01", "01", "03", "Original", 1.20, null]),
            // LOT01 R1: U2 (05), U5 (01)
            new(3, ["LOT01", "05", "02", "Retest", 1.11, 0.000003]),
            new(4, ["LOT01", "01", "04", "Retest", 1.26, 0.000004]),
            // LOT02 Orig: U1 (05), U2 (01); IDD absent -> 0.0
            new(5, ["LOT02", "05", "01", "Original", 1.18, 0.0]),
            new(6, ["LOT02", "01", "02", "Original", 1.22, 0.0])
        };

        var reader = new FakeVerificationReader("FT1_MultiLot", columns, actualRows);
        var request = new FtImportVerificationRequest(
            ExpectedWorksheetName: "FT1_MultiLot",
            Profile: profile,
            SelectedMeasurementIdentities: ["VDD", "IDD"],
            ExternalHeaderMapping: ExternalHeaderMappingOptions.Disabled,
            Sources: sources);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.None, result.FailureKind);
        Assert.True(result.IsComplete);
        Assert.Equal(4, result.CheckedSourceFileCount);
        Assert.Equal(8, result.Metrics.ProcessedSourceRowCount);
        Assert.Equal(7, result.Metrics.ExpectedRetainedRowCount);
        Assert.Equal(7, result.Metrics.ActualRowCount);
        Assert.Equal(7, result.Metrics.ComparedRowCount);
        Assert.Equal(6, result.Metrics.CheckedColumnCount);
        Assert.Equal(42, result.Metrics.CheckedCellCount);
        Assert.Equal(0, result.TotalMismatchCount);
        Assert.True(reader.LastCursorDisposed);
    }

    [Fact]
    public void Verify_Reg_KeywordRows_CompositeExpansion_BlankAndMinusOneIgnored_DuplicateHeaders_Passes()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "REG_Composite_Dup",
            SchemaVersion = ImportProfile.CurrentSchemaVersion,
            FilenameRules = CreateDummyFilenameRules(FilenameRuleMode.ManualRegex),
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "HDR", MatchMode = KeywordMatchMode.Exact },
                UnitRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "UNIT", MatchMode = KeywordMatchMode.Exact },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "DATA", MatchMode = KeywordMatchMode.StartsWith },
                CompositeFields =
                [
                    new CompositeFieldRule(
                        new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN_SITE" },
                        "/",
                        ["BIN_OUT", "SITE_OUT"],
                        CompositeSplitMode.Literal)
                ],
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN_OUT" },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_OUT" },
                IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "HDR" }]
            },
            BinRules = new BinRuleSet { GoodBins = ["01"], NonRetestFailBins = ["99"] },
            MissingValueRules = new MissingValueRuleSet { Markers = ["", "N/A"], Policy = MissingValuePolicy.UseMissing }
        };

        var regFile = WritePlainFile("LOT9_FT2.reg",
            "META,Tester=V93000\n" +
            "HDR,BIN_SITE,,-1, VDD ,VDD\n" +
            "UNIT,NA,,,V,V\n" +
            "DATA1,01/S1,x,y,1.01,2.02\n" +
            "DATA2,01/S2,x,y,1.03,2.04\n");

        var source = MakeSource(regFile, "LOT9", "FT2", FtTestRole.Original, null, includeDigest: true);
        var columns = BuildStandardColumns("VDD", "VDD__2");
        var actualRows = new FakeRow[]
        {
            new(0, ["LOT9", "01", "S1", "Original", 1.01, 2.02]),
            new(1, ["LOT9", "01", "S2", "Original", 1.03, 2.04])
        };

        var reader = new FakeVerificationReader("REG_WS", columns, actualRows);
        var request = new FtImportVerificationRequest(
            "REG_WS",
            profile,
            ["VDD", "VDD__2"],
            ExternalHeaderMappingOptions.Disabled,
            [source]);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
        Assert.Equal(2, result.Metrics.ComparedRowCount);
        Assert.Equal(0, result.TotalMismatchCount);
    }

    [Fact]
    public void Verify_Zip_SingleEntry_WithCompleteDecompressedSha256Digest_Passes()
    {
        var profile = CreateStandardCsvProfile();
        const string content = "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.8\nU2,01,2,1.9\n";
        var zipPath = WriteZipFile("LOTZ_FT1.Reg.zip", "nested/LOTZ_FT1.Reg", content);
        var expectedDigest = ComputeDecompressedZipDigest("nested/LOTZ_FT1.Reg", Encoding.UTF8.GetBytes(content));

        var source = MakeSource(zipPath, "LOTZ", "FT1", FtTestRole.Original, null, includeDigest: false) with
        {
            ExpectedDigest = expectedDigest
        };

        var columns = BuildStandardColumns("VDD");
        var actualRows = new FakeRow[]
        {
            new(0, ["LOTZ", "01", "1", "Original", 1.8]),
            new(1, ["LOTZ", "01", "2", "Original", 1.9])
        };

        var reader = new FakeVerificationReader("ZIP_WS", columns, actualRows);
        var request = new FtImportVerificationRequest("ZIP_WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
        Assert.Equal(2, result.Metrics.ComparedRowCount);
    }

    [Theory]
    [InlineData(ExternalHeaderMappingMode.Replace, "Vcore_mV", "Ileak_nA")]
    [InlineData(ExternalHeaderMappingMode.Combine, "T01_Vcore_mV", "T02_Ileak_nA")]
    public void Verify_ExternalHeader_ReplaceAndCombine_ProtectedColumns_Passes(
        ExternalHeaderMappingMode mode,
        string expectedCol1,
        string expectedCol2)
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile($"ext_{mode}.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,T01,T02\n" +
            "U1,01,1,1.1,2.2\n");

        var spec = new ExternalHeaderMappingSpec(
            ExternalHeaderInputFormat.Csv,
            "map.csv",
            [
                new ExternalHeaderMappingEntry(0, "SOFT_BIN", "SHOULD_BE_IGNORED_PROTECTED"),
                new ExternalHeaderMappingEntry(1, "T01", "Vcore_mV"),
                new ExternalHeaderMappingEntry(2, "T02", "Ileak_nA")
            ],
            3);

        var options = new ExternalHeaderMappingOptions(mode, spec);
        var source = MakeSource(file, "LOTX", "FT1", FtTestRole.Original, null, includeDigest: true);
        var columns = BuildStandardColumns(expectedCol1, expectedCol2);
        var actualRows = new FakeRow[]
        {
            new(0, ["LOTX", "01", "1", "Original", 1.1, 2.2])
        };

        var reader = new FakeVerificationReader("EXT_WS", columns, actualRows);
        var request = new FtImportVerificationRequest("EXT_WS", profile, ["T01", "T02"], options, [source]);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
    }

    [Fact]
    public void Verify_UnnumberedRetestGroup_And_DuplicateRecordsPreserved_Passes()
    {
        var profile = CreateStandardCsvProfile();
        var orig = WritePlainFile("LOTU_FT1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,1.5\n" +
            "U1,01,1,1.5\n" + // exact duplicate row must be preserved
            "U2,07,1,1.6\n"); // RetestFail dropped because unnumbered retest exists

        var rt = WritePlainFile("LOTU_FT1_RT.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U2,07,1,1.65\n"); // unnumbered retest retains all bins

        var sources = new[]
        {
            MakeSource(orig, "LOTU", "FT1", FtTestRole.Original, null, includeDigest: true),
            MakeSource(rt, "LOTU", "FT1", FtTestRole.Retest, null, includeDigest: true)
        };

        var columns = BuildStandardColumns("VDD");
        var actualRows = new FakeRow[]
        {
            new(0, ["LOTU", "01", "1", "Original", 1.5]),
            new(1, ["LOTU", "01", "1", "Original", 1.5]),
            new(2, ["LOTU", "07", "1", "Retest", 1.65])
        };

        var reader = new FakeVerificationReader("UNNUM_WS", columns, actualRows);
        var request = new FtImportVerificationRequest("UNNUM_WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, sources);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
        Assert.Equal(3, result.Metrics.ComparedRowCount);
    }

    [Fact]
    public void Verify_NumericBoundaries_TinyLeakage_NegativeZero_ExtremeFinite_Passes()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("bounds.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,LEAK,ZERO,EXTREME\n" +
            "U1,01,1,1.23456789012345e-15,-0.0,1.7976931348623157e+308\n" +
            "U2,01,2,4.9406564584124654e-324,0.0,-1.7976931348623157e+308\n");

        var source = MakeSource(file, "LOTB", "FT1", FtTestRole.Original, null, includeDigest: true);
        var columns = BuildStandardColumns("LEAK", "ZERO", "EXTREME");
        var actualRows = new FakeRow[]
        {
            // -0.0 stored as +0.0 is equivalent per IEEE-754 storage semantics
            new(0, ["LOTB", "01", "1", "Original", 1.23456789012345e-15, 0.0, double.MaxValue]),
            new(1, ["LOTB", "01", "2", "Original", double.Epsilon, -0.0, double.MinValue])
        };

        var reader = new FakeVerificationReader("BOUNDS_WS", columns, actualRows);
        var request = new FtImportVerificationRequest("BOUNDS_WS", profile, ["LEAK", "ZERO", "EXTREME"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Passed, result.Status);
    }

    [Fact]
    public void Verify_MalformedNumericInput_ReportsSourceParsingFailed_NeverSilentZero()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("badnum.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,NOT_A_NUMBER\n");

        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: false);
        var columns = BuildStandardColumns("VDD");
        var actualRows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 0.0]) };

        var reader = new FakeVerificationReader("BAD_WS", columns, actualRows);
        var request = new FtImportVerificationRequest("BAD_WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(request, reader);

        Assert.Equal(FtImportVerificationStatus.Failed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SourceParsingFailed, result.FailureKind);
        Assert.False(result.IsComplete);
        Assert.NotEmpty(result.SourceParsingErrors);
    }

    // =========================================================================
    // Section 11: All 16 Mutation and Fault-Injection Controls
    // =========================================================================

    [Fact]
    public void Mutation01_MissingRecord_Detected()
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        var reader = new FakeVerificationReader("WS", cols, rows[..1]); // dropped row 1

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.True(result.IsComplete);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "MissingRow" && m.WorksheetRowIndex == 1);
    }

    [Fact]
    public void Mutation02_ExtraTrailingRecord_Detected()
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        var withExtra = rows.Append(new FakeRow(2, ["LOT1", "01", "1", "Original", 9.9, 8.8])).ToArray();
        var reader = new FakeVerificationReader("WS", cols, withExtra);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "ExtraRow" && m.WorksheetRowIndex == 2);
    }

    [Theory]
    [InlineData(-1, 1)]  // negative row index
    [InlineData(0, 0)]   // duplicate row index
    [InlineData(0, 2)]   // skipped/discontinuous row index
    public void Mutation03_RowIndexContinuityViolations_Detected(long idx0, long idx1)
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        var mutated = new FakeRow[]
        {
            new(idx0, rows[0].Values),
            new(idx1, rows[1].Values)
        };
        var reader = new FakeVerificationReader("WS", cols, mutated);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "RowIndexContinuity");
    }

    [Fact]
    public void Mutation04_IncorrectBinRetention_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var orig = WritePlainFile("m04_orig.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,1.1\n" +
            "U2,05,1,1.2\n"); // RetestFail must be excluded
        var r1 = WritePlainFile("m04_r1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U2,05,1,1.3\n");

        var sources = new[]
        {
            MakeSource(orig, "LOT1", "FT1", FtTestRole.Original, null, true),
            MakeSource(r1, "LOT1", "FT1", FtTestRole.Retest, 1, true)
        };
        var cols = BuildStandardColumns("VDD");
        // Mutated actual erroneously retains Original RetestFail row (U2, 05, 1.2)
        var mutatedRows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 1.1]),
            new(1, ["LOT1", "05", "1", "Original", 1.2]),
            new(2, ["LOT1", "05", "1", "Retest", 1.3])
        };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, sources);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.True(result.TotalMismatchCount > 0);
    }

    [Fact]
    public void Mutation05_IncorrectEarlierVsLatestRetestRetention_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var orig = WritePlainFile("m05_orig.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.0\n");
        var r1 = WritePlainFile("m05_r1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU2,05,1,2.0\nU3,99,1,2.1\n"); // R1 has R2 -> drop 05, keep 99
        var r2 = WritePlainFile("m05_r2.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU2,05,1,3.0\n"); // R2 is latest -> keep 05

        var sources = new[]
        {
            MakeSource(orig, "LOT1", "FT1", FtTestRole.Original, null, true),
            MakeSource(r1, "LOT1", "FT1", FtTestRole.Retest, 1, true),
            MakeSource(r2, "LOT1", "FT1", FtTestRole.Retest, 2, true)
        };
        var cols = BuildStandardColumns("VDD");
        // Mutated actual erroneously drops R2 RetestFail
        var mutatedRows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 1.0]),
            new(1, ["LOT1", "99", "1", "Retest", 2.1])
        };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, sources);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "MissingRow");
    }

    [Theory]
    [InlineData(0, "LOT_WRONG")] // Lot_ID
    [InlineData(1, "1")]         // Bin leading zero lost ("01" -> "1")
    [InlineData(2, "")]          // Site empty string instead of "1"
    [InlineData(3, "Retest")]    // Test_Role wrong
    public void Mutation06_IncorrectSystemMetadataColumn_Detected(int colIdx, object? badValue)
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        var mutatedValues = (object?[])rows[0].Values.Clone();
        mutatedValues[colIdx] = badValue;
        var mutated = new FakeRow[] { new(0, mutatedValues), rows[1] };

        var reader = new FakeVerificationReader("WS", cols, mutated);
        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "SystemColumnValue" && m.ColumnName == cols[colIdx].Name);
    }

    [Fact]
    public void Mutation07_TinyNumericDifferenceAndNonFiniteActual_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m07.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,LEAK,VDD\n" +
            "U1,01,1,1.0e-12,1.25\n" +
            "U2,01,2,2.0e-12,1.30\n");

        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, true);
        var cols = BuildStandardColumns("LEAK", "VDD");
        var mutatedRows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 1.000001e-12, 1.25]), // tiny difference
            new(1, ["LOT1", "01", "2", "Original", 2.0e-12, double.NaN]) // unexpected NaN
        };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["LEAK", "VDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "MeasurementValue" && m.ColumnName == "LEAK");
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "NonFiniteNumeric" && m.ColumnName == "VDD");
    }

    [Fact]
    public void Mutation08_ColumnMisalignment_Detected()
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        // Swap VDD (col 4) and IDD (col 5) values on row 0
        var swapped = (object?[])rows[0].Values.Clone();
        (swapped[4], swapped[5]) = (swapped[5], swapped[4]);
        var reader = new FakeVerificationReader("WS", cols, [new FakeRow(0, swapped), rows[1]]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Equal(2, result.TotalMismatchCount);
    }

    [Fact]
    public void Mutation09_DuplicateColumnMisalignment_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m09_dup.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,VDD\n" +
            "U1,01,1,1.11,2.22\n");

        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, true);
        var cols = BuildStandardColumns("VDD", "VDD__2");
        // Swapped VDD and VDD__2
        var mutatedRows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 2.22, 1.11]) };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD", "VDD__2"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.ColumnName == "VDD");
        Assert.Contains(result.RepresentativeMismatches, m => m.ColumnName == "VDD__2");
    }

    [Fact]
    public void Mutation10_IncorrectMissingColumnZeroFill_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var f1 = WritePlainFile("m10_l1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\nU1,01,1,1.1,2.2\n");
        var f2 = WritePlainFile("m10_l2.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU2,01,1,1.2\n"); // IDD absent -> must be 0.0

        var sources = new[]
        {
            MakeSource(f1, "LOT1", "FT1", FtTestRole.Original, null, true),
            MakeSource(f2, "LOT2", "FT1", FtTestRole.Original, null, true)
        };
        var cols = BuildStandardColumns("VDD", "IDD");
        var mutatedRows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 1.1, 2.2]),
            new(1, ["LOT2", "01", "1", "Original", 1.2, null]) // NULL instead of 0.0 zero fill!
        };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD", "IDD"], ExternalHeaderMappingOptions.Disabled, sources);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "MissingColumnZeroFill" && m.ColumnName == "IDD");
    }

    [Fact]
    public void Mutation11_NullVersusZeroConfusion_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m11.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,1,N/A,0.0\n");

        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, true);
        var cols = BuildStandardColumns("VDD", "IDD");
        // Confused: VDD (missing -> NULL) stored as 0.0; IDD (0.0) stored as NULL
        var mutatedRows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 0.0, null])
        };

        var reader = new FakeVerificationReader("WS", cols, mutatedRows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD", "IDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Equal(2, result.TotalMismatchCount);
        Assert.All(result.RepresentativeMismatches, m => Assert.Equal("NullVsZero", m.Category));
    }

    [Fact]
    public void Mutation12_IncorrectExternalHeaderMapping_Detected()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m12.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,T01\nU1,01,1,1.5\n");
        var spec = new ExternalHeaderMappingSpec(
            ExternalHeaderInputFormat.Csv,
            "map.csv",
            [new ExternalHeaderMappingEntry(0, "T01", "Vcore")],
            1);
        var options = new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, spec);
        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, true);

        // Persisted worksheet erroneously kept "T01" instead of mapped "Vcore"
        var cols = BuildStandardColumns("T01");
        var rows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 1.5]) };

        var reader = new FakeVerificationReader("WS", cols, rows);
        var req = new FtImportVerificationRequest("WS", profile, ["T01"], options, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "ColumnSchema" && m.ExpectedValue == "Vcore" && m.ActualValue == "T01");
    }

    [Fact]
    public void Mutation13_IncorrectMetadataAndPhysicalColumnCorrespondence_Detected()
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        // Replace one physical column ID with a random orphan GUID
        var badPhysicalIds = cols.Select(c => c.Id).ToArray();
        badPhysicalIds[^1] = Guid.NewGuid();

        var reader = new FakeVerificationReader("WS", cols, rows, physicalColumnIdsOverride: badPhysicalIds);
        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SchemaMismatch, result.FailureKind);
        Assert.False(result.IsComplete);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "PhysicalColumnCorrespondence");
    }

    [Fact]
    public void Mutation14_IncompleteActualDataStream_DetectedEvenWhenMetadataRowCountMatches()
    {
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        // Metadata claims RowCount == 2, but physical cursor only yields 1 row and PhysicalRowCount == 1
        var reader = new FakeVerificationReader("WS", cols, rows[..1], metadataRowCountOverride: 2, physicalRowCountOverride: 1);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Mismatch, result.Status);
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "MissingRow");
        Assert.Contains(result.RepresentativeMismatches, m => m.Category == "RowCount");
    }

    [Fact]
    public void Mutation15_SameLengthSameTimestampSourceModification_DetectedBySha256Digest()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m15.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,1.25\n");

        // Capture stamp & SHA-256 digest before in-place modification
        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: true);
        var originalMtime = File.GetLastWriteTimeUtc(file);

        // Mutate in-place with EXACT same byte length and restore EXACT same LastWriteTimeUtc
        File.WriteAllText(file,
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,1.26\n",
            new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(file, originalMtime);

        // Actual worksheet matches the modified content so ONLY SHA-256 digest can catch the silent mutation!
        var cols = BuildStandardColumns("VDD");
        var rows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 1.26]) };

        var reader = new FakeVerificationReader("WS", cols, rows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Failed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, result.FailureKind);
        Assert.False(result.IsComplete);
        Assert.NotEmpty(result.SourceIntegrityErrors);
    }

    [Fact]
    public void Mutation15b_IncompleteExpectedDigest_RejectedAsIntegrityFailure()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("m15b.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: true);
        var incompleteSource = source with { ExpectedDigest = source.ExpectedDigest! with { IsComplete = false } };

        var cols = BuildStandardColumns("VDD");
        var rows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 1.25]) };

        var reader = new FakeVerificationReader("WS", cols, rows);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [incompleteSource]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Failed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, result.FailureKind);
    }

    [Fact]
    public void Mutation16_Cancellation_ExecutionFailure_And_BoundedMismatchDetails()
    {
        // 16a. Cancellation mid-stream disposes cursor and returns Cancelled
        var (req, cols, rows) = CreateBaseTwoRowScenario();
        using var cts = new CancellationTokenSource();
        var cancelReader = new FakeVerificationReader("WS", cols, rows, onMoveNext: rowIdx =>
        {
            if (rowIdx == 0)
            {
                cts.Cancel();
            }
        });

        var cancelResult = _service.Verify(req, cancelReader, cancellationToken: cts.Token);
        Assert.Equal(FtImportVerificationStatus.Cancelled, cancelResult.Status);
        Assert.Equal(FtImportVerificationFailureKind.Cancelled, cancelResult.FailureKind);
        Assert.False(cancelResult.IsComplete);
        Assert.True(cancelReader.LastCursorDisposed);

        // 16b. Reader execution failure returns Failed / ExecutionFailed
        var failReader = new FakeVerificationReader("WS", cols, rows, onMoveNext: _ => throw new IOException("Simulated disk fault"));
        var failResult = Verify(req, failReader);
        Assert.Equal(FtImportVerificationStatus.Failed, failResult.Status);
        Assert.Equal(FtImportVerificationFailureKind.ExecutionFailed, failResult.FailureKind);
        Assert.False(failResult.IsComplete);
        Assert.True(failReader.LastCursorDisposed);

        // 16c. Bounded mismatch details cap (50 mismatches -> TotalMismatchCount == 50, RepresentativeMismatches.Count == 20)
        var profile = CreateStandardCsvProfile();
        var sb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n");
        var badRows = new FakeRow[50];
        for (var i = 0; i < 50; i++)
        {
            sb.Append($"U{i},01,1,{i + 1}.0\n");
            badRows[i] = new FakeRow(i, ["LOT1", "01", "1", "Original", (double)(i + 100)]);
        }

        var manyFile = WritePlainFile("m16_many.csv", sb.ToString());
        var manySrc = MakeSource(manyFile, "LOT1", "FT1", FtTestRole.Original, null, true);
        var manyCols = BuildStandardColumns("VDD");
        var manyReader = new FakeVerificationReader("WS", manyCols, badRows);
        var manyReq = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [manySrc], MaxMismatchDetails: 20);

        var manyResult = Verify(manyReq, manyReader);
        Assert.Equal(FtImportVerificationStatus.Mismatch, manyResult.Status);
        Assert.True(manyResult.IsComplete);
        Assert.Equal(50, manyResult.TotalMismatchCount);
        Assert.Equal(20, manyResult.RepresentativeMismatches.Count);
    }

    // =========================================================================
    // Pre-Closure Review Regressions (R01–R03)
    // =========================================================================

    [Fact]
    public void Review01_HeaderChangedBetweenHeaderScanAndFullRead_SameLengthSameMtime_DetectedAsIntegrityFailure()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile("r01_drift.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,AAA,BBB\n" +
            "U1,01,1,1.1,2.2\n");
        var originalMtime = File.GetLastWriteTimeUtc(file);

        // No ExpectedDigest supplied; only header-consistency check can catch same-length/same-mtime header swap between Phase 3 and Phase 6.
        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: false);
        var cols = BuildStandardColumns("AAA");
        var rows = new FakeRow[] { new(0, ["LOT1", "01", "1", "Original", 1.1]) };

        var reader = new FakeVerificationReader("WS", cols, rows, onOpenCursor: () =>
        {
            // Swap header columns AAA/BBB (exact same byte length and restored mtime) between header scan and full read.
            File.WriteAllText(file,
                "UNIT_ID,SOFT_BIN,SITE_NUM,BBB,AAA\n" +
                "U1,01,1,2.2,1.1\n",
                new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(file, originalMtime);
        });

        var req = new FtImportVerificationRequest("WS", profile, ["AAA"], ExternalHeaderMappingOptions.Disabled, [source]);
        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Failed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, result.FailureKind);
        Assert.False(result.IsComplete);
        Assert.NotEmpty(result.SourceIntegrityErrors);
    }

    [Fact]
    public void Review02_CompositeTargetingReservedHeader_RejectedConsistentWithProduction()
    {
        var profile = CreateStandardCsvProfile();
        profile = profile with
        {
            StructureRules = profile.StructureRules with
            {
                CompositeFields =
                [
                    new CompositeFieldRule(
                        new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 3 },
                        "/",
                        ["C1", "C2"],
                        CompositeSplitMode.Literal)
                ]
            }
        };

        var file = WritePlainFile("r02_comp_reserved.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,-1,VDD\n" +
            "U1,01,1,a/b,1.2\n");
        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: false);
        var reader = new FakeVerificationReader("WS", BuildStandardColumns("VDD"), [new FakeRow(0, ["LOT1", "01", "1", "Original", 1.2])]);
        var req = new FtImportVerificationRequest("WS", profile, ["VDD"], ExternalHeaderMappingOptions.Disabled, [source]);

        var result = Verify(req, reader);

        Assert.Equal(FtImportVerificationStatus.Failed, result.Status);
        Assert.Equal(FtImportVerificationFailureKind.SourceParsingFailed, result.FailureKind);
    }

    [Fact]
    public async Task Review03_StreamingSha256Stream_ZeroLengthShortAndAsyncReads_CompletenessAndRepeatedDigest()
    {
        var payload = Encoding.UTF8.GetBytes("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\nU2,01,2,1.35\n");
        var expectedHex = Convert.ToHexStringLower(SHA256.HashData(payload));

        // 1. Zero-length reads (array, Span, async array, async Memory) must NOT set ReachedEof.
        using (var s = new StreamingSha256Stream(new ShortReadStream(payload, maxChunk: 5)))
        {
            var buf = new byte[16];
            Assert.Equal(0, s.Read(buf, 0, 0));
            Assert.False(s.ReachedEof);
            Assert.Equal(0, s.Read(Span<byte>.Empty));
            Assert.False(s.ReachedEof);
            Assert.Equal(0, await s.ReadAsync(buf, 0, 0, Token));
            Assert.False(s.ReachedEof);
            Assert.Equal(0, await s.ReadAsync(Memory<byte>.Empty, Token));
            Assert.False(s.ReachedEof);

            // Mix array Read, Span Read, and async Memory Read across short chunks until EOF.
            Assert.Equal(5, s.Read(buf, 0, 16));
            Assert.Equal(5, s.Read(buf.AsSpan(0, 16)));
            while (await s.ReadAsync(buf.AsMemory(), Token) > 0)
            {
            }

            Assert.True(s.ReachedEof);
            var d1 = s.CompleteDigest(FtSourceDigestScope.PlainTextRawBytes, null);
            var d2 = s.CompleteDigest(FtSourceDigestScope.PlainTextRawBytes, null);
            Assert.True(d1.IsComplete);
            Assert.Equal(expectedHex, d1.Sha256Hex);
            Assert.Equal(payload.Length, d1.ByteCount);
            Assert.Equal(d1, d2);

            // Reading after CompleteDigest must throw InvalidOperationException.
            Assert.Throws<InvalidOperationException>(() => s.Read(buf, 0, 1));
        }

        // 2. Partial read before EOF produces IsComplete == false; CompleteDigest after Dispose throws ObjectDisposedException.
        var partial = new StreamingSha256Stream(new MemoryStream(payload));
        var oneByte = new byte[1];
        Assert.Equal(1, partial.Read(oneByte, 0, 1));
        var partialDigest = partial.CompleteDigest(FtSourceDigestScope.PlainTextRawBytes, null);
        Assert.False(partialDigest.IsComplete);
        Assert.Equal(1, partialDigest.ByteCount);
        partial.Dispose();
        Assert.Throws<ObjectDisposedException>(() => partial.CompleteDigest(FtSourceDigestScope.PlainTextRawBytes, null));
    }

    [Fact]
    public async Task C_R05_StreamingImport_MissingOrSwappedDigest_FailsClosedAndPreservesDiagnostics()
    {
        var profile = CreateStandardCsvProfile();
        profile = profile with
        {
            FilenameRules = CreateDummyFilenameRules(FilenameRuleMode.Structured) with
            {
                AcceptedExtensions = [".csv"],
                SegmentDelimiters = ['_', '.'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 1, Marker = "R" }
                },
                FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 }
            }
        };

        var dir = Path.Combine(_tempRoot, "digest_swap");
        Directory.CreateDirectory(dir);
        var f1 = Path.Combine(dir, "LOT1_FT1_1.csv");
        var f2 = Path.Combine(dir, "LOT1_FT1_2.csv");
        File.WriteAllText(f1, "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.11\n", new UTF8Encoding(false));
        File.WriteAllText(f2, "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU2,01,2,2.22\n", new UTF8Encoding(false));

        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, dir, Token);
        var plan = new FtImportSelectionModel(discovery).BuildImportPlan().Plan!;
        var schemaPrep = new FtSchemaPreparationService();
        var union = schemaPrep.ScanUnionSchema(plan, Token).UnionSchema!;
        var prepared = schemaPrep.PrepareImportPlan(union, ["VDD"], Token).Plan!;

        // 1. Missing digest via DigestCaptureHook
        var importerMissing = new FtStreamingImportService { DigestCaptureHook = (_, _) => null };
        var creatorStub = new NoCommitStubCreator();
        var resMissing = await importerMissing.ImportAsync(creatorStub, Guid.NewGuid(), "WS_MISSING", prepared, cancellationToken: Token, verifyImportedData: true);
        Assert.False(resMissing.IsSuccess);
        Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, resMissing.VerificationResult!.FailureKind);
        Assert.Contains(resMissing.Errors, e => e.Code == FtImportDiagnosticCode.VerificationSourceIntegrityFailed);

        // 2. Swapped digest between file 0 and file 1 (incorrectly associated digest)
        var d0 = MakeSource(f1, "LOT1", "FT1", FtTestRole.Original, null, true).ExpectedDigest!;
        var d1 = MakeSource(f2, "LOT1", "FT1", FtTestRole.Original, null, true).ExpectedDigest!;
        var importerSwapped = new FtStreamingImportService
        {
            DigestCaptureHook = (idx, _) => idx == 0 ? d1 : d0
        };
        var resSwapped = await importerSwapped.ImportAsync(creatorStub, Guid.NewGuid(), "WS_SWAP", prepared, cancellationToken: Token, verifyImportedData: true);
        Assert.False(resSwapped.IsSuccess);
        Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, resSwapped.VerificationResult!.FailureKind);
        Assert.NotEmpty(resSwapped.VerificationResult.SourceIntegrityErrors);
    }

    // =========================================================================
    // Test Helpers
    // =========================================================================

    private (FtImportVerificationRequest Request, WorksheetColumn[] Columns, FakeRow[] Rows) CreateBaseTwoRowScenario()
    {
        var profile = CreateStandardCsvProfile();
        var file = WritePlainFile($"base_{Guid.NewGuid():N}.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,1,1.25,0.50\n" +
            "U2,01,2,1.35,0.60\n");

        var source = MakeSource(file, "LOT1", "FT1", FtTestRole.Original, null, includeDigest: true);
        var cols = BuildStandardColumns("VDD", "IDD");
        var rows = new FakeRow[]
        {
            new(0, ["LOT1", "01", "1", "Original", 1.25, 0.50]),
            new(1, ["LOT1", "01", "2", "Original", 1.35, 0.60])
        };

        var req = new FtImportVerificationRequest("WS", profile, ["VDD", "IDD"], ExternalHeaderMappingOptions.Disabled, [source]);
        return (req, cols, rows);
    }

    private string WritePlainFile(string name, string content)
    {
        var path = Path.Combine(_tempRoot, name);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private string WriteZipFile(string zipName, string entryName, string content)
    {
        var path = Path.Combine(_tempRoot, zipName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(entryName);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
        return path;
    }

    private static FtImportVerificationSourceInput MakeSource(
        string path,
        string lotId,
        string stage,
        FtTestRole role,
        int? round,
        bool includeDigest)
    {
        var info = new FileInfo(path);
        FtSourceDigest? digest = null;
        if (includeDigest)
        {
            var rawBytes = File.ReadAllBytes(path);
            var hex = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            digest = new FtSourceDigest(FtSourceDigestScope.PlainTextRawBytes, null, hex, rawBytes.Length, IsComplete: true);
        }

        return new FtImportVerificationSourceInput(
            SourcePath: path,
            FileName: info.Name,
            LotId: lotId,
            TestStage: stage,
            TestRole: role,
            RetestRound: round,
            ExpectedFileStamp: new FtSourceFileStamp(info.Length, info.LastWriteTimeUtc),
            ExpectedDigest: digest);
    }

    private static FtSourceDigest ComputeDecompressedZipDigest(string entryName, byte[] decompressedBytes)
    {
        var hex = Convert.ToHexStringLower(SHA256.HashData(decompressedBytes));
        return new FtSourceDigest(FtSourceDigestScope.ZipEntryDecompressedBytes, entryName, hex, decompressedBytes.Length, IsComplete: true);
    }

    private static ImportProfile CreateStandardCsvProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "StandardCsv",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = CreateDummyFilenameRules(FilenameRuleMode.Structured),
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

    private static FilenameRuleSet CreateDummyFilenameRules(FilenameRuleMode mode) => new()
    {
        AcceptedExtensions = [".csv", ".reg", ".Reg.zip"],
        Mode = mode,
        SegmentDelimiters = ['_', '.'],
        LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
        TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
        Retest = new FilenameRetestRule
        {
            RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
            RetestMarker = "R",
            RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 1, Marker = "R" }
        }
    };

    private static WorksheetColumn[] BuildStandardColumns(params string[] measurementNames)
    {
        var wsId = Guid.NewGuid();
        var cols = new List<WorksheetColumn>(4 + measurementNames.Length)
        {
            new() { Id = Guid.NewGuid(), WorksheetId = wsId, Index = 0, Name = "Lot_ID", DataType = WorksheetDataType.String, SemanticType = ColumnSemanticType.Lot },
            new() { Id = Guid.NewGuid(), WorksheetId = wsId, Index = 1, Name = "Bin", DataType = WorksheetDataType.String, SemanticType = ColumnSemanticType.Bin },
            new() { Id = Guid.NewGuid(), WorksheetId = wsId, Index = 2, Name = "Site", DataType = WorksheetDataType.String, SemanticType = ColumnSemanticType.Site },
            new() { Id = Guid.NewGuid(), WorksheetId = wsId, Index = 3, Name = "Test_Role", DataType = WorksheetDataType.String, SemanticType = null }
        };

        for (var i = 0; i < measurementNames.Length; i++)
        {
            cols.Add(new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = wsId,
                Index = 4 + i,
                Name = measurementNames[i],
                DataType = WorksheetDataType.Numeric,
                SemanticType = ColumnSemanticType.TestParameter
            });
        }

        return cols.ToArray();
    }

    private sealed record FakeRow(long RowIndex, object?[] Values);

    private sealed class FakeVerificationReader(
        string worksheetName,
        WorksheetColumn[] columns,
        FakeRow[] rows,
        long? metadataRowCountOverride = null,
        long? physicalRowCountOverride = null,
        Guid[]? physicalColumnIdsOverride = null,
        Action<int>? onMoveNext = null,
        Action? onOpenCursor = null) : IWorksheetVerificationReader
    {
        public int GetSnapshotCalls { get; private set; }
        public int OpenCursorCalls { get; private set; }
        public bool LastCursorDisposed { get; private set; }

        public WorksheetVerificationSnapshot GetSnapshot(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetSnapshotCalls++;
            var ws = new Worksheet
            {
                Id = columns.Length > 0 ? columns[0].WorksheetId : Guid.NewGuid(),
                ProjectId = Guid.NewGuid(),
                Name = worksheetName,
                RowCount = metadataRowCountOverride ?? rows.Length,
                ColumnCount = columns.Length,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            var physIds = physicalColumnIdsOverride ?? columns.Select(c => c.Id).ToArray();
            return new WorksheetVerificationSnapshot(ws, columns, physicalRowCountOverride ?? rows.Length, physIds);
        }

        public IWorksheetVerificationRowCursor OpenRowCursor(IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCursorCalls++;
            onOpenCursor?.Invoke();
            LastCursorDisposed = false;
            return new FakeCursor(columns.Length, rows, onMoveNext, () => LastCursorDisposed = true);
        }

        private sealed class FakeCursor(int columnCount, FakeRow[] rows, Action<int>? onMoveNext, Action onDispose)
            : IWorksheetVerificationRowCursor
        {
            private int _index = -1;

            public int ColumnCount => columnCount;

            public long CurrentRowIndex => rows[_index].RowIndex;

            public bool MoveNext()
            {
                var next = _index + 1;
                if (next >= rows.Length)
                {
                    return false;
                }

                onMoveNext?.Invoke(next);
                _index = next;
                return true;
            }

            public bool IsNull(int columnIndex) => rows[_index].Values[columnIndex] is null;

            public string GetString(int columnIndex) => (string)rows[_index].Values[columnIndex]!;

            public double GetDouble(int columnIndex) => (double)rows[_index].Values[columnIndex]!;

            public void Dispose() => onDispose();
        }
    }

    private sealed class ShortReadStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0 || _pos >= data.Length)
            {
                return 0;
            }

            var n = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            Buffer.BlockCopy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NoCommitStubCreator : IAtomicWorksheetCreator
    {
        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            Action<IWorksheetVerificationReader, CancellationToken>? verifyBeforeCommit,
            CancellationToken cancellationToken = default)
        {
            var rows = new List<FakeRow>();
            var writer = new CapturingWriter(rows);
            writeRows(writer);

            var wsId = Guid.NewGuid();
            var cols = request.Columns.Select((c, i) => new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = wsId,
                Index = i,
                Name = c.Name,
                DataType = c.DataType,
                SemanticType = c.SemanticType,
                Unit = c.Unit
            }).ToArray();

            var reader = new FakeVerificationReader(request.WorksheetName, cols, rows.ToArray());
            verifyBeforeCommit?.Invoke(reader, cancellationToken);
            throw new InvalidOperationException("Unexpected commit reached in NoCommitStubCreator.");
        }

        private sealed class CapturingWriter(List<FakeRow> rows) : IRawDataRowWriter
        {
            private readonly List<object?> _current = [];
            public void BeginRow() => _current.Clear();
            public void WriteNull() => _current.Add(null);
            public void WriteDouble(double value) => _current.Add(value);
            public void WriteString(ReadOnlySpan<char> value) => _current.Add(value.ToString());
            public void EndRow() => rows.Add(new FakeRow(rows.Count, _current.ToArray()));
        }
    }
}
