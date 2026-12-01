using YAT.Application.FtImport;

namespace YAT.Application.ImportProfiles;

// Pure string-based batch filename validation service (FT-E01B).
// Delegates all extraction to FilenameRuleMatcher without opening or parsing datalog files,
// and strictly distinguishes extraction success from user-supplied expected-value agreement.
public sealed class FilenameBatchValidationService
{
    private readonly FilenameRuleMatcher _matcher;

    public FilenameBatchValidationService(FilenameRuleMatcher? matcher = null)
    {
        _matcher = matcher ?? new FilenameRuleMatcher();
    }

    public BatchFilenameValidationResult Validate(
        ImportProfile profile,
        IReadOnlyList<BatchFilenameValidationItem> items)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(items);

        var entries = new List<BatchFilenameValidationEntry>(items.Count);
        var extractedCount = 0;
        var failedCount = 0;
        var expectedCheckedCount = 0;
        var expectedMatchedCount = 0;
        var expectedMismatchedCount = 0;

        foreach (var item in items)
        {
            var hasExpected = item.ExpectedLotId is not null
                || item.ExpectedTestStage is not null
                || item.ExpectedRetestRole is not null
                || item.ExpectedRetestRound is not null
                || item.ExpectedFilePart is not null;

            var match = _matcher.Match(profile, item.FileName);
            if (!match.IsSuccess || match.Value is not { } matched)
            {
                failedCount++;
                bool? expectedMatched = hasExpected ? false : null;
                if (hasExpected)
                {
                    expectedCheckedCount++;
                    expectedMismatchedCount++;
                }

                entries.Add(new BatchFilenameValidationEntry(
                    item.FileName,
                    ExtractionSucceeded: false,
                    LotId: null,
                    TestStage: null,
                    RetestRole: null,
                    RetestRound: null,
                    FilePart: null,
                    ErrorCode: match.ErrorCode,
                    Diagnostic: match.ErrorMessage,
                    HasExpectedValues: hasExpected,
                    ExpectedValuesMatched: expectedMatched,
                    Mismatches: hasExpected ? [match.ErrorMessage ?? "Filename extraction failed."] : []));
                continue;
            }

            extractedCount++;
            var mismatches = CompareExpected(item, matched);
            bool? expectedOk = null;
            if (hasExpected)
            {
                expectedCheckedCount++;
                expectedOk = mismatches.Count == 0;
                if (expectedOk.Value)
                {
                    expectedMatchedCount++;
                }
                else
                {
                    expectedMismatchedCount++;
                }
            }

            entries.Add(new BatchFilenameValidationEntry(
                item.FileName,
                ExtractionSucceeded: true,
                LotId: matched.LotId,
                TestStage: matched.TestStage,
                RetestRole: matched.TestRole,
                RetestRound: matched.RetestRound,
                FilePart: matched.FilePart,
                ErrorCode: null,
                Diagnostic: null,
                HasExpectedValues: hasExpected,
                ExpectedValuesMatched: expectedOk,
                Mismatches: mismatches));
        }

        return new BatchFilenameValidationResult(
            items.Count,
            extractedCount,
            failedCount,
            expectedCheckedCount,
            expectedMatchedCount,
            expectedMismatchedCount,
            entries);
    }

    private static List<string> CompareExpected(BatchFilenameValidationItem item, MatchedDatalogFilename actual)
    {
        var mismatches = new List<string>();
        if (item.ExpectedLotId is not null && !string.Equals(item.ExpectedLotId, actual.LotId, StringComparison.Ordinal))
        {
            mismatches.Add($"Expected LotId '{item.ExpectedLotId}', got '{actual.LotId}'.");
        }

        if (item.ExpectedTestStage is not null && !string.Equals(item.ExpectedTestStage, actual.TestStage, StringComparison.Ordinal))
        {
            mismatches.Add($"Expected TestStage '{item.ExpectedTestStage}', got '{actual.TestStage}'.");
        }

        if (item.ExpectedRetestRole is not null && item.ExpectedRetestRole != actual.TestRole)
        {
            mismatches.Add($"Expected RetestRole '{item.ExpectedRetestRole}', got '{actual.TestRole}'.");
        }

        if (item.ExpectedRetestRound is not null && item.ExpectedRetestRound != actual.RetestRound)
        {
            mismatches.Add($"Expected RetestRound '{item.ExpectedRetestRound}', got '{actual.RetestRound?.ToString() ?? "null"}'.");
        }

        if (item.ExpectedFilePart is not null && item.ExpectedFilePart != actual.FilePart)
        {
            mismatches.Add($"Expected FilePart '{item.ExpectedFilePart}', got '{actual.FilePart?.ToString() ?? "null"}'.");
        }

        return mismatches;
    }
}
