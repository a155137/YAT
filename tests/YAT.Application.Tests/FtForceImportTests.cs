using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class FtForceImportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "YAT_FtForceImportTests_" + Guid.NewGuid().ToString("N"));

    public FtForceImportTests()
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
    public void Structured_FallbackExtractsLotIdIndependently_AndPreservesFullMatchRoles()
    {
        var profile = CreateStructuredProfile();
        var matcher = new FilenameRuleMatcher();

        // Full match succeeds -> preserves Original
        var fullOrig = matcher.Match(profile, "01_lotA_ft1_1.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(fullOrig.IsSuccess);
        Assert.Equal("lotA", fullOrig.Value!.LotId);
        Assert.Equal("ft1", fullOrig.Value.TestStage);
        Assert.Equal(FtTestRole.Original, fullOrig.Value.TestRole);

        // Missing stage/retest fails normal match, but Structured LotId fallback succeeds -> Forced
        var forced = matcher.Match(profile, "02_LOTA_BADSTAGE.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(forced.IsSuccess);
        Assert.Equal("LOTA", forced.Value!.LotId);
        Assert.Equal(FilenameRuleMatcher.ForcedTestStage, forced.Value.TestStage);
        Assert.Equal(FtTestRole.Forced, forced.Value.TestRole);

        // Standard mode (ForceImport=false) rejects the same irregular filename
        var std = matcher.Match(profile, "02_LOTA_BADSTAGE.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: false));
        Assert.False(std.IsSuccess);
    }

    [Fact]
    public void RegexAndManualRegex_RequireForcePatternForFallback_AndRejectAmbiguityOrUnsafePatterns()
    {
        var regexProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "RegexProfile",
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Regex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                AdvancedRegexPattern = @"^(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)(?:_R(?<retest_round>\d+))?\.csv$"
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var manualProfile = regexProfile with
        {
            Name = "ManualProfile",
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
                        Name = "Orig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            }
        };

        var matcher = new FilenameRuleMatcher();
        const string irregular = "TEMP_lot202_debug.csv";

        // Without ForceLotIdPattern, Regex and ManualRegex remain unidentified
        Assert.False(matcher.Match(regexProfile, irregular, new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true)).IsSuccess);
        Assert.False(matcher.Match(manualProfile, irregular, new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true)).IsSuccess);

        // Standalone regex without named groups or full-filename anchoring works on stem
        var withPattern = matcher.Match(manualProfile, irregular, new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"lot\d+"));
        Assert.True(withPattern.IsSuccess);
        Assert.Equal("lot202", withPattern.Value!.LotId);
        Assert.Equal(FtTestRole.Forced, withPattern.Value.TestRole);

        // IgnoreFilenameCase=false isolates case sensitivity for standalone ForceLotIdPattern
        var caseSensitiveFail = matcher.Match(manualProfile, irregular, new FilenameMatchOptions(
            IgnoreFilenameCase: false,
            ForceImport: true,
            ForceLotIdPattern: @"LOT\d+"));
        Assert.False(caseSensitiveFail.IsSuccess);

        // Wrong extension is never bypassed
        var badExt = matcher.Match(manualProfile, "TEMP_lot202_debug.txt", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"lot\d+"));
        Assert.False(badExt.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.ExtensionNotAccepted, badExt.ErrorCode);

        // Ambiguous multiple distinct Lot IDs in stem is rejected
        var ambiguous = matcher.Match(manualProfile, "lot100_vs_lot200.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"lot\d+"));
        Assert.False(ambiguous.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, ambiguous.ErrorCode);

        // Multiple identical occurrences of the same Lot ID yield single distinct candidate
        var repeatedSame = matcher.Match(manualProfile, "lot100_copy_LOT100.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"lot\d+"));
        Assert.True(repeatedSame.IsSuccess);
        Assert.Equal("lot100", repeatedSame.Value!.LotId);

        // Regex timeout is respected and reported
        var fastTimeoutMatcher = new FilenameRuleMatcher(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50));
        var evilInput = new string('a', 30) + "!.csv";
        var timeoutRes = fastTimeoutMatcher.Match(manualProfile, evilInput, new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"(a+)+b"));
        Assert.False(timeoutRes.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.RegexTimeout, timeoutRes.ErrorCode);
    }

    [Fact]
    public void DiscoveryAndPlan_ForceImport_BypassesStageRoundAndCollisionRestrictionsWithWarnings()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "ManualMixedForceProfile",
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
                        Name = "Orig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"\d+_(?<lot_id>LOT[A-Z0-9]+)_(?<test_stage>FT\d+)_\d+\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    },
                    new ManualFilenameRule
                    {
                        Id = "r_num",
                        Name = "RetestNum",
                        Role = ManualFilenameRuleRole.Retest,
                        Pattern = @"\d+_(?<lot_id>LOT[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.Numbered,
                        IgnoreCase = false
                    },
                    new ManualFilenameRule
                    {
                        Id = "r_unnum",
                        Name = "RetestUnnum",
                        Role = ManualFilenameRuleRole.Retest,
                        Pattern = @"\d+_(?<lot_id>LOT[A-Z0-9]+)_(?<test_stage>FT\d+)_RT\.csv",
                        RetestSemantics = ManualRetestSemantics.Unnumbered,
                        IgnoreCase = false
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var f1 = Path.Combine(_tempDir, "01_lotA_ft1_1.csv");
        var f2 = Path.Combine(_tempDir, "02_LOTA_ft1_r1.csv");
        var f3 = Path.Combine(_tempDir, "03_lotA_ft1_rt.csv");
        var f4 = Path.Combine(_tempDir, "04_lotA_ft2_1.csv");
        var f5 = Path.Combine(_tempDir, "05_TEMP_LOTA_BROKEN.csv");
        var f6Collide = Path.Combine(_tempDir, "06_LOTA_ft1_1.csv");

        foreach (var f in new[] { f1, f2, f3, f4, f5, f6Collide })
        {
            File.WriteAllText(f, "BIN,VDD\n1,1.1\n5,2.2\n");
        }

        var discoverySvc = new FtFileDiscoveryService();
        // Duplicate physical path f1 is deduplicated safely
        var disc = discoverySvc.DiscoverFiles(profile, [f1, f1, f2, f3, f4, f5, f6Collide], TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: true,
            forceLotIdPattern: @"lot[a-z0-9]+");

        Assert.Equal(6, disc.Files.Count);
        Assert.Equal(1, disc.SkippedDuplicatePathCount);
        Assert.All(disc.Files, f => Assert.True(f.IsIdentified));
        Assert.Single(disc.LotGroups);
        Assert.Equal("lotA", disc.LotGroups[0].LotId);

        var planRes = new FtImportSelectionModel(disc).BuildImportPlan();
        Assert.True(planRes.IsValid);
        Assert.True(planRes.Plan!.ForceImport);
        Assert.Equal(6, planRes.Plan.OrderedFiles.Count);
        Assert.Contains(planRes.Warnings, w => w.Code == FtImportDiagnosticCode.LogicalFileCollision);
        Assert.Contains(planRes.Warnings, w => w.Code == FtImportDiagnosticCode.MultipleTestStages);
        Assert.Contains(planRes.Warnings, w => w.Code == FtImportDiagnosticCode.AmbiguousMixedRetestRounds);

        // Independent retention evaluator must evaluate RetainAllRows for all sources when forceImport=true
        var verSources = planRes.Plan.OrderedFiles.Select(s => new FtImportVerificationSourceInput(
            s.SourcePath, s.FileName, s.LotId, s.TestStage, s.TestRole, s.RetestRound,
            new FtSourceFileStamp(10, DateTime.UtcNow))).ToArray();

        Assert.True(IndependentFtRetentionEvaluator.TryEvaluate(
            verSources, profile.BinRules, ignoreFilenameCase: true, forceImport: true, out var decisions, out var err));
        Assert.Null(err);
        Assert.All(decisions, d => Assert.Equal(IndependentRetentionRule.RetainAll, d.Rule));
    }

    [Fact]
    public void TryParsePastedForceLotIdPattern_SupportsPlainAndSingleFencedBlock_RejectsMalformed()
    {
        Assert.True(FilenameRuleMatcher.TryParsePastedForceLotIdPattern(@"LOT\d+", out var p1, out _));
        Assert.Equal(@"LOT\d+", p1);

        Assert.True(FilenameRuleMatcher.TryParsePastedForceLotIdPattern("```regex\n(?<lot_id>[A-Z0-9]+)\n```", out var p2, out _));
        Assert.Equal(@"(?<lot_id>[A-Z0-9]+)", p2);

        Assert.False(FilenameRuleMatcher.TryParsePastedForceLotIdPattern("", out _, out _));
        Assert.False(FilenameRuleMatcher.TryParsePastedForceLotIdPattern("```regex\na\n```\n```regex\nb\n```", out _, out _));
        Assert.False(FilenameRuleMatcher.TryParsePastedForceLotIdPattern("line1\nline2", out _, out _));
        Assert.False(FilenameRuleMatcher.TryParsePastedForceLotIdPattern("[unclosed", out _, out _));
        Assert.False(FilenameRuleMatcher.TryParsePastedForceLotIdPattern(".*", out _, out _));
    }

    private static ImportProfile CreateStructuredProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "StructuredProfile",
        SchemaVersion = ImportProfile.SchemaVersionV2,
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
