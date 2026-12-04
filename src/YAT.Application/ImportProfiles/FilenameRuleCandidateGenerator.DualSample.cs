using System.Text;
using System.Text.RegularExpressions;
using YAT.Application.FtImport;

namespace YAT.Application.ImportProfiles;

public sealed partial class FilenameRuleCandidateGenerator
{
    public static FilenameStageMapping? SuggestStageMapping(string originalStage, string retestStage)
    {
        if (string.IsNullOrWhiteSpace(originalStage)
            || string.IsNullOrWhiteSpace(retestStage)
            || string.Equals(originalStage, retestStage, StringComparison.Ordinal))
        {
            return null;
        }

        // Find longest common non-empty numeric suffix so prefix pairs like F1/R1 generalize to R->F (R1->F1, R2->F2, R3->F3),
        // without over-generalizing purely alphabetic stage names like FT/RT into Prefix R->F.
        var suffixLen = 0;
        var maxCommon = Math.Min(originalStage.Length, retestStage.Length) - 1;
        while (suffixLen < maxCommon
            && char.IsDigit(originalStage[originalStage.Length - 1 - suffixLen])
            && originalStage[originalStage.Length - 1 - suffixLen] == retestStage[retestStage.Length - 1 - suffixLen])
        {
            suffixLen++;
        }

        if (suffixLen > 0)
        {
            var origPrefix = originalStage[..^suffixLen];
            var retestPrefix = retestStage[..^suffixLen];
            if (origPrefix.Length > 0
                && retestPrefix.Length > 0
                && !string.Equals(origPrefix, retestPrefix, StringComparison.Ordinal))
            {
                return new FilenameStageMapping
                {
                    Kind = FilenameStageMappingKind.Prefix,
                    RetestStage = retestPrefix,
                    CanonicalStage = origPrefix
                };
            }
        }

        return new FilenameStageMapping
        {
            Kind = FilenameStageMappingKind.Exact,
            RetestStage = retestStage,
            CanonicalStage = originalStage
        };
    }

