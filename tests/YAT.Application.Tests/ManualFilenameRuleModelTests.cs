using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class ManualFilenameRuleModelTests
{
    private static ImportProfile CreateValidManualProfile(
        IReadOnlyList<ManualFilenameRule>? rules = null,
        int schemaVersion = ImportProfile.SchemaVersionV3,
        FilenameRuleMode mode = FilenameRuleMode.ManualRegex,
        IReadOnlyList<FilenameStageMapping>? stageMappings = null)
    {
        rules ??=
        [
            new ManualFilenameRule
            {
                Id = "orig-1",
                Name = "Standard Original",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)(?:_P(?<file_part>\d+))?\.csv$",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.None
            },
            new ManualFilenameRule
            {
                Id = "rt-num-1",
                Name = "Numbered Retest",
                Role = ManualFilenameRuleRole.Retest,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)(?:_P(?<file_part>\d+))?\.csv$",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.Numbered
            },
            new ManualFilenameRule
            {
                Id = "rt-unnum-1",
                Name = "Unnumbered Retest",
                Role = ManualFilenameRuleRole.Retest,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>RT)\.csv$",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.Unnumbered
            }
        ];

        return new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "Manual Regex Profile",
            SchemaVersion = schemaVersion,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv"],
                Mode = mode,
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
    public void ValidManualProfile_WithMultipleOriginalAndRetestRules_PassesValidation()
    {
        var profile = CreateValidManualProfile(
            rules:
            [
                new ManualFilenameRule
                {
                    Id = "orig-1",
                    Name = "Original A",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv$"
                },
                new ManualFilenameRule
                {
                    Id = "orig-2",
                    Name = "Original B",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"^LOT_(?<lot_id>[A-Z0-9]+)_(?<test_stage>QA\d+)_P(?<file_part>\d+)\.csv$"
                },
                new ManualFilenameRule
                {
                    Id = "rt-1",
                    Name = "Numbered Retest",
                    Role = ManualFilenameRuleRole.Retest,
                    Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)\.csv$",
                    RetestSemantics = ManualRetestSemantics.Numbered
                },
                new ManualFilenameRule
                {
                    Id = "rt-2",
                    Name = "Unnumbered Retest",
                    Role = ManualFilenameRuleRole.Retest,
                    Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>RT)_HOLD\.csv$",
                    IsEnabled = false,
                    RetestSemantics = ManualRetestSemantics.Unnumbered
                }
            ],
            stageMappings: [new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT1" }]);

        Assert.True(profile.RequiresSchemaV3());
        Assert.Equal(ImportProfile.SchemaVersionV3, profile.ResolveRequiredSchemaVersion());

        var result = new ImportProfileValidator().Validate(profile);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void SchemaVersionHelpers_PreserveV1AndV2_AndRequireV3OnlyForManualRegex()
    {
        var baseProfile = CreateValidManualProfile(rules: null, schemaVersion: ImportProfile.SchemaVersionV1, mode: FilenameRuleMode.Structured);
        var v1 = baseProfile with { FilenameRules = baseProfile.FilenameRules with { ManualRules = null } };
        Assert.False(v1.RequiresSchemaV2());
        Assert.False(v1.RequiresSchemaV3());
        Assert.Equal(ImportProfile.SchemaVersionV1, v1.ResolveRequiredSchemaVersion());

        var v2 = v1 with
        {
            SchemaVersion = ImportProfile.SchemaVersionV2,
            FilenameRules = v1.FilenameRules with
            {
                RetestStageMappings = [new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT1" }]
            }
        };
        Assert.True(v2.RequiresSchemaV2());
        Assert.False(v2.RequiresSchemaV3());
        Assert.Equal(ImportProfile.SchemaVersionV2, v2.ResolveRequiredSchemaVersion());
    }

    [Theory]
    [InlineData(ImportProfile.SchemaVersionV1)]
    [InlineData(ImportProfile.SchemaVersionV2)]
    [InlineData(99)]
    public void ManualRegexWithIncompatibleOrUnsupportedSchemaVersion_FailsValidation(int schemaVersion)
    {
        var profile = CreateValidManualProfile(schemaVersion: schemaVersion);
        var result = new ImportProfileValidator().Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == ImportProfileValidationCode.UnsupportedSchemaVersion);
    }

    [Fact]
    public void NonManualModeWithManualRules_FailsValidation()
    {
        var profile = CreateValidManualProfile(
            schemaVersion: ImportProfile.SchemaVersionV3,
            mode: FilenameRuleMode.Structured);
        var result = new ImportProfileValidator().Validate(profile);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == ImportProfileValidationCode.InvalidFilenameRules && e.Field == nameof(FilenameRuleSet.ManualRules));
    }

    [Fact]
    public void DisabledOnlyOriginalRule_FailsValidation()
    {
        var profile = CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-1",
                Name = "Disabled Original",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv$",
                IsEnabled = false
            }
        ]);

        var result = new ImportProfileValidator().Validate(profile);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("at least one enabled Original rule", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateRuleIds_CaseInsensitive_FailsValidation()
    {
        var profile = CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "Rule-A",
                Name = "Original 1",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv$"
            },
            new ManualFilenameRule
            {
                Id = "rule-a",
                Name = "Retest 1",
                Role = ManualFilenameRuleRole.Retest,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)\.csv$",
                RetestSemantics = ManualRetestSemantics.Numbered
            }
        ]);

        var result = new ImportProfileValidator().Validate(profile);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Duplicate manual rule Id", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"^(?<test_stage>FT\d+)\.csv$")]
    [InlineData(@"^(?<lot_id>[A-Z0-9]+)\.csv$")]
    [InlineData(@"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+\.csv$")] // invalid syntax
    public void MissingRequiredGroupsOrInvalidRegexSyntax_FailsValidation(string pattern)
    {
        var profile = CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-1",
                Name = "Bad Rule",
                Role = ManualFilenameRuleRole.Original,
                Pattern = pattern
            }
        ]);

        var result = new ImportProfileValidator().Validate(profile);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == ImportProfileValidationCode.InvalidFilenameRules);
    }

    [Theory]
    [InlineData(ManualFilenameRuleRole.Original, ManualRetestSemantics.Numbered, @"^(?<lot_id>A)_(?<test_stage>B)_R(?<retest_round>\d+)\.csv$")]
    [InlineData(ManualFilenameRuleRole.Original, ManualRetestSemantics.None, @"^(?<lot_id>A)_(?<test_stage>B)_R(?<retest_round>\d+)\.csv$")]
    [InlineData(ManualFilenameRuleRole.Retest, ManualRetestSemantics.None, @"^(?<lot_id>A)_(?<test_stage>B)_RT\.csv$")]
    [InlineData(ManualFilenameRuleRole.Retest, ManualRetestSemantics.Numbered, @"^(?<lot_id>A)_(?<test_stage>B)_RT\.csv$")]
    [InlineData(ManualFilenameRuleRole.Retest, ManualRetestSemantics.Unnumbered, @"^(?<lot_id>A)_(?<test_stage>B)_R(?<retest_round>\d+)\.csv$")]
    public void ContradictoryRetestSemanticsOrCaptureGroup_FailsValidation(
        ManualFilenameRuleRole role,
        ManualRetestSemantics semantics,
        string pattern)
    {
        var rules = new List<ManualFilenameRule>
        {
            new()
            {
                Id = "orig-ok",
                Name = "Valid Original",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>A)_(?<test_stage>B)\.csv$"
            }
        };

        if (role == ManualFilenameRuleRole.Original)
        {
            rules[0] = new ManualFilenameRule
            {
                Id = "orig-bad",
                Name = "Invalid Original",
                Role = role,
                RetestSemantics = semantics,
                Pattern = pattern
            };
        }
        else
        {
            rules.Add(new ManualFilenameRule
            {
                Id = "rt-bad",
                Name = "Invalid Retest",
                Role = role,
                RetestSemantics = semantics,
                Pattern = pattern
            });
        }

        var result = new ImportProfileValidator().Validate(CreateValidManualProfile(rules));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == ImportProfileValidationCode.InvalidFilenameRules);
    }

    [Fact]
    public void RuleCountAndPatternLengthLimits_AreEnforced()
    {
        var tooManyRules = Enumerable.Range(1, ImportProfileValidator.MaxManualRuleCount + 1)
            .Select(i => new ManualFilenameRule
            {
                Id = $"r-{i}",
                Name = $"Rule {i}",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv$"
            })
            .ToArray();

        var countResult = new ImportProfileValidator().Validate(CreateValidManualProfile(tooManyRules));
        Assert.False(countResult.IsValid);
        Assert.Contains(countResult.Errors, e => e.Message.Contains("exceeds the maximum allowed limit", StringComparison.OrdinalIgnoreCase));

        var tooLongPattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)_" + new string('a', ImportProfileValidator.MaxManualRulePatternLength) + @"\.csv$";
        var lengthResult = new ImportProfileValidator().Validate(CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-long",
                Name = "Too Long",
                Role = ManualFilenameRuleRole.Original,
                Pattern = tooLongPattern
            }
        ]));
        Assert.False(lengthResult.IsValid);
        Assert.Contains(lengthResult.Errors, e => e.Message.Contains("exceeds the maximum allowed limit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FixedTestStage_WithoutCaptureGroup_PassesValidation_AndPreservesIgnoreCaseDefault()
    {
        var rule = new ManualFilenameRule
        {
            Id = "orig-fixed",
            Name = "Fixed Stage Original",
            Role = ManualFilenameRuleRole.Original,
            Pattern = @"^(?<lot_id>[A-Z0-9]+)_\d{8}\.csv$",
            FixedTestStage = "FT1"
        };

        Assert.False(rule.IgnoreCase);

        var profile = CreateValidManualProfile([rule]);
        var result = new ImportProfileValidator().Validate(profile);
        Assert.True(result.IsValid);

        // Verify defensive cloning preserves FixedTestStage and IgnoreCase.
        var explicitIgnoreCase = rule with { IgnoreCase = true };
        var discovery = new FtFileDiscoveryService().DiscoverFiles(
            CreateValidManualProfile([explicitIgnoreCase]),
            [],
            TestContext.Current.CancellationToken);
        var clonedRule = Assert.Single(discovery.ProfileSnapshot.FilenameRules.ManualRules!);
        Assert.NotSame(explicitIgnoreCase, clonedRule);
        Assert.Equal("FT1", clonedRule.FixedTestStage);
        Assert.True(clonedRule.IgnoreCase);
    }

    [Fact]
    public void FixedTestStage_WithTestStageCaptureGroup_IsRejectedAsContradictory()
    {
        var profile = CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-both",
                Name = "Both Stage Sources",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\d+)\.csv$",
                FixedTestStage = "FT1"
            }
        ]);

        var result = new ImportProfileValidator().Validate(profile);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == ImportProfileValidationCode.InvalidFilenameRules);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" FT1")]
    [InlineData("FT1 ")]
    public void InvalidFixedTestStageValues_AreRejected(string fixedStage)
    {
        var profile = CreateValidManualProfile(
        [
            new ManualFilenameRule
            {
                Id = "orig-bad-fixed",
                Name = "Bad Fixed Stage",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"^(?<lot_id>[A-Z0-9]+)\.csv$",
                FixedTestStage = fixedStage
            }
        ]);

        var result = new ImportProfileValidator().Validate(profile);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field.EndsWith(nameof(ManualFilenameRule.FixedTestStage), StringComparison.Ordinal));
    }

    [Fact]
    public void DefensiveChecks_NullEntriesInvalidEnumsWhitespaceAndIrrelevantLegacyFields()
    {
        // Null rule entry + invalid enum values + whitespace fields are safely rejected.
        var badProfile = CreateValidManualProfile(
        [
            null!,
            new ManualFilenameRule
            {
                Id = "   ",
                Name = "   ",
                Role = (ManualFilenameRuleRole)99,
                RetestSemantics = (ManualRetestSemantics)99,
                Pattern = "   "
            }
        ]);

        var badResult = new ImportProfileValidator().Validate(badProfile);
        Assert.False(badResult.IsValid);
        Assert.Contains(badResult.Errors, e => e.Message.Contains("must not be null", StringComparison.OrdinalIgnoreCase));

        // ManualRegex validation does not depend on irrelevant legacy Structured extraction fields.
        var baseValid = CreateValidManualProfile();
        var withoutLegacyFields = baseValid with
        {
            FilenameRules = baseValid.FilenameRules with
            {
                SegmentDelimiters = [],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = -1 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = -1 },
                Retest = new FilenameRetestRule()
            }
        };

        var validResult = new ImportProfileValidator().Validate(withoutLegacyFields);
        Assert.True(validResult.IsValid);
    }
}
