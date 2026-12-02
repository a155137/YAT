using System.Diagnostics;
using System.Text;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class ExternalHeaderMappingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ExternalHeaderTableParser _parser = new();
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaService = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ExternalHeaderMappingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "yat-ext-hdr-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static ImportProfile CreateProfile(
        IReadOnlyList<CompositeFieldRule>? compositeFields = null,
        ColumnSelector? binColumn = null,
        ColumnSelector? siteColumn = null,
        IReadOnlyList<ColumnSelector>? ignoredColumns = null)
    {
        var baseProfile = FilenameRuleMatcherTests.CreateStructuredRepresentativeProfile();
        return baseProfile with
        {
            FilenameRules = baseProfile.FilenameRules with
            {
                AcceptedExtensions = [".csv"]
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                CompositeFields = compositeFields ?? [],
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = binColumn ?? new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
                SiteColumn = siteColumn ?? new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
                IgnoredColumns = ignoredColumns ?? [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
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
    }

    private static string RepresentativeName(string lot, string stageSeg, int part = 1) =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stageSeg}_{part}_20261122171516_20261123110911.csv";

    private string WriteDatalog(string subDir, string fileName, params string[] lines)
    {
        var dir = Path.Combine(_tempDir, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllLines(path, lines, Encoding.UTF8);
        return path;
    }

    private (FtUnionSchema UnionSchema, FtTestItemSelectionModel Selection) ScanFiles(
        ImportProfile profile,
        params (string FileName, string[] Lines)[] files)
    {
        var paths = new List<string>(files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            paths.Add(WriteDatalog($"s{i}", files[i].FileName, files[i].Lines));
        }

        var discovery = _discovery.DiscoverFiles(profile, paths, Token);
        var selection = new FtImportSelectionModel(discovery);
        var plan = selection.BuildImportPlan();
        Assert.True(plan.IsValid, string.Join("; ", plan.Errors.Select(e => e.Message)));

        var scan = _schemaService.ScanUnionSchema(plan.Plan!, Token);
        Assert.True(scan.IsSuccess, string.Join("; ", scan.Errors.Select(e => e.Message)));

        var itemSelection = new FtTestItemSelectionModel(scan.UnionSchema!, selectAllByDefault: true);
        return (scan.UnionSchema!, itemSelection);
    }

    // --- Parser Tests ---

    [Fact]
    public void ParseCsv_SupportsQuotedFieldsEmbeddedCommasEscapedQuotesAndEmptyFields()
    {
        var csv =
            "\"Dark, Current\",\"Volt \"\"A\"\"\", ,New_Trimmed , \r\n" +
            "PARM001,PARM002,,PARM003,\r\n";

        var result = _parser.ParseCsv(csv, "mapping.csv");

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Spec);
        Assert.Equal(5, result.Spec!.TotalFieldCount);
        Assert.Equal(3, result.Spec.Entries.Count);

        Assert.Equal(new ExternalHeaderMappingEntry(0, "PARM001", "Dark, Current"), result.Spec.Entries[0]);
        Assert.Equal(new ExternalHeaderMappingEntry(1, "PARM002", "Volt \"A\""), result.Spec.Entries[1]);
        // Index 2 (both empty) and index 4 (trailing both empty) are ignored; index 3 preserves New_Trimmed trimmed.
        Assert.Equal(new ExternalHeaderMappingEntry(3, "PARM003", "New_Trimmed"), result.Spec.Entries[2]);
    }

    [Theory]
    [InlineData("\"unterminated,b\r\nPARM001,PARM002\r\n")]
    [InlineData("a\"b,c\r\nPARM001,PARM002\r\n")]
    [InlineData("\"a\"b,c\r\nPARM001,PARM002\r\n")]
    public void ParseCsv_RejectsMalformedQuotes(string malformedCsv)
    {
        var result = _parser.ParseCsv(malformedCsv);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Spec);
        Assert.Contains(result.Diagnostics, d => d.IsError);
    }

    [Fact]
    public void ParseCsv_HandlesUtf8BomAndCrLfOrLfOrCrLineEndings()
    {
        var bomBytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("  Dark Current  ,  \rPARM001,PARM002\r"))
            .ToArray();

        using var ms = new MemoryStream(bomBytes);
        var streamResult = _parser.ParseCsv(ms, "bom.csv");
        Assert.True(streamResult.IsSuccess);
        Assert.Equal("Dark Current", streamResult.Spec!.Entries[0].NewHeader);
        Assert.Equal(string.Empty, streamResult.Spec.Entries[1].NewHeader);

        var lfString = "\uFEFFNew1,New2\nPARM1,PARM2\n";
        var strResult = _parser.ParseCsv(lfString);
        Assert.True(strResult.IsSuccess);
        Assert.Equal(2, strResult.Spec!.Entries.Count);
    }

    [Fact]
    public void ParseTsv_SupportsExcelClipboardTextWithEmptyAndQuotedFields()
    {
        var tsv = "Dark Current\t\"Spec \"\"Max\"\"\"\t\t\r\nPARM001\tPARM002\tPARM003\t\r\n";
        var result = _parser.ParseTsv(tsv, "clipboard");

        Assert.True(result.IsSuccess);
        Assert.Equal(4, result.Spec!.TotalFieldCount);
        Assert.Equal(3, result.Spec.Entries.Count);
        Assert.Equal("Dark Current", result.Spec.Entries[0].NewHeader);
        Assert.Equal("Spec \"Max\"", result.Spec.Entries[1].NewHeader);
        Assert.Equal(string.Empty, result.Spec.Entries[2].NewHeader);
    }

    [Theory]
    [InlineData("New1,New2\n")] // Only 1 row
    [InlineData("New1,New2\nOrig1,Orig2\nExtra1,Extra2\n")] // 3 rows
    [InlineData("New1,New2\nOrig1,Orig2\n\n")] // Extra trailing empty row
    [InlineData("New1,New2,New3\nOrig1,Orig2\n")] // Unequal field counts
    [InlineData("New1\n\n")] // Empty original with non-empty new
    [InlineData("New1,New2\nPARM001,PARM001\n")] // Duplicate original (Ordinal)
    [InlineData("New\t1,New2\nPARM1,PARM2\n")] // Control char in New Header
    public void ParseCsv_RejectsInvalidRowOrFieldContracts(string csv)
    {
        var result = _parser.ParseCsv(csv);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.IsError);
    }

    [Fact]
    public void ParseCsv_RejectsOversizedInputWithoutFullAllocation()
    {
        var smallCapParser = new ExternalHeaderTableParser(maxInputChars: 64);
        var oversized = new string('A', 65);

        var strResult = smallCapParser.ParseCsv(oversized);
        Assert.False(strResult.IsSuccess);
        Assert.Contains(strResult.Diagnostics, d => d.Code == "InputTooLarge");

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(oversized));
        var streamResult = smallCapParser.ParseCsv(ms);
        Assert.False(streamResult.IsSuccess);
        Assert.Contains(streamResult.Diagnostics, d => d.Code == "InputTooLarge");
    }

    [Theory]
    [InlineData(ExternalHeaderMappingMode.Replace)]
    [InlineData(ExternalHeaderMappingMode.Combine)]
    public void EnabledMode_WithoutSpec_DoesNotSilentlyFallBackToDisabled(ExternalHeaderMappingMode mode)
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001", "U1,1,1,1.5"]));

        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(mode, Spec: null),
            Token);

        Assert.False(result.IsValid);
        Assert.Null(result.Plan);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.ExternalHeaderMappingInvalid);
    }

    // --- Cases A through K + Extended Validation ---

    [Fact]
    public void CaseA_ReplaceMode_RenamesOutputColumnWithoutChangingSelectedIdentity()
    {
        var profile = CreateProfile();
        var (union, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002", "U1,1,1,1.5,2.5"]));

        var parse = _parser.ParseCsv("Dark Current\nPARM001\n");
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.True(result.IsValid);
        Assert.Equal(["PARM001", "PARM002"], result.Plan!.SelectedMeasurementHeaders);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "Dark Current", "PARM002"],
            result.Plan.OutputColumns.Select(c => c.Name).ToArray());
        Assert.Equal(ExternalHeaderPreviewStatus.Mapped, result.HeaderMappings![0].Status);
        Assert.Equal(ExternalHeaderPreviewStatus.Unmapped, result.HeaderMappings![1].Status);
    }

    [Fact]
    public void CaseB_CombineMode_FormatsOriginalUnderscoreNew()
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001", "U1,1,1,1.5"]));

        var parse = _parser.ParseCsv("Dark Current\nPARM001\n");
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Combine, parse.Spec),
            Token);

        Assert.True(result.IsValid);
        Assert.Equal("PARM001_Dark Current", result.Plan!.OutputColumns[4].Name);
        Assert.Equal("PARM001", result.Plan.SelectedMeasurementHeaders[0]);
    }

    [Fact]
    public void CaseC_And_Identical_PreserveOriginalWithoutDuplication()
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002", "U1,1,1,1.5,2.5"]));

        var parse = _parser.ParseCsv("PARM001,   \nPARM001,PARM002\n");
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Combine, parse.Spec),
            Token);

        Assert.True(result.IsValid);
        Assert.Equal(["PARM001", "PARM002"], result.Plan!.OutputColumns.Skip(4).Select(c => c.Name).ToArray());
        Assert.Equal(ExternalHeaderPreviewStatus.PreservedIdentical, result.HeaderMappings![0].Status);
        Assert.Equal(ExternalHeaderPreviewStatus.PreservedEmptyNewHeader, result.HeaderMappings![1].Status);
    }

    [Fact]
    public void CaseE_DistinguishesExtraMappingWarningFromValidUnselectedMapping()
    {
        var profile = CreateProfile();
        var (union, _) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002", "U1,1,1,1.5,2.5"]));

        // Select only PARM001; PARM002 is valid in union (no warning), PARM999 is extra (warning).
        var parse = _parser.ParseCsv("DC,UnselectedNew,ExtraNew\nPARM001,PARM002,PARM999\n");
        var result = _schemaService.PrepareImportPlan(
            union,
            ["PARM001"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.True(result.IsValid);
        var unusedWarnings = result.Warnings.Where(w => w.Code == FtImportDiagnosticCode.ExternalHeaderUnused).ToArray();
        Assert.Single(unusedWarnings);
        Assert.Contains("PARM999", unusedWarnings[0].Message);
    }

    [Fact]
    public void CaseF_DuplicateOriginalInManualSpec_IsRejected()
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001", "U1,1,1,1.5"]));

        var manualSpec = new ExternalHeaderMappingSpec(
            ExternalHeaderInputFormat.Csv,
            "manual",
            [
                new ExternalHeaderMappingEntry(0, "PARM001", "NewA"),
                new ExternalHeaderMappingEntry(1, "PARM001", "NewB")
            ],
            2);

        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, manualSpec),
            Token);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.ExternalHeaderMappingInvalid);
    }

    [Theory]
    [InlineData(ExternalHeaderMappingMode.Replace, "Dark Current,dark current\nPARM001,PARM002\n")]
    [InlineData(ExternalHeaderMappingMode.Replace, "PARM002\nPARM001\n")]
    [InlineData(ExternalHeaderMappingMode.Combine, "A_B,B\nPARM_A,PARM_A_A\n")] // Combine: PARM_A_A_B vs PARM_A_A_B? Let's test exact Combine collision below
    public void CaseG_DuplicateFinalColumnName_IsRejectedWithConflictPreview(
        ExternalHeaderMappingMode mode,
        string csv)
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,PARM_A,PARM_A_A", "U1,1,1,1,2,3,4"]));

        if (mode == ExternalHeaderMappingMode.Combine)
        {
            // PARM_A + "A_B" -> "PARM_A_A_B"; PARM_A_A + "B" -> "PARM_A_A_B"
            csv = "A_B,B\nPARM_A,PARM_A_A\n";
        }

        var parse = _parser.ParseCsv(csv);
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(mode, parse.Spec),
            Token);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.DuplicateFinalColumnName);
        Assert.NotNull(result.HeaderMappings);
        Assert.True(result.HeaderMappings!.Count(r => r.Status == ExternalHeaderPreviewStatus.Conflict) >= 2);
    }

    [Theory]
    [InlineData("Lot_ID")]
    [InlineData("lot_id")]
    [InlineData("Bin")]
    [InlineData("Site")]
    [InlineData("Test_Role")]
    [InlineData("NO.")]
    [InlineData("BIN")]
    [InlineData("SITE")]
    [InlineData("MARK")]
    [InlineData("mark")]
    [InlineData("SOFT_BIN")]
    [InlineData("SITE_NUM")]
    [InlineData("UNIT_ID")]
    public void CaseH_ReservedAndStructuralColumnProtection_RejectsTargetNamesCaseInsensitively(string forbiddenNewName)
    {
        var profile = CreateProfile();
        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001", "U1,1,1,1.5"]));

        var parse = _parser.ParseCsv($"{forbiddenNewName}\nPARM001\n");
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.ReservedColumnNameConflict);
    }

    [Fact]
    public void CaseH_IndexBasedStructuralColumns_AreAlsoProtected()
    {
        var profile = CreateProfile(
            binColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 1 },
            siteColumn: new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 2 },
            ignoredColumns: [new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 0 }]);

        var (_, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["RAW_UNIT,RAW_BIN,RAW_SITE,PARM001", "U1,1,1,1.5"]));

        var parse = _parser.ParseCsv("raw_bin\nPARM001\n");
        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.ReservedColumnNameConflict);
    }

    [Fact]
    public void Uat03_ProtectedOriginalHeaderMappings_AreAutomaticallyIgnoredWithoutErrorOrWarning()
    {
        var profile = CreateProfile();
        // Profile leaves NO. and MARK as selectable measurement items (not in IgnoredColumns).
        var (union, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,NO.,MARK,PARM001", "U1,1,1,1,0,1.5"]));

        // External header file includes full test report header: NO., BIN, SITE, MARK, Lot_ID, Test_Role, SOFT_BIN, SITE_NUM, UNIT_ID, PARM001
        var parse = _parser.ParseCsv(
            "Idx,BinRenamed,SiteRenamed,MarkRenamed,LotRenamed,RoleRenamed,SoftBinRenamed,SiteNumRenamed,UnitRenamed,Dark Current\n" +
            "NO.,BIN,SITE,MARK,Lot_ID,Test_Role,SOFT_BIN,SITE_NUM,UNIT_ID,PARM001\n");
        Assert.True(parse.IsSuccess);

        var result = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Message)));
        // None of the ignored protected mappings produce an unused-mapping warning.
        Assert.DoesNotContain(result.Warnings, w => w.Code == FtImportDiagnosticCode.ExternalHeaderUnused);
        // NO. and MARK remain selectable and preserve their original names; PARM001 is renamed to Dark Current.
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "NO.", "MARK", "Dark Current"],
            result.Plan!.OutputColumns.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void Uat04_And_Uat05_Reg352ToLotId_ValidInCombine_AndValidatedOnlyWhenSelectedInReplace()
    {
        var profile = CreateProfile();
        var (union, _) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,Reg352,PARM001", "U1,1,1,1.5,2.5"]));

        var parse = _parser.ParseCsv("lot_ID,Dark Current\nReg352,PARM001\n");
        Assert.True(parse.IsSuccess);

        // Combine: Reg352 + lot_ID -> Reg352_lot_ID (valid!)
        var combineResult = _schemaService.PrepareImportPlan(
            union,
            ["Reg352", "PARM001"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Combine, parse.Spec),
            Token);
        Assert.True(combineResult.IsValid);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "Reg352_lot_ID", "PARM001_Dark Current"],
            combineResult.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        // Replace with Reg352 selected -> blocking conflict
        var replaceSelected = _schemaService.PrepareImportPlan(
            union,
            ["Reg352", "PARM001"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);
        Assert.False(replaceSelected.IsValid);
        Assert.Contains(replaceSelected.Errors, e => e.Code == FtImportDiagnosticCode.ReservedColumnNameConflict);
        Assert.Equal(ExternalHeaderPreviewStatus.Conflict, replaceSelected.HeaderMappings![0].Status);

        // Replace with Reg352 unselected -> PARM001 imports cleanly, no unused warning for valid unselected Reg352
        var replaceUnselected = _schemaService.PrepareImportPlan(
            union,
            ["PARM001"],
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);
        Assert.True(replaceUnselected.IsValid);
        Assert.Empty(replaceUnselected.Warnings);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "Dark Current"],
            replaceUnselected.Plan!.OutputColumns.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void CaseI_J_K_And_CaseSensitiveOriginalAndCompositeHeaders_PreserveSemantics()
    {
        var profile = CreateProfile(compositeFields:
        [
            new CompositeFieldRule(
                new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "COMP" },
                "|",
                ["PARM_X", "PARM_Y"])
        ]);

        var (union, selection) = ScanFiles(profile,
            (RepresentativeName("LOT1", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,COMP", "U1,1,1,1.5,2.0,2.5|3.5"]),
            (RepresentativeName("LOT2", "FT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,COMP", "U2,1,1,4.5,5.5|6.5"]),
            (RepresentativeName("LOT1", "RT1"), ["UNIT_ID,SOFT_BIN,SITE_NUM,PARM001,PARM002,COMP", "U3,1,1,9.5,8.0,8.5|7.5"]));

        // Case-sensitive original: "parm001" does not match "PARM001"; "PARM_X" (expanded composite) matches.
        var parse = _parser.ParseCsv("LowerMiss,CompRenamed\nparm001,PARM_X\n");
        var disabled = _schemaService.PrepareImportPlan(selection, ExternalHeaderMappingOptions.Disabled, Token);
        var enabled = _schemaService.PrepareImportPlan(
            selection,
            new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parse.Spec),
            Token);

        Assert.True(disabled.IsValid);
        Assert.True(enabled.IsValid);

        // Disabled mode keeps v0.6.1 behavior (no mapping warning, exact original OutputColumns).
        Assert.Empty(disabled.Warnings);
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "PARM001", "PARM002", "PARM_X", "PARM_Y"],
            disabled.Plan!.OutputColumns.Select(c => c.Name).ToArray());

        // Enabled mode renames only PARM_X -> CompRenamed, keeps PARM001/PARM002/PARM_Y, preserves original identities for Lot2 missing-col zero-fill & Retest retention.
        Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "PARM001", "PARM002", "CompRenamed", "PARM_Y"],
            enabled.Plan!.OutputColumns.Select(c => c.Name).ToArray());
        Assert.Equal(["PARM001", "PARM002", "PARM_X", "PARM_Y"], enabled.Plan.SelectedMeasurementHeaders);
        Assert.Equal(["PARM002"], enabled.Plan.Sources[1].MeasurementMapping.AbsentHeaders);
        Assert.Contains(enabled.Warnings, w => w.Code == FtImportDiagnosticCode.ExternalHeaderUnused);
    }

    [Fact(Explicit = true)]
    public void Benchmark_ExternalHeaderParsingAndResolution_100_1000_5000()
    {
        var profile = CreateProfile();
        foreach (var count in new[] { 100, 1000, 5000 })
        {
            var newHeaders = Enumerable.Range(0, count).Select(i => $"Mapped_Name_{i}");
            var origHeaders = Enumerable.Range(0, count).Select(i => $"PARM_{i:D4}");
            var csv = string.Join(",", newHeaders) + "\r\n" + string.Join(",", origHeaders) + "\r\n";

            var datalogHeader = "UNIT_ID,SOFT_BIN,SITE_NUM," + string.Join(",", origHeaders);
            var datalogRow = "U1,1,1," + string.Join(",", Enumerable.Repeat("1.0", count));
            var (union, selection) = ScanFiles(profile, (RepresentativeName("LOT1", "FT1"), [datalogHeader, datalogRow]));
            var selected = selection.GetSelectedHeaders();
            var unionSet = new HashSet<string>(union.UnionMeasurementHeaders, StringComparer.Ordinal);
            var protectedSet = ExternalHeaderMappingResolver.BuildProtectedColumnNameSet(profile, union.ScannedFiles);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var swParse = Stopwatch.StartNew();
            var parsed = _parser.ParseCsv(csv);
            swParse.Stop();
            var allocAfterParse = GC.GetAllocatedBytesForCurrentThread();

            var options = new ExternalHeaderMappingOptions(ExternalHeaderMappingMode.Replace, parsed.Spec);
            var swResolve = Stopwatch.StartNew();
            var resolved = ExternalHeaderMappingResolver.Resolve(selected, unionSet, protectedSet, options);
            swResolve.Stop();
            var allocAfterResolve = GC.GetAllocatedBytesForCurrentThread();

            Assert.True(parsed.IsSuccess);
            Assert.True(resolved.IsValid);

            Console.WriteLine(
                $"Count={count}: Parse={swParse.Elapsed.TotalMilliseconds:F3}ms ({(allocAfterParse - allocBefore) / 1024.0:F1} KB), " +
                $"Resolve={swResolve.Elapsed.TotalMilliseconds:F3}ms ({(allocAfterResolve - allocAfterParse) / 1024.0:F1} KB)");
        }
    }
}
