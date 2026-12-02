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

    [Fact]
    public void DualSample_FtAndRtWithIndependentRetestRound_GeneratesUnambiguousV2DualBranchRule()
    {
        const string origFile = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip";
        const string origStem = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000";
        const string retestFile = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip";
        const string retestStem = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000";

        var origFilePartIdx = origStem.IndexOf("_1_", StringComparison.Ordinal) + 1;
        var retestRoundIdx = retestStem.IndexOf("_1_", StringComparison.Ordinal) + 1;

        var origSelections = new VisualRoleSelection[]
        {
            Select(VisualFilenameRole.LotId, origStem, "A00-4872"),
            Select(VisualFilenameRole.TestStage, origStem, "FT"),
            new(VisualFilenameRole.FilePart, origFilePartIdx, 1, "1")
        };
        var retestSelections = new VisualRoleSelection[]
        {
            Select(VisualFilenameRole.LotId, retestStem, "A00-4872"),
            Select(VisualFilenameRole.TestStage, retestStem, "RT"),
            new(VisualFilenameRole.RetestRound, retestRoundIdx, 1, "1")
        };

        // 1. Unconfirmed generation must suggest Exact RT -> FT (not Prefix R -> F) and require confirmation.
        var unconfirmed = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections = origSelections,
            RetestSample = new AnnotatedSampleFilename(retestFile, retestSelections, ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_']
        });

        Assert.True(unconfirmed.IsSuccess, $"{unconfirmed.ErrorMessage} | {string.Join("; ", unconfirmed.Diagnostics)}");
        var unconfirmedCand = unconfirmed.Candidates[0];
        Assert.True(unconfirmedCand.RequiresStageMappingConfirmation);
        Assert.NotNull(unconfirmedCand.SuggestedStageMappings);
        var suggested = Assert.Single(unconfirmedCand.SuggestedStageMappings!);
        Assert.Equal(FilenameStageMappingKind.Exact, suggested.Kind);
        Assert.Equal("RT", suggested.RetestStage);
        Assert.Equal("FT", suggested.CanonicalStage);

        // 2. Confirmed Exact RT -> FT generation succeeds and produces mutually exclusive branches.
        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections = origSelections,
            RetestSample = new AnnotatedSampleFilename(retestFile, retestSelections, ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings = [suggested],
            PreferredDelimiters = ['_']
        });

        Assert.True(result.IsSuccess, $"{result.ErrorMessage} | {string.Join("; ", result.Diagnostics)}");
        var cand = result.Candidates[0];
        Assert.False(cand.RequiresStageMappingConfirmation);
        Assert.Equal(ImportProfile.SchemaVersionV2, cand.RequiredSchemaVersion);
        Assert.Contains("(?<test_stage>FT)", cand.RuleSet.AdvancedRegexPattern!, StringComparison.Ordinal);
        Assert.Contains("(?<test_stage>RT)", cand.RuleSet.AdvancedRegexPattern!, StringComparison.Ordinal);

        var profile = ProfileWithRules(cand.RuleSet, cand.RequiredSchemaVersion);

        // 3. Expected classifications for FT_1, FT_2, RT_1, RT_2, RT_10 and changed LotId/tester/timestamps.
        var validCases = new[]
        {
            ("A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip", "A00-4872", "FT", FtTestRole.Original, (int?)null, (int?)1),
            ("A00-4872_T69319-Z01_FT_2_20261001040229_20261002000000.Reg.zip", "A00-4872", "FT", FtTestRole.Original, (int?)null, (int?)2),
            ("A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip", "A00-4872", "FT", FtTestRole.Retest, (int?)1, (int?)null),
            ("A00-4872_T69319-Z01_RT_2_20261002135829_20261003000000.Reg.zip", "A00-4872", "FT", FtTestRole.Retest, (int?)2, (int?)null),
            ("A00-4872_T69319-Z01_RT_10_20261002135829_20261003000000.Reg.zip", "A00-4872", "FT", FtTestRole.Retest, (int?)10, (int?)null),
            ("B99-1234_T88888-X02_FT_1_20261115091200_20261116000000.Reg.zip", "B99-1234", "FT", FtTestRole.Original, (int?)null, (int?)1),
            ("B99-1234_T88888-X02_RT_3_20261115101500_20261116000000.Reg.zip", "B99-1234", "FT", FtTestRole.Retest, (int?)3, (int?)null)
        };

        foreach (var (file, lot, stage, role, round, part) in validCases)
        {
            var m = _matcher.Match(profile, file);
            Assert.True(m.IsSuccess, $"Expected match for '{file}', got: {m.ErrorMessage}");
            Assert.Equal(lot, m.Value!.LotId);
            Assert.Equal(stage, m.Value.TestStage);
            Assert.Equal(role, m.Value.TestRole);
            Assert.Equal(round, m.Value.RetestRound);
            Assert.Equal(part, m.Value.FilePart);
        }

        // 4. Reject unrelated/unsupported/wrong-case stages and invalid RetestRound values.
        var invalidCases = new[]
        {
            "A00-4872_T69319-Z01_CP_1_20261001040229_20261002000000.Reg.zip",
            "A00-4872_T69319-Z01_F1_1_20261001040229_20261002000000.Reg.zip",
            "A00-4872_T69319-Z01_R1_1_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_FT1_1_20261001040229_20261002000000.Reg.zip",
            "A00-4872_T69319-Z01_RT1_1_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_ft_1_20261001040229_20261002000000.Reg.zip",
            "A00-4872_T69319-Z01_rt_1_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_RT_0_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_RT_-1_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_RT_abc_20261002135829_20261003000000.Reg.zip",
            "A00-4872_T69319-Z01_RT_99999999999999_20261002135829_20261003000000.Reg.zip"
        };

        foreach (var invalid in invalidCases)
        {
            var m = _matcher.Match(profile, invalid);
            Assert.False(m.IsSuccess, $"Expected rejection for '{invalid}'");
        }

        // 5. Profile JSON serialization and reload preserves classification.
        var json = System.Text.Json.JsonSerializer.Serialize(profile);
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<ImportProfile>(json);
        Assert.NotNull(reloaded);
        var reloadedMatch = _matcher.Match(reloaded!, "A00-4872_T69319-Z01_RT_10_20261002135829_20261003000000.Reg.zip");
        Assert.True(reloadedMatch.IsSuccess, reloadedMatch.ErrorMessage);
        Assert.Equal("FT", reloadedMatch.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, reloadedMatch.Value.TestRole);
        Assert.Equal(10, reloadedMatch.Value.RetestRound);
    }

    [Fact]
    public void DualSample_FtAndRt_IncorrectConfirmedStageMapping_IsRejected()
    {
        const string origFile = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip";
        const string origStem = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000";
        const string retestFile = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip";
        const string retestStem = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "A00-4872"),
                Select(VisualFilenameRole.TestStage, origStem, "FT"),
                new(VisualFilenameRole.FilePart, origStem.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "A00-4872"),
                    Select(VisualFilenameRole.TestStage, retestStem, "RT"),
                    new(VisualFilenameRole.RetestRound, retestStem.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings =
            [
                new FilenameStageMapping
                {
                    Kind = FilenameStageMappingKind.Exact,
                    RetestStage = "RT",
                    CanonicalStage = "WRONG"
                }
            ],
            PreferredDelimiters = ['_']
        });

        Assert.False(result.IsSuccess);
        Assert.Contains("WRONG", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void DualSample_F1AndR1WithIndependentRetestRound_CompatiblePrefixMapping()
    {
        const string origFile = "LOT01_F1_1.Reg.zip";
        const string origStem = "LOT01_F1_1";
        const string retestFile = "LOT01_R1_1.Reg.zip";
        const string retestStem = "LOT01_R1_1";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "LOT01"),
                Select(VisualFilenameRole.TestStage, origStem, "F1"),
                SelectLast(VisualFilenameRole.FilePart, origStem, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "LOT01"),
                    Select(VisualFilenameRole.TestStage, retestStem, "R1"),
                    SelectLast(VisualFilenameRole.RetestRound, retestStem, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_']
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var cand = result.Candidates[0];
        Assert.True(cand.RequiresStageMappingConfirmation);
        var mapping = Assert.Single(cand.SuggestedStageMappings!);
        Assert.Equal(FilenameStageMappingKind.Prefix, mapping.Kind);
        Assert.Equal("R", mapping.RetestStage);
        Assert.Equal("F", mapping.CanonicalStage);

        var profile = ProfileWithRules(cand.RuleSet, cand.RequiredSchemaVersion);
        var r1_2 = _matcher.Match(profile, "LOT01_R1_2.Reg.zip");
        Assert.True(r1_2.IsSuccess, r1_2.ErrorMessage);
        Assert.Equal("F1", r1_2.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, r1_2.Value.TestRole);
        Assert.Equal(2, r1_2.Value.RetestRound);
        Assert.Null(r1_2.Value.FilePart);

        var r2_1 = _matcher.Match(profile, "LOT01_R2_1.Reg.zip");
        Assert.True(r2_1.IsSuccess, r2_1.ErrorMessage);
        Assert.Equal("F2", r2_1.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, r2_1.Value.TestRole);
        Assert.Equal(1, r2_1.Value.RetestRound);
    }

    [Fact]
    public void EndToEndFtDiscovery_FtAndRtWithIndependentRetestRound_GroupsAndRetainsCorrectly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yat-fte01f-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const string origFile = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000.Reg.zip";
            const string origStem = "A00-4872_T69319-Z01_FT_1_20261001040229_20261002000000";
            const string retestFile = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000.Reg.zip";
            const string retestStem = "A00-4872_T69319-Z01_RT_1_20261002135829_20261003000000";

            File.WriteAllText(Path.Combine(dir, origFile), "UNIT,BIN,V\n1,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "A00-4872_T69319-Z01_FT_2_20261001040229_20261002000000.Reg.zip"), "UNIT,BIN,V\n2,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, retestFile), "UNIT,BIN,V\n3,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "A00-4872_T69319-Z01_RT_2_20261002135829_20261003000000.Reg.zip"), "UNIT,BIN,V\n4,1,1.0\n");
            File.WriteAllText(Path.Combine(dir, "A00-4872_T69319-Z01_RT_10_20261002135829_20261003000000.Reg.zip"), "UNIT,BIN,V\n5,1,1.0\n");

            var gen = _generator.Generate(new FilenameCandidateGenerationRequest
            {
                PrimarySampleFileName = origFile,
                Selections =
                [
                    Select(VisualFilenameRole.LotId, origStem, "A00-4872"),
                    Select(VisualFilenameRole.TestStage, origStem, "FT"),
                    new(VisualFilenameRole.FilePart, origStem.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
                ],
                RetestSample = new AnnotatedSampleFilename(
                    retestFile,
                    [
                        Select(VisualFilenameRole.LotId, retestStem, "A00-4872"),
                        Select(VisualFilenameRole.TestStage, retestStem, "RT"),
                        new(VisualFilenameRole.RetestRound, retestStem.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
                    ],
                    ExpectedRole: FtTestRole.Retest),
                ConfirmedStageMappings =
                [
                    new FilenameStageMapping
                    {
                        Kind = FilenameStageMappingKind.Exact,
                        RetestStage = "RT",
                        CanonicalStage = "FT"
                    }
                ],
                PreferredDelimiters = ['_']
            });
            Assert.True(gen.IsSuccess, gen.ErrorMessage);

            var profile = ProfileWithRules(gen.Candidates[0].RuleSet, gen.Candidates[0].RequiredSchemaVersion);
            var discovery = new FtFileDiscoveryService(_matcher, _validator);
            var res = discovery.DiscoverFolder(profile, dir, TestContext.Current.CancellationToken);
            var stage = res.LotGroups.Single().Stages.Single(s => s.TestStage == "FT");
            Assert.Equal([1, 2], stage.OriginalFiles.Select(f => f.Match!.FilePart!.Value).ToArray());
            Assert.Equal([1, 2, 10], stage.RetestRounds.Select(r => r.RetestRound).ToArray());

            var selModel = new FtImportSelectionModel(res);
            selModel.SelectAll();
            var planRes = selModel.BuildImportPlan();
            Assert.True(planRes.IsValid);
            var plannedLot = planRes.Plan!.Lots.Single();
            Assert.Equal(FtLatestRetestKind.NumberedRound, plannedLot.LatestRetestKind);
            Assert.Equal(10, plannedLot.LatestSelectedRetestRound);

            var retainAll = FtSourceBinRetentionPolicy.CreateRetainAll();
            var filtered = FtSourceBinRetentionPolicy.CreateFiltered(profile.BinRules);
            Assert.All(plannedLot.OriginalFiles, f =>
                Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, f, retainAll, filtered)));
            Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 1).Files[0], retainAll, filtered));
            Assert.Same(filtered, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 2).Files[0], retainAll, filtered));
            Assert.Same(retainAll, FtBinRetentionPolicyResolver.ResolveForFile(plannedLot, plannedLot.RetestRounds.Single(r => r.RetestRound == 10).Files[0], retainAll, filtered));

            // Collision check: duplicate FT_1 in a subdirectory still surfaces as collision.
            var subDir = Path.Combine(dir, "dup");
            Directory.CreateDirectory(subDir);
            var dupPath = Path.Combine(subDir, origFile);
            File.WriteAllText(dupPath, "UNIT,BIN,V\n1,1,1.0\n");
            var dupRes = discovery.Discover(
                profile,
                [Path.Combine(dir, origFile), dupPath],
                folderPath: null,
                TestContext.Current.CancellationToken);
            Assert.NotEmpty(dupRes.Collisions);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("FT", "RT", FilenameStageMappingKind.Exact, "RT", "FT")]
    [InlineData("F1", "R1", FilenameStageMappingKind.Prefix, "R", "F")]
    [InlineData("FT1", "RT1", FilenameStageMappingKind.Prefix, "RT", "FT")]
    [InlineData("F1Q2", "R1Q2", FilenameStageMappingKind.Prefix, "R1Q", "F1Q")]
    [InlineData("FA", "RA", FilenameStageMappingKind.Exact, "RA", "FA")]
    public void SuggestStageMapping_NumericCommonSuffixUsesPrefix_AlphabeticUsesExact(
        string originalStage,
        string retestStage,
        FilenameStageMappingKind expectedKind,
        string expectedRetest,
        string expectedCanonical)
    {
        var mapping = FilenameRuleCandidateGenerator.SuggestStageMapping(originalStage, retestStage);

        Assert.NotNull(mapping);
        Assert.Equal(expectedKind, mapping!.Kind);
        Assert.Equal(expectedRetest, mapping.RetestStage);
        Assert.Equal(expectedCanonical, mapping.CanonicalStage);
    }

    [Fact]
    public void DualSample_ExplicitConfirmedNonNumericPrefixMapping_RemainsSupported()
    {
        const string origFile = "LOT01_FT_HOT_1.Reg.zip";
        const string origStem = "LOT01_FT_HOT_1";
        const string retestFile = "LOT01_RT_HOT_1.Reg.zip";
        const string retestStem = "LOT01_RT_HOT_1";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, "LOT01"),
                Select(VisualFilenameRole.TestStage, origStem, "FT_HOT"),
                SelectLast(VisualFilenameRole.FilePart, origStem, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, "LOT01"),
                    Select(VisualFilenameRole.TestStage, retestStem, "RT_HOT"),
                    SelectLast(VisualFilenameRole.RetestRound, retestStem, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings =
            [
                new FilenameStageMapping
                {
                    Kind = FilenameStageMappingKind.Prefix,
                    RetestStage = "RT_",
                    CanonicalStage = "FT_"
                }
            ],
            PreferredDelimiters = ['_']
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var cand = result.Candidates[0];
        var profile = ProfileWithRules(cand.RuleSet, cand.RequiredSchemaVersion);

        var origCold = _matcher.Match(profile, "LOT01_FT_COLD_2.Reg.zip");
        Assert.True(origCold.IsSuccess, origCold.ErrorMessage);
        Assert.Equal("FT_COLD", origCold.Value!.TestStage);
        Assert.Equal(FtTestRole.Original, origCold.Value.TestRole);
        Assert.Equal(2, origCold.Value.FilePart);

        var retestCold = _matcher.Match(profile, "LOT01_RT_COLD_2.Reg.zip");
        Assert.True(retestCold.IsSuccess, retestCold.ErrorMessage);
        Assert.Equal("FT_COLD", retestCold.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, retestCold.Value.TestRole);
        Assert.Equal(2, retestCold.Value.RetestRound);
    }
}
