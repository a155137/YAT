using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;

namespace YAT.Application.Tests;

public sealed class ManualAiRuleAuthoringTests
{
    private static ManualAiRulePackage CreateSamplePackage() => new()
    {
        PackageType = ManualAiRulePackage.ExpectedPackageType,
        PackageVersion = ManualAiRulePackage.CurrentPackageVersion,
        AcceptedExtensions = [".csv", ".Reg.zip"],
        ManualRules =
        [
            new ManualFilenameRule
            {
                Id = "orig-main",
                Name = "Original Standard",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)(?:_P(?<file_part>\d+))?\.csv",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.None,
                IgnoreCase = false
            },
            new ManualFilenameRule
            {
                Id = "orig-fixed",
                Name = "Original Fixed Stage",
                Role = ManualFilenameRuleRole.Original,
                Pattern = @"FIX_(?<lot_id>[A-Za-z0-9]+)\.Reg\.zip",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.None,
                FixedTestStage = "FT1",
                IgnoreCase = true
            },
            new ManualFilenameRule
            {
                Id = "rt-num",
                Name = "Numbered Retest",
                Role = ManualFilenameRuleRole.Retest,
                Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)_R(?<retest_round>\d+)(?:_P(?<file_part>\d+))?\.csv",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.Numbered
            },
            new ManualFilenameRule
            {
                Id = "rt-unnum",
                Name = "Unnumbered Retest",
                Role = ManualFilenameRuleRole.Retest,
                Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>RT)\.csv",
                IsEnabled = true,
                RetestSemantics = ManualRetestSemantics.Unnumbered
            }
        ],
        RetestStageMappings =
        [
            new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT1" }
        ],
        Examples =
        [
            new BatchFilenameValidationItem("LOT1_FT1_P1.csv", "LOT1", "FT1", FtTestRole.Original, null, 1),
            new BatchFilenameValidationItem("fix_LOT2.reg.zip", "LOT2", "FT1", FtTestRole.Original, null, null),
            new BatchFilenameValidationItem("LOT1_FT1_R2_P1.csv", "LOT1", "FT1", FtTestRole.Retest, 2, 1),
            new BatchFilenameValidationItem("LOT1_RT.csv", "LOT1", "FT1", FtTestRole.Retest, null, null)
        ]
    };

    [Fact]
    public void PackageRoundTrip_PlainAndSingleFencedJson_Succeed_WithoutMutatingExistingProfile()
    {
        var parser = new ManualAiRulePackageParser();
        var pkg = CreateSamplePackage();
        var plainJson = parser.Serialize(pkg);

        var plainResult = parser.Parse(plainJson);
        Assert.True(plainResult.IsSuccess);
        Assert.NotNull(plainResult.Package);
        Assert.Equal(4, plainResult.Package!.ManualRules.Count);
        Assert.Equal("FT1", plainResult.Package.ManualRules[1].FixedTestStage);
        Assert.True(plainResult.Package.ManualRules[1].IgnoreCase);
        Assert.Equal(4, plainResult.Package.Examples!.Count);

        var fencedInput = $"""
            Here is the rule package based on your filenames:

            ```json
            {plainJson}
            ```

            Click Paste AI Rules in YAT to apply it.
            """;
        var fencedResult = parser.Parse(fencedInput);
        Assert.True(fencedResult.IsSuccess);
        Assert.Equal(pkg.ManualRules[0].Pattern, fencedResult.Package!.ManualRules[0].Pattern);

        // Failed parse does not mutate an existing ImportProfile.
        var existingProfile = pkg.ToValidationProfile();
        var beforeName = existingProfile.Name;
        var failed = parser.Parse("{ invalid json");
        Assert.False(failed.IsSuccess);
        Assert.Equal(beforeName, existingProfile.Name);
    }

    [Fact]
    public void ParserRejectsUnsupportedVersionsMalformedMultipleBlocksDuplicatesUnknownFieldsInvalidEnumsAndSizeLimits()
    {
        var parser = new ManualAiRulePackageParser();
        var validJson = parser.Serialize(CreateSamplePackage());

        // Unsupported version
        Assert.False(parser.Parse(validJson.Replace("\"packageVersion\": 1", "\"packageVersion\": 2")).IsSuccess);
        // Unsupported packageType
        Assert.False(parser.Parse(validJson.Replace(ManualAiRulePackage.ExpectedPackageType, "other.pkg")).IsSuccess);
        // Malformed JSON
        Assert.False(parser.Parse("{ broken").IsSuccess);
        // Multiple fenced blocks
        var multiFenced = $"```json\n{validJson}\n```\n\n```json\n{validJson}\n```";
        Assert.False(parser.Parse(multiFenced).IsSuccess);
        // Duplicate JSON properties
        var duplicateProp = validJson.Replace("\"packageVersion\": 1,", "\"packageVersion\": 1,\n  \"packageVersion\": 1,");
        Assert.False(parser.Parse(duplicateProp).IsSuccess);
        // Unknown / unexpected field
        var unknownField = validJson.Replace("\"packageVersion\": 1,", "\"packageVersion\": 1,\n  \"structureRules\": {},");
        Assert.False(parser.Parse(unknownField).IsSuccess);
        // Invalid enum
        var invalidEnum = validJson.Replace("\"role\": \"original\"", "\"role\": \"unknown_role\"");
        Assert.False(parser.Parse(invalidEnum).IsSuccess);
        // Oversized input
        Assert.False(parser.Parse(new string(' ', ManualAiRulePackageParser.MaxRawInputLength + 1)).IsSuccess);
        // Too many examples
        var tooManyExamples = CreateSamplePackage() with
        {
            Examples = Enumerable.Range(1, ManualAiRulePackageParser.MaxExamplesCount + 1)
                .Select(i => new BatchFilenameValidationItem($"LOT{i}_FT1.csv"))
                .ToArray()
        };
        Assert.False(parser.Parse(parser.Serialize(tooManyExamples)).IsSuccess);
    }

    [Fact]
    public void PromptBuilder_IsConsistentWithPackageContract_AndExcludesConfidentialInfoByDefault()
    {
        var prompt = new ManualAiPromptBuilder().BuildPrompt();

        Assert.Contains(ManualAiRulePackage.ExpectedPackageType, prompt, StringComparison.Ordinal);
        Assert.Contains(ImportProfileValidator.MaxManualRuleCount.ToString(), prompt, StringComparison.Ordinal);
        Assert.Contains(ImportProfileValidator.MaxManualRulePatternLength.ToString(), prompt, StringComparison.Ordinal);
        Assert.Contains("fixedTestStage", prompt, StringComparison.Ordinal);
        Assert.Contains("ignoreCase", prompt, StringComparison.Ordinal);
        Assert.Contains("retestSemantics", prompt, StringComparison.Ordinal);
        Assert.Contains("retestStageMappings", prompt, StringComparison.Ordinal);
        Assert.Contains("confidential", prompt, StringComparison.OrdinalIgnoreCase);

        var withExplicit = new ManualAiPromptBuilder().BuildPrompt(new ManualAiPromptOptions(
            AcceptedExtensions: [".csv"],
            UserProvidedSampleFileNames: ["DEMO_LOT_FT1.csv"]));
        Assert.Contains("DEMO_LOT_FT1.csv", withExplicit, StringComparison.Ordinal);
    }

    [Fact]
    public void PromptBuilder_IncludesPlainLanguageClarificationGuidance_WithoutAssumingRetestMarkerMeaning()
    {
        var prompt = new ManualAiPromptBuilder().BuildPrompt();

        Assert.Contains("ordinary semiconductor testing terminology", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("actual filename examples", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("internal YAT fields", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do NOT repeat questions", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("distinguish a retest round/pass from a retest stage identifier", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do NOT assume markers like `R1` always mean retest round 1", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("which Original test files/stage the Retest files belong to", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("confirm with the user BEFORE generating", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BatchValidation_WithActualMatcher_DistinguishesOutcomesProducesWarningsCancellationAndCorrectionReport()
    {
        var pkg = CreateSamplePackage();
        var profile = pkg.ToValidationProfile();
        var batchService = new FilenameBatchValidationService();

        // 1. Validate package examples directly -> all match and match expected values.
        var exampleResult = batchService.ValidateWithCancellation(profile, pkg.Examples!, TestContext.Current.CancellationToken);
        Assert.Equal(4, exampleResult.ExtractedCount);
        Assert.Equal(0, exampleResult.FailedCount);
        Assert.Equal(4, exampleResult.ExpectedMatchedCount);
        Assert.Equal(0, exampleResult.ExpectedMismatchedCount);
        Assert.Empty(exampleResult.SemanticWarnings!);

        // 2. Mixed outcomes + case-only LotId/Stage warnings + stage mapping mismatch warning.
        var conflictingProfile = (pkg with
        {
            ManualRules =
            [
                .. pkg.ManualRules.Select(r => r.Id == "orig-main" ? r with { IgnoreCase = true } : r),
                new ManualFilenameRule
                {
                    Id = "orig-overlap",
                    Name = "Overlapping Original",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"DUP_(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\d+)\.csv"
                },
                new ManualFilenameRule
                {
                    Id = "orig-overlap-2",
                    Name = "Overlapping Original 2",
                    Role = ManualFilenameRuleRole.Original,
                    Pattern = @"DUP_(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT1)\.csv"
                },
                new ManualFilenameRule
                {
                    Id = "rt-unmapped",
                    Name = "Unmapped Retest Stage",
                    Role = ManualFilenameRuleRole.Retest,
                    RetestSemantics = ManualRetestSemantics.Numbered,
                    Pattern = @"(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>QA\d+)_R(?<retest_round>\d+)\.csv"
                }
            ]
        }).ToValidationProfile();

        var batchItems = new[]
        {
            new BatchFilenameValidationItem("LOT1_FT1.csv", ExpectedLotId: "LOT1", ExpectedTestStage: "FT2"), // Expected mismatch
            new BatchFilenameValidationItem("lot1_ft1.csv"),                                                   // Case-only difference warning
            new BatchFilenameValidationItem("LOT1_QA1_R1.csv"),                                                // Unmapped Retest stage warning
            new BatchFilenameValidationItem("DUP_LOT1_FT1.csv"),                                               // Ambiguous
            new BatchFilenameValidationItem("UNMATCHED_FILE.csv"),                                             // Unmatched
            new BatchFilenameValidationItem("LOT1_FT1_R0.csv")                                                 // Error (InvalidNumericField)
        };

        var result = batchService.ValidateWithCancellation(conflictingProfile, batchItems, TestContext.Current.CancellationToken);
        Assert.Equal(3, result.ExtractedCount);
        Assert.Equal(3, result.FailedCount);
        Assert.Equal(1, result.UnmatchedCount);
        Assert.Equal(1, result.AmbiguousCount);
        Assert.Equal(1, result.ErrorCount);
        Assert.Equal(1, result.ExpectedMismatchedCount);

        // Case-only identities are NOT merged silently.
        Assert.Equal("LOT1", result.Entries[0].LotId);
        Assert.Equal("lot1", result.Entries[1].LotId);
        Assert.Contains(result.SemanticWarnings!, w => w.Contains("Case-only LotId", StringComparison.Ordinal));
        Assert.Contains(result.SemanticWarnings!, w => w.Contains("Case-only TestStage", StringComparison.Ordinal));
        Assert.Contains(result.SemanticWarnings!, w => w.Contains("RetestStageMappings", StringComparison.Ordinal));

        var ambigEntry = result.Entries[3];
        Assert.Equal(BatchFilenameOutcome.Ambiguous, ambigEntry.Outcome);
        Assert.Equal(["orig-overlap", "orig-overlap-2"], ambigEntry.ConflictingRules!.Select(r => r.Id).ToArray());

        // 3. Cancellation reaches ManualRegex matcher.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => batchService.ValidateWithCancellation(profile, batchItems, cts.Token));

        // 4. AI Correction Report includes relevant errors, conflicts, mismatches, and warnings.
        var report = new ManualAiCorrectionReportBuilder().BuildReport(
            packageErrors: ["Sample package error"],
            batchResult: result);
        Assert.True(report.Length <= ManualAiCorrectionReportBuilder.MaxReportLength);
        Assert.Contains("Sample package error", report, StringComparison.Ordinal);
        Assert.Contains("DUP_LOT1_FT1.csv", report, StringComparison.Ordinal);
        Assert.Contains("Overlapping Original", report, StringComparison.Ordinal);
        Assert.Contains("UNMATCHED_FILE.csv", report, StringComparison.Ordinal);
        Assert.Contains("Expected TestStage 'FT2', got 'FT1'", report, StringComparison.Ordinal);
        Assert.Contains("Case-only LotId", report, StringComparison.Ordinal);
    }

    [Fact]
    public void PromptExample_ParsesAndPassesBatchValidationWithActualMatcher()
    {
        var prompt = new ManualAiPromptBuilder().BuildPrompt();
        var start = prompt.LastIndexOf("```json", StringComparison.Ordinal);
        var end = prompt.IndexOf("```", start + 7, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);

        var exampleBlock = prompt[start..(end + 3)];
        var parsed = new ManualAiRulePackageParser().Parse(exampleBlock);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Errors));

        var batchResult = new FilenameBatchValidationService().ValidateWithCancellation(
            parsed.Package!.ToValidationProfile(),
            parsed.Package.Examples!,
            TestContext.Current.CancellationToken);

        Assert.Equal(4, batchResult.ExtractedCount);
        Assert.Equal(0, batchResult.FailedCount);
        Assert.Equal(4, batchResult.ExpectedMatchedCount);
        Assert.Equal(0, batchResult.ExpectedMismatchedCount);
    }

    [Fact]
    public void ExpectedNullVsUnspecified_DistinguishesOmittedFromExplicitNull()
    {
        var parser = new ManualAiRulePackageParser();
        var json = """
            {
              "packageType": "yat.manual_filename_rules",
              "packageVersion": 1,
              "acceptedExtensions": [".csv"],
              "manualRules": [
                {
                  "id": "rt",
                  "name": "Numbered Retest",
                  "role": "retest",
                  "pattern": "(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\\d+)_R(?<retest_round>\\d+)_P(?<file_part>\\d+)\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "numbered"
                },
                {
                  "id": "orig",
                  "name": "Original",
                  "role": "original",
                  "pattern": "(?<lot_id>[A-Z0-9]+)_(?<test_stage>FT\\d+)\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "none"
                }
              ],
              "examples": [
                {
                  "fileName": "LOT1_FT1_R2_P1.csv",
                  "expectedLotId": "LOT1"
                },
                {
                  "fileName": "LOT1_FT1_R2_P1.csv",
                  "expectedRetestRound": null,
                  "expectedFilePart": null
                }
              ]
            }
            """;

        var parsed = parser.Parse(json);
        Assert.True(parsed.IsSuccess);
        Assert.False(parsed.Package!.Examples![0].CheckExpectedRetestRoundNull);
        Assert.True(parsed.Package.Examples[1].CheckExpectedRetestRoundNull);
        Assert.True(parsed.Package.Examples[1].CheckExpectedFilePartNull);

        var batch = new FilenameBatchValidationService().ValidateWithCancellation(
            parsed.Package.ToValidationProfile(),
            parsed.Package.Examples,
            TestContext.Current.CancellationToken);

        // Item 0: omitted RetestRound/FilePart -> skipped -> ExpectedValuesMatched = true.
        Assert.True(batch.Entries[0].ExpectedValuesMatched);
        // Item 1: explicit null RetestRound/FilePart -> mismatch against actual 2 and 1.
        Assert.False(batch.Entries[1].ExpectedValuesMatched);
        Assert.Contains(batch.Entries[1].Mismatches, m => m.Contains("Expected RetestRound 'null', got '2'", StringComparison.Ordinal));
        Assert.Contains(batch.Entries[1].Mismatches, m => m.Contains("Expected FilePart 'null', got '1'", StringComparison.Ordinal));
    }

    [Fact]
    public void ParserDefensiveChecks_CrlfNullEntriesMissingFieldsAndFullProfileJson_AndCorrectionReportTruncation()
    {
        var parser = new ManualAiRulePackageParser();
        var validJson = parser.Serialize(CreateSamplePackage());

        // CRLF fenced JSON succeeds
        var crlf = "Explanation\r\n```json\r\n" + validJson.Replace("\n", "\r\n") + "\r\n```\r\nDone.";
        Assert.True(parser.Parse(crlf).IsSuccess);

        // Missing required fields, null required fields, null collection entries, and full ImportProfile JSON rejected
        Assert.False(parser.Parse("{\"packageType\":\"yat.manual_filename_rules\",\"packageVersion\":1}").IsSuccess);
        Assert.False(parser.Parse(validJson.Replace("\"manualRules\": [", "\"manualRules\": [null,")).IsSuccess);
        Assert.False(parser.Parse(validJson.Replace("\".csv\"", "null")).IsSuccess);

        var fullProfileJson = Infrastructure_DummyProfileLikeJson();
        Assert.False(parser.Parse(fullProfileJson).IsSuccess);

        // Correction report includes user-provided package context and clearly indicates truncation at MaxReportLength.
        var manyErrors = Enumerable.Range(1, 500)
            .Select(i => $"Validation error #{i}: detailed diagnostic text padding for truncation verification.")
            .ToArray();
        var truncatedReport = new ManualAiCorrectionReportBuilder().BuildReport(
            packageErrors: manyErrors,
            batchResult: null,
            currentPackage: CreateSamplePackage());

        Assert.True(truncatedReport.Length <= ManualAiCorrectionReportBuilder.MaxReportLength);
        Assert.Contains("Current Package Context", truncatedReport, StringComparison.Ordinal);
        Assert.Contains("TRUNCATED", truncatedReport, StringComparison.Ordinal);
        Assert.Contains("incomplete", truncatedReport, StringComparison.OrdinalIgnoreCase);
    }

    private static string Infrastructure_DummyProfileLikeJson() => """
        {
          "id": "11111111-1111-1111-1111-111111111111",
          "name": "FullProfile",
          "schemaVersion": 3,
          "filenameRules": {},
          "structureRules": {},
          "binRules": {},
          "missingValueRules": {}
        }
        """;
}