    private FilenameCandidateGenerationResult GenerateDualSample(
        FilenameCandidateGenerationRequest request,
        string origFileName,
        string origStem,
        IReadOnlyList<string> extensions,
        int maxCandidates)
    {
        var retestSample = request.RetestSample!;
        if (string.IsNullOrWhiteSpace(retestSample.FileName))
        {
            return FilenameCandidateGenerationResult.Failure("Retest sample filename is required when RetestSample is provided.");
        }

        if (request.Selections.Any(s => s.Role == VisualFilenameRole.RetestRound))
        {
            return FilenameCandidateGenerationResult.Failure("RetestRound is not applicable to the Original sample.");
        }

        var origLot = request.Selections.FirstOrDefault(s => s.Role == VisualFilenameRole.LotId);
        var origStageSel = request.Selections.FirstOrDefault(s => s.Role == VisualFilenameRole.TestStage);
        if (origLot is null || origStageSel is null)
        {
            return FilenameCandidateGenerationResult.Failure("Original sample requires both LotId and TestStage selections.");
        }

        var retestFileName = Path.GetFileName(retestSample.FileName.Trim());
        var retestExt = MatchLongestExtension(retestFileName, extensions)
            ?? InferExtension(retestFileName)
            ?? ".csv";
        if (!extensions.Contains(retestExt, StringComparer.OrdinalIgnoreCase))
        {
            extensions = [.. extensions, retestExt];
        }

        var retestStem = retestFileName.EndsWith(retestExt, StringComparison.OrdinalIgnoreCase)
            ? retestFileName[..^retestExt.Length]
            : Path.GetFileNameWithoutExtension(retestFileName);
        if (string.IsNullOrEmpty(retestStem))
        {
            return FilenameCandidateGenerationResult.Failure("Retest sample filename has no stem before extension.");
        }

        if (retestSample.Selections is null || retestSample.Selections.Count == 0)
        {
            return FilenameCandidateGenerationResult.Failure("Retest sample requires LotId and TestStage selections.");
        }

        if (!ValidateSelections(retestStem, retestSample.Selections, out var retestSelError))
        {
            return FilenameCandidateGenerationResult.Failure($"Retest sample: {retestSelError}");
        }

        var retestLot = retestSample.Selections.FirstOrDefault(s => s.Role == VisualFilenameRole.LotId);
        var retestStageSel = retestSample.Selections.FirstOrDefault(s => s.Role == VisualFilenameRole.TestStage);
        if (retestLot is null || retestStageSel is null)
        {
            return FilenameCandidateGenerationResult.Failure("Retest sample requires both LotId and TestStage selections.");
        }

        var delimiters = ResolveDelimiters(request);
        var diagnostics = new List<string>();
        var warnings = new List<string>();

        // Resolve TestStage mapping (only needed when Retest TestStage differs from Original TestStage).
        IReadOnlyList<FilenameStageMapping>? activeMappings = null;
        IReadOnlyList<FilenameStageMapping>? suggestedMappings = null;
        var requiresStageConfirmation = false;

        var origStageText = origStageSel.SelectedText;
        var retestStageText = retestStageSel.SelectedText;

        if (!string.Equals(origStageText, retestStageText, StringComparison.Ordinal))
        {
            if (request.ConfirmedStageMappings is { Count: > 0 } confirmed)
            {
                var mapped = FilenameRuleMatcher.ApplyRetestStageMapping(
                    retestStageText,
                    FtTestRole.Retest,
                    isSchemaV2: true,
                    confirmed);
                if (!string.Equals(mapped, origStageText, StringComparison.Ordinal))
                {
                    return FilenameCandidateGenerationResult.Failure(
                        $"Confirmed stage mapping maps Retest stage '{retestStageText}' to '{mapped}', which does not match Original stage '{origStageText}'.",
                        [$"Expected canonical stage '{origStageText}' for Retest stage '{retestStageText}'."]);
                }

                activeMappings = confirmed;
            }
            else
            {
                var suggested = SuggestStageMapping(origStageText, retestStageText);
                if (suggested is not null)
                {
                    activeMappings = [suggested];
                    suggestedMappings = [suggested];
                    requiresStageConfirmation = true;
                    warnings.Add(
                        $"Suggested TestStage mapping ({suggested.Kind}: '{suggested.RetestStage}' -> '{suggested.CanonicalStage}') requires explicit user confirmation before applying.");
                }
            }
        }
        else if (request.ConfirmedStageMappings is { Count: > 0 } extraConfirmed)
        {
            activeMappings = extraConfirmed;
        }

        // Prepare effective Retest selections: if RetestRound is selected without explicit RetestRole,
        // expand RetestRole to its enclosing delimiter-bounded token ONLY if it contains a non-digit marker (e.g., "RT1" around "1").
        var retestEffectiveSelections = BuildEffectiveRetestSelections(retestStem, retestSample.Selections, delimiters);
        var hasRetestRound = retestEffectiveSelections.Any(s => s.Role == VisualFilenameRole.RetestRound);
        var hasExplicitRetestRole = retestEffectiveSelections.Any(s => s.Role == VisualFilenameRole.RetestRole);
        var hasPartialRetestStage = HasNonDelimiterNeighbor(retestStem, retestStageSel, delimiters);
        var hasSeparateRoleAndRound = HasSeparateRetestRoleAndRound(retestEffectiveSelections, retestStem, delimiters);

        // Build sample evaluation list: [0] Original, [1] Retest (with canonical TestStage expectation), [2..] AdditionalSamples.
        var canonicalRetestSelections = retestSample.Selections
            .Select(s => s.Role == VisualFilenameRole.TestStage
                ? s with { SelectedText = origStageText }
                : s)
            .ToArray();

        var evalSamples = new List<SampleEntry>
        {
            new(origFileName, origStem, request.Selections, FtTestRole.Original),
            new(retestFileName, retestStem, canonicalRetestSelections, FtTestRole.Retest)
        };
        if (request.AdditionalSamples is not null)
        {
            foreach (var add in request.AdditionalSamples)
            {
                if (!string.IsNullOrWhiteSpace(add.FileName))
                {
                    evalSamples.Add(new(Path.GetFileName(add.FileName.Trim()), string.Empty, add.Selections, add.ExpectedRole));
                }
            }
        }

        var rawCandidates = new List<FilenameRuleCandidate>();

        // Strategy 1: Same-structure unified BoundaryRegex with optional retest segment (e.g., Case B: LOT01_FT1 / LOT01_FT1_RT1).
        if (!hasPartialRetestStage
            && !hasSeparateRoleAndRound
            && string.Equals(origStageText, retestStageText, StringComparison.Ordinal)
            && (hasRetestRound || hasExplicitRetestRole))
        {
            var unifiedPattern = BuildRegexPattern(
                retestStem,
                retestEffectiveSelections,
                delimiters,
                allowOptionalPrefix: request.AllowOptionalPrefix,
                allowOptionalRetest: true,
                fixedLengths: false);

            var unifiedRuleSet = new FilenameRuleSet
            {
                AcceptedExtensions = extensions,
                Mode = FilenameRuleMode.Regex,
                SegmentDelimiters = delimiters,
                LotId = PlaceholderFieldRule(),
                TestStage = PlaceholderFieldRule(),
                Retest = new FilenameRetestRule
                {
                    RoleField = null,
                    OriginalToken = request.OriginalToken,
                    RetestMarker = hasRetestRound ? request.RetestMarker : ResolveExplicitRetestMarker(request, retestEffectiveSelections, activeMappings),
                    RetestRoundField = null,
                    AllowUnnumberedRegexRetest = !hasRetestRound ? true : null
                },
                FilePart = null,
                AdvancedRegexPattern = unifiedPattern,
                RetestStageMappings = activeMappings
            };

            EvaluateAndAddDualCandidate(
                "dual-unified-boundary-regex",
                FilenameRuleCandidateKind.BoundaryRegex,
                "Unified Optional-Retest Rule",
                "Matches Original and Retest filenames using a single anchored pattern with an optional Retest segment.",
                unifiedRuleSet,
                evalSamples,
                warnings,
                suggestedMappings,
                requiresStageConfirmation,
                rawCandidates,
                diagnostics);
        }

        // Strategy 2: Dual-branch anchored Regex ^(?:<OriginalBranch>|<RetestBranch>)$ (e.g., Case A: different structures).
        TryAddDualBranchRegexCandidate(
            request,
            origStem,
            retestStem,
            request.Selections,
            retestEffectiveSelections,
            origStageText,
            retestStageText,
            hasRetestRound,
            activeMappings,
            suggestedMappings,
            requiresStageConfirmation,
            extensions,
            delimiters,
            evalSamples,
            warnings,
            rawCandidates,
            diagnostics);

        var deduplicated = DeduplicateAndRank(rawCandidates, maxCandidates);
        if (deduplicated.Count == 0)
        {
            return FilenameCandidateGenerationResult.Failure(
                "Could not generate a safe, unambiguous filename rule for both Original and Retest samples.",
                diagnostics);
        }

        return new FilenameCandidateGenerationResult(true, deduplicated, null, diagnostics);
    }

