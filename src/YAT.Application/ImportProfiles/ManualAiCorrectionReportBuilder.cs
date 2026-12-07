using System.Text;

namespace YAT.Application.ImportProfiles;

// Generates a bounded, user-triggered correction report for external AI when package parsing or
// semantic batch validation detects errors, conflicts, or warnings (FT-E03D).
// Never includes datalog file contents or unrelated ImportProfile settings.
public sealed class ManualAiCorrectionReportBuilder
{
    public const int MaxReportLength = 16_384;

    public string BuildReport(
        IReadOnlyList<string>? packageErrors = null,
        BatchFilenameValidationResult? batchResult = null,
        ManualAiRulePackage? currentPackage = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Please fix the YAT Manual AI Rule Package based on the validation diagnostics below and return ONE complete, corrected ```json ... ``` package.");
        sb.AppendLine();

        if (currentPackage is not null)
        {
            var pkgJson = new ManualAiRulePackageParser().Serialize(currentPackage);
            if (pkgJson.Length <= MaxReportLength / 2)
            {
                sb.AppendLine("## Current Package Context");
                sb.AppendLine("```json");
                sb.AppendLine(pkgJson);
                sb.AppendLine("```");
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("## Current Package Context");
                sb.AppendLine($"(Omitted because serialized package size {pkgJson.Length} chars exceeds inline budget; {currentPackage.ManualRules.Count} rules configured.)");
                sb.AppendLine();
            }
        }

        var truncated = false;
        var omittedCount = 0;

        if (packageErrors is { Count: > 0 })
        {
            sb.AppendLine("## Package Validation Errors");
            for (var i = 0; i < packageErrors.Count; i++)
            {
                if (sb.Length >= MaxReportLength - 256)
                {
                    truncated = true;
                    omittedCount += packageErrors.Count - i;
                    break;
                }

                sb.AppendLine($"- {packageErrors[i]}");
            }
            sb.AppendLine();
        }

        if (batchResult is not null && !truncated)
        {
            sb.AppendLine($"## Batch Validation Summary (Total: {batchResult.TotalCount}, Matched: {batchResult.ExtractedCount}, Unmatched: {batchResult.UnmatchedCount}, Ambiguous: {batchResult.AmbiguousCount}, Error: {batchResult.ErrorCount})");

            if (batchResult.SemanticWarnings is { Count: > 0 })
            {
                sb.AppendLine("### Semantic Warnings");
                foreach (var w in batchResult.SemanticWarnings)
                {
                    if (sb.Length >= MaxReportLength - 256)
                    {
                        truncated = true;
                        break;
                    }

                    sb.AppendLine($"- {w}");
                }
            }

            var failedOrMismatched = batchResult.Entries
                .Where(e => e.Outcome != BatchFilenameOutcome.Matched || e.ExpectedValuesMatched == false)
                .ToList();

            for (var i = 0; i < failedOrMismatched.Count; i++)
            {
                if (sb.Length >= MaxReportLength - 256)
                {
                    truncated = true;
                    omittedCount += failedOrMismatched.Count - i;
                    break;
                }

                var entry = failedOrMismatched[i];
                sb.AppendLine($"- File: {entry.FileName} | Outcome: {entry.Outcome}");
                if (entry.MatchedRule is { } matchedRule)
                {
                    sb.AppendLine($"  MatchedRule: {matchedRule.Name} ({matchedRule.Id})");
                }

                if (entry.ConflictingRules is { Count: > 0 })
                {
                    sb.AppendLine($"  ConflictingRules: {string.Join(", ", entry.ConflictingRules.Select(r => $"{r.Name} ({r.Id})"))}");
                }

                if (!string.IsNullOrWhiteSpace(entry.Diagnostic))
                {
                    sb.AppendLine($"  Diagnostic: {entry.Diagnostic}");
                }

                if (entry.ExtractionSucceeded)
                {
                    sb.AppendLine($"  Actual: LotId={entry.LotId}, Stage={entry.TestStage}, Role={entry.RetestRole}, Round={entry.RetestRound?.ToString() ?? "null"}, Part={entry.FilePart?.ToString() ?? "null"}");
                }

                if (entry.Mismatches.Count > 0)
                {
                    sb.AppendLine($"  ExpectedMismatches: {string.Join("; ", entry.Mismatches)}");
                }
            }
        }

        if (truncated)
        {
            var notice = $"\n[TRUNCATED: Output reached {MaxReportLength} char limit; {omittedCount} diagnostic item(s) omitted. This report is incomplete.]";
            var maxBody = MaxReportLength - notice.Length;
            if (sb.Length > maxBody)
            {
                sb.Length = Math.Max(0, maxBody);
            }

            sb.Append(notice);
        }

        var result = sb.ToString();
        if (result.Length > MaxReportLength)
        {
            const string hardNotice = "\n[TRUNCATED: Report exceeded size limit and is incomplete.]";
            return result[..(MaxReportLength - hardNotice.Length)] + hardNotice;
        }

        return result;
    }
}
