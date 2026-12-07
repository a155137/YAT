using System.Text;

namespace YAT.Application.ImportProfiles;

public sealed record ManualAiPromptOptions(
    IReadOnlyList<string>? AcceptedExtensions = null,
    IReadOnlyList<string>? UserProvidedSampleFileNames = null);

// Builds a self-contained, offline prompt for external AI assistants to guide semiconductor engineers
// (without Regex/JSON/Markdown background) through creating a valid ManualAiRulePackage V1.
public sealed class ManualAiPromptBuilder
{
    public string BuildPrompt(ManualAiPromptOptions? options = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are helping a semiconductor test engineer create a YAT Advanced Manual Filename Rule Package.");
        sb.AppendLine("The user may have NO knowledge of Regular Expressions, JSON, or Markdown. Keep explanations simple, clear, and respond in the user's language.");
        sb.AppendLine();
        sb.AppendLine("## Safety & Privacy");
        sb.AppendLine("- Do NOT ask for or inspect confidential datalog file contents. Filenames only (anonymized filenames are fine).");
        sb.AppendLine();
        sb.AppendLine("## Guided Workflow");
        sb.AppendLine("1. Ask the user for representative Original and Retest filenames (including file extensions).");
        sb.AppendLine("2. Identify Lot ID, Test Stage, Original vs. Retest runs, Retest Round/pass (numbered vs. unnumbered), and optional split File Part from those filenames.");
        sb.AppendLine("3. If any naming convention detail is missing or ambiguous, ask only necessary clarification questions BEFORE generating rules:");
        sb.AppendLine("   - Use ordinary semiconductor testing terminology; NEVER ask the user to understand or choose internal YAT fields (such as `retestSemantics`, `retestStageMappings`, `fixedTestStage`, `retest_round`, or `file_part`).");
        sb.AppendLine("   - Reference the user's actual filename examples directly when asking questions, and do NOT repeat questions whose answers are already known from the filenames or earlier messages.");
        sb.AppendLine("   - Clearly distinguish a retest round/pass from a retest stage identifier, and do NOT assume markers like `R1` always mean retest round 1.");
        sb.AppendLine("   - Ask which Original test files/stage the Retest files belong to using concrete examples (for example, instead of asking which stage `R1`/`R2`/`R3` maps to, show the observed Original and Retest filenames and ask whether they represent successive retests of the same Original stage).");
        sb.AppendLine("4. Summarize your interpreted naming convention in plain language and confirm with the user BEFORE generating the final JSON package.");
        sb.AppendLine("5. When ready, output ONE complete, valid AI Rule Package inside a single ```json ... ``` code block, and explain in simple steps how to click 'Paste AI Rules' in YAT.");
        sb.AppendLine();
        sb.AppendLine("## Exact YAT AI Rule Package Contract (V1)");
        sb.AppendLine($"- `packageType`: MUST be \"{ManualAiRulePackage.ExpectedPackageType}\"");
        sb.AppendLine($"- `packageVersion`: MUST be {ManualAiRulePackage.CurrentPackageVersion}");
        sb.AppendLine("- `acceptedExtensions`: array of lowercase/canonical dot-prefixed extensions (e.g. [\".csv\", \".Reg.zip\"]). Longest compound extension matches first.");
        sb.AppendLine("- `manualRules`: array of 1 to " + ImportProfileValidator.MaxManualRuleCount + " rules (at least 1 enabled Original rule). Each rule object has:");
        sb.AppendLine($"  - `id`: unique string (max {ImportProfileValidator.MaxManualRuleIdLength} chars)");
        sb.AppendLine($"  - `name`: human-readable rule name (max {ImportProfileValidator.MaxManualRuleNameLength} chars)");
        sb.AppendLine("  - `role`: \"original\" or \"retest\"");
        sb.AppendLine($"  - `pattern`: .NET regular expression (max {ImportProfileValidator.MaxManualRulePatternLength} chars).");
        sb.AppendLine("    - YAT matches the COMPLETE filename including extension (excluding directory path) with full-string matching.");
        sb.AppendLine("    - Do NOT use overly broad patterns like .* or .+ that could swallow Retest markers.");
        sb.AppendLine("    - Required named capture group: `(?<lot_id>...)` (non-empty, no leading/trailing spaces).");
        sb.AppendLine("    - Stage source (EXACTLY ONE): either `(?<test_stage>...)` capture group OR `fixedTestStage` string (mutually exclusive).");
        sb.AppendLine("    - Optional named capture group: `(?<file_part>...)` (positive integer >= 1 only).");
        sb.AppendLine("  - `isEnabled`: boolean (true/false)");
        sb.AppendLine("  - `retestSemantics`: \"none\" for Original; \"numbered\" (requires `(?<retest_round>...)` positive integer >= 1; NEVER guess round from timestamps) or \"unnumbered\" (must NOT define `retest_round`) for Retest.");
        sb.AppendLine("  - `fixedTestStage`: optional non-empty string without leading/trailing whitespace (only when `test_stage` group is omitted).");
        sb.AppendLine("  - `ignoreCase`: boolean (default false). Controls regex matching only; captured Lot ID and Test Stage keep original casing.");
        sb.AppendLine("- `retestStageMappings`: optional array of stage mappings applied ONLY to Retest files (e.g. {\"kind\": \"exact\"|\"prefix\", \"retestStage\": \"RT\", \"canonicalStage\": \"FT1\"}).");
        sb.AppendLine("- `examples`: optional array (max " + ManualAiRulePackageParser.MaxExamplesCount + " items) of representative filenames with expected values (`fileName`, `expectedLotId`, `expectedTestStage`, `expectedRetestRole`, `expectedRetestRound`, `expectedFilePart`). Omitted expected fields are not checked; explicit `null` for `expectedRetestRound`/`expectedFilePart` asserts the extracted value is null.");
        sb.AppendLine("- Input limits & escaping: Raw JSON/text input must not exceed " + ManualAiRulePackageParser.MaxRawInputLength + " characters. Escape .NET regex backslashes properly in JSON (e.g. `\\\\d+`, `\\\\.`).");
        sb.AppendLine("- Unsupported scenarios (clarify with user if encountered): non-integer `retest_round`/`file_part` (such as `PartA` or `0`), guessing retest order from timestamps, or missing Lot ID.");
        sb.AppendLine();
        sb.AppendLine("## Strict Conflict Rule");
        sb.AppendLine("- Original and Retest rules MUST NOT overlap on the same filename. YAT rejects any filename matching 2 or more enabled rules as Ambiguous.");
        sb.AppendLine();
        sb.AppendLine("## Complete Valid Package Example");
        sb.AppendLine("```json");
        sb.AppendLine("""
            {
              "packageType": "yat.manual_filename_rules",
              "packageVersion": 1,
              "acceptedExtensions": [".csv"],
              "manualRules": [
                {
                  "id": "orig-main",
                  "name": "Standard Original",
                  "role": "original",
                  "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\\d+)(?:_P(?<file_part>\\d+))?\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "none",
                  "ignoreCase": false
                },
                {
                  "id": "orig-fixed",
                  "name": "Fixed Stage Original",
                  "role": "original",
                  "pattern": "ENG_(?<lot_id>[A-Za-z0-9]+)\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "none",
                  "fixedTestStage": "FT1",
                  "ignoreCase": true
                },
                {
                  "id": "rt-num",
                  "name": "Numbered Retest",
                  "role": "retest",
                  "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>FT\\d+)_R(?<retest_round>\\d+)\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "numbered",
                  "ignoreCase": false
                },
                {
                  "id": "rt-unnum",
                  "name": "Unnumbered Retest Mapped",
                  "role": "retest",
                  "pattern": "(?<lot_id>[A-Za-z0-9]+)_(?<test_stage>RT)\\.csv",
                  "isEnabled": true,
                  "retestSemantics": "unnumbered",
                  "ignoreCase": false
                }
              ],
              "retestStageMappings": [
                {
                  "kind": "exact",
                  "retestStage": "RT",
                  "canonicalStage": "FT1"
                }
              ],
              "examples": [
                {
                  "fileName": "LOT1_FT1_P1.csv",
                  "expectedLotId": "LOT1",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "original",
                  "expectedRetestRound": null,
                  "expectedFilePart": 1
                },
                {
                  "fileName": "eng_LOT2.CSV",
                  "expectedLotId": "LOT2",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "original",
                  "expectedRetestRound": null,
                  "expectedFilePart": null
                },
                {
                  "fileName": "LOT1_FT1_R2.csv",
                  "expectedLotId": "LOT1",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "retest",
                  "expectedRetestRound": 2,
                  "expectedFilePart": null
                },
                {
                  "fileName": "LOT1_RT.csv",
                  "expectedLotId": "LOT1",
                  "expectedTestStage": "FT1",
                  "expectedRetestRole": "retest",
                  "expectedRetestRound": null,
                  "expectedFilePart": null
                }
              ]
            }
            """);
        sb.AppendLine("```");

        if (options?.AcceptedExtensions is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## User-Selected Extensions");
            sb.AppendLine(string.Join(", ", options.AcceptedExtensions));
        }

        if (options?.UserProvidedSampleFileNames is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## User-Provided Sample Filenames");
            foreach (var name in options.UserProvidedSampleFileNames)
            {
                sb.AppendLine($"- {name}");
            }
        }

        return sb.ToString();
    }
}