    private void TryAddDualBranchRegexCandidate(
        FilenameCandidateGenerationRequest request,
        string origStem,
        string retestStem,
        IReadOnlyList<VisualRoleSelection> origSelections,
        IReadOnlyList<VisualRoleSelection> retestSelections,
        string origStageText,
        string retestStageText,
        bool hasRetestRound,
        IReadOnlyList<FilenameStageMapping>? activeMappings,
        IReadOnlyList<FilenameStageMapping>? suggestedMappings,
        bool requiresStageConfirmation,
        IReadOnlyList<string> extensions,
        char[] delimiters,
        IReadOnlyList<SampleEntry> evalSamples,
        IReadOnlyList<string> warnings,
        List<FilenameRuleCandidate> results,
        List<string> diagnostics)
    {
        var activeStageMapping = activeMappings?.FirstOrDefault();
        var retestMarker = hasRetestRound
            ? request.RetestMarker
            : ResolveExplicitRetestMarker(request, retestSelections, activeMappings);

        if (!hasRetestRound && string.IsNullOrWhiteSpace(retestMarker))
        {
            diagnostics.Add(
                "dual-branch-regex: Unnumbered Retest sample requires an explicit RetestMarker, RetestRole selection, or TestStage mapping to safely distinguish Retest from Original.");
            return;
        }

        if (hasRetestRound
            && !retestSelections.Any(s => s.Role == VisualFilenameRole.RetestRole)
            && string.IsNullOrWhiteSpace(retestMarker)
            && activeStageMapping is null)
        {
            diagnostics.Add(
                "dual-branch-regex: Independent numeric RetestRound requires an explicit RetestRole selection, RetestMarker, or TestStage mapping to safely distinguish Retest from Original.");
            return;
        }

        var origStageSel = origSelections.First(s => s.Role == VisualFilenameRole.TestStage);
        var retestStageSel = retestSelections.First(s => s.Role == VisualFilenameRole.TestStage);
        var retestStagePartial = HasNonDelimiterNeighbor(retestStem, retestStageSel, delimiters);
        var origStagePartial = HasNonDelimiterNeighbor(origStem, origStageSel, delimiters);

        string? retestStageOverride = null;
        string? retestMarkerInStage = null;
        if (!hasRetestRound && !retestSelections.Any(s => s.Role == VisualFilenameRole.RetestRole))
        {
            retestStageOverride = BuildAnchoredRetestStagePattern(retestStageText, activeStageMapping, retestMarker!);
            retestMarkerInStage = retestMarker;
        }
        else if (retestStagePartial)
        {
            var left = retestStageSel.StartIndex > 0 ? retestStem[retestStageSel.StartIndex - 1] : (char?)null;
            var rightIdx = retestStageSel.StartIndex + retestStageSel.Length;
            var right = rightIdx < retestStem.Length ? retestStem[rightIdx] : (char?)null;
            if (!TryBuildBoundedStageShapePattern(retestStageText, left, right, delimiters, out var boundedRetestStage, out var stageErr))
            {
                diagnostics.Add($"dual-branch-regex: {stageErr}");
                return;
            }

            retestStageOverride = boundedRetestStage;
        }
        else if (activeStageMapping is not null)
        {
            retestStageOverride = BuildAnchoredRetestStageMatchPattern(retestStageText, activeStageMapping);
        }

        // Build Original branch inner pattern (anchored stage prefix/exact if stage mapping or partial stage applies, plus empty (?<retest>)).
        var origStageOverride = BuildAnchoredOriginalStagePattern(origStageText, activeStageMapping);
        if (origStageOverride is null && (retestStagePartial || origStagePartial))
        {
            var left = origStageSel.StartIndex > 0 ? origStem[origStageSel.StartIndex - 1] : (char?)null;
            var rightIdx = origStageSel.StartIndex + origStageSel.Length;
            var right = rightIdx < origStem.Length ? origStem[rightIdx] : (char?)null;
            if (!TryBuildBoundedStageShapePattern(origStageText, left, right, delimiters, out var boundedOrigStage, out var origStageErr))
            {
                diagnostics.Add($"dual-branch-regex: {origStageErr}");
                return;
            }

            origStageOverride = boundedOrigStage;
        }

        var origInner = BuildBranchInnerPattern(
            origStem,
            origSelections,
            delimiters,
            allowOptionalPrefix: false,
            stagePatternOverride: origStageOverride,
            retestMarkerInStage: null,
            appendEmptyRetestGroup: true);

        var retestInner = BuildBranchInnerPattern(
            retestStem,
            retestSelections,
            delimiters,
            allowOptionalPrefix: false,
            stagePatternOverride: retestStageOverride,
            retestMarkerInStage: retestMarkerInStage,
            appendEmptyRetestGroup: false);

        // Structural distinguishability & mutual exclusion verification.
        if (!VerifyBranchesDistinguishable(origInner, retestInner, origStem, retestStem, out var branchError))
        {
            diagnostics.Add($"dual-branch-regex: {branchError}");
            return;
        }

        var combinedPattern = $"^(?:{origInner}|{retestInner})$";
        var ruleSet = new FilenameRuleSet
        {
            AcceptedExtensions = extensions,
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = delimiters,
            LotId = PlaceholderFieldRule(),
            TestStage = PlaceholderFieldRule(),
            Retest = new FilenameRetestRule
            {
                RoleField = null,
                OriginalToken = request.OriginalToken,
                RetestMarker = retestMarker,
                RetestRoundField = null,
                AllowUnnumberedRegexRetest = !hasRetestRound ? true : null
            },
            FilePart = null,
            AdvancedRegexPattern = combinedPattern,
            RetestStageMappings = activeMappings
        };

        EvaluateAndAddDualCandidate(
            "dual-branch-regex",
            FilenameRuleCandidateKind.BoundaryRegex,
            "Dual-Structure Original & Retest Rule",
            "Uses mutually exclusive anchored Original and Retest Regex branches with explicit Retest identification and optional TestStage mapping.",
            ruleSet,
            evalSamples,
            warnings,
            suggestedMappings,
            requiresStageConfirmation,
            results,
            diagnostics);
    }

