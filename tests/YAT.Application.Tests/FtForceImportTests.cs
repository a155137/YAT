using System.Diagnostics;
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
    public void ForceMode_ClassifiesAllRecognizedFilesAsOriginal_AndDoesNotGuessWholeSegment()
    {
        var wholeSegProfile = CreateStructuredProfile(new FilenameFieldRule
        {
            Kind = FilenameFieldKind.WholeSegment,
            SegmentIndex = 1
        });
        var matcher = new FilenameRuleMatcher();

        // Normal match succeeds -> LotId extracted, treated as Original in Force Mode
        var fullOrig = matcher.Match(wholeSegProfile, "01_lotA_ft1_1.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(fullOrig.IsSuccess);
        Assert.Equal("lotA", fullOrig.Value!.LotId);
        Assert.Equal(FilenameRuleMatcher.ForcedTestStage, fullOrig.Value.TestStage);
        Assert.Equal(FtTestRole.Original, fullOrig.Value.TestRole);

        // Even normal Retest file is classified as Original in Lot ID Only Force Mode
        var fullRetest = matcher.Match(wholeSegProfile, "02_LOTA_ft1_r1.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(fullRetest.IsSuccess);
        Assert.Equal("LOTA", fullRetest.Value!.LotId);
        Assert.Equal(FtTestRole.Original, fullRetest.Value.TestRole);
        Assert.Null(fullRetest.Value.RetestRound);

        // WholeSegment does NOT guess from arbitrary segment positions when structure is damaged
        var damagedWhole = matcher.Match(wholeSegProfile, "02_LOTA_BADSTAGE.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.False(damagedWhole.IsSuccess);

        // MarkerAfter with distinctive marker ("LOT-") succeeds when structure is damaged
        var markerProfile = CreateStructuredProfile(new FilenameFieldRule
        {
            Kind = FilenameFieldKind.MarkerAfter,
            SegmentIndex = 1,
            Marker = "LOT-"
        });
        var damagedMarker = matcher.Match(markerProfile, "weird_extra_LOT-A99_broken.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(damagedMarker.IsSuccess);
        Assert.Equal("A99", damagedMarker.Value!.LotId);
        Assert.Equal(FtTestRole.Original, damagedMarker.Value.TestRole);

        // RegexCapture with specific REG pattern succeeds when structure is damaged
        var regCapProfile = CreateStructuredProfile(new FilenameFieldRule
        {
            Kind = FilenameFieldKind.RegexCapture,
            SegmentIndex = 1,
            Pattern = @"([A-Za-z0-9]{4}\.\d{2}-\d{4})"
        });
        var damagedReg = matcher.Match(regCapProfile, "damaged_AB12.34-5678.csv", new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(damagedReg.IsSuccess);
        Assert.Equal("AB12.34-5678", damagedReg.Value!.LotId);
        Assert.Equal(FtTestRole.Original, damagedReg.Value.TestRole);
    }

    [Fact]
    public void DerivedRegex_SupportsSpecificRegLotIdPattern_AndRejectsGenericPatterns()
    {
        // Representative REG Lot ID pattern: [A-Za-z0-9]{4}\.\d{2}-\d{4}
        var regProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "RegManualProfile",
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
                        Id = "reg_orig",
                        Name = "RegOrig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>[A-Za-z0-9]{4}\.\d{2}-\d{4})_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var matcher = new FilenameRuleMatcher();
        // All filenames structurally damaged (no FT1 stage): automatic extraction derives [A-Za-z0-9]{4}\.\d{2}-\d{4}
        var res = matcher.Match(regProfile, "dump_X9K2.07-1234_retest_notes.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true));
        Assert.True(res.IsSuccess);
        Assert.Equal("X9K2.07-1234", res.Value!.LotId);
        Assert.Equal(FtTestRole.Original, res.Value.TestRole);

        // Generic pattern (?<lot_id>[A-Za-z0-9]+) is NOT safely derivable when all filenames are damaged
        var genericProfile = regProfile with
        {
            Name = "GenericManual",
            FilenameRules = regProfile.FilenameRules with
            {
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "gen_orig",
                        Name = "GenOrig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            }
        };
        var genRes = matcher.Match(genericProfile, "TEMP_lot202_debug.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true));
        Assert.False(genRes.IsSuccess);

        // Explicit ForceLotIdPattern overrides normal matching exclusively against stem
        var explicitOverride = matcher.Match(regProfile, "AB12.34-5678_FT1.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            ForceLotIdPattern: @"FT\d+"));
        Assert.True(explicitOverride.IsSuccess);
        Assert.Equal("FT1", explicitOverride.Value!.LotId);
        Assert.Equal(FtTestRole.Original, explicitOverride.Value.TestRole);
    }

    [Fact]
    public void TwoPassDiscovery_MixedNormalAndDamaged_BoundaryOverlapsAndMethodConflictRejection()
    {
        var genericProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "MixedTwoPassGeneric",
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
                        Pattern = @"(?<lot_id>[A-Za-z0-9-]+)_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = true
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var fNorm1 = Path.Combine(_tempDir, "LOT1_FT1.csv");
        var fNorm2 = Path.Combine(_tempDir, "LOT1-A_FT1.csv");
        var fDamagedMatch = Path.Combine(_tempDir, "TEMP_lot1_debug.csv");
        var fOverlapLongest = Path.Combine(_tempDir, "TEMP_LOT1-A_debug.csv");
        var fBoundaryReject = Path.Combine(_tempDir, "TEMP_LOT10_debug.csv");
        var fMultiAmbiguous = Path.Combine(_tempDir, "LOT1_and_LOT1-A.csv");

        foreach (var f in new[] { fNorm1, fNorm2, fDamagedMatch, fOverlapLongest, fBoundaryReject, fMultiAmbiguous })
        {
            File.WriteAllText(f, "BIN,VDD\n1,1.1\n5,2.2\n");
        }

        var discoverySvc = new FtFileDiscoveryService();
        var disc = discoverySvc.DiscoverFiles(
            genericProfile,
            [fNorm1, fNorm2, fDamagedMatch, fOverlapLongest, fBoundaryReject, fMultiAmbiguous],
            TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: true);

        Assert.True(disc.Files.Single(f => f.FileName == "LOT1_FT1.csv").IsIdentified);
        Assert.True(disc.Files.Single(f => f.FileName == "TEMP_lot1_debug.csv").IsIdentified);
        Assert.Equal("LOT1", disc.Files.Single(f => f.FileName == "TEMP_lot1_debug.csv").Match!.LotId);

        // Overlapping IDs: LOT1-A wins over LOT1 cleanly
        var overlapFile = disc.Files.Single(f => f.FileName == "TEMP_LOT1-A_debug.csv");
        Assert.True(overlapFile.IsIdentified);
        Assert.Equal("LOT1-A", overlapFile.Match!.LotId);

        // Boundary check: LOT1 does NOT match LOT10
        Assert.False(disc.Files.Single(f => f.FileName == "TEMP_LOT10_debug.csv").IsIdentified);

        // Ambiguous multiple known Lot IDs in one filename is rejected
        var ambigFile = disc.Files.Single(f => f.FileName == "LOT1_and_LOT1-A.csv");
        Assert.False(ambigFile.IsIdentified);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, ambigFile.MatchErrorCode);

        // Conflicting distinct candidates between derived Method B and Two-Pass Method C are rejected
        var matcher = new FilenameRuleMatcher();
        var regProfile = genericProfile with
        {
            FilenameRules = genericProfile.FilenameRules with
            {
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "reg_orig",
                        Name = "RegOrig",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"(?<lot_id>[A-Za-z0-9]{4}\.\d{2}-\d{4})_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = false
                    }
                ]
            }
        };
        var conflict = matcher.Match(regProfile, "AB12.34-5678_with_LOT999.csv", new FilenameMatchOptions(
            IgnoreFilenameCase: true,
            ForceImport: true,
            KnownLotIds: ["LOT999"]));
        Assert.False(conflict.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, conflict.ErrorCode);
    }

    [Fact]
    public void Discovery_ForceImport_LargeFileCountPerformanceIsBounded()
    {
        var profile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "PerfProfile",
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
                        Pattern = @"(?<lot_id>LOT\d{3})_(?<test_stage>FT\d+)\.csv",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = true
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var perfDir = Path.Combine(_tempDir, "perf");
        Directory.CreateDirectory(perfDir);
        var files = new List<string>(2000);
        for (var i = 0; i < 1000; i++)
        {
            var lot = $"LOT{(i % 20):D3}";
            var pNorm = Path.Combine(perfDir, $"{lot}_FT1_{i}.csv");
            // Keep first 20 normal without suffix so Pass 1 has 20 known lots; others are damaged
            if (i < 20)
            {
                pNorm = Path.Combine(perfDir, $"{lot}_FT1.csv");
            }

            var pDamaged = Path.Combine(perfDir, $"EXTRA_{i}_{lot}_DEBUG.csv");
            File.WriteAllText(pNorm, "BIN,V\n1,1.0\n");
            File.WriteAllText(pDamaged, "BIN,V\n1,1.0\n");
            files.Add(pNorm);
            files.Add(pDamaged);
        }

        var discoverySvc = new FtFileDiscoveryService();
        var sw = Stopwatch.StartNew();
        var res = discoverySvc.DiscoverFiles(profile, files, TestContext.Current.CancellationToken, ignoreFilenameCase: true, forceImport: true);
        sw.Stop();

        Assert.Equal(2000, res.Files.Count);
        Assert.Equal(20, res.LotGroups.Count);
        Assert.All(res.Files, f => Assert.True(f.IsIdentified));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Large discovery took too long: {sw.Elapsed}");
        TestContext.Current.SendDiagnosticMessage($"2000-file Force discovery elapsed: {sw.Elapsed.TotalMilliseconds:F1} ms across {res.LotGroups.Count} distinct lots.");

        using var cancelCts = new CancellationTokenSource();
        cancelCts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            discoverySvc.DiscoverFiles(profile, files, cancelCts.Token, ignoreFilenameCase: true, forceImport: true));
    }

    [Fact]
    public void Uat_C3R04_RegFilenames_AllResolveToSingleCanonicalLotAndPreserveDistinctShorterLots()
    {
        // Representative REG profile where an incomplete rule could capture AAAA.01 on _F1.Reg
        // while the full rule captures AAAA.01-0051 on _F1_1.Reg.
        var regProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "RegUatProfile",
            SchemaVersion = ImportProfile.SchemaVersionV3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "reg_full",
                        Name = "RegFull",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"\d+_(?<lot_id>[A-Za-z0-9]{4}\.\d{2}-\d{4})_(?<test_stage>F\d+)_\d+\.Reg",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = true
                    },
                    new ManualFilenameRule
                    {
                        Id = "reg_short_prefix",
                        Name = "RegShortPrefix",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"\d+_(?<lot_id>[A-Za-z0-9]{4}\.\d{2})(?:-\d+)?_(?<test_stage>F\d+)\.Reg",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = true
                    }
                ]
            },
            StructureRules = MinimalStructure(),
            BinRules = MinimalBins(),
            MissingValueRules = MinimalMissing()
        };

        var uatDir = Path.Combine(_tempDir, "uat_c3r04");
        Directory.CreateDirectory(uatDir);

        var f1 = Path.Combine(uatDir, "0110_AAAA.01-0051_F1.Reg");
        var f2 = Path.Combine(uatDir, "0110_AAAA.01-0051.Reg");
        var f3 = Path.Combine(uatDir, "0110_AAAA.01-0051_F1_1.Reg");
        var f4 = Path.Combine(uatDir, "AAAA.01-0051.Reg");

        foreach (var f in new[] { f1, f2, f3, f4 })
        {
            File.WriteAllText(f, "BIN,V\n1,1.0\n");
        }

        var discoverySvc = new FtFileDiscoveryService();
        var disc = discoverySvc.DiscoverFiles(
            regProfile,
            [f1, f2, f3, f4],
            TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: true,
            forceLotIdPattern: null);

        Assert.Equal(4, disc.Files.Count);
        Assert.All(disc.Files, f =>
        {
            Assert.True(f.IsIdentified);
            Assert.Equal("AAAA.01-0051", f.Match!.LotId);
            Assert.Equal(FtTestRole.Original, f.Match.TestRole);
        });
        Assert.Single(disc.LotGroups);
        Assert.Equal("AAAA.01-0051", disc.LotGroups[0].LotId);

        // Legitimate shorter vs longer distinct Lot IDs must NOT be incorrectly merged
        var fShort = Path.Combine(uatDir, "0110_AAAA.01_F1.Reg");
        File.WriteAllText(fShort, "BIN,V\n1,1.0\n");
        var discMixed = discoverySvc.DiscoverFiles(
            regProfile,
            [f1, f2, f3, f4, fShort],
            TestContext.Current.CancellationToken,
            ignoreFilenameCase: true,
            forceImport: true,
            forceLotIdPattern: null);

        Assert.Equal(2, discMixed.LotGroups.Count);
        Assert.Contains(discMixed.LotGroups, g => g.LotId == "AAAA.01" && g.Stages[0].OriginalFiles.Count == 1);
        Assert.Contains(discMixed.LotGroups, g => g.LotId == "AAAA.01-0051" && g.Stages[0].OriginalFiles.Count == 4);

        // C3-R02: Distinct non-contained occurrences of shorter and longer Lot IDs in the same filename must be rejected as AmbiguousMatch
        var matcher = new FilenameRuleMatcher();
        var distinctBoth = matcher.Match(
            regProfile,
            "AAAA.01_and_AAAA.01-0051_F1.Reg",
            new FilenameMatchOptions(
                IgnoreFilenameCase: true,
                ForceImport: true,
                KnownLotIds: ["AAAA.01", "AAAA.01-0051"]));
        Assert.False(distinctBoth.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, distinctBoth.ErrorCode);

        // C3-R01: Non-Lot-ID stage-mapping AmbiguousMatch in normal matching must not block independent Force extraction
        var stageAmbigProfile = regProfile with
        {
            FilenameRules = regProfile.FilenameRules with
            {
                RetestStageMappings =
                [
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "F1", CanonicalStage = "FT1" },
                    new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "f1", CanonicalStage = "FT2" }
                ],
                ManualRules =
                [
                    new ManualFilenameRule
                    {
                        Id = "orig_ok",
                        Name = "OrigOk",
                        Role = ManualFilenameRuleRole.Original,
                        Pattern = @"\d+_(?<lot_id>[A-Za-z0-9]{4}\.\d{2}-\d{4})_(?<test_stage>F\d+)_ORIG\.Reg",
                        RetestSemantics = ManualRetestSemantics.None,
                        IgnoreCase = true
                    },
                    new ManualFilenameRule
                    {
                        Id = "retest_ambig_stage",
                        Name = "RetestAmbigStage",
                        Role = ManualFilenameRuleRole.Retest,
                        Pattern = @"\d+_(?<lot_id>[A-Za-z0-9]{4}\.\d{2}-\d{4})_(?<test_stage>F\d+)_\d+\.Reg",
                        RetestSemantics = ManualRetestSemantics.Unnumbered,
                        IgnoreCase = true
                    }
                ]
            }
        };
        var forceBypassStageAmbig = matcher.Match(
            stageAmbigProfile,
            "0110_AAAA.01-0051_F1_1.Reg",
            new FilenameMatchOptions(IgnoreFilenameCase: true, ForceImport: true));
        Assert.True(forceBypassStageAmbig.IsSuccess);
        Assert.Equal("AAAA.01-0051", forceBypassStageAmbig.Value!.LotId);
        Assert.Equal(FtTestRole.Original, forceBypassStageAmbig.Value.TestRole);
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

    private static ImportProfile CreateStructuredProfile(FilenameFieldRule lotIdRule) => new()
    {
        Id = Guid.NewGuid(),
        Name = "StructuredProfile",
        SchemaVersion = ImportProfile.SchemaVersionV2,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
            Mode = FilenameRuleMode.Structured,
            SegmentDelimiters = ['_'],
            LotId = lotIdRule,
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
