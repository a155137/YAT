using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class FtE01kDelimiterAwareFilenameTests
{
    private readonly FilenameRuleCandidateGenerator _generator = new();
    private readonly FilenameRuleMatcher _matcher = new();

    private static readonly string[] HouseAPoFixtures =
    [
        "E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip",
        "E320BD-A02.20261204005742.YGX111.1-1002_TQB022LAB2_F1_1_20261203024341_20261204005510.Reg.zip",
        "E320BD-A03.20261120151522.YGX222.1-1003_TQB00WQAA1_F1_1_20261119004111_20261120151208.Reg.zip",
        "E320BD-B01.20261119225554.A01-1004_TQB01DRAA1_F1_1_20261118202556_20261119225214.Reg.zip",
        "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1B45678R1_1_20261119092717_20261119100107.Reg.zip",
        "E320BD-B03.20261120130044.A11-1006_TQB016HAA1_F1_1_20261118115245_20261120125529.Reg.zip",
        "E320BD-B04.20261120143520.A11-1007_TQB016CAA1_F1_1_20261118042844_20261120143041.Reg.zip",
        "E320BD-B05.20261120044551.A11-1008_TQB0184AA1_F1_1_20261119030127_20261120044207.Reg.zip",
        "E320BD-B06.20261122022607.N01-1009_TQB01S9AA1_20261122021856_20261122022248.Reg.zip",
        "E320BD-B07.20261129022625.GMAB11.1-1010_TQB01MSAA1_20261129021846_20261129022316.Reg.zip"
    ];

    [Fact]
    public void TestingHouseA_SingleGeneratedProfile_ClassifiesAllTenProductOwnerFixturesAccurately()
    {
        var profile = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1B45678R1_1_20261119092717_20261119100107.Reg.zip",
            "W01-1005");

        var expected = new (string FileName, bool Identified, string? LotId, string? Stage, FtTestRole? Role, int? Part, int? Round)[]
        {
            (HouseAPoFixtures[0], true, "X2AA11.00-1001", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[1], true, "YGX111.1-1002", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[2], true, "YGX222.1-1003", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[3], true, "A01-1004", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[4], true, "W01-1005", "F1", FtTestRole.Retest, null, 1),
            (HouseAPoFixtures[5], true, "A11-1006", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[6], true, "A11-1007", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[7], true, "A11-1008", "F1", FtTestRole.Original, 1, null),
            (HouseAPoFixtures[8], false, null, null, null, null, null),
            (HouseAPoFixtures[9], false, null, null, null, null, null)
        };

        var originalCount = 0;
        var retestCount = 0;
        var unidentifiedCount = 0;

        foreach (var exp in expected)
        {
            var match = _matcher.Match(profile, exp.FileName);
            Assert.Equal(exp.Identified, match.IsSuccess);
            if (!exp.Identified)
            {
                unidentifiedCount++;
                continue;
            }

            Assert.NotNull(match.Value);
            Assert.Equal(exp.LotId, match.Value!.LotId);
            Assert.Equal(exp.Stage, match.Value.TestStage);
            Assert.Equal(exp.Role, match.Value.TestRole);
            Assert.Equal(exp.Part, match.Value.FilePart);
            Assert.Equal(exp.Round, match.Value.RetestRound);

            if (match.Value.TestRole == FtTestRole.Original) originalCount++;
            else retestCount++;
        }

        Assert.Equal(7, originalCount);
        Assert.Equal(1, retestCount);
        Assert.Equal(2, unidentifiedCount);

        // Synthetic extension: F1B45678R1_2 must extract RetestRound = 2 (NOT 1 from R1).
        var round2 = _matcher.Match(
            profile,
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1B45678R1_2_20261119092717_20261119100107.Reg.zip");
        Assert.True(round2.IsSuccess, round2.ErrorMessage);
        Assert.Equal(FtTestRole.Retest, round2.Value!.TestRole);
        Assert.Equal("F1", round2.Value.TestStage);
        Assert.Equal(2, round2.Value.RetestRound);
        Assert.Null(round2.Value.FilePart);
    }

    [Fact]
    public void TestingHouseB_SingleGeneratedProfile_ClassifiesFixtureAndDerivedVariationsAccurately()
    {
        const string origFixture = "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg";
        const string retestFixture = "ABC123.1-1001_T6B367-Z01_RT_1_20261125034710_20261125151710.Reg";
        var profile = GenerateHouseBProfile(origFixture, "ABC123.1-1001", retestFixture, "ABC123.1-1001");

        var cases = new (string FileName, string LotId, FtTestRole Role, int? Part, int? Round)[]
        {
            (origFixture, "ABC123.1-1001", FtTestRole.Original, 1, null),
            ("ABC123.1-1001_T6B367-Z01_FT_2_20261123034710_20261124151710.Reg", "ABC123.1-1001", FtTestRole.Original, 2, null),
            (retestFixture, "ABC123.1-1001", FtTestRole.Retest, null, 1),
            ("ABC123.1-1001_T6B367-Z01_RT_2_20261126034710_20261126151710.Reg", "ABC123.1-1001", FtTestRole.Retest, null, 2),
            ("ABC123.1-1001_T6B367-Z01_RT_10_20261126034710_20261126151710.Reg", "ABC123.1-1001", FtTestRole.Retest, null, 10),
            // Variable internal Lot ID lengths/compositions & Lot IDs with/without internal dots:
            ("H24Q90-6451_T6B367Z01_FT_1_20261123034710_20261124151710.Reg", "H24Q90-6451", FtTestRole.Original, 1, null),
            ("LOT1001_T6-B367-Z01-99_RT_2_20261126034710_20261126151710.Reg", "LOT1001", FtTestRole.Retest, null, 2),
            ("XXX123.1-6846_12345_FT_2_20261123034710_20261124151710.Reg", "XXX123.1-6846", FtTestRole.Original, 2, null)
        };

        foreach (var c in cases)
        {
            var match = _matcher.Match(profile, c.FileName);
            Assert.True(match.IsSuccess, $"Expected match for '{c.FileName}': {match.ErrorMessage}");
            Assert.Equal(c.LotId, match.Value!.LotId);
            Assert.Equal("FT", match.Value.TestStage);
            Assert.Equal(c.Role, match.Value.TestRole);
            Assert.Equal(c.Part, match.Value.FilePart);
            Assert.Equal(c.Round, match.Value.RetestRound);
        }
    }

    [Fact]
    public void SampleIndependence_DotAndNoDotLotsAndNumericAndAlphaTesters_DoNotOverconstrainRules()
    {
        // House A generated from numeric tester suffix (E320BD-262) & no-dot LotId (LOT1001)
        var houseAFromNoDotNumeric = GenerateHouseAProfile(
            "E320BD-262.20261119163320.LOT1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip",
            "LOT1001",
            "E320BD-262.20261119100429.LOT1001_TQA0204AA1_F1B45678R1_1_20261119092717_20261119100107.Reg.zip",
            "LOT1001");

        // Must still match all 7 Original + 1 Retest + 2 Unidentified PO fixtures (with alpha testers & dotted lots)!
        Assert.Equal(7, HouseAPoFixtures.Count(f => _matcher.Match(houseAFromNoDotNumeric, f) is { IsSuccess: true, Value.TestRole: FtTestRole.Original }));
        Assert.Equal(1, HouseAPoFixtures.Count(f => _matcher.Match(houseAFromNoDotNumeric, f) is { IsSuccess: true, Value.TestRole: FtTestRole.Retest }));
        Assert.Equal(2, HouseAPoFixtures.Count(f => !_matcher.Match(houseAFromNoDotNumeric, f).IsSuccess));

        // House B generated from no-dot LotId (H24Q90-6451) & hyphen-free internal LotId (T6B367Z01)
        var houseBFromNoDot = GenerateHouseBProfile(
            "H24Q90-6451_T6B367Z01_FT_1_20261123034710_20261124151710.Reg",
            "H24Q90-6451",
            "H24Q90-6451_T6B367Z01_RT_1_20261125034710_20261125151710.Reg",
            "H24Q90-6451");

        var dottedMatch = _matcher.Match(houseBFromNoDot, "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg");
        Assert.True(dottedMatch.IsSuccess, dottedMatch.ErrorMessage);
        Assert.Equal("ABC123.1-1001", dottedMatch.Value!.LotId);
    }

    [Fact]
    public void PositiveVariations_TesterLotProgramAndInternalIdVariations_ExtractExactIdentities()
    {
        var profileA = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            HouseAPoFixtures[4],
            "W01-1005");

        string[] testers = ["E320BD-262", "E320BD-C183", "E320BD-A01", "E320BD-B01", "ABC123", "TESTER-XYZ-001"];
        string[] lots = ["XXX123.1-6846", "H24Q90-6451", "X2AA11.00-1001", "YGX111.1-1002", "A01-1004", "ABC123.1-1001"];
        string[] programs = ["TQB01AJAA1", "TQB-01", "123456", "PROG_A".Replace('_', '-')];

        foreach (var tester in testers)
        {
            foreach (var lot in lots)
            {
                var file = $"{tester}.20261119163320.{lot}_{programs[0]}_F1_2_20261118080627_20261119162949.Reg.zip";
                var m = _matcher.Match(profileA, file);
                Assert.True(m.IsSuccess, $"Failed '{file}': {m.ErrorMessage}");
                Assert.Equal(lot, m.Value!.LotId);
                Assert.Equal("F1", m.Value.TestStage);
                Assert.Equal(FtTestRole.Original, m.Value.TestRole);
                Assert.Equal(2, m.Value.FilePart);
            }
        }

        foreach (var prog in programs)
        {
            var orig = $"TESTER-XYZ-001.20261119163320.XXX123.1-6846_{prog}_F1_1_20261118080627_20261119162949.Reg.zip";
            var ret = $"ABC123.20261119100429.XXX123.1-6846_{prog}_F1B99999R1_10_20261119092717_20261119100107.Reg.zip";
            var mo = _matcher.Match(profileA, orig);
            var mr = _matcher.Match(profileA, ret);
            Assert.True(mo.IsSuccess, mo.ErrorMessage);
            Assert.True(mr.IsSuccess, mr.ErrorMessage);
            Assert.Equal("XXX123.1-6846", mo.Value!.LotId);
            Assert.Equal("F1", mo.Value.TestStage);
            Assert.Equal("XXX123.1-6846", mr.Value!.LotId);
            Assert.Equal("F1", mr.Value.TestStage);
            Assert.Equal(10, mr.Value.RetestRound);
        }
    }

    [Fact]
    public void EmbeddedRetestStageCaptureSafety_RejectsAmbiguousNumericIntermediateAndCapturesExactStage()
    {
        var profileA = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            HouseAPoFixtures[4],
            "W01-1005");

        // 1. Marker-like characters inside intermediate identifier (BR100 before R1_1) must still capture Stage F1 & Round 1.
        var markerLike = _matcher.Match(
            profileA,
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1BR100R1_1_20261119092717_20261119100107.Reg.zip");
        Assert.True(markerLike.IsSuccess, markerLike.ErrorMessage);
        Assert.Equal("F1", markerLike.Value!.TestStage);
        Assert.Equal(FtTestRole.Retest, markerLike.Value.TestRole);
        Assert.Equal(1, markerLike.Value.RetestRound);

        // 2. Inherently ambiguous numeric-only intermediate immediately following numeric Stage F1 (F199999R1_1)
        // must be REJECTED rather than falsely capturing "F199999" as TestStage!
        var ambiguousNumeric = _matcher.Match(
            profileA,
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F199999R1_1_20261119092717_20261119100107.Reg.zip");
        Assert.False(ambiguousNumeric.IsSuccess, $"Ambiguous numeric intermediate should be rejected, but matched Stage='{ambiguousNumeric.Value?.TestStage}'.");

        // 3. Empty intermediate (F1R1_1) when generated from non-empty intermediate sample (F1B45678R1_1) is rejected,
        // whereas generating directly from F1R1_1 matches F1R1_1 with exact Stage F1.
        var emptyIntermediate = _matcher.Match(
            profileA,
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1R1_1_20261119092717_20261119100107.Reg.zip");
        Assert.False(emptyIntermediate.IsSuccess);

        var profileEmptyInter = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1R1_1_20261119092717_20261119100107.Reg.zip",
            "W01-1005");
        var matchedEmptyInter = _matcher.Match(
            profileEmptyInter,
            "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1R1_1_20261119092717_20261119100107.Reg.zip");
        Assert.True(matchedEmptyInter.IsSuccess, matchedEmptyInter.ErrorMessage);
        Assert.Equal("F1", matchedEmptyInter.Value!.TestStage);
        Assert.Equal(1, matchedEmptyInter.Value.RetestRound);
    }

    [Fact]
    public void TimestampInferenceSafety_NumericAnd14DigitNonTimestampIdentifiersDoNotOverconstrainOtherLengths()
    {
        // Numeric-only Tester (123456) and 14-digit non-timestamp Program (12345678901234)
        var profileA = GenerateHouseAProfile(
            "123456.20261119163320.X2AA11.00-1001_12345678901234_F1_1_20261118080627_20261119162949.Reg.zip",
            "X2AA11.00-1001",
            "999.20261119100429.W01-1005_123456_F1B45678R1_1_20261119092717_20261119100107.Reg.zip",
            "W01-1005");

        // Must still match all 7 Original + 1 Retest + 2 Unidentified PO fixtures (with alphanumeric testers & 10-char Programs)!
        Assert.Equal(7, HouseAPoFixtures.Count(f => _matcher.Match(profileA, f) is { IsSuccess: true, Value.TestRole: FtTestRole.Original }));
        Assert.Equal(1, HouseAPoFixtures.Count(f => _matcher.Match(profileA, f) is { IsSuccess: true, Value.TestRole: FtTestRole.Retest }));
        Assert.Equal(2, HouseAPoFixtures.Count(f => !_matcher.Match(profileA, f).IsSuccess));

        // 14-digit non-timestamp Internal Lot ID in House B (12345678901234) must still match T6B367-Z01 and 12345!
        var profileB = GenerateHouseBProfile(
            "ABC123.1-1001_12345678901234_FT_1_20261123034710_20261124151710.Reg",
            "ABC123.1-1001",
            "ABC123.1-1001_999_RT_1_20261125034710_20261125151710.Reg",
            "ABC123.1-1001");

        Assert.True(_matcher.Match(profileB, "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg").IsSuccess);
        Assert.True(_matcher.Match(profileB, "ABC123.1-1001_12345_RT_2_20261125034710_20261125151710.Reg").IsSuccess);
        // While actual 14-digit timestamp segments remain constrained to 14 digits:
        Assert.False(_matcher.Match(profileB, "ABC123.1-1001_T6B367-Z01_FT_1_20261123_20261124151710.Reg").IsSuccess);
    }

    [Fact]
    public void RegeneratingExistingProfileRules_PreservesStructureBinAndMissingValueSettings()
    {
        var originalProfile = BuildProfile(
            new FilenameRuleSet
            {
                AcceptedExtensions = [".Reg.zip"],
                Mode = FilenameRuleMode.Regex,
                SegmentDelimiters = ['_', '.', '-'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
                Retest = new FilenameRetestRule { RetestMarker = "R1" },
                AdvancedRegexPattern = @"^(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>F1)(?<retest>)$"
            },
            ImportProfile.SchemaVersionV2);

        var regenerated = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            HouseAPoFixtures[4],
            "W01-1005");

        var updatedProfile = originalProfile with
        {
            SchemaVersion = regenerated.SchemaVersion,
            FilenameRules = regenerated.FilenameRules
        };

        Assert.Equal(originalProfile.StructureRules, updatedProfile.StructureRules);
        Assert.Equal(originalProfile.BinRules, updatedProfile.BinRules);
        Assert.Equal(originalProfile.MissingValueRules, updatedProfile.MissingValueRules);
        Assert.True(_matcher.Match(updatedProfile, HouseAPoFixtures[3]).IsSuccess);
    }

    [Theory]
    [InlineData(".20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Empty tester
    [InlineData("   .20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Whitespace tester
    [InlineData("20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Missing tester separator
    [InlineData("E320BD-A01.20261119163320._TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Empty LotId
    [InlineData("E320BD-A01.20261119163320.   _TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Whitespace LotId
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001__F1_1_20261118080627_20261119162949.Reg.zip")] // Empty Program
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_   _F1_1_20261118080627_20261119162949.Reg.zip")] // Whitespace Program
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_20261118080627_20261119162949.Reg.zip")] // Missing Stage/Part (B06/B07)
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_20261118080627_20261119162949.Reg.zip")] // Missing Part
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_0_20261118080627_20261119162949.Reg.zip")] // Zero FilePart
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_-1_20261118080627_20261119162949.Reg.zip")] // Negative FilePart
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1B45678R1_0_20261118080627_20261119162949.Reg.zip")] // Zero RetestRound
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1B45678R1_99999999999999_20261118080627_20261119162949.Reg.zip")] // Overflow Round
    [InlineData("E320BD-A01.20261119.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip")] // Invalid 8-digit timestamp
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627.Reg.zip")] // Missing second trailing timestamp
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.csv")] // Unexpected extension
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_EXTRA_20261118080627_20261119162949.Reg.zip")] // Extra segment
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_CP_1_20261118080627_20261119162949.Reg.zip")] // Unsupported stage shape
    [InlineData("E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1B45678R2_1_20261118080627_20261119162949.Reg.zip")] // Unsupported marker R2
    public void NegativeMatrix_HouseA_RejectsInvalidOrUnsupportedFilenames(string fileName)
    {
        var profileA = GenerateHouseAProfile(
            HouseAPoFixtures[0],
            "X2AA11.00-1001",
            HouseAPoFixtures[4],
            "W01-1005");

        var match = _matcher.Match(profileA, fileName);
        Assert.False(match.IsSuccess, $"Expected rejection for '{fileName}' but matched {match.Value}");
    }

    [Theory]
    [InlineData("_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg")] // Empty LotId
    [InlineData("   _T6B367-Z01_FT_1_20261123034710_20261124151710.Reg")] // Whitespace LotId
    [InlineData("ABC123.1-1001__FT_1_20261123034710_20261124151710.Reg")] // Empty Internal LotId
    [InlineData("ABC123.1-1001_   _FT_1_20261123034710_20261124151710.Reg")] // Whitespace Internal LotId
    [InlineData("ABC123.1-1001_T6B367-Z01_FT_0_20261123034710_20261124151710.Reg")] // Zero FilePart
    [InlineData("ABC123.1-1001_T6B367-Z01_RT_0_20261125034710_20261125151710.Reg")] // Zero RetestRound
    [InlineData("ABC123.1-1001_T6B367-Z01_RT_-1_20261125034710_20261125151710.Reg")] // Negative RetestRound
    [InlineData("ABC123.1-1001_T6B367-Z01_FT_1_20261123_20261124151710.Reg")] // Invalid timestamp
    [InlineData("ABC123.1-1001_T6B367-Z01_FT_1_20261123034710.Reg")] // Missing timestamp
    [InlineData("ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.csv")] // Wrong extension
    [InlineData("ABC123.1-1001_T6B367-Z01_F1_1_20261123034710_20261124151710.Reg")] // Unsupported stage F1
    public void NegativeMatrix_HouseB_RejectsInvalidOrUnsupportedFilenames(string fileName)
    {
        var profileB = GenerateHouseBProfile(
            "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg",
            "ABC123.1-1001",
            "ABC123.1-1001_T6B367-Z01_RT_1_20261125034710_20261125151710.Reg",
            "ABC123.1-1001");

        var match = _matcher.Match(profileB, fileName);
        Assert.False(match.IsSuccess, $"Expected rejection for '{fileName}' but matched {match.Value}");
    }

    private ImportProfile GenerateHouseAProfile(string origFile, string origLot, string retestFile, string retestLot)
    {
        var origStem = origFile[..^".Reg.zip".Length];
        var retestStem = retestFile[..^".Reg.zip".Length];

        var origPartIdx = origStem.IndexOf("_1_", StringComparison.Ordinal) + 1;
        var retestRoleIdx = retestStem.IndexOf("R1_", StringComparison.Ordinal);
        var retestRoundIdx = retestStem.IndexOf("R1_", StringComparison.Ordinal) + 3;

        var res = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, origLot),
                Select(VisualFilenameRole.TestStage, origStem, "F1"),
                new(VisualFilenameRole.FilePart, origPartIdx, 1, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, retestLot),
                    Select(VisualFilenameRole.TestStage, retestStem, "F1"),
                    new(VisualFilenameRole.RetestRole, retestRoleIdx, 2, "R1"),
                    new(VisualFilenameRole.RetestRound, retestRoundIdx, 1, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_', '.', '-']
        });

        Assert.True(res.IsSuccess, $"{res.ErrorMessage} | {string.Join("; ", res.Diagnostics)}");
        var cand = res.Candidates[0];
        TestContext.Current.TestOutputHelper?.WriteLine($"[House A Generated Regex] {cand.RuleSet.AdvancedRegexPattern}");
        return BuildProfile(cand.RuleSet, cand.RequiredSchemaVersion);
    }

    private ImportProfile GenerateHouseBProfile(string origFile, string origLot, string retestFile, string retestLot)
    {
        var origStem = origFile[..^".Reg".Length];
        var retestStem = retestFile[..^".Reg".Length];

        var origPartIdx = origStem.IndexOf("_1_", StringComparison.Ordinal) + 1;
        var retestRoundIdx = retestStem.IndexOf("_1_", StringComparison.Ordinal) + 1;

        var res = _generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origFile,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origStem, origLot),
                Select(VisualFilenameRole.TestStage, origStem, "FT"),
                new(VisualFilenameRole.FilePart, origPartIdx, 1, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retestFile,
                [
                    Select(VisualFilenameRole.LotId, retestStem, retestLot),
                    Select(VisualFilenameRole.TestStage, retestStem, "RT"),
                    new(VisualFilenameRole.RetestRound, retestRoundIdx, 1, "1")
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
            PreferredDelimiters = ['_', '.', '-']
        });

        Assert.True(res.IsSuccess, $"{res.ErrorMessage} | {string.Join("; ", res.Diagnostics)}");
        var cand = res.Candidates[0];
        TestContext.Current.TestOutputHelper?.WriteLine($"[House A Generated Regex] {cand.RuleSet.AdvancedRegexPattern}");
        return BuildProfile(cand.RuleSet, cand.RequiredSchemaVersion);
    }

    private static VisualRoleSelection Select(VisualFilenameRole role, string stem, string token)
    {
        var idx = stem.IndexOf(token, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"Token '{token}' not found in '{stem}'.");
        return new(role, idx, token.Length, token);
    }

    private static ImportProfile BuildProfile(FilenameRuleSet rules, int schemaVersion) => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E01K_Test",
        SchemaVersion = schemaVersion,
        FilenameRules = rules,
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" }
        },
        BinRules = new BinRuleSet
        {
            GoodBins = ["1"],
            NonRetestFailBins = []
        },
        MissingValueRules = new MissingValueRuleSet
        {
            Markers = [""],
            Policy = MissingValuePolicy.UseMissing
        }
    };
}