    private void EvaluateAndAddDualCandidate(
        string id,
        FilenameRuleCandidateKind kind,
        string title,
        string description,
        FilenameRuleSet ruleSet,
        IReadOnlyList<SampleEntry> samples,
        IReadOnlyList<string> warnings,
        IReadOnlyList<FilenameStageMapping>? suggestedStageMappings,
        bool requiresStageMappingConfirmation,
        List<FilenameRuleCandidate> results,
        List<string> diagnostics)
    {
        var testProfile = BuildTestProfile(ruleSet);
        var validation = _validator.Validate(testProfile);
        if (!validation.IsValid)
        {
            diagnostics.Add($"{id}: {validation.Errors[0].Message}");
            return;
        }

        MatchedDatalogFilename? origMatch = null;
        MatchedDatalogFilename? retestMatch = null;
        var matchedCount = 0;

        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var match = _matcher.Match(testProfile, sample.FileName);
            if (!match.IsSuccess || match.Value is null)
            {
                diagnostics.Add($"{id} failed '{sample.FileName}': {match.ErrorMessage}");
                continue;
            }

            if (!MatchesAnnotatedSelections(match.Value, sample))
            {
                diagnostics.Add($"{id} extracted mismatched values for '{sample.FileName}'.");
                continue;
            }

            if (i == 0)
            {
                origMatch = match.Value;
            }
            else if (i == 1)
            {
                retestMatch = match.Value;
            }

            matchedCount++;
        }

