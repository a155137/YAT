using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class ManualFilenameRuleMatcherTests
{
    private static ImportProfile CreateManualProfile(
        IReadOnlyList<ManualFilenameRule> rules,
        IReadOnlyList<string>? acceptedExtensions = null,
        IReadOnlyList<FilenameStageMapping>? stageMappings = null)
    {
        return new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "Manual Matcher Test Profile",
            SchemaVersion = ImportProfile.SchemaVersionV3,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = acceptedExtensions ?? [".csv", ".Reg.zip"],
                Mode = FilenameRuleMode.ManualRegex,
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule(),
                ManualRules = rules,
                RetestStageMappings = stageMappings
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1, ColumnIndex = 0 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2, ColumnIndex = 0 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 1 },
                IgnoredColumns = []
            },
            BinRules = new BinRuleSet
            {
                GoodBins = ["1"],
                NonRetestFailBins = []
            },
            MissingValueRules = new MissingValueRuleSet
            {
                Policy = MissingValuePolicy.UseMissing,
                Markers = ["", "NA"]
            }
        };
    }

    [Fact]
    public void MultipleOriginalAndRetestRules_WithCompoundExtensionsAndRepresentativeFormats_MatchCorrectly()
    {
        var profile = CreateManualProfile(
            rules:
            [
                new ManualFilenameRule
                {
                    Id = "orig-csv",
                    Name = "Original CSV Multipart",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"\d+_(?<lot_id>[A-Za-z0-9-]+)_(?<test_stage>F\d+)_(?<file_part>\d+)\.csv"
                },
                new ManualFilenameRule
                {
                    Id = "orig-zip",
                    Name = "Original RegZip Multipart",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"\d+_(?<lot_id>[A-Za-z0-9-]+)_(?<test_stage>F\d+)_(?<file_part>\d+)\.Reg\.zip"
                },
                new ManualFilenameRule
                {
                    Id = "rt-unnum",
                    Name = "Unnumbered RT RegZip",
                    Role = ManualFilenameRuleRole.Retest,
                    RetestSemantics = ManualRetestSemantics.Unnumbered,
                    Pattern = @"\d+_(?<lot_id>[A-Za-z0-9-]+)_(?<test_stage>RT)\.Reg\.zip"
                },
                new ManualFilenameRule
                {
                    Id = "rt-num",
                    Name = "Numbered R-Round RegZip",
                    Role = ManualFilenameRuleRole.Retest,
                    RetestSemantics = ManualRetestSemantics.Numbered,
                    Pattern = @"(?<lot_id>[A-Za-z0-9-]+)_(?<test_stage>F\d+)_R(?<retest_round>\d+)_(?<file_part>\d+)\.Reg\.zip"
                }
            ],
            stageMappings:
            [
                new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "F1" }
            ]);

        var matcher = new FilenameRuleMatcher();

        var m1 = matcher.Match(profile, @"C:\data\01_LOTA_F1_1.csv");
        Assert.True(m1.IsSuccess);
        Assert.Equal("orig-csv", m1.MatchedRule?.Id);
        Assert.Equal("LOTA", m1.Value!.LotId);
        Assert.Equal("F1", m1.Value.TestStage);
        Assert.Equal(FtTestRole.Original, m1.Value.TestRole);
        Assert.Null(m1.Value.RetestRound);
        Assert.Equal(1, m1.Value.FilePart);

        var m2 = matcher.Match(profile, "01_LOTA_F1_2.Reg.zip");
        Assert.True(m2.IsSuccess);
        Assert.Equal(".Reg.zip", m2.Value!.MatchedExtension);
        Assert.Equal(2, m2.Value.FilePart);

        var m3 = matcher.Match(profile, "01_LOTA_RT.Reg.zip");
        Assert.True(m3.IsSuccess);
        Assert.Equal("F1", m3.Value!.TestStage); // Mapped from RT -> F1
        Assert.Equal(FtTestRole.Retest, m3.Value.TestRole);
        Assert.Null(m3.Value.RetestRound);

        var m4 = matcher.Match(profile, "H00-0006_F1_R2_1.Reg.zip");
        Assert.True(m4.IsSuccess);
        Assert.Equal("H00-0006", m4.Value!.LotId);
        Assert.Equal("F1", m4.Value.TestStage);
        Assert.Equal(FtTestRole.Retest, m4.Value.TestRole);
        Assert.Equal(2, m4.Value.RetestRound);
        Assert.Equal(1, m4.Value.FilePart);
    }

    [Fact]
    public void FullStringMatching_EnforcesExtensionAndWrapsAlternations_WithoutStemFallback()
    {
        var profile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-1",
                Name = "No Explicit Anchors + Alternation",
                Role = ManualFilenameRuleRole.Original,
                // Even without ^...$ and with top-level alternation, only full filename including extension matches.
                Pattern = @"(?<lot_id>LOT1)_(?<test_stage>FT1)\.csv|(?<lot_id>LOT2)_(?<test_stage>FT2)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "orig-no-ext",
                Name = "Missing Extension Pattern",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>LOT3)_(?<test_stage>FT1)"
            }
        ]);

        var matcher = new FilenameRuleMatcher();

        Assert.True(matcher.Match(profile, "LOT1_FT1.csv").IsSuccess);
        Assert.True(matcher.Match(profile, "LOT2_FT2.csv").IsSuccess);
        // Substring / prefix / suffix must fail full-string match.
        Assert.Equal(FilenameMatchErrorCode.PatternMismatch, matcher.Match(profile, "EXTRA_LOT1_FT1.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.PatternMismatch, matcher.Match(profile, "LOT1_FT1.csv.bak.csv").ErrorCode);
        // No stem fallback: pattern omitting ".csv" must NOT match "LOT3_FT1.csv".
        Assert.Equal(FilenameMatchErrorCode.PatternMismatch, matcher.Match(profile, "LOT3_FT1.csv").ErrorCode);
    }

    [Fact]
    public void IgnoreCase_AndCasingAndLeadingZeroPreservation_WorkAsSpecified()
    {
        var caseSensitive = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-cs",
                Name = "Case Sensitive",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv",
                IgnoreCase = false
            }
        ]);

        var caseInsensitive = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-ci",
                Name = "Case Insensitive",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv",
                IgnoreCase = true
            }
        ]);

        var matcher = new FilenameRuleMatcher();
        Assert.Equal(FilenameMatchErrorCode.PatternMismatch, matcher.Match(caseSensitive, "007ab_ft1.CSV").ErrorCode);

        var matched = matcher.Match(caseInsensitive, "007ab_ft1.CSV");
        Assert.True(matched.IsSuccess);
        // Captured LotId and TestStage preserve original casing and leading zeros.
        Assert.Equal("007ab", matched.Value!.LotId);
        Assert.Equal("ft1", matched.Value.TestStage);
    }

    [Fact]
    public void FixedTestStage_WithExactAndPrefixStageMappings_AppliesOnlyToRetest()
    {
        var profile = CreateManualProfile(
            rules:
            [
                new ManualFilenameRule
                {
                    Id = "orig-fixed",
                    Name = "Fixed Original",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"(?<lot_id>[A-Z0-9]+)\.csv",
                    FixedTestStage = "RT_HOT"
                },
                new ManualFilenameRule
                {
                    Id = "rt-fixed",
                    Name = "Fixed Retest",
                    Role = ManualFilenameRuleRole.Retest,
                    RetestSemantics = ManualRetestSemantics.Unnumbered,
                    Pattern = @"(?<lot_id>[A-Z0-9]+)_RETEST\.csv",
                    FixedTestStage = "RT_HOT"
                }
            ],
            stageMappings:
            [
                new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "RT_", CanonicalStage = "FT_" }
            ]);

        var matcher = new FilenameRuleMatcher();

        var orig = matcher.Match(profile, "LOT9.csv");
        Assert.True(orig.IsSuccess);
        Assert.Equal("RT_HOT", orig.Value!.TestStage); // Mapping must NOT apply to Original.

        var ret = matcher.Match(profile, "LOT9_RETEST.csv");
        Assert.True(ret.IsSuccess);
        Assert.Equal("FT_HOT", ret.Value!.TestStage); // Prefix mapping applies to Retest including FixedTestStage.
    }

    [Fact]
    public void DisabledRulesAreSkipped_AndAmbiguousMatchesIncludingIdenticalOrInvalidCapturesAreRejected()
    {
        var withDisabled = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-1",
                Name = "Enabled Original",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv",
                IsEnabled = true
            },
            new ManualFilenameRule
            {
                Id = "orig-disabled",
                Name = "Disabled Overlapping",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv",
                IsEnabled = false
            }
        ]);

        var matcher = new FilenameRuleMatcher();
        Assert.True(matcher.Match(withDisabled, "LOT1_FT1.csv").IsSuccess);

        // Two enabled rules producing identical values -> AmbiguousMatch.
        var identicalConflict = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-a",
                Name = "Rule A",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "orig-b",
                Name = "Rule B",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>LOT\d+)_(?<test_stage>FT1)\.csv"
            }
        ]);

        var conflictRes = matcher.Match(identicalConflict, "LOT1_FT1.csv");
        Assert.False(conflictRes.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, conflictRes.ErrorCode);
        Assert.NotNull(conflictRes.ConflictingRules);
        Assert.Equal(["orig-a", "orig-b"], conflictRes.ConflictingRules!.Select(c => c.Id).ToArray());

        // Count full-pattern matches BEFORE excluding invalid field extractions.
        var invalidSecondStillAmbiguous = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-valid",
                Name = "Valid Rule",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-invalid-round",
                Name = "Invalid Numbered Round",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Numbered,
                // Matches full filename, even though retest_round is missing/empty.
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)(?:_R(?<retest_round>\d+))?\.csv"
            }
        ]);

        var ambiguousBeforeExtract = matcher.Match(invalidSecondStillAmbiguous, "LOT1_FT1.csv");
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, ambiguousBeforeExtract.ErrorCode);
    }

    [Fact]
    public void RepeatedWhitespaceMissingAndInvalidNumericCaptures_AreRejected()
    {
        var matcher = new FilenameRuleMatcher();

        // Repeated semantic capture (Captures.Count > 1)
        var repeated = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-rep",
                Name = "Repeated Capture",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?:(?<lot_id>[A-Z0-9]+)-)+(?<test_stage>FT1)\.csv"
            }
        ]);
        Assert.Equal(FilenameMatchErrorCode.AmbiguousMatch, matcher.Match(repeated, "A-B-FT1.csv").ErrorCode);

        // Leading/trailing whitespace in lot_id or test_stage
        var whitespace = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-ws",
                Name = "Whitespace Capture",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[^_]+)_(?<test_stage>[^.]+)\.csv"
            }
        ]);
        Assert.Equal(FilenameMatchErrorCode.FieldExtractionFailed, matcher.Match(whitespace, " LOT1_FT1.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.FieldExtractionFailed, matcher.Match(whitespace, "LOT1_FT1 .csv").ErrorCode);

        // Numbered retest with missing/optional round must NOT downgrade to unnumbered.
        var numberedOptional = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-x",
                Name = "Dummy Orig",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"ORIG_(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT1)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-num-opt",
                Name = "Numbered Opt",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Numbered,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT1)(?:_R(?<retest_round>\d+))?\.csv"
            }
        ]);
        Assert.Equal(FilenameMatchErrorCode.FieldExtractionFailed, matcher.Match(numberedOptional, "LOT1_FT1.csv").ErrorCode);

        // Numeric round/part boundaries: 0, negative, overflow, non-numeric.
        var numeric = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-p",
                Name = "Part Boundary",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>LOT1)_(?<test_stage>FT1)_P(?<file_part>[^.]+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-r",
                Name = "Round Boundary",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Numbered,
                Pattern = @"(?<lot_id>LOT1)_(?<test_stage>FT1)_R(?<retest_round>[^.]+)\.csv"
            }
        ]);
        Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, matcher.Match(numeric, "LOT1_FT1_P0.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, matcher.Match(numeric, "LOT1_FT1_P-1.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, matcher.Match(numeric, "LOT1_FT1_P999999999999.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, matcher.Match(numeric, "LOT1_FT1_R0.csv").ErrorCode);
        Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, matcher.Match(numeric, "LOT1_FT1_R999999999999.csv").ErrorCode);
    }

    [Fact]
    public void TimeoutBudgetCancellationAndBoundedRegexReuse_BehaveSafely()
    {
        // ReDoS pattern must fail fast with RegexTimeout, even if an earlier rule already matched.
        var redosProfile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-fast",
                Name = "Fast Match",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>a+)_(?<test_stage>FT1)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-slow",
                Name = "Slow ReDoS",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Unnumbered,
                Pattern = @"(?<lot_id>(a+)+)_(?<test_stage>FT1)X\.csv"
            }
        ]);

        var fastTimeoutMatcher = new FilenameRuleMatcher(TimeSpan.FromMilliseconds(20));
        var timeoutRes = fastTimeoutMatcher.Match(redosProfile, new string('a', 30) + "_FT1.csv");
        Assert.False(timeoutRes.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.RegexTimeout, timeoutRes.ErrorCode);

        // Overall per-filename budget exhausted -> fail fast with RegexTimeout.
        var zeroBudgetMatcher = new FilenameRuleMatcher(TimeSpan.FromMilliseconds(250), TimeSpan.Zero);
        var simpleProfile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-simple",
                Name = "Simple",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>LOT1)_(?<test_stage>FT1)\.csv"
            }
        ]);
        Assert.Equal(FilenameMatchErrorCode.RegexTimeout, zeroBudgetMatcher.Match(simpleProfile, "LOT1_FT1.csv").ErrorCode);

        // Cancellation is respected.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => new FilenameRuleMatcher().MatchWithCancellation(simpleProfile, "LOT1_FT1.csv", cts.Token));

        // Bounded regex reuse across > 256 distinct patterns does not throw or fail.
        var reuseMatcher = new FilenameRuleMatcher();
        for (var i = 0; i < 300; i++)
        {
            var p = CreateManualProfile(
            [
                new ManualFilenameRule
                {
                    Id = $"r-{i}",
                    Name = $"Rule {i}",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = $@"(?<lot_id>LOT{i})_(?<test_stage>FT1)\.csv"
                }
            ]);
            Assert.True(reuseMatcher.Match(p, $"LOT{i}_FT1.csv").IsSuccess);
        }
    }

    [Fact]
    public void DiscoveryAndSelectionIntegration_SupportsLatestRetestMultipartAndCollisionSafeguards()
    {
        var profile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig",
                Name = "Orig",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_P(?<file_part>\d+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt",
                Name = "Retest",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Numbered,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)(?:_P(?<file_part>\d+))?\.csv"
            }
        ]);

        var tempDir = Path.Combine(Path.GetTempPath(), $"yat-e03c-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var files = new[]
            {
                Path.Combine(tempDir, "LOT1_FT1_P1.csv"),
                Path.Combine(tempDir, "LOT1_FT1_P2.csv"),
                Path.Combine(tempDir, "LOT1_FT1_R1_P1.csv"),
                Path.Combine(tempDir, "LOT1_FT1_R2_P1.csv")
            };
            foreach (var f in files)
            {
                File.WriteAllText(f, "header");
            }

            var discovery = new FtFileDiscoveryService().DiscoverFiles(profile, files, TestContext.Current.CancellationToken);
            Assert.Empty(discovery.Collisions);
            Assert.All(discovery.Files, f => Assert.True(f.IsIdentified));

            var selection = new FtImportSelectionModel(discovery);
            var planResult = selection.BuildImportPlan();
            Assert.True(planResult.IsValid);
            var lot = Assert.Single(planResult.Plan!.Lots);
            Assert.Equal(2, lot.OriginalFiles.Count);
            Assert.Equal(2, lot.LatestSelectedRetestRound);
            Assert.Equal(FtLatestRetestKind.NumberedRound, lot.LatestRetestKind);

            // Logical collision between two distinct physical files resolving to same logical key is flagged and blocked.
            var dupSubDir = Path.Combine(tempDir, "sub");
            Directory.CreateDirectory(dupSubDir);
            var dupFile = Path.Combine(dupSubDir, "LOT1_FT1_P1.csv");
            File.WriteAllText(dupFile, "header");

            var collisionDiscovery = new FtFileDiscoveryService().DiscoverFiles(profile, [.. files, dupFile], TestContext.Current.CancellationToken);
            Assert.Single(collisionDiscovery.Collisions);
            var collisionPlan = new FtImportSelectionModel(collisionDiscovery).BuildImportPlan();
            Assert.False(collisionPlan.IsValid);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ValidatorAndMatcherConsistency_AndSevereErrorBlockingVsPatternMismatch()
    {
        // C02: Pattern with (?x) trailing comment without newline is rejected statically by Validator
        // rather than passing validation and throwing ArgumentException at runtime.
        var commentProfile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-comment",
                Name = "Inline Comment",
                Role = ManualFilenameRuleRole.Original,
                Pattern = "(?x)(?<lot_id>LOT1)_(?<test_stage>FT1)\\.csv # trailing comment"
            }
        ]);
        Assert.False(new ImportProfileValidator().Validate(commentProfile).IsValid);

        // C03 & C04: Multipart Original + multiple Retest rounds + Latest Retest + Mixed Retest rejection,
        // and severe error on latest Retest must block BuildImportPlan() rather than silently omitting it.
        var profile = CreateManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig",
                Name = "Orig Multipart",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_P(?<file_part>\d+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-num",
                Name = "Retest Numbered",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Numbered,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>[^_]+)_P(?<file_part>\d+)\.csv"
            },
            new ManualFilenameRule
            {
                Id = "rt-unnum",
                Name = "Retest Unnumbered",
                Role = ManualFilenameRuleRole.Retest,
                RetestSemantics = ManualRetestSemantics.Unnumbered,
                Pattern = @"(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_UNNUM_P(?<file_part>\d+)\.csv"
            }
        ]);

        var tempDir = Path.Combine(Path.GetTempPath(), $"yat-e03c-c03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var orig1 = Path.Combine(tempDir, "LOT1_FT1_P1.csv");
            var orig2 = Path.Combine(tempDir, "LOT1_FT1_P2.csv");
            var r1p1 = Path.Combine(tempDir, "LOT1_FT1_R1_P1.csv");
            var r1p2 = Path.Combine(tempDir, "LOT1_FT1_R1_P2.csv");
            var r2p1 = Path.Combine(tempDir, "LOT1_FT1_R2_P1.csv");
            var r2p2 = Path.Combine(tempDir, "LOT1_FT1_R2_P2.csv");
            var unrelatedMismatch = Path.Combine(tempDir, "README_NOTES.csv");
            var unsupportedExt = Path.Combine(tempDir, "NOTES.txt");
            foreach (var f in new[] { orig1, orig2, r1p1, r1p2, r2p1, r2p2, unrelatedMismatch, unsupportedExt })
            {
                File.WriteAllText(f, "header");
            }

            // Ordinary PatternMismatch & ExtensionNotAccepted do NOT block valid multipart plan.
            var normalDiscovery = new FtFileDiscoveryService().DiscoverFiles(
                profile,
                [orig1, orig2, r1p1, r1p2, r2p1, r2p2, unrelatedMismatch, unsupportedExt],
                TestContext.Current.CancellationToken);
            var normalPlan = new FtImportSelectionModel(normalDiscovery).BuildImportPlan();
            Assert.True(normalPlan.IsValid);
            var lot = Assert.Single(normalPlan.Plan!.Lots);
            Assert.Equal(2, lot.OriginalFiles.Count);
            Assert.Equal(2, lot.RetestRounds.Count);
            Assert.Equal(2, lot.LatestSelectedRetestRound);
            Assert.Equal(2, lot.RetestRounds[1].FileParts.Count);

            // Mixed numbered and unnumbered Retest is rejected.
            var unnum = Path.Combine(tempDir, "LOT1_FT1_UNNUM_P1.csv");
            File.WriteAllText(unnum, "header");
            var mixedDiscovery = new FtFileDiscoveryService().DiscoverFiles(
                profile,
                [orig1, r1p1, unnum],
                TestContext.Current.CancellationToken);
            var mixedPlan = new FtImportSelectionModel(mixedDiscovery).BuildImportPlan();
            Assert.False(mixedPlan.IsValid);
            Assert.Contains(mixedPlan.Errors, e => e.Code == FtImportDiagnosticCode.AmbiguousMixedRetestRounds);

            // Latest Retest encountering a severe error (InvalidNumericField on R0) must block BuildImportPlan.
            var severeLatestRetest = Path.Combine(tempDir, "LOT1_FT1_R0_P1.csv");
            File.WriteAllText(severeLatestRetest, "header");
            var severeDiscovery = new FtFileDiscoveryService().DiscoverFiles(
                profile,
                [orig1, r1p1, severeLatestRetest],
                TestContext.Current.CancellationToken);
            var severeFile = Assert.Single(severeDiscovery.Files, f => f.FileName == "LOT1_FT1_R0_P1.csv");
            Assert.False(severeFile.IsIdentified);
            Assert.Equal(FilenameMatchErrorCode.InvalidNumericField, severeFile.MatchErrorCode);

            var severePlan = new FtImportSelectionModel(severeDiscovery).BuildImportPlan();
            Assert.False(severePlan.IsValid);
            Assert.Contains(severePlan.Errors, e => e.Code == FtImportDiagnosticCode.FilenameMatchFailed);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
