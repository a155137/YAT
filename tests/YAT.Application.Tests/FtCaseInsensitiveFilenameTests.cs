using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class FtCaseInsensitiveFilenameTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "YAT_FtCaseInsensitiveTests_" + Guid.NewGuid().ToString("N"));

    public FtCaseInsensitiveFilenameTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void StructuredMode_IgnoreFilenameCase_MatchesMixedCaseMarkersAndStageMappings()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "StructuredMixedCase",
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 0, Marker = "LOT" },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                    OriginalToken = "ORIG",
                    RetestMarker = "RT",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 2, Marker = "RT" }
                },
                RetestStageMappings =
                [
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "R", CanonicalStage = "F" },
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RETEST1", CanonicalStage = "FT1" }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var matcher = new FilenameRuleMatcher();
        // Exact ("RETEST1" -> "FT1") takes precedence over Prefix ("R" -> "F") case-insensitively
        var offResult = matcher.Match(profile, "lotA1_retest1_rt2.csv", new FilenameMatchOptions(IgnoreFilenameCase: false));
        Assert.False(offResult.IsSuccess);

        var onResult = matcher.Match(profile, "lotA1_retest1_rt2.csv", new FilenameMatchOptions(IgnoreFilenameCase: true));
        Assert.True(onResult.IsSuccess);
        Assert.Equal("A1", onResult.Value!.LotId);
        Assert.Equal("FT1", onResult.Value.TestStage);
        Assert.Equal(FtTestRole.Retest, onResult.Value.TestRole);
        Assert.Equal(2, onResult.Value.RetestRound);
    }

    [Fact]
    public void RegexAndManualRegex_RespectIgnoreFilenameCaseOnAndOff()
    {
        var regexProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "LegacyRegex",
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Regex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule { RetestMarker = "RT", AllowUnnumberedRegexRetest = true },
                AdvancedRegexPattern = @"^(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)(?:_(?<retest>RT)|_R(?<retest_round>\d+))?\.csv$"
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var matcher = new FilenameRuleMatcher();
        Assert.False(matcher.Match(regexProfile, "lot100_ft1_rt.csv", new FilenameMatchOptions(false)).IsSuccess);
        var regexOn = matcher.Match(regexProfile, "lot100_ft1_rt.csv", new FilenameMatchOptions(true));
        Assert.True(regexOn.IsSuccess);
        Assert.Equal("lot100", regexOn.Value!.LotId);
        Assert.Equal("ft1", regexOn.Value.TestStage);
        Assert.Equal(FtTestRole.Retest, regexOn.Value.TestRole);

        var manualProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "ManualRegexProfile",
            SchemaVersion = 3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "orig",
                        Name = "Orig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        // OFF preserves per-rule IgnoreCase = false
        Assert.False(matcher.Match(manualProfile, "lot100_ft1.csv", new FilenameMatchOptions(false)).IsSuccess);
        // ON applies case-insensitive matching
        Assert.True(matcher.Match(manualProfile, "lot100_ft1.csv", new FilenameMatchOptions(true)).IsSuccess);
    }

    [Fact]
    public void AmbiguousCaseInsensitiveStageMapping_IsRejectedSafely()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "AmbiguousStageMapping",
            SchemaVersion = ImportProfile.SchemaVersionV3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "orig",
                        Name = "Original",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>[A-Za-z0-9]+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    },
                    new ManualFilenameRule
                    {
                        Id = "rt",
                        Name = "Retest",
                        Role = ManualFilenameRuleRole.Retest,
                        Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>[A-Za-z0-9]+)_R(?<retest_round>\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.Numbered,
                        IgnoreCase = false
                    }
                ],
                RetestStageMappings =
                [
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "rt", CanonicalStage = "FT1" },
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT2" }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var res = new FilenameRuleMatcher().Match(profile, "LOT1_Rt_R1.csv", new FilenameMatchOptions(IgnoreFilenameCase: true));
        Assert.False(res.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, res.ErrorCode);
    }

    [Fact]
    public void Discovery_IgnoreFilenameCase_GroupsMixedCaseLotsDeterministicallyAndDetectsCollisions()
    {
        var f1 = Path.Combine(_tempDir, "a_lotX_ft1_1.csv");
        var f2 = Path.Combine(_tempDir, "b_LOTx_FT1_r1.csv");
        var f3 = Path.Combine(_tempDir, "c_LOTX_FT1_1.csv");
        File.WriteAllText(f1, "BIN,VDD\n1,1.2\n");
        File.WriteAllText(f2, "BIN,VDD\n1,1.3\n");
        File.WriteAllText(f3, "BIN,VDD\n1,1.4\n");

        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "LegacyV1",
            SchemaVersion = 1,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 3 },
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 3, Marker = "R" }
                }
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var discovery = new FtFileDiscoveryService();
        // With IgnoreFilenameCase = true:
        // - a_lotX_ft1_1.csv sorts first -> canonical LotId = "lotX", canonical Stage = "ft1"
        // - b_LOTx_FT1_r1.csv groups into same Lot ("lotX") & Stage ("ft1") as Retest Round 1
        // - c_LOTX_FT1_1.csv collides logically with a_lotX_ft1_1.csv!
        var res = discovery.DiscoverFiles(profile, [f3, f2, f1], TestContext.Current.CancellationToken, ignoreFilenameCase: true);

        Assert.Single(res.LotGroups);
        Assert.Equal("lotX", res.LotGroups[0].LotId);
        Assert.Single(res.LotGroups[0].Stages);
        Assert.Equal("ft1", res.LotGroups[0].Stages[0].TestStage);
        Assert.Single(res.Collisions);
        Assert.Contains(res.Files, f => f.FileName == "a_lotX_ft1_1.csv" && f.HasLogicalCollision);
        Assert.Contains(res.Files, f => f.FileName == "c_LOTX_FT1_1.csv" && f.HasLogicalCollision);

        // With IgnoreFilenameCase = false: r1 does not match RetestMarker "R", and lotX != LOTx != LOTX
        var offRes = discovery.DiscoverFiles(profile, [f3, f2, f1], TestContext.Current.CancellationToken, ignoreFilenameCase: false);
        Assert.Empty(offRes.Collisions);
        Assert.Equal(3, offRes.LotGroups.Count);
    }

    [Fact]
    public void ManualRegex_SameMatcherInstance_OnOffOnToggleIsolatesRegexCacheAndPreservesPerRuleIgnoreCase()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "ManualRegexCacheIsolation",
            SchemaVersion = ImportProfile.SchemaVersionV3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "orig_strict",
                        Name = "OrigStrict",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    },
                    new ManualFilenameRule
                    {
                        Id = "retest_per_rule_icase",
                        Name = "RetestPerRuleIgnoreCase",
                        Role = ManualFilenameRuleRole.Retest,
                        Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.Numbered,
                        IgnoreCase = true
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var matcher = new FilenameRuleMatcher();
        const string lowerOrig = "lot100_ft1.csv";
        const string lowerRetest = "lot100_ft1_r1.csv";

        // 1. ON: both rules match case-insensitively (populates _regexCache with IgnoreCase)
        Assert.True(matcher.Match(profile, lowerOrig, new FilenameMatchOptions(IgnoreFilenameCase: true)).IsSuccess);
        Assert.True(matcher.Match(profile, lowerRetest, new FilenameMatchOptions(IgnoreFilenameCase: true)).IsSuccess);

        // 2. OFF on same matcher instance: cache key isolates options; rule 1 (IgnoreCase=false) rejects lowercase,
        //    while rule 2 (IgnoreCase=true) still matches lowercase.
        Assert.False(matcher.Match(profile, lowerOrig, new FilenameMatchOptions(IgnoreFilenameCase: false)).IsSuccess);
        var retestOff = matcher.Match(profile, lowerRetest, new FilenameMatchOptions(IgnoreFilenameCase: false));
        Assert.True(retestOff.IsSuccess);
        Assert.Equal(FtTestRole.Retest, retestOff.Value!.TestRole);
        Assert.Equal(1, retestOff.Value.RetestRound);

        // 3. ON again on same matcher instance: rule 1 matches again
        Assert.True(matcher.Match(profile, lowerOrig, new FilenameMatchOptions(IgnoreFilenameCase: true)).IsSuccess);
    }

    private static DatalogStructureRuleSet MinimalStructure() => new()
    {
        Delimiter = ",",
        CompositeFields = [],
        HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
        DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
        BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
        IgnoredColumns = []
    };

    private static BinRuleSet MinimalBins() => new() { GoodBins = ["1"], NonRetestFailBins = [] };

    private static MissingValueRuleSet MinimalMissing() => new() { Markers = [""], Policy = MissingValuePolicy.UseMissing };
}