        // Both primary Original and Retest samples MUST succeed and classify accurately.
        if (origMatch is null || retestMatch is null)
        {
            return;
        }

        results.Add(new FilenameRuleCandidate(
            id,
            kind,
            Rank: (int)kind + 1,
            title,
            description,
            ruleSet,
            origMatch,
            matchedCount,
            samples.Count,
            warnings,
            RetestPreview: retestMatch,
            SuggestedStageMappings: suggestedStageMappings,
            RequiresStageMappingConfirmation: requiresStageMappingConfirmation,
            RequiredSchemaVersion: testProfile.SchemaVersion));
    }

    private static IReadOnlyList<VisualRoleSelection> BuildEffectiveRetestSelections(
        string stem,
        IReadOnlyList<VisualRoleSelection> selections,
        char[] delimiters)
    {
        var roundSel = selections.FirstOrDefault(s => s.Role == VisualFilenameRole.RetestRound);
        if (roundSel is null || selections.Any(s => s.Role == VisualFilenameRole.RetestRole))
        {
            return selections;
        }

        // Expand RetestRole to enclosing delimiter-bounded token around RetestRound (e.g. "RT1" around "1").
        var start = roundSel.StartIndex;
        while (start > 0 && !delimiters.Contains(stem[start - 1]))
        {
            start--;
        }

        var end = roundSel.StartIndex + roundSel.Length;
        while (end < stem.Length && !delimiters.Contains(stem[end]))
        {
            end++;
        }

        var tokenText = stem[start..end];
        if (tokenText.All(char.IsDigit))
        {
            // Standalone pure-numeric round segment (e.g. "_1_") cannot safely serve as an implicit RetestRole marker.
            return selections;
        }

        var list = new List<VisualRoleSelection>(selections.Count + 1)
        {
            new(VisualFilenameRole.RetestRole, start, end - start, tokenText)
        };
        list.AddRange(selections);
        return list;
    }

    private static bool HasNonDelimiterNeighbor(string stem, VisualRoleSelection sel, char[] delimiters)
    {
        var leftNonDelim = sel.StartIndex > 0 && !delimiters.Contains(stem[sel.StartIndex - 1]);
        var rightIdx = sel.StartIndex + sel.Length;
        var rightNonDelim = rightIdx < stem.Length && !delimiters.Contains(stem[rightIdx]);
        return leftNonDelim || rightNonDelim;
    }

    private static bool HasSeparateRetestRoleAndRound(
        IReadOnlyList<VisualRoleSelection> selections,
        string stem,
        char[] delimiters)
    {
        var role = selections.FirstOrDefault(s => s.Role == VisualFilenameRole.RetestRole);
        var round = selections.FirstOrDefault(s => s.Role == VisualFilenameRole.RetestRound);
        if (role is null || round is null)
        {
            return false;
        }

        var minEnd = Math.Min(role.StartIndex + role.Length, round.StartIndex + round.Length);
        var maxStart = Math.Max(role.StartIndex, round.StartIndex);
        for (var i = minEnd; i < maxStart; i++)
        {
            if (delimiters.Contains(stem[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveExplicitRetestMarker(
        FilenameCandidateGenerationRequest request,
        IReadOnlyList<VisualRoleSelection> retestSelections,
        IReadOnlyList<FilenameStageMapping>? activeMappings)
    {
        if (!string.IsNullOrWhiteSpace(request.RetestMarker))
        {
            return request.RetestMarker.Trim();
        }

        var explicitRole = retestSelections.FirstOrDefault(s => s.Role == VisualFilenameRole.RetestRole);
        if (explicitRole is not null && !string.IsNullOrWhiteSpace(explicitRole.SelectedText))
        {
            return explicitRole.SelectedText;
        }

        var firstMapping = activeMappings?.FirstOrDefault();
        if (firstMapping is not null && !string.IsNullOrWhiteSpace(firstMapping.RetestStage))
        {
            return firstMapping.RetestStage;
        }

        return null;
    }

    private static string? BuildAnchoredOriginalStagePattern(string origStageText, FilenameStageMapping? mapping)
    {
        if (mapping is null)
        {
            return null;
        }

        if (mapping.Kind == FilenameStageMappingKind.Prefix
            && origStageText.Length > mapping.CanonicalStage.Length
            && origStageText.StartsWith(mapping.CanonicalStage, StringComparison.Ordinal))
        {
            var suffix = origStageText[mapping.CanonicalStage.Length..];
            var suffixPattern = suffix.All(char.IsDigit) ? @"\d+" : "[A-Za-z0-9]+";
            return Regex.Escape(mapping.CanonicalStage) + suffixPattern;
        }

        if (mapping.Kind == FilenameStageMappingKind.Exact)
        {
            return Regex.Escape(origStageText);
        }

        return null;
    }

    private static string? BuildAnchoredRetestStageMatchPattern(string retestStageText, FilenameStageMapping? mapping)
    {
        if (mapping is null)
        {
            return null;
        }

        if (mapping.Kind == FilenameStageMappingKind.Prefix
            && retestStageText.Length > mapping.RetestStage.Length
            && retestStageText.StartsWith(mapping.RetestStage, StringComparison.Ordinal))
        {
            var suffix = retestStageText[mapping.RetestStage.Length..];
            var suffixPattern = suffix.All(char.IsDigit) ? @"\d+" : "[A-Za-z0-9]+";
            return Regex.Escape(mapping.RetestStage) + suffixPattern;
        }

        if (mapping.Kind == FilenameStageMappingKind.Exact)
        {
            return Regex.Escape(retestStageText);
        }

        return null;
    }

    private static string BuildAnchoredRetestStagePattern(string retestStageText, FilenameStageMapping? mapping, string retestMarker)
    {
        if (mapping is { Kind: FilenameStageMappingKind.Prefix }
            && retestStageText.Length > mapping.RetestStage.Length
            && retestStageText.StartsWith(mapping.RetestStage, StringComparison.Ordinal))
        {
            var suffix = retestStageText[mapping.RetestStage.Length..];
            var suffixPattern = suffix.All(char.IsDigit) ? @"\d+" : "[A-Za-z0-9]+";
            return $"(?<retest>{Regex.Escape(retestMarker)}){suffixPattern}";
        }

        return $"(?<retest>{Regex.Escape(retestMarker)})";
    }

    private static string BuildBranchInnerPattern(
        string stem,
        IReadOnlyList<VisualRoleSelection> selections,
        char[] delimiters,
        bool allowOptionalPrefix,
        string? stagePatternOverride,
        string? retestMarkerInStage,
        bool appendEmptyRetestGroup)
    {
        var ordered = selections
            .OrderBy(s => s.StartIndex)
            .ThenByDescending(s => s.Length)
            .ToList();

        var topLevel = new List<SpanNode>();
        foreach (var sel in ordered)
        {
            var container = topLevel.FirstOrDefault(n =>
                n.Selection.StartIndex <= sel.StartIndex
                && sel.StartIndex + sel.Length <= n.Selection.StartIndex + n.Selection.Length);
            if (container is not null)
            {
                container.Children.Add(sel);
            }
            else
            {
                topLevel.Add(new SpanNode(sel));
            }
        }

        var sb = new StringBuilder();
        var cursor = 0;
        var hasRetestGroup = retestMarkerInStage is not null;
        var gapDelimiters = ResolveGapDelimiters(stem, selections, delimiters);

        for (var idx = 0; idx < topLevel.Count; idx++)
        {
            var node = topLevel[idx];
            var sel = node.Selection;

            var gap = stem[cursor..sel.StartIndex];
            if (gap.Length > 0)
            {
                var isSameSegmentGap = idx > 0 && !gap.Any(c => delimiters.Contains(c));
                var prevChar = cursor > 0 ? stem[cursor - 1] : (char?)null;
                var gapPattern = SummarizeGap(gap, gapDelimiters, fixedLengths: false, nonGreedy: isSameSegmentGap, prevBoundaryChar: prevChar);
                if (idx == 0 && allowOptionalPrefix)
                {
                    sb.Append("(?:").Append(gapPattern).Append(")?");
                }
                else
                {
                    sb.Append(gapPattern);
                }
            }

            if (sel.Role == VisualFilenameRole.TestStage && stagePatternOverride is not null)
            {
                sb.Append("(?<test_stage>").Append(stagePatternOverride).Append(')');
            }
            else if (sel.Role == VisualFilenameRole.RetestRole && node.Children.Count == 0)
            {
                // Explicit unnumbered RetestRole must match its exact literal marker, not arbitrary text.
                hasRetestGroup = true;
                sb.Append("(?<retest>").Append(Regex.Escape(sel.SelectedText)).Append(')');
            }
            else
            {
                sb.Append(BuildCaptureGroup(node, stem, delimiters, fixedLengths: false, ref hasRetestGroup));
            }

            cursor = sel.StartIndex + sel.Length;
        }

        if (cursor < stem.Length)
        {
            sb.Append(SummarizeGap(stem[cursor..], gapDelimiters, fixedLengths: false));
        }

        if (appendEmptyRetestGroup && !hasRetestGroup)
        {
            sb.Append("(?<retest>)");
        }

        return sb.ToString();
    }

    private static bool VerifyBranchesDistinguishable(
        string origInner,
        string retestInner,
        string origStem,
        string retestStem,
        out string? error)
    {
        try
        {
            var timeout = TimeSpan.FromMilliseconds(200);
            var origRegex = new Regex($"^{origInner}$", RegexOptions.None, timeout);
            var retestRegex = new Regex($"^{retestInner}$", RegexOptions.None, timeout);

            if (!origRegex.IsMatch(origStem))
            {
                error = "Original branch did not match Original sample.";
                return false;
            }

            if (!retestRegex.IsMatch(retestStem))
            {
                error = "Retest branch did not match Retest sample.";
                return false;
            }

            if (origRegex.IsMatch(retestStem))
            {
                error = "Ambiguous branches: Original branch also matches the Retest sample.";
                return false;
            }

            if (retestRegex.IsMatch(origStem))
            {
                error = "Ambiguous branches: Retest branch also matches the Original sample.";
                return false;
            }

            // Structural skeleton comparison: strip named-group wrappers and empty (?<retest>)
            // so two branches cannot be structurally identical generic patterns.
            var origSkeleton = NormalizeBranchSkeleton(origInner);
            var retestSkeleton = NormalizeBranchSkeleton(retestInner);
            if (string.Equals(origSkeleton, retestSkeleton, StringComparison.Ordinal))
            {
                error = "Original and Retest branches are structurally indistinguishable.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            error = $"Branch verification failed: {ex.Message}";
            return false;
        }
    }

    private static string NormalizeBranchSkeleton(string inner)
    {
        var s = inner.Replace("(?<retest>)", string.Empty, StringComparison.Ordinal);
        return Regex.Replace(s, @"\(\?<[a-z_]+>", "(", RegexOptions.None, TimeSpan.FromMilliseconds(100));
    }
}
