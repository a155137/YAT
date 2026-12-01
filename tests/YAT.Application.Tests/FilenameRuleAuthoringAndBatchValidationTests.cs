using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class FilenameRuleAuthoringAndBatchValidationTests
{
    private readonly FilenameRuleCandidateGenerator _generator = new();
    private readonly FilenameBatchValidationService _batchValidator = new();
    private readonly FilenameRuleMatcher _matcher = new();

    private static VisualRoleSelection Select(VisualFilenameRole role, string stem, string value)
    {
        var idx = stem.IndexOf(value, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"'{value}' not found in '{stem}'");
        return new VisualRoleSelection(role, idx, value.Length, value);
    }

    private static VisualRoleSelection SelectLast(VisualFilenameRole role, string stem, string value)
    {
        var idx = stem.LastIndexOf(value, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"'{value}' not found in '{stem}'");
        return new VisualRoleSelection(role, idx, value.Length, value);
    }

    private static VisualRoleSelection SelectAt(string stem, VisualFilenameRole role, string anchor, string value)
    {
        var anchorIdx = stem.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(anchorIdx >= 0, $"'{anchor}' not found in '{stem}'");
        var localIdx = anchor.IndexOf(value, StringComparison.Ordinal);
        Assert.True(localIdx >= 0, $"'{value}' not found in '{anchor}'");
        return new VisualRoleSelection(role, anchorIdx + localIdx, value.Length, value);
    }

    private static ImportProfile ProfileWithRules(FilenameRuleSet rules) => new()
    {
        Id = Guid.Parse("99999999-1111-2222-3333-444444444444"),
        Name = "FT_E01B_Test",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = rules,
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" }
        },
        BinRules = new BinRuleSet { GoodBins = ["1"], NonRetestFailBins = ["2"] },
        MissingValueRules = new MissingValueRuleSet { Markers = [""], Policy = MissingValuePolicy.UseMissing }
    };

    [Fact]
    public void GroupA_GeneratesBoundaryCandidateHandlingOptionalPrefixDotsHyphensAndCompoundExtensions()
    {
        const string primary = "X000AA-Z999.20260101010101.B00-0000_TST0000ZZ1_F1_1_20260101000000_20260102000000.Reg.zip";
        const string stem = "X000AA-Z999.20260101010101.B00-0000_TST0000ZZ1_F1_1_20260101000000_20260102000000";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = primary,
            Selections =
            [
                Select(VisualFilenameRole.LotId, stem, "B00-0000"),
                Select(VisualFilenameRole.TestStage, stem, "F1")
            ],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip", ".Reg"],
                SegmentDelimiters = ['_', '.'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule { RetestMarker = "R" }
            },
            AllowOptionalPrefix = true
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var boundary = result.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
        var profile = ProfileWithRules(boundary.RuleSet);

        var validation = _batchValidator.Validate(profile,
        [
            new("X000AA-Z999.20260101010101.B00-0000_TST0000ZZ1_F1_1_20260101000000_20260102000000.Reg.zip", "B00-0000", "F1"),
            new("X000AA-Z998.20260103020202.C00-0001_TST0001ZZ1_FA_1_20260103000000_20260104000000.Reg.zip", "C00-0001", "FA"),
            new("X000AA-Z997.20260105030303.D00-0002_TST0002ZZ1_F1Q2_1_20260105000000_20260106000000.Reg.zip", "D00-0002", "F1Q2"),
            new("X000AA-Z996.20260107040404.E00-0003_TST0003ZZ1_F2_1_20260107000000_20260108000000.Reg.zip", "E00-0003", "F2"),
            new("F00-0004_TST0004ZZ1_FT_1_20260109000000_20260110000000.Reg.zip", "F00-0004", "FT"),
            new("G00-0005_TST0005ZZ1_F1_1_20260111000000_20260112000000.Reg.zip", "G00-0005", "F1"),
            new("E320BD-C232.20260714170636.WHP123.00-3318_TQ700JUAA1_F1_1_20260713035133_20260714170311.Reg", "WHP123.00-3318", "F1")
        ]);

        Assert.Equal(7, validation.TotalCount);
        Assert.Equal(7, validation.ExtractedCount);
        Assert.Equal(7, validation.ExpectedMatchedCount);
        Assert.Equal(0, validation.FailedCount);
    }

    [Fact]
    public void GroupB_GeneratesBoundaryCandidateWithOverlappingRetestRoleAndOptionalMiddleSegment()
    {
        const string primary = "A00-0005_EQ0001-FT1-RT1-7D001.csv";
        const string stem = "A00-0005_EQ0001-FT1-RT1-7D001";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = primary,
            Selections =
            [
                Select(VisualFilenameRole.LotId, stem, "A00-0005"),
                Select(VisualFilenameRole.TestStage, stem, "FT1"),
                Select(VisualFilenameRole.RetestRole, stem, "RT1"),
                SelectAt(stem, VisualFilenameRole.RetestRound, "RT1", "1")
            ],
            AllowOptionalRetestSegment = true
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var boundary = result.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
        var profile = ProfileWithRules(boundary.RuleSet);

        var validation = _batchValidator.Validate(profile,
        [
            new("A00-0005_EQ0001-FT1-7D001.csv", "A00-0005", "FT1", FtTestRole.Original),
            new("A00-0005_EQ0001-FT1-RT1-7D001.csv", "A00-0005", "FT1", FtTestRole.Retest, 1),
            new("A00-0005_EQ0001-FT1-RT2-7D001.csv", "A00-0005", "FT1", FtTestRole.Retest, 2),
            new("B00-0006_EQ0002-EQ1-7D002.csv", "B00-0006", "EQ1", FtTestRole.Original)
        ]);

        Assert.Equal(4, validation.ExtractedCount);
        Assert.Equal(4, validation.ExpectedMatchedCount);
        Assert.All(validation.Entries, e => Assert.Null(e.FilePart));
    }

    [Fact]
    public void GroupC_GeneratesBoundaryCandidateHandlingHyphenInsideLotIdAndOptionalRetestSegment()
    {
        const string primary = "A00-0005-FT1-RT1-7D001.csv";
        const string stem = "A00-0005-FT1-RT1-7D001";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = primary,
            Selections =
            [
                Select(VisualFilenameRole.LotId, stem, "A00-0005"),
                Select(VisualFilenameRole.TestStage, stem, "FT1"),
                Select(VisualFilenameRole.RetestRole, stem, "RT1"),
                SelectAt(stem, VisualFilenameRole.RetestRound, "RT1", "1")
            ],
            AllowOptionalRetestSegment = true
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var boundary = result.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
        var profile = ProfileWithRules(boundary.RuleSet);

        var validation = _batchValidator.Validate(profile,
        [
            new("A00-0005-FT1-7D001.csv", "A00-0005", "FT1", FtTestRole.Original),
            new("A00-0005-FT1-RT1-7D001.csv", "A00-0005", "FT1", FtTestRole.Retest, 1),
            new("A00-0005-FT1-RT2-7D001.csv", "A00-0005", "FT1", FtTestRole.Retest, 2),
            new("B00-0006-EQ1-7D002.csv", "B00-0006", "EQ1", FtTestRole.Original)
        ]);

        Assert.Equal(4, validation.ExtractedCount);
        Assert.Equal(4, validation.ExpectedMatchedCount);
    }

    [Fact]
    public void CandidateRanking_PrefersStructuredBoundaryWhenAppropriate_AndDeterministicallyOrdersCandidates()
    {
        const string primary = "LOTA_F1_1.csv";
        const string stem = "LOTA_F1_1";

        var req = new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = primary,
            Selections =
            [
                Select(VisualFilenameRole.LotId, stem, "LOTA"),
                Select(VisualFilenameRole.TestStage, stem, "F1"),
                SelectLast(VisualFilenameRole.FilePart, stem, "1")
            ],
            PreferredDelimiters = ['_'],
            RetestMarker = "R"
        };

        var r1 = _generator.Generate(req);
        var r2 = _generator.Generate(req);

        Assert.True(r1.IsSuccess);
        Assert.Equal(FilenameRuleCandidateKind.StructuredBoundary, r1.Candidates[0].Kind);
        Assert.Equal(r1.Candidates.Select(c => c.Id), r2.Candidates.Select(c => c.Id));
        Assert.Equal(
            r1.Candidates.Select(c => c.RuleSet.AdvancedRegexPattern),
            r2.Candidates.Select(c => c.RuleSet.AdvancedRegexPattern));
        Assert.Contains(r1.Candidates, c => c.Kind == FilenameRuleCandidateKind.FixedPositionFallback);
    }

    [Fact]
    public void BatchValidation_DistinguishesExtractionSuccessFromExpectedValueMismatches_AndHandlesInvalidCases()
    {
        var profile = FilenameRuleMatcherTests.CreateStructuredRepresentativeProfile();

        // Missing expected values -> ExpectedValuesMatched must be null (do not claim semantic correctness).
        var noExpected = _batchValidator.Validate(profile,
        [
            new("E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip")
        ]);
        Assert.Equal(1, noExpected.ExtractedCount);
        Assert.Equal(0, noExpected.ExpectedCheckedCount);
        Assert.Null(noExpected.Entries[0].ExpectedValuesMatched);

        // Wrong expected values & non-matching filename
        var mixed = _batchValidator.Validate(profile,
        [
            new("E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip",
                ExpectedLotId: "WRONG_LOT",
                ExpectedTestStage: "F2"),
            new("NON_EXISTENT_BAD_FILE.txt", ExpectedLotId: "X")
        ]);

        Assert.Equal(1, mixed.ExtractedCount);
        Assert.Equal(1, mixed.FailedCount);
        Assert.Equal(2, mixed.ExpectedCheckedCount);
        Assert.Equal(0, mixed.ExpectedMatchedCount);
        Assert.Equal(2, mixed.ExpectedMismatchedCount);
        Assert.False(mixed.Entries[0].ExpectedValuesMatched);
        Assert.Equal(2, mixed.Entries[0].Mismatches.Count);
        Assert.False(mixed.Entries[1].ExtractionSucceeded);
        Assert.False(mixed.Entries[1].ExpectedValuesMatched);
    }

    [Fact]
    public void CandidateGeneration_EscapesRegexMetacharacters_RejectsMissingRequiredRoles_AndHandlesRegexTimeout()
    {
        // Missing required role -> failure
        var missingRole = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "LOTA_F1.csv",
            Selections = [new VisualRoleSelection(VisualFilenameRole.LotId, 0, 4, "LOTA")]
        });
        Assert.False(missingRole.IsSuccess);

        // Regex metacharacters in prefix/delimiter: "(v1)+[a]"
        const string metaFile = "PRE(v1)+[a]_LOT1_FT1_01.csv";
        const string metaStem = "PRE(v1)+[a]_LOT1_FT1_01";
        var metaRes = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = metaFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, metaStem, "LOT1"),
                Select(VisualFilenameRole.TestStage, metaStem, "FT1")
            ],
            AllowOptionalPrefix = false
        });
        Assert.True(metaRes.IsSuccess, metaRes.ErrorMessage);
        Assert.Equal("LOT1", metaRes.Candidates[0].PrimaryPreview!.LotId);
        Assert.Equal("FT1", metaRes.Candidates[0].PrimaryPreview!.TestStage);

        // Regex timeout safety on catastrophic backtracking pattern
        var slowMatcher = new FilenameRuleMatcher(TimeSpan.FromMilliseconds(20));
        var slowProfile = ProfileWithRules(new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = ['_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
            Retest = new FilenameRetestRule { RetestMarker = "R" },
            AdvancedRegexPattern = @"^(?<lot_id>(a+)+)_(?<test_stage>F\d+)(?<retest>)$"
        });
        var timeoutRes = slowMatcher.Match(slowProfile, new string('a', 35) + "_X.csv");
        Assert.False(timeoutRes.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.RegexTimeout, timeoutRes.ErrorCode);
    }

    [Fact]
    public void GeneratedCandidate_IntegratesEndToEndWithFtFileDiscoveryService()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01b-disc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "A00-0005-FT1-7D001.csv"), "UNIT,BIN,V\n1,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "A00-0005-FT1-RT1-7D001.csv"), "UNIT,BIN,V\n1,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "B00-0006-EQ1-7D002.csv"), "UNIT,BIN,V\n1,1,1.0\n");

            const string stem = "A00-0005-FT1-RT1-7D001";
            var gen = _generator.Generate(new FilenameCandidateGenerationRequest
            {
                PrimarySampleFileName = stem + ".csv",
                Selections =
                [
                    Select(VisualFilenameRole.LotId, stem, "A00-0005"),
                    Select(VisualFilenameRole.TestStage, stem, "FT1"),
                    Select(VisualFilenameRole.RetestRole, stem, "RT1"),
                    SelectAt(stem, VisualFilenameRole.RetestRound, "RT1", "1")
                ]
            });
            Assert.True(gen.IsSuccess);
            var profile = ProfileWithRules(gen.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex).RuleSet);

            var discovery = new FtFileDiscoveryService(_matcher);
            var result = discovery.DiscoverFolder(profile, dir, Token);
            Assert.Equal(3, result.Files.Count);
            Assert.All(result.Files, f => Assert.True(f.IsIdentified));
            Assert.Equal(2, result.Files.Select(f => f.Match!.LotId).Distinct(StringComparer.Ordinal).Count());
            Assert.Contains(result.Files, f => f.Match!.LotId == "A00-0005" && f.Match.TestRole == FtTestRole.Original);
            Assert.Contains(result.Files, f => f.Match!.LotId == "A00-0005" && f.Match.TestRole == FtTestRole.Retest && f.Match.RetestRound == 1);
            Assert.Contains(result.Files, f => f.Match!.LotId == "B00-0006" && f.Match.TestRole == FtTestRole.Original);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ExistingRulePreservation_PreservesStructuredRoles_AndRejectsUnsafePartialConversionWithDiagnostics()
    {
        var existingStructured = FilenameRuleMatcherTests.CreateStructuredRepresentativeProfile().FilenameRules;
        const string sample = "E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911.Reg.zip";
        const string stem = "E320BD-262.20261123111219.XXX123.1-6846_TQB01RXAA1_F1_1_20261122171516_20261123110911";

        // 1. Updating only LotId on an existing Structured profile preserves TestStage, Retest, FilePart, and extensions.
        var partialStructured = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = sample,
            Selections = [Select(VisualFilenameRole.LotId, stem, "TQB01RXAA1")],
            ExistingRules = existingStructured
        });

        Assert.True(partialStructured.IsSuccess, partialStructured.ErrorMessage);
        var preserved = partialStructured.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.StructuredBoundary);
        Assert.Equal(FilenameRuleMode.Structured, preserved.RuleSet.Mode);
        Assert.Equal(existingStructured.TestStage, preserved.RuleSet.TestStage);
        Assert.Equal(existingStructured.FilePart, preserved.RuleSet.FilePart);
        Assert.Equal(existingStructured.Retest, preserved.RuleSet.Retest);
        Assert.Contains(".Reg.zip", preserved.RuleSet.AcceptedExtensions);

        // 2. Partial update on an existing Regex profile cannot silently fall back to placeholder fields.
        var existingRegex = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv"],
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = ['_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            Retest = new FilenameRetestRule { OriginalToken = "ORG", RetestMarker = "RT" },
            AdvancedRegexPattern = @"^(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>[A-Za-z0-9]+)(?<retest>)$"
        };

        var partialRegex = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "LOTA_F1.csv",
            Selections = [new VisualRoleSelection(VisualFilenameRole.LotId, 0, 4, "LOTA")],
            ExistingRules = existingRegex
        });

        Assert.False(partialRegex.IsSuccess);
        Assert.NotEmpty(partialRegex.Diagnostics);

        // 3. Cross-delimiter partial selection on an existing Structured profile fails explicitly instead of dropping TestStage.
        var crossDelimPartial = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "A00-0005_FT1_1.csv",
            Selections = [new VisualRoleSelection(VisualFilenameRole.LotId, 0, 8, "A00-0005")],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_', '-'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule { RetestMarker = "R" }
            }
        });

        Assert.False(crossDelimPartial.IsSuccess);
        Assert.NotEmpty(crossDelimPartial.Diagnostics);
    }

    [Fact]
    public void OriginalRetestSafety_MalformedRetestOrExtraSegments_NeverSilentlyBecomeOriginal()
    {
        // Group B configured structure
        const string groupBStem = "A00-0005_EQ0001-FT1-RT1-7D001";
        var groupBGen = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = groupBStem + ".csv",
            Selections =
            [
                Select(VisualFilenameRole.LotId, groupBStem, "A00-0005"),
                Select(VisualFilenameRole.TestStage, groupBStem, "FT1"),
                Select(VisualFilenameRole.RetestRole, groupBStem, "RT1"),
                SelectAt(groupBStem, VisualFilenameRole.RetestRound, "RT1", "1")
            ],
            AllowOptionalRetestSegment = true
        });
        Assert.True(groupBGen.IsSuccess);
        var groupBProfile = ProfileWithRules(groupBGen.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex).RuleSet);

        var groupBNegatives = _batchValidator.Validate(groupBProfile,
        [
            new("A00-0005_EQ0001-FT1-RT-7D001.csv"),          // missing retest round
            new("A00-0005_EQ0001-FT1-RTx-7D001.csv"),         // non-numeric retest round
            new("A00-0005_EQ0001-FT1-RT1-RT2-7D001.csv"),     // multiple conflicting retest segments
            new("A00-0005_EQ0001-FT1-EXTRA-7D001.csv"),       // unexpected extra segment
            new("A00-0005_EQ0001-FT1.csv")                    // invalid Original structure (missing tail segment)
        ]);
        Assert.Equal(0, groupBNegatives.ExtractedCount);
        Assert.Equal(5, groupBNegatives.FailedCount);
        Assert.All(groupBNegatives.Entries, e => Assert.False(e.ExtractionSucceeded));

        // Group C configured structure
        const string groupCStem = "A00-0005-FT1-RT1-7D001";
        var groupCGen = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = groupCStem + ".csv",
            Selections =
            [
                Select(VisualFilenameRole.LotId, groupCStem, "A00-0005"),
                Select(VisualFilenameRole.TestStage, groupCStem, "FT1"),
                Select(VisualFilenameRole.RetestRole, groupCStem, "RT1"),
                SelectAt(groupCStem, VisualFilenameRole.RetestRound, "RT1", "1")
            ],
            AllowOptionalRetestSegment = true
        });
        Assert.True(groupCGen.IsSuccess);
        var groupCProfile = ProfileWithRules(groupCGen.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex).RuleSet);

        var groupCNegatives = _batchValidator.Validate(groupCProfile,
        [
            new("A00-0005-FT1-RT-7D001.csv"),
            new("A00-0005-FT1-RTx-7D001.csv"),
            new("A00-0005-FT1-RT1-RT2-7D001.csv"),
            new("A00-0005-FT1-RT1-EXTRA-7D001.csv"),
            new("A00-0005-FT1-Original-7D001.csv")
        ]);
        Assert.Equal(0, groupCNegatives.ExtractedCount);
        Assert.Equal(5, groupCNegatives.FailedCount);
        Assert.All(groupCNegatives.Entries, e => Assert.False(e.ExtractionSucceeded));
    }

    [Fact]
    public void Generalization_HandlesUnseenVariableLengthFieldsOptionalSegmentsAndCompoundExtensions()
    {
        const string primaryStem = "PRE01_LOT12_FT1_RT1_01";
        var gen = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = primaryStem + ".Reg",
            Selections =
            [
                Select(VisualFilenameRole.LotId, primaryStem, "LOT12"),
                Select(VisualFilenameRole.TestStage, primaryStem, "FT1"),
                Select(VisualFilenameRole.RetestRole, primaryStem, "RT1"),
                SelectAt(primaryStem, VisualFilenameRole.RetestRound, "RT1", "1"),
                SelectLast(VisualFilenameRole.FilePart, primaryStem, "01")
            ],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg", ".Reg.zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule { RetestMarker = "RT" }
            },
            AllowOptionalPrefix = true,
            AllowOptionalRetestSegment = true
        });

        Assert.True(gen.IsSuccess, gen.ErrorMessage);
        var boundary = gen.Candidates.First(c => c.Kind == FilenameRuleCandidateKind.BoundaryRegex);
        var profile = ProfileWithRules(boundary.RuleSet);

        var unseenValidation = _batchValidator.Validate(profile,
        [
            new("LOT99887766_FINALTEST2_0007.Reg.zip", "LOT99887766", "FINALTEST2", FtTestRole.Original, null, 7),
            new("PREFIX9999_LOT99887766_FINALTEST2_RT12_15.Reg", "LOT99887766", "FINALTEST2", FtTestRole.Retest, 12, 15)
        ]);

        Assert.Equal(2, unseenValidation.ExtractedCount);
        Assert.Equal(2, unseenValidation.ExpectedMatchedCount);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
