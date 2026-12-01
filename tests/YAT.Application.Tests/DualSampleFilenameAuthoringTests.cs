using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class DualSampleFilenameAuthoringTests
{
    private readonly FilenameRuleCandidateGenerator _generator = new();
    private readonly FilenameBatchValidationService _batchValidator = new();
    private readonly FilenameRuleMatcher _matcher = new();
    private readonly ImportProfileValidator _validator = new();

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

    private static ImportProfile ProfileWithRules(FilenameRuleSet rules, int? schemaVersion = null) => new()
    {
        Id = Guid.Parse("88888888-1111-2222-3333-444444444444"),
        Name = "FT_E01D1_Test",
        SchemaVersion = schemaVersion ?? (rules.RequiresSchemaV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1),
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
    public void CaseA_DifferentStructuresAndUnnumberedRetest_GeneratesV2DualBranchWithStagePrefixMapping()
    {
        const string origFile = "0110_AAAA.01-0051_F1_1.Reg";
        const string origStem = "0110_AAAA.01-0051_F1_1";
        const string retestFile = "553790_AAAA.01-0051_R1.Reg";
        const string retestStem = "553790_AAAA.01-0051_R1";

        // 1. Unconfirmed initial generation suggests Prefix R -> F and marks confirmation required.
        var unconfirmed = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "AAAA.01-0051"),
                Select(VisualFilenameRole.TestStage, origStem, "F1"),
                SelectLast(VisualFilenameRole.FilePart, origStem, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "AAAA.01-0051"),
                    Select(VisualFilenameRole.TestStage, retestStem, "R1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_']
        });

        Assert.True(unconfirmed.IsSuccess, unconfirmed.ErrorMessage);
        var suggestedCand = unconfirmed.Candidates[0];
        Assert.True(suggestedCand.RequiresStageMappingConfirmation);
        Assert.NotNull(suggestedCand.SuggestedStageMappings);
        Assert.Single(suggestedCand.SuggestedStageMappings!);
        Assert.Equal(FilenameStageMappingKind.Prefix, suggestedCand.SuggestedStageMappings![0].Kind);
        Assert.Equal("R", suggestedCand.SuggestedStageMappings[0].RetestStage);
        Assert.Equal("F", suggestedCand.SuggestedStageMappings[0].CanonicalStage);
        Assert.Equal(ImportProfile.SchemaVersionV2, suggestedCand.RequiredSchemaVersion);

        // 2. Explicitly confirmed mapping produces ready-to-apply V2 rule.
        var confirmed = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "AAAA.01-0051"),
                Select(VisualFilenameRole.TestStage, origStem, "F1"),
                SelectLast(VisualFilenameRole.FilePart, origStem, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "AAAA.01-0051"),
                    Select(VisualFilenameRole.TestStage, retestStem, "R1")
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings = suggestedCand.SuggestedStageMappings,
            PreferredDelimiters = ['_']
        });

        Assert.True(confirmed.IsSuccess, confirmed.ErrorMessage);
        var cand = confirmed.Candidates[0];
        Assert.False(cand.RequiresStageMappingConfirmation);
        Assert.Equal(ImportProfile.SchemaVersionV2, cand.RequiredSchemaVersion);
        Assert.Equal("AAAA.01-0051", cand.PrimaryPreview!.LotId);
        Assert.Equal("F1", cand.PrimaryPreview.TestStage);
        Assert.Equal(FtTestRole.Original, cand.PrimaryPreview.TestRole);
        Assert.Null(cand.PrimaryPreview.RetestRound);
        Assert.Equal(1, cand.PrimaryPreview.FilePart);

        Assert.NotNull(cand.RetestPreview);
        Assert.Equal("AAAA.01-0051", cand.RetestPreview!.LotId);
        Assert.Equal("F1", cand.RetestPreview.TestStage);
        Assert.Equal(FtTestRole.Retest, cand.RetestPreview.TestRole);
        Assert.Null(cand.RetestPreview.RetestRound);
        Assert.Null(cand.RetestPreview.FilePart);

        // 3. Validate unseen R2->F2, R3->F3, F2, F3 and malformed negatives.
        var profile = ProfileWithRules(cand.RuleSet, cand.RequiredSchemaVersion);
        var batch = _batchValidator.Validate(profile,
        [
            new("0110_AAAA.01-0051_F1_1.Reg", "AAAA.01-0051", "F1", FtTestRole.Original, null, 1),
            new("553790_AAAA.01-0051_R1.Reg", "AAAA.01-0051", "F1", FtTestRole.Retest, null, null),
            new("0110_AAAA.01-0051_F2_1.Reg", "AAAA.01-0051", "F2", FtTestRole.Original, null, 1),
            new("553790_AAAA.01-0051_R2.Reg", "AAAA.01-0051", "F2", FtTestRole.Retest, null, null),
            new("0110_AAAA.01-0051_F3_1.Reg", "AAAA.01-0051", "F3", FtTestRole.Original, null, 1),
            new("553790_AAAA.01-0051_R3.Reg", "AAAA.01-0051", "F3", FtTestRole.Retest, null, null),
            new("553790_AAAA.01-0051_R.Reg"),         // missing stage suffix
            new("553790_AAAA.01-0051_X1.Reg"),        // unknown stage prefix
            new("0110_AAAA.01-0051_F1_1_EXTRA.Reg"),  // unexpected extra segment
            new("0110_AAAA.01-0051_R1_1.Reg"),        // retest stage in Original 4-segment shape must not become Original
            new("0110_AAAA.01-0051_X1_1.Reg"),        // unexpected stage prefix in Original shape
            new("553790_AAAA.01-0051_R1A.Reg"),       // unexpected non-digit suffix
            new("553790_AAAA.01-0051_RT1.Reg")        // malformed retest marker
        ]);

        Assert.Equal(6, batch.ExtractedCount);
        Assert.Equal(6, batch.ExpectedMatchedCount);
        Assert.Equal(7, batch.FailedCount);
        for (var i = 6; i < 13; i++)
        {
            Assert.False(batch.Entries[i].ExtractionSucceeded);
        }

        // 4. Do not infer FilePart if not explicitly selected on Original.
        var withoutFilePart = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "AAAA.01-0051"),
                Select(VisualFilenameRole.TestStage, origStem, "F1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "AAAA.01-0051"),
                    Select(VisualFilenameRole.TestStage, retestStem, "R1")
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings = suggestedCand.SuggestedStageMappings,
            PreferredDelimiters = ['_']
        });
        Assert.True(withoutFilePart.IsSuccess, withoutFilePart.ErrorMessage);
        Assert.Null(withoutFilePart.Candidates[0].PrimaryPreview!.FilePart);
    }

    [Fact]
    public void CaseB_NumberedRetest_StaysV1AndPreservesLatestRoundRetention()
    {
        const string origFile = "LOT01_FT1.csv";
        const string origStem = "LOT01_FT1";
        const string retestFile = "LOT99_FT1_RT1.csv"; // deliberately different LotId to verify no shared-LotId assumption
        const string retestStem = "LOT99_FT1_RT1";

        var gen = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "LOT01"),
                Select(VisualFilenameRole.TestStage, origStem, "FT1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "LOT99"),
                    Select(VisualFilenameRole.TestStage, retestStem, "FT1"),
                    SelectLast(VisualFilenameRole.RetestRound, retestStem, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_']
        });

        Assert.True(gen.IsSuccess, gen.ErrorMessage);
        var cand = gen.Candidates[0];
        Assert.Equal(ImportProfile.SchemaVersionV1, cand.RequiredSchemaVersion);
        Assert.False(cand.RequiresStageMappingConfirmation);

        var profile = ProfileWithRules(cand.RuleSet, cand.RequiredSchemaVersion);
        var batch = _batchValidator.Validate(profile,
        [
            new("LOT01_FT1.csv", "LOT01", "FT1", FtTestRole.Original, null, null),
            new("LOT01_FT1_RT1.csv", "LOT01", "FT1", FtTestRole.Retest, 1, null),
            new("LOT01_FT1_RT2.csv", "LOT01", "FT1", FtTestRole.Retest, 2, null),
            new("LOT01_FT1_RT3.csv", "LOT01", "FT1", FtTestRole.Retest, 3, null),
            new("LOT01_FT1_RT.csv"),
            new("LOT01_FT1_RTx.csv"),
            new("LOT01_FT1_RT1_RT2.csv")
        ]);

        Assert.Equal(4, batch.ExtractedCount);
        Assert.Equal(4, batch.ExpectedMatchedCount);
        Assert.Equal(3, batch.FailedCount);
    }

    [Fact]
    public void TestStageMapping_ExactPrecedenceLongestPrefixSinglePassCaseSensitiveAndRetestOnly()
    {
        var mappings = new[]
        {
            new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "R", CanonicalStage = "F" },
            new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "RT_", CanonicalStage = "FT_" },
            new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT_HOT", CanonicalStage = "FT_SPECIAL" },
            new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "F", CanonicalStage = "G" }
        };

        // Exact takes precedence over Prefix
        Assert.Equal("FT_SPECIAL", FilenameRuleMatcher.ApplyRetestStageMapping("RT_HOT", FtTestRole.Retest, true, mappings));
        // Longest prefix takes precedence
        Assert.Equal("FT_COLD", FilenameRuleMatcher.ApplyRetestStageMapping("RT_COLD", FtTestRole.Retest, true, mappings));
        // Single-pass: R1 -> F1 (must NOT recursively map F1 -> G1)
        Assert.Equal("F1", FilenameRuleMatcher.ApplyRetestStageMapping("R1", FtTestRole.Retest, true, mappings));
        // Non-empty remaining suffix required: bare "R" is NOT mapped
        Assert.Equal("R", FilenameRuleMatcher.ApplyRetestStageMapping("R", FtTestRole.Retest, true, mappings));
        // Case-sensitive: "r1" is NOT mapped
        Assert.Equal("r1", FilenameRuleMatcher.ApplyRetestStageMapping("r1", FtTestRole.Retest, true, mappings));
        // Retest only: Original is never transformed
        Assert.Equal("RT_HOT", FilenameRuleMatcher.ApplyRetestStageMapping("RT_HOT", FtTestRole.Original, true, mappings));
    }

    [Fact]
    public void NegativeAndSchemaV2Enforcement_RejectsAmbiguousBranchesBadMappingsAndV1Downgrades()
    {
        // 1. Ambiguous / structurally indistinguishable branches must be rejected.
        var ambiguous = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "LOT1_FT1.csv",
            Selections =
            [
                Select(VisualFilenameRole.LotId, "LOT1_FT1", "LOT1"),
                Select(VisualFilenameRole.TestStage, "LOT1_FT1", "FT1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                "LOT2_FT1.csv",
                [
                    Select(VisualFilenameRole.LotId, "LOT2_FT1", "LOT2"),
                    Select(VisualFilenameRole.TestStage, "LOT2_FT1", "FT1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_']
        });
        Assert.False(ambiguous.IsSuccess);
        Assert.NotEmpty(ambiguous.Diagnostics);

        // 2. RetestRound on Original sample is rejected.
        var origRound = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "LOT1_FT1_1.csv",
            Selections =
            [
                Select(VisualFilenameRole.LotId, "LOT1_FT1_1", "LOT1"),
                Select(VisualFilenameRole.TestStage, "LOT1_FT1_1", "FT1"),
                SelectLast(VisualFilenameRole.RetestRound, "LOT1_FT1_1", "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                "LOT1_FT1_RT1.csv",
                [
                    Select(VisualFilenameRole.LotId, "LOT1_FT1_RT1", "LOT1"),
                    Select(VisualFilenameRole.TestStage, "LOT1_FT1_RT1", "FT1")
                ])
        });
        Assert.False(origRound.IsSuccess);

        // 3. Mismatched confirmed stage mapping is rejected.
        var badMap = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = "0110_AAAA_F1_1.Reg",
            Selections =
            [
                Select(VisualFilenameRole.LotId, "0110_AAAA_F1_1", "AAAA"),
                Select(VisualFilenameRole.TestStage, "0110_AAAA_F1_1", "F1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                "553790_AAAA_R1.Reg",
                [
                    Select(VisualFilenameRole.LotId, "553790_AAAA_R1", "AAAA"),
                    Select(VisualFilenameRole.TestStage, "553790_AAAA_R1", "R1")
                ]),
            ConfirmedStageMappings = [new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "R1", CanonicalStage = "WRONG" }]
        });
        Assert.False(badMap.IsSuccess);

        // 4. V1 profile declaring V2 capabilities is rejected at validator & matcher boundaries.
        var v2Rules = new FilenameRuleSet
        {
            AcceptedExtensions = [".Reg"],
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = ['_'],
            LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
            Retest = new FilenameRetestRule { RetestMarker = "R", AllowUnnumberedRegexRetest = true },
            AdvancedRegexPattern = @"^(?<lot_id>[^_]+)_(?<test_stage>(?<retest>R)\d+)$",
            RetestStageMappings = [new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "R", CanonicalStage = "F" }]
        };
        var downgradedV1 = ProfileWithRules(v2Rules, schemaVersion: ImportProfile.SchemaVersionV1);
        var valRes = _validator.Validate(downgradedV1);
        Assert.False(valRes.IsValid);
        Assert.Contains(valRes.Errors, e => e.Code == ImportProfileValidationCode.UnsupportedSchemaVersion);

        var matchRes = _matcher.Match(downgradedV1, "LOT1_R1.Reg");
        Assert.False(matchRes.IsSuccess);
        Assert.Equal(FilenameMatchErrorCode.InvalidProfile, matchRes.ErrorCode);

        // 5. Conflicting/duplicate and self-mapping entries rejected.
        var duplicateMapProfile = ProfileWithRules(v2Rules with
        {
            RetestStageMappings =
            [
                new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "R1", CanonicalStage = "F1" },
                new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "R1", CanonicalStage = "F2" }
            ]
        }, schemaVersion: ImportProfile.SchemaVersionV2);
        Assert.False(_validator.Validate(duplicateMapProfile).IsValid);
    }

    [Fact]
    public void EndToEndFtDiscoveryAndRetention_GroupsByCanonicalStageAndPreservesUnnumberedAndNumberedSemantics()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d1-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Case A files spanning F1/R1, F2/R2, F3/R3
            string[] caseAFiles =
            [
                "0110_AAAA.01-0051_F1_1.Reg",
                "553790_AAAA.01-0051_R1.Reg",
                "0110_AAAA.01-0051_F2_1.Reg",
                "553790_AAAA.01-0051_R2.Reg",
                "553790_AAAA.01-0051_R3.Reg"
            ];
            foreach (var f in caseAFiles)
            {
                File.WriteAllText(Path.Combine(dir, f), "UNIT,BIN,V\n1,1,1.0\n");
            }

            var genA = _generator.Generate(new FilenameCandidateGenerationRequest
            {
                PrimarySampleFileName = "0110_AAAA.01-0051_F1_1.Reg",
                Selections =
                [
                    Select(VisualFilenameRole.LotId, "0110_AAAA.01-0051_F1_1", "AAAA.01-0051"),
                    Select(VisualFilenameRole.TestStage, "0110_AAAA.01-0051_F1_1", "F1"),
                    SelectLast(VisualFilenameRole.FilePart, "0110_AAAA.01-0051_F1_1", "1")
                ],
                RetestSample = new AnnotatedSampleFilename(
                    "553790_AAAA.01-0051_R1.Reg",
                    [
                        Select(VisualFilenameRole.LotId, "553790_AAAA.01-0051_R1", "AAAA.01-0051"),
                        Select(VisualFilenameRole.TestStage, "553790_AAAA.01-0051_R1", "R1")
                    ]),
                ConfirmedStageMappings = [new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "R", CanonicalStage = "F" }],
                PreferredDelimiters = ['_']
            });
            Assert.True(genA.IsSuccess, genA.ErrorMessage);

            var profileA = ProfileWithRules(genA.Candidates[0].RuleSet, genA.Candidates[0].RequiredSchemaVersion);
            var discovery = new FtFileDiscoveryService(_matcher, _validator);
            var resultA = discovery.DiscoverFolder(profileA, dir, TestContext.Current.CancellationToken);

            Assert.Equal(5, resultA.Files.Count);
            Assert.All(resultA.Files, f => Assert.True(f.IsIdentified));
            Assert.Single(resultA.LotGroups);
            var lotGroup = resultA.LotGroups[0];
            Assert.Equal("AAAA.01-0051", lotGroup.LotId);

            // F1, F2, F3 must remain 3 independent canonical stages (never merged across stages).
            Assert.Equal(["F1", "F2", "F3"], lotGroup.Stages.Select(s => s.TestStage).ToArray());

            var f1Stage = lotGroup.Stages.Single(s => s.TestStage == "F1");
            Assert.Single(f1Stage.OriginalFiles);
            Assert.Single(f1Stage.RetestRounds);
            Assert.Null(f1Stage.RetestRounds[0].RetestRound);

            // Verify FtImportSelectionModel + FtBinRetentionPolicyResolver for F1 (UnnumberedGroup)
            var selectionModel = new FtImportSelectionModel(resultA);
            selectionModel.SelectOnlyStage("F1");
            var planRes = selectionModel.BuildImportPlan();
            Assert.True(planRes.IsValid);
            var plannedLot = planRes.Plan!.Lots.Single();
            Assert.Equal("F1", plannedLot.TestStage);
            Assert.Equal(FtLatestRetestKind.UnnumberedGroup, plannedLot.LatestRetestKind);

            var retainAll = FtSourceBinRetentionPolicy.CreateRetainAll();
            var filtered = FtSourceBinRetentionPolicy.CreateFiltered(profileA.BinRules);
            var origPolicy = FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.OriginalFiles[0], retainAll, filtered);
            var retestPolicy = FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds[0].Files[0], retainAll, filtered);
            Assert.Same(filtered, origPolicy);
            Assert.Same(retainAll, retestPolicy);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EndToEndFtDiscoveryAndRetention_CaseBNumberedRoundsMultiPartAndMixedRejection()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d1-caseb-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string[] files =
            [
                "LOT01_FT1.csv",
                "LOT01_FT1_RT1.csv",
                "LOT01_FT1_RT2.csv",
                "LOT01_FT1_RT3.csv"
            ];
            foreach (var f in files)
            {
                File.WriteAllText(Path.Combine(dir, f), "UNIT,BIN,V\n1,1,1.0\n");
            }

            var genB = _generator.Generate(new FilenameCandidateGenerationRequest
            {
                PrimarySampleFileName = "LOT01_FT1.csv",
                Selections =
                [
                    Select(VisualFilenameRole.LotId, "LOT01_FT1", "LOT01"),
                    Select(VisualFilenameRole.TestStage, "LOT01_FT1", "FT1")
                ],
                RetestSample = new AnnotatedSampleFilename(
                    "LOT01_FT1_RT1.csv",
                    [
                        Select(VisualFilenameRole.LotId, "LOT01_FT1_RT1", "LOT01"),
                        Select(VisualFilenameRole.TestStage, "LOT01_FT1_RT1", "FT1"),
                        SelectLast(VisualFilenameRole.RetestRound, "LOT01_FT1_RT1", "1")
                    ]),
                AdditionalSamples =
                [
                    new AnnotatedSampleFilename("LOT01_FT1_RT2.csv", [], FtTestRole.Retest),
                    new AnnotatedSampleFilename("LOT01_FT1_RT3.csv", [], FtTestRole.Retest)
                ],
                PreferredDelimiters = ['_']
            });

            Assert.True(genB.IsSuccess, genB.ErrorMessage);
            var candB = genB.Candidates[0];
            // AdditionalSamples participate in validation and scoring (2 primary + 2 additional = 4/4).
            Assert.Equal(4, candB.TotalSampleCount);
            Assert.Equal(4, candB.MatchedSampleCount);

            var profileB = ProfileWithRules(candB.RuleSet, candB.RequiredSchemaVersion);
            var discovery = new FtFileDiscoveryService(_matcher, _validator);
            var discRes = discovery.DiscoverFolder(profileB, dir, TestContext.Current.CancellationToken);
            Assert.Equal(4, discRes.Files.Count);
            Assert.All(discRes.Files, f => Assert.True(f.IsIdentified));

            var selModel = new FtImportSelectionModel(discRes);
            selModel.SelectAll();
            var planRes = selModel.BuildImportPlan();
            Assert.True(planRes.IsValid);
            var plannedLot = planRes.Plan!.Lots.Single();
            Assert.Equal(FtLatestRetestKind.NumberedRound, plannedLot.LatestRetestKind);
            Assert.Equal(3, plannedLot.LatestSelectedRetestRound);

            var retainAll = FtSourceBinRetentionPolicy.CreateRetainAll();
            var filtered = FtSourceBinRetentionPolicy.CreateFiltered(profileB.BinRules);
            Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.OriginalFiles[0], retainAll, filtered));
            Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 1).Files[0], retainAll, filtered));
            Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 2).Files[0], retainAll, filtered));
            Assert.Same(retainAll, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 3).Files[0], retainAll, filtered));

            // Mixed numbered/unnumbered Retest file against a NumberedRound lot is still rejected.
            var unnumberedFile = new FtPlannedSourceFile(
                Guid.NewGuid(),
                Path.Combine(dir, "LOT01_FT1_RT.csv"),
                "LOT01_FT1_RT.csv",
                "LOT01",
                "FT1",
                FtTestRole.Retest,
                RetestRound: null,
                FilePart: null);
            Assert.Throws<InvalidOperationException>(() =>
                FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, unnumberedFile, retainAll, filtered));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EndToEndFtDiscovery_MultiPartOriginalWithUnnumberedRetest_OrdersPartsDeterministically()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01d1-multipart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "0110_AAAA.01-0051_F1_2.Reg"), "UNIT,BIN,V\n2,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "0110_AAAA.01-0051_F1_1.Reg"), "UNIT,BIN,V\n1,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "553790_AAAA.01-0051_R1.Reg"), "UNIT,BIN,V\n3,1,1.0\n");

            var genA = _generator.Generate(new FilenameCandidateGenerationRequest
            {
                PrimarySampleFileName = "0110_AAAA.01-0051_F1_1.Reg",
                Selections =
                [
                    Select(VisualFilenameRole.LotId, "0110_AAAA.01-0051_F1_1", "AAAA.01-0051"),
                    Select(VisualFilenameRole.TestStage, "0110_AAAA.01-0051_F1_1", "F1"),
                    SelectLast(VisualFilenameRole.FilePart, "0110_AAAA.01-0051_F1_1", "1")
                ],
                RetestSample = new AnnotatedSampleFilename(
                    "553790_AAAA.01-0051_R1.Reg",
                    [
                        Select(VisualFilenameRole.LotId, "553790_AAAA.01-0051_R1", "AAAA.01-0051"),
                        Select(VisualFilenameRole.TestStage, "553790_AAAA.01-0051_R1", "R1")
                    ]),
                ConfirmedStageMappings = [new FilenameStageMapping { Kind = FilenameStageMappingKind.Prefix, RetestStage = "R", CanonicalStage = "F" }],
                PreferredDelimiters = ['_']
            });
            Assert.True(genA.IsSuccess, genA.ErrorMessage);

            var profile = ProfileWithRules(genA.Candidates[0].RuleSet, genA.Candidates[0].RequiredSchemaVersion);
            var discovery = new FtFileDiscoveryService(_matcher, _validator);
            var res = discovery.DiscoverFolder(profile, dir, TestContext.Current.CancellationToken);
            var stage = res.LotGroups.Single().Stages.Single(s => s.TestStage == "F1");
            Assert.Equal([1, 2], stage.OriginalFiles.Select(f => f.Match!.FilePart!.Value).ToArray());
            Assert.Single(stage.RetestRounds);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
