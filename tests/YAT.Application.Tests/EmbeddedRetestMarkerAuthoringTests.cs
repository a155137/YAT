using System.Diagnostics;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class EmbeddedRetestMarkerAuthoringTests
{
    private const string UserOriginalFile =
        "X000AA-Z995.20260113010101.H00-0006_TST0006ZZ1_F1_1_20260113000000_20260114000000.Reg.zip";
    private const string UserOriginalStem =
        "X000AA-Z995.20260113010101.H00-0006_TST0006ZZ1_F1_1_20260113000000_20260114000000";

    private const string UserRetest1File =
        "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_1_20260115000000_20260116000000.Reg.zip";
    private const string UserRetest1Stem =
        "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_1_20260115000000_20260116000000";

    private const string UserRetest2File =
        "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_2_20260115000000_20260116000000.Reg.zip";

    private readonly FilenameRuleCandidateGenerator _generator = new();
    private readonly FilenameRuleMatcher _matcher = new();
    private readonly FilenameBatchValidationService _batchValidator = new();
    private readonly ImportProfileValidator _validator = new();

    private static VisualRoleSelection SelectAt(VisualFilenameRole role, string stem, string value, int startAfter = 0)
    {
        var idx = stem.IndexOf(value, startAfter, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"'{value}' not found in '{stem}' after {startAfter}");
        return new VisualRoleSelection(role, idx, value.Length, value);
    }

    private static FilenameCandidateGenerationRequest BuildUserSampleRequest(bool includeRetestRole = true)
    {
        var origLot = SelectAt(VisualFilenameRole.LotId, UserOriginalStem, "H00-0006");
        var origStage = SelectAt(VisualFilenameRole.TestStage, UserOriginalStem, "F1", origLot.StartIndex + origLot.Length);

        var retestLot = SelectAt(VisualFilenameRole.LotId, UserRetest1Stem, "H00-0006");
        var retestStage = SelectAt(VisualFilenameRole.TestStage, UserRetest1Stem, "F1", retestLot.StartIndex + retestLot.Length);
        var retestRole = SelectAt(VisualFilenameRole.RetestRole, UserRetest1Stem, "R1", retestStage.StartIndex + retestStage.Length);
        var retestRound = SelectAt(VisualFilenameRole.RetestRound, UserRetest1Stem, "1", retestRole.StartIndex + retestRole.Length);

        var retestSelections = includeRetestRole
            ? new[] { retestLot, retestStage, retestRole, retestRound }
            : new[] { retestLot, retestStage, retestRound };

        return new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = UserOriginalFile,
            Selections = [origLot, origStage],
            RetestSample = new AnnotatedSampleFilename(
                UserRetest1File,
                retestSelections,
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['.', '_'],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['.', '_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule()
            }
        };
    }

    private static ImportProfile CreateProfile(FilenameRuleSet rules) => new()
    {
        Id = Guid.Parse("77777777-1111-2222-3333-444444444444"),
        Name = "FT_E01E_Profile",
        SchemaVersion = rules.RequiresSchemaV2() ? ImportProfile.SchemaVersionV2 : ImportProfile.SchemaVersionV1,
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
    public void CaseB_C_D_E_F_UserSamples_GenerateValidRuleAndExtractOriginalAndRetest1And2()
    {
        var result = _generator.Generate(BuildUserSampleRequest());

        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var candidate = result.Candidates[0];
        var profile = CreateProfile(candidate.RuleSet);
        Assert.True(_validator.Validate(profile).IsValid);

        // Original -> Original, null round
        var mOrig = _matcher.Match(profile, UserOriginalFile);
        Assert.True(mOrig.IsSuccess, mOrig.ErrorMessage);
        Assert.Equal("H00-0006", mOrig.Value!.LotId);
        Assert.Equal("F1", mOrig.Value.TestStage);
        Assert.Equal(FtTestRole.Original, mOrig.Value.TestRole);
        Assert.Null(mOrig.Value.RetestRound);

        // Retest 1 -> Retest, round 1 (from independent _1_ segment, not R1)
        var mRet1 = _matcher.Match(profile, UserRetest1File);
        Assert.True(mRet1.IsSuccess, mRet1.ErrorMessage);
        Assert.Equal("H00-0006", mRet1.Value!.LotId);
        Assert.Equal("F1", mRet1.Value.TestStage);
        Assert.Equal(FtTestRole.Retest, mRet1.Value.TestRole);
        Assert.Equal(1, mRet1.Value.RetestRound);

        // Retest 2 -> Retest, round 2
        var mRet2 = _matcher.Match(profile, UserRetest2File);
        Assert.True(mRet2.IsSuccess, mRet2.ErrorMessage);
        Assert.Equal("H00-0006", mRet2.Value!.LotId);
        Assert.Equal("F1", mRet2.Value.TestStage);
        Assert.Equal(FtTestRole.Retest, mRet2.Value.TestRole);
        Assert.Equal(2, mRet2.Value.RetestRound);

        // Different LotId without hardcoding
        var diffLotFile = UserRetest2File.Replace("H00-0006", "H99-1234", StringComparison.Ordinal);
        var mDiffLot = _matcher.Match(profile, diffLotFile);
        Assert.True(mDiffLot.IsSuccess, mDiffLot.ErrorMessage);
        Assert.Equal("H99-1234", mDiffLot.Value!.LotId);
        Assert.Equal(2, mDiffLot.Value.RetestRound);

        // Print generated regex pattern for audit traceability
        Assert.StartsWith("^(?:", candidate.RuleSet.AdvancedRegexPattern, StringComparison.Ordinal);
        Assert.EndsWith(")$", candidate.RuleSet.AdvancedRegexPattern, StringComparison.Ordinal);
    }

    [Fact]
    public void CaseG_SyntheticRt1AndRt2_WithConfirmedExactMappingToF1_ExtractsCanonicalStageAndRound()
    {
        // Clearly labelled synthetic RT_1 and RT_2 fixtures (not confirmed production format).
        const string origFile = "SYNTH.LOT100_F1_1.Reg.zip";
        const string origStem = "SYNTH.LOT100_F1_1";
        const string rt1File = "SYNTH.LOT100_RT_1.Reg.zip";
        const string rt1Stem = "SYNTH.LOT100_RT_1";
        const string rt2File = "SYNTH.LOT100_RT_2.Reg.zip";

        var result = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                SelectAt(VisualFilenameRole.LotId, origStem, "LOT100"),
                SelectAt(VisualFilenameRole.TestStage, origStem, "F1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                rt1File,
                [
                    SelectAt(VisualFilenameRole.LotId, rt1Stem, "LOT100"),
                    SelectAt(VisualFilenameRole.TestStage, rt1Stem, "RT"),
                    SelectAt(VisualFilenameRole.RetestRole, rt1Stem, "RT"),
                    SelectAt(VisualFilenameRole.RetestRound, rt1Stem, "1", rt1Stem.LastIndexOf('_'))
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings =
            [
                new FilenameStageMapping
                {
                    Kind = FilenameStageMappingKind.Exact,
                    RetestStage = "RT",
                    CanonicalStage = "F1"
                }
            ],
            PreferredDelimiters = ['.', '_'],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['.', '_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                Retest = new FilenameRetestRule()
            }
        });

        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var profile = CreateProfile(result.Candidates[0].RuleSet);
        Assert.Equal(ImportProfile.SchemaVersionV2, profile.SchemaVersion);

        var mOrig = _matcher.Match(profile, origFile);
        Assert.True(mOrig.IsSuccess);
        Assert.Equal("F1", mOrig.Value!.TestStage);
        Assert.Equal(FtTestRole.Original, mOrig.Value.TestRole);
        Assert.Null(mOrig.Value.RetestRound);

        var mRt1 = _matcher.Match(profile, rt1File);
        Assert.True(mRt1.IsSuccess);
        Assert.Equal("F1", mRt1.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, mRt1.Value.TestRole);
        Assert.Equal(1, mRt1.Value.RetestRound);

        var mRt2 = _matcher.Match(profile, rt2File);
        Assert.True(mRt2.IsSuccess);
        Assert.Equal("F1", mRt2.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, mRt2.Value.TestRole);
        Assert.Equal(2, mRt2.Value.RetestRound);
    }

    [Theory]
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1__20260115000000_20260116000000.Reg.zip")] // Missing/empty round
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_0_20260115000000_20260116000000.Reg.zip")] // Zero round
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_-1_20260115000000_20260116000000.Reg.zip")] // Negative round
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_A_20260115000000_20260116000000.Reg.zip")] // Non-numeric round
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345R1_9999999999999_20260115000000_20260116000000.Reg.zip")] // Overflow
    [InlineData("X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F1B12345X1_1_20260115000000_20260116000000.Reg.zip")] // Missing R1 marker
    public void CaseH_RejectsMissingZeroNegativeNonNumericOverflowAndMissingMarker(string invalidFile)
    {
        var result = _generator.Generate(BuildUserSampleRequest());
        Assert.True(result.IsSuccess);
        var profile = CreateProfile(result.Candidates[0].RuleSet);

        var match = _matcher.Match(profile, invalidFile);
        Assert.False(match.IsSuccess);
    }

    [Fact]
    public void CaseI_UnrelatedIdentifierContainingROrRt_DoesNotFalseTriggerRetest()
    {
        var result = _generator.Generate(BuildUserSampleRequest());
        Assert.True(result.IsSuccess);
        var profile = CreateProfile(result.Candidates[0].RuleSet);

        var origWithRtr = UserOriginalFile.Replace("TST0006ZZ1", "RTR0006ZZ1", StringComparison.Ordinal);
        var match = _matcher.Match(profile, origWithRtr);
        Assert.True(match.IsSuccess, match.ErrorMessage);
        Assert.Equal(FtTestRole.Original, match.Value!.TestRole);
        Assert.Null(match.Value.RetestRound);
    }

    [Fact]
    public void CaseJ_RejectsIndependentNumericRoundWithoutExplicitRetestRole_AndRejectsAmbiguousStageBoundary()
    {
        // 1. Independent pure-numeric RetestRound without explicit RetestRole must be rejected safely.
        var noRoleResult = _generator.Generate(BuildUserSampleRequest(includeRetestRole: false));
        Assert.False(noRoleResult.IsSuccess);
        Assert.Contains(noRoleResult.Diagnostics, d => d.Contains("RetestRole", StringComparison.Ordinal));

        // 2. Ambiguous partial TestStage boundary (all-letter "FT" adjacent to letter 'B' without delimiter) must be rejected.
        const string origFile = "X000AA-Z995.20260113010101.H00-0006_TST0006ZZ1_FT_1_20260113000000_20260114000000.Reg.zip";
        const string origStem = "X000AA-Z995.20260113010101.H00-0006_TST0006ZZ1_FT_1_20260113000000_20260114000000";
        const string ambigRetest = "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_FTB12345R1_1_20260115000000_20260116000000.Reg.zip";
        const string ambigStem = "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_FTB12345R1_1_20260115000000_20260116000000";

        var ambigResult = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                SelectAt(VisualFilenameRole.LotId, origStem, "H00-0006"),
                SelectAt(VisualFilenameRole.TestStage, origStem, "FT")
            ],
            RetestSample = new AnnotatedSampleFilename(
                ambigRetest,
                [
                    SelectAt(VisualFilenameRole.LotId, ambigStem, "H00-0006"),
                    SelectAt(VisualFilenameRole.TestStage, ambigStem, "FT"),
                    SelectAt(VisualFilenameRole.RetestRole, ambigStem, "R1"),
                    SelectAt(VisualFilenameRole.RetestRound, ambigStem, "1", ambigStem.IndexOf("R1", StringComparison.Ordinal) + 2)
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['.', '_'],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['.', '_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule()
            }
        });

        Assert.False(ambigResult.IsSuccess);
        Assert.Contains(ambigResult.Diagnostics, d => d.Contains("ambiguous", StringComparison.OrdinalIgnoreCase));

        // 3. Hypothetical digit-leading intermediate identifier (e.g., F1 followed immediately by '9' in F19B12345R1) must also be rejected as ambiguous.
        const string digitLeadRetest = "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F19B12345R1_1_20260115000000_20260116000000.Reg.zip";
        const string digitLeadStem = "X000AA-Z995.20260115010101.H00-0006_TST0006ZZ1_F19B12345R1_1_20260115000000_20260116000000";
        var digitLeadResult = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = UserOriginalFile,
            Selections =
            [
                SelectAt(VisualFilenameRole.LotId, UserOriginalStem, "H00-0006"),
                SelectAt(VisualFilenameRole.TestStage, UserOriginalStem, "F1", UserOriginalStem.IndexOf("_F1_", StringComparison.Ordinal))
            ],
            RetestSample = new AnnotatedSampleFilename(
                digitLeadRetest,
                [
                    SelectAt(VisualFilenameRole.LotId, digitLeadStem, "H00-0006"),
                    SelectAt(VisualFilenameRole.TestStage, digitLeadStem, "F1", digitLeadStem.IndexOf("_F1", StringComparison.Ordinal)),
                    SelectAt(VisualFilenameRole.RetestRole, digitLeadStem, "R1"),
                    SelectAt(VisualFilenameRole.RetestRound, digitLeadStem, "1", digitLeadStem.IndexOf("R1_", StringComparison.Ordinal) + 3)
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['.', '_'],
            ExistingRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['.', '_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule()
            }
        });

        Assert.False(digitLeadResult.IsSuccess);
        Assert.Contains(digitLeadResult.Diagnostics, d => d.Contains("ambiguous", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CaseN_And_O_FilePartPreservedOnOriginal_AndHypotheticalIntermediateLengths()
    {
        var req = BuildUserSampleRequest();
        var origFilePart = SelectAt(VisualFilenameRole.FilePart, UserOriginalStem, "1", UserOriginalStem.IndexOf("_F1_", StringComparison.Ordinal) + 3);
        var withPart = req with { Selections = [.. req.Selections, origFilePart] };

        var result = _generator.Generate(withPart);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var profile = CreateProfile(result.Candidates[0].RuleSet);

        var mOrig = _matcher.Match(profile, UserOriginalFile);
        Assert.True(mOrig.IsSuccess);
        Assert.Equal(1, mOrig.Value!.FilePart);
        Assert.Equal(FtTestRole.Original, mOrig.Value.TestRole);

        // Hypothetical intermediate identifier variations (not confirmed production contract)
        var shortMid = UserRetest1File.Replace("B12345", "X9", StringComparison.Ordinal);
        var longMid = UserRetest2File.Replace("B12345", "ABC12345678", StringComparison.Ordinal);
        Assert.Equal(1, _matcher.Match(profile, shortMid).Value!.RetestRound);
        Assert.Equal(2, _matcher.Match(profile, longMid).Value!.RetestRound);
    }

    [Fact]
    public void CaseQ_And_R_DiscoveryGroupingAndLatestRetestRoundRetention_WorkEndToEnd()
    {
        var result = _generator.Generate(BuildUserSampleRequest());
        Assert.True(result.IsSuccess);
        var profile = CreateProfile(result.Candidates[0].RuleSet);

        var tempDir = Path.Combine(Path.GetTempPath(), "yat-ft-e01e-disc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var pOrig = Path.Combine(tempDir, UserOriginalFile);
            var pRet1 = Path.Combine(tempDir, UserRetest1File);
            var pRet2 = Path.Combine(tempDir, UserRetest2File);
            File.WriteAllText(pOrig, "placeholder");
            File.WriteAllText(pRet1, "placeholder");
            File.WriteAllText(pRet2, "placeholder");

            var discovery = new FtFileDiscoveryService().DiscoverFiles(profile, [pOrig, pRet1, pRet2], TestContext.Current.CancellationToken);
            var planResult = new FtImportSelectionModel(discovery).BuildImportPlan();
            Assert.True(planResult.IsValid, string.Join("; ", planResult.Errors.Select(e => e.Message)));

            var lot = Assert.Single(planResult.Plan!.Lots);
            Assert.Equal("H00-0006", lot.LotId);
            Assert.Equal("F1", lot.TestStage);
            Assert.Equal(FtLatestRetestKind.NumberedRound, lot.LatestRetestKind);
            Assert.Equal(2, lot.LatestSelectedRetestRound);

            var retainAll = FtSourceBinRetentionPolicy.CreateRetainAll();
            var filtered = FtSourceBinRetentionPolicy.CreateFiltered(profile.BinRules);

            var origPolicy = FtBinRetentionPolicyResolver.ResolveForFile(lot, lot.OrderedFiles[0], retainAll, filtered);
            var ret1Policy = FtBinRetentionPolicyResolver.ResolveForFile(lot, lot.OrderedFiles[1], retainAll, filtered);
            var ret2Policy = FtBinRetentionPolicyResolver.ResolveForFile(lot, lot.OrderedFiles[2], retainAll, filtered);

            // Original & Retest 1 filter non-Good/non-NonRetestFail bins; Retest 2 (latest) retains all (IncludeBinPredicate == null).
            Assert.NotNull(origPolicy.IncludeBinPredicate);
            Assert.False(origPolicy.IncludeBinPredicate!("99"));
            Assert.NotNull(ret1Policy.IncludeBinPredicate);
            Assert.False(ret1Policy.IncludeBinPredicate!("99"));
            Assert.Null(ret2Policy.IncludeBinPredicate);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact(Explicit = true)]
    public void Benchmark_EmbeddedRetestGenerationMatchingAndBatchValidation_100_1000()
    {
        var req = BuildUserSampleRequest();

        // Warm-up
        var warmGen = _generator.Generate(req);
        Assert.True(warmGen.IsSuccess);
        var profile = CreateProfile(warmGen.Candidates[0].RuleSet);
        _ = _matcher.Match(profile, UserRetest1File);

        var swGen = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
        {
            var g = _generator.Generate(req);
            Assert.True(g.IsSuccess);
        }
        swGen.Stop();

        var swMatch = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            var m = _matcher.Match(profile, i % 2 == 0 ? UserOriginalFile : UserRetest2File);
            Assert.True(m.IsSuccess);
        }
        swMatch.Stop();

        foreach (var count in new[] { 100, 1000 })
        {
            var batch = Enumerable.Range(0, count)
                .Select(i => new BatchFilenameValidationItem(i % 2 == 0 ? UserOriginalFile : UserRetest2File))
                .ToArray();
            var swBatch = Stopwatch.StartNew();
            var batchRes = _batchValidator.Validate(profile, batch);
            swBatch.Stop();
            Assert.Equal(count, batchRes.ExtractedCount);
            Console.WriteLine($"Batch {count} files: {swBatch.Elapsed.TotalMilliseconds:F2} ms");
        }

        Console.WriteLine($"Generator (10x avg): {swGen.Elapsed.TotalMilliseconds / 10.0:F2} ms | Matcher (1000x total): {swMatch.Elapsed.TotalMilliseconds:F2} ms");
    }
}
