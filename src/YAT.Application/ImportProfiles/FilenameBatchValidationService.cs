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
        IReadOnlyList<BatchFilenameValidationItem> items) =>
        ValidateWithCancellation(profile, items, CancellationToken.None);

    public BatchFilenameValidationResult ValidateWithCancellation(
        ImportProfile profile,
        IReadOnlyList<BatchFilenameValidationItem> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(items);

        var entries = new List<BatchFilenameValidationEntry>(items.Count);
        var extractedCount = 0;
        var failedCount = 0;
        var unmatchedCount = 0;
        var ambiguousCount = 0;
        var errorCount = 0;
        var expectedCheckedCount = 0;
        var expectedMatchedCount = 0;
        var expectedMismatchedCount = 0;

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hasExpected = item.ExpectedLotId is not null
                || item.ExpectedTestStage is not null
                || item.ExpectedRetestRole is not null
                || item.ExpectedRetestRound is not null
                || item.ExpectedFilePart is not null
                || item.CheckExpectedRetestRoundNull
                || item.CheckExpectedFilePartNull;

            var match = _matcher.MatchWithCancellation(profile, item.FileName, cancellationToken);
            if (!match.IsSuccess || match.Value is not { } matched)
            {
                failedCount++;
                var outcome = ClassifyFailureOutcome(match.ErrorCode);
                switch (outcome)
                {
                    case BatchFilenameOutcome.Unmatched:
                        unmatchedCount++;
                        break;
                    case BatchFilenameOutcome.Ambiguous:
                        ambiguousCount++;
                        break;
                    default:
                        errorCount++;
                        break;
                }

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
                    Mismatches: hasExpected ? [match.ErrorMessage ?? "Filename extraction failed."] : [],
                    Outcome: outcome,
                    MatchedRule: match.MatchedRule,
                    ConflictingRules: match.ConflictingRules));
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
                Mismatches: mismatches,
                Outcome: BatchFilenameOutcome.Matched,
                MatchedRule: match.MatchedRule));
        }

        var semanticWarnings = BuildSemanticWarnings(entries);

        return new BatchFilenameValidationResult(
            items.Count,
            extractedCount,
            failedCount,
            expectedCheckedCount,
            expectedMatchedCount,
            expectedMismatchedCount,
            entries,
            unmatchedCount,
            ambiguousCount,
            errorCount,
            semanticWarnings);
    }

    private static BatchFilenameOutcome ClassifyFailureOutcome(FilenameMatchErrorCode? errorCode) => errorCode switch
    {
        FilenameMatchErrorCode.PatternMismatch or FilenameMatchErrorCode.ExtensionNotAccepted => BatchFilenameOutcome.Unmatched,
        FilenameMatchErrorCode.AmbiguousMatch => BatchFilenameOutcome.Ambiguous,
        _ => BatchFilenameOutcome.Error
    };

    private static IReadOnlyList<string> BuildSemanticWarnings(IReadOnlyList<BatchFilenameValidationEntry> entries)
    {
        var matched = entries.Where(e => e.ExtractionSucceeded && e.LotId is not null && e.TestStage is not null).ToList();
        if (matched.Count == 0)
        {
            return [];
        }

        var warnings = new List<string>();

        // Detect case-only LotId differences without normalizing or merging identities.
        foreach (var group in matched
            .Select(e => e.LotId!)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1))
        {
            warnings.Add($"Case-only LotId difference detected ({string.Join(", ", group.OrderBy(v => v, StringComparer.Ordinal))}); YAT treats these as distinct lots.");
        }

        // Detect case-only TestStage differences without normalizing or merging identities.
        foreach (var group in matched
            .Select(e => e.TestStage!)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1))
        {
            warnings.Add($"Case-only TestStage difference detected ({string.Join(", ", group.OrderBy(v => v, StringComparer.Ordinal))}); YAT treats these as distinct stages.");
        }

        // Detect potentially inconsistent Original vs Retest stage mapping.
        var originalStages = matched
            .Where(e => e.RetestRole == FtTestRole.Original)
            .Select(e => e.TestStage!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        var retestStages = matched
            .Where(e => e.RetestRole == FtTestRole.Retest)
            .Select(e => e.TestStage!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        if (originalStages.Length > 0 && retestStages.Length > 0)
        {
            var originalSet = new HashSet<string>(originalStages, StringComparer.Ordinal);
            var unmappedRetestStages = retestStages.Where(s => !originalSet.Contains(s)).ToArray();
            if (unmappedRetestStages.Length > 0)
            {
                warnings.Add(
                    $"Retest TestStage(s) [{string.Join(", ", unmappedRetestStages)}] do not match any Original TestStage [{string.Join(", ", originalStages)}]; verify RetestStageMappings.");
            }
        }

        return Array.AsReadOnly(warnings.ToArray());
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
        else if (item.ExpectedRetestRound is null && item.CheckExpectedRetestRoundNull && actual.RetestRound is not null)
        {
            mismatches.Add($"Expected RetestRound 'null', got '{actual.RetestRound}'.");
        }

        if (item.ExpectedFilePart is not null && item.ExpectedFilePart != actual.FilePart)
        {
            mismatches.Add($"Expected FilePart '{item.ExpectedFilePart}', got '{actual.FilePart?.ToString() ?? "null"}'.");
        }
        else if (item.ExpectedFilePart is null && item.CheckExpectedFilePartNull && actual.FilePart is not null)
        {
            mismatches.Add($"Expected FilePart 'null', got '{actual.FilePart}'.");
        }

        return mismatches;
    }
}
