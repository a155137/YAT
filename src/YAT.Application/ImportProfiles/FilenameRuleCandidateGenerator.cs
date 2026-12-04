using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YAT.Application.FtImport;

namespace YAT.Application.ImportProfiles;

// Deterministic, bounded candidate rule generator for visual filename authoring (FT-E01B).
// Compiles visual character selections into existing FilenameRuleSet representations (Structured or Regex)
// and verifies every candidate through ImportProfileValidator and FilenameRuleMatcher.
public sealed partial class FilenameRuleCandidateGenerator
{
    private static readonly char[] DefaultDelimiters = ['_', '.', '-'];
    private static readonly string[] CompoundArchiveSuffixes = [".zip", ".gz"];

    private readonly FilenameRuleMatcher _matcher;
    private readonly ImportProfileValidator _validator = new();

    public FilenameRuleCandidateGenerator(FilenameRuleMatcher? matcher = null)
    {
        _matcher = matcher ?? new FilenameRuleMatcher();
    }

    public FilenameCandidateGenerationResult Generate(FilenameCandidateGenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.PrimarySampleFileName))
        {
            return FilenameCandidateGenerationResult.Failure("Primary sample filename is required.");
        }

        if (request.Selections is null || request.Selections.Count == 0)
        {
            return FilenameCandidateGenerationResult.Failure("At least one role selection is required.");
        }

        var maxCandidates = Math.Clamp(request.MaxCandidates, 1, 10);
        var extensions = ResolveAcceptedExtensions(request);
        var primaryFileName = Path.GetFileName(request.PrimarySampleFileName.Trim());
        var primaryExt = MatchLongestExtension(primaryFileName, extensions)
            ?? InferExtension(primaryFileName)
            ?? ".csv";
        if (!extensions.Contains(primaryExt, StringComparer.OrdinalIgnoreCase))
        {
            extensions = [.. extensions, primaryExt];
        }

        var primaryStem = primaryFileName.EndsWith(primaryExt, StringComparison.OrdinalIgnoreCase)
            ? primaryFileName[..^primaryExt.Length]
            : Path.GetFileNameWithoutExtension(primaryFileName);

        if (string.IsNullOrEmpty(primaryStem))
        {
            return FilenameCandidateGenerationResult.Failure("Primary sample filename has no stem before extension.");
        }

        if (!ValidateSelections(primaryStem, request.Selections, out var selectionError))
        {
            return FilenameCandidateGenerationResult.Failure(selectionError!);
        }

        if (request.RetestSample is not null)
        {
            return GenerateDualSample(request, primaryFileName, primaryStem, extensions, maxCandidates);
        }

        var selectedLotId = request.Selections.Any(s => s.Role == VisualFilenameRole.LotId);
        var selectedStage = request.Selections.Any(s => s.Role == VisualFilenameRole.TestStage);
        var existingStructured = request.ExistingRules is { Mode: FilenameRuleMode.Structured }
            ? request.ExistingRules
            : null;

        if (request.ExistingRules is { Mode: FilenameRuleMode.Regex } && (!selectedLotId || !selectedStage))
        {
            return FilenameCandidateGenerationResult.Failure(
                "Cannot partially update an existing Regex profile without selecting both LotId and TestStage.",
                ["Existing Regex rules use placeholder field definitions; select both LotId and TestStage to regenerate a complete rule."]);
        }

        var hasLotId = selectedLotId || existingStructured?.LotId is not null;
        var hasStage = selectedStage || existingStructured?.TestStage is not null;
        if (!hasLotId || !hasStage)
        {
            return FilenameCandidateGenerationResult.Failure(
                "Both LotId and TestStage roles must be selected or already configured.");
        }

        var samples = BuildSampleList(primaryFileName, primaryStem, request);
        var delimiters = ResolveDelimiters(request);
        var rawCandidates = new List<FilenameRuleCandidate>();
        var diagnostics = new List<string>();

        // 1. Try Structured boundary candidate when selections fit single segments cleanly.
        TryAddStructuredCandidate(request, existingStructured, extensions, delimiters, samples, rawCandidates, diagnostics);

        if (selectedLotId && selectedStage)
        {
            // 2. Boundary-based Regex candidates (handles cross-delimiter, optional prefix, optional retest, variable length).
            TryAddBoundaryRegexCandidates(request, extensions, delimiters, samples, rawCandidates, diagnostics);

            // 3. Fixed-position fallback candidate.
            TryAddFixedFallbackCandidate(request, extensions, samples, rawCandidates, diagnostics);
        }
        else if (rawCandidates.Count == 0)
        {
            diagnostics.Add(
                "Partial role update could not preserve existing Structured roles with the selected span; select both LotId and TestStage to generate a Regex candidate.");
        }

        var deduplicated = DeduplicateAndRank(rawCandidates, maxCandidates);
        if (deduplicated.Count == 0)
        {
            return FilenameCandidateGenerationResult.Failure(
                "Could not generate a valid filename rule matching the selected values.",
                diagnostics);
        }

        return new FilenameCandidateGenerationResult(true, deduplicated, null, diagnostics);
    }

    private void TryAddStructuredCandidate(
        FilenameCandidateGenerationRequest request,
        FilenameRuleSet? existingStructured,
        IReadOnlyList<string> extensions,
        char[] delimiters,
        IReadOnlyList<SampleEntry> samples,
        List<FilenameRuleCandidate> results,
        List<string> diagnostics)
    {
        var primary = samples[0];
        var selections = primary.Selections;
        var inheritsExistingField = existingStructured is not null &&
            (!selections.Any(s => s.Role == VisualFilenameRole.LotId)
             || !selections.Any(s => s.Role == VisualFilenameRole.TestStage)
             || (existingStructured.FilePart is not null && !selections.Any(s => s.Role == VisualFilenameRole.FilePart))
             || (!selections.Any(s => s.Role is VisualFilenameRole.RetestRole or VisualFilenameRole.RetestRound)));

        var delimCandidates = inheritsExistingField && existingStructured!.SegmentDelimiters.Count > 0
            ? new[] { existingStructured.SegmentDelimiters.ToArray() }
            : new[] { delimiters, new[] { '_' } }.DistinctBy(d => new string(d)).ToArray();

        // Structured mode cannot span across delimiters if those delimiters are used to split segments.
        foreach (var activeDelimSet in delimCandidates)
        {
            if (activeDelimSet.Length == 0)
            {
                continue;
            }

            var segments = primary.Stem.Split(activeDelimSet, StringSplitOptions.None);
            var offsets = ComputeSegmentOffsets(segments);
            var roleRules = new Dictionary<VisualFilenameRole, FilenameFieldRule>();
            var fitsStructured = true;

            foreach (var sel in selections)
            {
                if (!TryFindContainingSegment(offsets, sel.StartIndex, sel.Length, out var segIdx, out var localStart))
                {
                    fitsStructured = false;
                    break;
                }

                var segText = segments[segIdx];
                if (localStart == 0 && sel.Length == segText.Length)
                {
                    roleRules[sel.Role] = new FilenameFieldRule
                    {
                        Kind = FilenameFieldKind.WholeSegment,
                        SegmentIndex = segIdx
                    };
                }
                else
                {
                    var leftChar = localStart > 0 ? segText[localStart - 1] : (char?)null;
                    var rightChar = localStart + sel.Length < segText.Length ? segText[localStart + sel.Length] : (char?)null;
                    if (leftChar is not null && rightChar is null && !segText[..localStart].Contains(leftChar.Value))
                    {
                        roleRules[sel.Role] = new FilenameFieldRule
                        {
                            Kind = FilenameFieldKind.MarkerAfter,
                            SegmentIndex = segIdx,
                            Marker = leftChar.Value.ToString(),
                            MarkerOccurrence = 1
                        };
                    }
                    else if (rightChar is not null && leftChar is null && !segText[(localStart + sel.Length)..].Contains(rightChar.Value))
                    {
                        roleRules[sel.Role] = new FilenameFieldRule
                        {
                            Kind = FilenameFieldKind.MarkerBefore,
                            SegmentIndex = segIdx,
                            Marker = rightChar.Value.ToString(),
                            MarkerOccurrence = 1
                        };
                    }
                    else
                    {
                        fitsStructured = false;
                        break;
                    }
                }
            }

            if (!fitsStructured)
            {
                continue;
            }

            var lotRule = roleRules.GetValueOrDefault(VisualFilenameRole.LotId) ?? existingStructured?.LotId;
            var stageRule = roleRules.GetValueOrDefault(VisualFilenameRole.TestStage) ?? existingStructured?.TestStage;
            if (lotRule is null || stageRule is null)
            {
                continue;
            }

            var retestRule = BuildStructuredRetestRule(request, existingStructured, roleRules, stageRule);
            if (retestRule is null)
            {
                continue;
            }

            var partRule = roleRules.GetValueOrDefault(VisualFilenameRole.FilePart) ?? existingStructured?.FilePart;
            var ruleSet = new FilenameRuleSet
            {
                AcceptedExtensions = extensions,
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = activeDelimSet,
                LotId = lotRule,
                TestStage = stageRule,
                Retest = retestRule,
                FilePart = partRule
            };

            EvaluateAndAddCandidate(
                "structured-boundary",
                FilenameRuleCandidateKind.StructuredBoundary,
                "Structured Segment Rule",
                $"Splits filename by '{new string(activeDelimSet)}' and extracts each role from its segment.",
                ruleSet,
                samples,
                warnings: [],
                results,
                diagnostics);
        }
    }

    private void TryAddBoundaryRegexCandidates(
        FilenameCandidateGenerationRequest request,
        IReadOnlyList<string> extensions,
        char[] delimiters,
        IReadOnlyList<SampleEntry> samples,
        List<FilenameRuleCandidate> results,
        List<string> diagnostics)
    {
        var primary = samples[0];
        var warnings = new List<string>();
        var hasExplicitRetestSelection = primary.Selections.Any(s =>
            s.Role is VisualFilenameRole.RetestRole or VisualFilenameRole.RetestRound);

        if (!hasExplicitRetestSelection && string.IsNullOrEmpty(request.OriginalToken ?? request.ExistingRules?.Retest?.OriginalToken))
        {
            warnings.Add("No Retest selection or Original token configured; matching files default to Original unless a Retest rule is added.");
        }

        // Variant A: Boundary-aware variable-length Regex with optional prefix & optional Retest segment (if applicable)
        var boundaryPattern = BuildRegexPattern(
            primary.Stem,
            primary.Selections,
            delimiters,
            allowOptionalPrefix: request.AllowOptionalPrefix,
            allowOptionalRetest: request.AllowOptionalRetestSegment,
            fixedLengths: false);

        var boundaryRuleSet = new FilenameRuleSet
        {
            AcceptedExtensions = extensions,
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = delimiters,
            LotId = request.ExistingRules?.LotId ?? PlaceholderFieldRule(),
            TestStage = request.ExistingRules?.TestStage ?? PlaceholderFieldRule(),
            Retest = BuildRegexRetestMetadata(request),
            FilePart = request.ExistingRules?.FilePart,
            AdvancedRegexPattern = boundaryPattern
        };

        EvaluateAndAddCandidate(
            "boundary-regex",
            FilenameRuleCandidateKind.BoundaryRegex,
            "Boundary-Based Variable-Length Rule",
            "Extracts variable-length values using surrounding delimiters and supports cross-delimiter selections and optional segments.",
            boundaryRuleSet,
            samples,
            warnings,
            results,
            diagnostics);

        // Variant B: Strict anchored Regex (without optional prefix if prefix exists, for stricter matching)
        if (request.AllowOptionalPrefix)
        {
            var strictPattern = BuildRegexPattern(
                primary.Stem,
                primary.Selections,
                delimiters,
                allowOptionalPrefix: false,
                allowOptionalRetest: request.AllowOptionalRetestSegment,
                fixedLengths: false);

            if (!string.Equals(strictPattern, boundaryPattern, StringComparison.Ordinal))
            {
                var strictRuleSet = boundaryRuleSet with { AdvancedRegexPattern = strictPattern };
                EvaluateAndAddCandidate(
                    "marker-pattern-regex",
                    FilenameRuleCandidateKind.MarkerPatternRegex,
                    "Strict Structure Pattern Rule",
                    "Requires the full prefix and delimiter structure to match without optional leading segments.",
                    strictRuleSet,
                    samples,
                    warnings,
                    results,
                    diagnostics);
            }
        }
    }

    private void TryAddFixedFallbackCandidate(
        FilenameCandidateGenerationRequest request,
        IReadOnlyList<string> extensions,
        IReadOnlyList<SampleEntry> samples,
        List<FilenameRuleCandidate> results,
        List<string> diagnostics)
    {
        var primary = samples[0];
        var fixedPattern = BuildRegexPattern(
            primary.Stem,
            primary.Selections,
            ResolveDelimiters(request),
            allowOptionalPrefix: false,
            allowOptionalRetest: request.AllowOptionalRetestSegment,
            fixedLengths: true);

        var ruleSet = new FilenameRuleSet
        {
            AcceptedExtensions = extensions,
            Mode = FilenameRuleMode.Regex,
            SegmentDelimiters = ResolveDelimiters(request),
            LotId = request.ExistingRules?.LotId ?? PlaceholderFieldRule(),
            TestStage = request.ExistingRules?.TestStage ?? PlaceholderFieldRule(),
            Retest = BuildRegexRetestMetadata(request),
            FilePart = request.ExistingRules?.FilePart,
            AdvancedRegexPattern = fixedPattern
        };

        EvaluateAndAddCandidate(
            "fixed-fallback",
            FilenameRuleCandidateKind.FixedPositionFallback,
            "Fixed-Length Position Fallback",
            "Matches exact character counts at fixed positions (fallback only; less tolerant of variable-length fields).",
            ruleSet,
            samples,
            warnings: ["Fixed-length fallback may fail on variable-length LotId or TestStage values."],
            results,
            diagnostics);
    }

    private void EvaluateAndAddCandidate(
        string id,
        FilenameRuleCandidateKind kind,
        string title,
        string description,
        FilenameRuleSet ruleSet,
        IReadOnlyList<SampleEntry> samples,
        IReadOnlyList<string> warnings,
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

        MatchedDatalogFilename? primaryMatch = null;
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
                primaryMatch = match.Value;
            }

            matchedCount++;
        }

        if (primaryMatch is null)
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
            primaryMatch,
            matchedCount,
            samples.Count,
            warnings));
    }

    private static bool MatchesAnnotatedSelections(MatchedDatalogFilename actual, SampleEntry sample)
    {
        foreach (var sel in sample.Selections)
        {
            switch (sel.Role)
            {
                case VisualFilenameRole.LotId:
                    if (!string.Equals(actual.LotId, sel.SelectedText, StringComparison.Ordinal)) return false;
                    break;
                case VisualFilenameRole.TestStage:
                    if (!string.Equals(actual.TestStage, sel.SelectedText, StringComparison.Ordinal)) return false;
                    break;
                case VisualFilenameRole.RetestRound:
                    if (!int.TryParse(sel.SelectedText, NumberStyles.None, CultureInfo.InvariantCulture, out var round)
                        || actual.RetestRound != round)
                    {
                        return false;
                    }
                    break;
                case VisualFilenameRole.FilePart:
                    if (!int.TryParse(sel.SelectedText, NumberStyles.None, CultureInfo.InvariantCulture, out var part)
                        || actual.FilePart != part)
                    {
                        return false;
                    }
                    break;
            }
        }

        if (sample.ExpectedRole is { } expectedRole && actual.TestRole != expectedRole)
        {
            return false;
        }

        return true;
    }

    private static string BuildRegexPattern(
        string stem,
        IReadOnlyList<VisualRoleSelection> selections,
        char[] delimiters,
        bool allowOptionalPrefix,
        bool allowOptionalRetest,
        bool fixedLengths)
    {
        // Build hierarchical nodes: top-level spans (with optional nested spans) ordered by StartIndex.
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
        sb.Append('^');
        var cursor = 0;
        var hasRetestGroup = false;

        var gapDelimiters = ResolveGapDelimiters(stem, selections, delimiters);

        for (var idx = 0; idx < topLevel.Count; idx++)
        {
            var node = topLevel[idx];
            var sel = node.Selection;

            // Handle partial overlap via zero-width lookahead if cursor passed sel.StartIndex
            if (sel.StartIndex < cursor)
            {
                var lookahead = BuildCaptureGroup(node, stem, delimiters, fixedLengths, ref hasRetestGroup);
                sb.Append("(?=");
                sb.Append(lookahead);
                sb.Append(')');
                continue;
            }

            var gap = stem[cursor..sel.StartIndex];
            if (idx == 0 && gap.Length > 0)
            {
                var prefixPattern = SummarizeGap(gap, gapDelimiters, fixedLengths);
                if (allowOptionalPrefix)
                {
                    sb.Append("(?:");
                    sb.Append(prefixPattern);
                    sb.Append(")?");
                }
                else
                {
                    sb.Append(prefixPattern);
                }
            }
            else if (gap.Length > 0 && IsOptionalRetestNode(node, allowOptionalRetest))
            {
                // Keep delimiter + optional retest together: (?:<gap><retestCapture>)?
                sb.Append("(?:");
                sb.Append(Regex.Escape(gap));
                sb.Append(BuildCaptureGroup(node, stem, delimiters, fixedLengths, ref hasRetestGroup));
                sb.Append(")?");
                cursor = sel.StartIndex + sel.Length;
                continue;
            }
            else if (gap.Length > 0)
            {
                var isSameSegmentGap = idx > 0 && !gap.Any(c => delimiters.Contains(c));
                var prevChar = cursor > 0 ? stem[cursor - 1] : (char?)null;
                sb.Append(SummarizeGap(gap, gapDelimiters, fixedLengths, nonGreedy: isSameSegmentGap, prevBoundaryChar: prevChar));
            }

            if (IsOptionalRetestNode(node, allowOptionalRetest) && gap.Length == 0)
            {
                sb.Append("(?:");
                sb.Append(BuildCaptureGroup(node, stem, delimiters, fixedLengths, ref hasRetestGroup));
                sb.Append(")?");
            }
            else
            {
                sb.Append(BuildCaptureGroup(node, stem, delimiters, fixedLengths, ref hasRetestGroup));
            }

            cursor = sel.StartIndex + sel.Length;
        }

        if (cursor < stem.Length)
        {
            sb.Append(SummarizeGap(stem[cursor..], gapDelimiters, fixedLengths));
        }

        if (!hasRetestGroup)
        {
            sb.Append("(?<retest>)");
        }

        sb.Append('$');
        return sb.ToString();
    }

    private static bool IsOptionalRetestNode(SpanNode node, bool allowOptionalRetest) =>
        allowOptionalRetest && node.Selection.Role is VisualFilenameRole.RetestRole or VisualFilenameRole.RetestRound;

    private static string BuildCaptureGroup(
        SpanNode node,
        string stem,
        char[] delimiters,
        bool fixedLengths,
        ref bool hasRetestGroup)
    {
        var sel = node.Selection;
        var groupName = ToRegexGroupName(sel.Role);
        if (sel.Role is VisualFilenameRole.RetestRole or VisualFilenameRole.RetestRound)
        {
            hasRetestGroup = true;
        }

        if (node.Children.Count == 0)
        {
            var rightDelim = sel.StartIndex + sel.Length < stem.Length ? stem[sel.StartIndex + sel.Length] : (char?)null;
            var inner = GeneralizeSelectedValue(sel.Role, sel.SelectedText, rightDelim, delimiters, fixedLengths);
            return $"(?<{groupName}>{inner})";
        }

        // Composite capture with nested child role(s), e.g., RetestRole "RT1" containing RetestRound "1"
        var sb = new StringBuilder();
        sb.Append("(?<").Append(groupName).Append('>');
        var localCursor = sel.StartIndex;
        foreach (var child in node.Children.OrderBy(c => c.StartIndex))
        {
            if (child.StartIndex > localCursor)
            {
                sb.Append(Regex.Escape(stem[localCursor..child.StartIndex]));
            }

            var childGroup = ToRegexGroupName(child.Role);
            if (child.Role is VisualFilenameRole.RetestRole or VisualFilenameRole.RetestRound)
            {
                hasRetestGroup = true;
            }

            var childPattern = child.Role == VisualFilenameRole.RetestRole
                ? Regex.Escape(child.SelectedText)
                : GeneralizeSelectedValue(child.Role, child.SelectedText, null, delimiters, fixedLengths);
            sb.Append("(?<").Append(childGroup).Append('>').Append(childPattern).Append(')');
            localCursor = child.StartIndex + child.Length;
        }

        var end = sel.StartIndex + sel.Length;
        if (localCursor < end)
        {
            sb.Append(Regex.Escape(stem[localCursor..end]));
        }

        sb.Append(')');
        return sb.ToString();
    }

    private static string GeneralizeSelectedValue(
        VisualFilenameRole role,
        string selectedText,
        char? rightBoundaryChar,
        char[] delimiters,
        bool fixedLengths)
    {
        if (role is VisualFilenameRole.RetestRound or VisualFilenameRole.FilePart)
        {
            return fixedLengths ? $@"\d{{{selectedText.Length}}}" : @"\d+";
        }

        if (fixedLengths)
        {
            return $".{{{selectedText.Length}}}";
        }

        // For delimiter-bounded LotId, prefer the outer delimiter boundary over sample-specific
        // letter/digit/dot/hyphen composition so samples with or without internal dots/hyphens generalize cleanly.
        if (role == VisualFilenameRole.LotId
            && rightBoundaryChar is { } lotStopChar
            && delimiters.Contains(lotStopChar)
            && !selectedText.Contains(lotStopChar))
        {
            var escapedStop = Regex.Escape(lotStopChar.ToString());
            return $"[^\\r\\n{escapedStop}]+";
        }

        if (selectedText.All(char.IsDigit))
        {
            return @"\d+";
        }

        if (selectedText.All(char.IsLetterOrDigit))
        {
            return "[A-Za-z0-9]+";
        }

        // If the selected text contains the right boundary delimiter (e.g., "A00-0005" before "-"),
        // preserve the internal delimiter structure so matching stops cleanly at the outer delimiter.
        if (rightBoundaryChar is { } boundary && selectedText.Contains(boundary))
        {
            var parts = selectedText.Split(boundary);
            var escapedBoundary = Regex.Escape(boundary.ToString());
            return string.Join(escapedBoundary, parts.Select(p =>
                p.Length == 0 ? string.Empty :
                p.All(char.IsDigit) ? @"\d+" :
                p.All(char.IsLetterOrDigit) ? "[A-Za-z0-9]+" :
                $"[^\\r\\n{escapedBoundary}]+"));
        }

        if (rightBoundaryChar is { } stopChar && delimiters.Contains(stopChar))
        {
            var escapedStop = Regex.Escape(stopChar.ToString());
            return $"[^\\r\\n{escapedStop}]+";
        }

        return "[A-Za-z0-9._-]+";
    }

    internal static char[] ResolveGapDelimiters(
        string stem,
        IReadOnlyList<VisualRoleSelection> selections,
        char[] delimiters)
    {
        if (delimiters.Length == 0 || !delimiters.Contains('-'))
        {
            return delimiters;
        }

        // Hyphens are commonly internal to tester names, Lot IDs, and internal identifiers.
        // Treat '-' as a structural gap delimiter only when a selected role is directly bounded by '-'.
        foreach (var sel in selections)
        {
            if ((sel.StartIndex > 0 && stem[sel.StartIndex - 1] == '-')
                || (sel.StartIndex + sel.Length < stem.Length && stem[sel.StartIndex + sel.Length] == '-'))
            {
                return delimiters;
            }
        }

        var filtered = delimiters.Where(d => d != '-').ToArray();
        return filtered.Length > 0 ? filtered : delimiters;
    }

    internal static bool TryBuildBoundedStageShapePattern(
        string stageText,
        char? leftBoundaryChar,
        char? rightBoundaryChar,
        char[] delimiters,
        out string pattern,
        out string? error)
    {
        pattern = string.Empty;
        error = null;

        if (string.IsNullOrEmpty(stageText))
        {
            error = "TestStage selection cannot be empty.";
            return false;
        }

        var hasNonDelimLeft = leftBoundaryChar is { } lc && !delimiters.Contains(lc);
        var hasNonDelimRight = rightBoundaryChar is { } rc && !delimiters.Contains(rc);

        if (hasNonDelimLeft && SameAlnumClass(leftBoundaryChar!.Value, stageText[0]))
        {
            error = $"Partial TestStage '{stageText}' has an ambiguous left boundary next to '{leftBoundaryChar}' without a delimiter or character-type transition.";
            return false;
        }

        if (hasNonDelimRight && SameAlnumClass(stageText[^1], rightBoundaryChar!.Value))
        {
            error = $"Partial TestStage '{stageText}' has an ambiguous right boundary next to '{rightBoundaryChar}' without a delimiter or character-type transition.";
            return false;
        }

        var sb = new StringBuilder();
        var i = 0;
        while (i < stageText.Length)
        {
            if (char.IsLetter(stageText[i]))
            {
                while (i < stageText.Length && char.IsLetter(stageText[i]))
                {
                    i++;
                }

                sb.Append("[A-Za-z]+");
            }
            else if (char.IsDigit(stageText[i]))
            {
                while (i < stageText.Length && char.IsDigit(stageText[i]))
                {
                    i++;
                }

                sb.Append(@"\d+");
            }
            else
            {
                sb.Append(Regex.Escape(stageText[i].ToString()));
                i++;
            }
        }

        pattern = sb.ToString();
        return true;
    }

    private static bool SameAlnumClass(char a, char b) =>
        (char.IsLetter(a) && char.IsLetter(b)) || (char.IsDigit(a) && char.IsDigit(b));

    internal static string SummarizeGap(
        string gap,
        char[] delimiters,
        bool fixedLengths,
        bool nonGreedy = false,
        char? prevBoundaryChar = null)
    {
        if (fixedLengths)
        {
            return Regex.Escape(gap);
        }

        var stopDelims = string.Concat(delimiters.Select(d => Regex.Escape(d.ToString())));
        if (nonGreedy && gap.Length > 0 && !gap.Any(c => delimiters.Contains(c)))
        {
            // When a same-segment gap immediately follows a partial role (e.g., "B45678" after "F1"),
            // anchor the character-type transition so greedy stage patterns like [A-Za-z]+\d+ cannot
            // swallow ambiguous numeric-only intermediates (e.g., "F199999R1_1").
            if (prevBoundaryChar is { } prev)
            {
                if (char.IsDigit(prev) && char.IsLetter(gap[0]))
                {
                    return $"[A-Za-z][^\\r\\n{stopDelims}]*?";
                }

                if (char.IsLetter(prev) && char.IsDigit(gap[0]))
                {
                    return $"\\d[^\\r\\n{stopDelims}]*?";
                }
            }

            return $"[^\\r\\n{stopDelims}]*?";
        }

        var quantifierSuffix = nonGreedy ? "?" : string.Empty;
        var sb = new StringBuilder();
        var i = 0;
        while (i < gap.Length)
        {
            if (delimiters.Contains(gap[i]))
            {
                sb.Append(Regex.Escape(gap[i].ToString()));
                i++;
                continue;
            }

            var start = i;
            while (i < gap.Length && !delimiters.Contains(gap[i]))
            {
                i++;
            }

            var token = gap[start..i];
            if (token.Length == 14
                && token.All(char.IsDigit)
                && DateTime.TryParseExact(token, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                sb.Append(@"\d{14}");
            }
            else if (i < gap.Length)
            {
                // Bounded on the right by a structural delimiter in `gap`: accept any non-empty,
                // non-whitespace-only value up to that delimiter instead of overfitting character classes.
                var escapedStop = Regex.Escape(gap[i].ToString());
                sb.Append($"(?!\\s+(?:{escapedStop}|$))[^\\r\\n{escapedStop}]+").Append(quantifierSuffix);
            }
            else if (token.All(char.IsDigit))
            {
                sb.Append(@"\d+").Append(quantifierSuffix);
            }
            else if (token.All(char.IsLetterOrDigit))
            {
                sb.Append("[A-Za-z0-9]+").Append(quantifierSuffix);
            }
            else
            {
                sb.Append($"[^\\r\\n{stopDelims}]+").Append(quantifierSuffix);
            }
        }

        return sb.ToString();
    }

    private static string ToRegexGroupName(VisualFilenameRole role) => role switch
    {
        VisualFilenameRole.LotId => "lot_id",
        VisualFilenameRole.TestStage => "test_stage",
        VisualFilenameRole.RetestRole => "retest",
        VisualFilenameRole.RetestRound => "retest_round",
        VisualFilenameRole.FilePart => "file_part",
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };

    private static FilenameRetestRule? BuildStructuredRetestRule(
        FilenameCandidateGenerationRequest request,
        FilenameRuleSet? existingStructured,
        Dictionary<VisualFilenameRole, FilenameFieldRule> roleRules,
        FilenameFieldRule stageRule)
    {
        var roleField = roleRules.GetValueOrDefault(VisualFilenameRole.RetestRole) ?? existingStructured?.Retest?.RoleField;
        var roundField = roleRules.GetValueOrDefault(VisualFilenameRole.RetestRound) ?? existingStructured?.Retest?.RetestRoundField;
        var origToken = request.OriginalToken ?? existingStructured?.Retest?.OriginalToken;
        var retestMarker = request.RetestMarker ?? existingStructured?.Retest?.RetestMarker;

        if (roleField is null && string.IsNullOrEmpty(origToken) && string.IsNullOrEmpty(retestMarker))
        {
            // Structured mode requires either RoleField or Original/Retest marker; do not invent a marker silently.
            return null;
        }

        if (roleField is null && !string.IsNullOrEmpty(retestMarker))
        {
            roleField = stageRule;
        }

        return new FilenameRetestRule
        {
            RoleField = roleField,
            OriginalToken = origToken,
            RetestMarker = retestMarker,
            RetestRoundField = roundField
        };
    }

    private static FilenameRetestRule BuildRegexRetestMetadata(FilenameCandidateGenerationRequest request) => new()
    {
        RoleField = null,
        OriginalToken = request.OriginalToken ?? request.ExistingRules?.Retest?.OriginalToken,
        RetestMarker = request.RetestMarker ?? request.ExistingRules?.Retest?.RetestMarker,
        RetestRoundField = null
    };

    private static FilenameFieldRule PlaceholderFieldRule() => new()
    {
        Kind = FilenameFieldKind.WholeSegment,
        SegmentIndex = 0
    };

    private static ImportProfile BuildTestProfile(FilenameRuleSet filenameRules) => new()
    {
        Id = Guid.NewGuid(),
        Name = "CandidateValidation",
        SchemaVersion = filenameRules.RequiresSchemaV2()
            ? ImportProfile.SchemaVersionV2
            : ImportProfile.SchemaVersionV1,
        FilenameRules = filenameRules,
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

    private static List<FilenameRuleCandidate> DeduplicateAndRank(List<FilenameRuleCandidate> raw, int maxCandidates)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = raw
            .OrderByDescending(c => c.MatchedSampleCount)
            .ThenBy(c => c.Kind)
            .ThenBy(c => c.RuleSet.AdvancedRegexPattern?.Length ?? 0)
            .ToList();

        var result = new List<FilenameRuleCandidate>(Math.Min(ordered.Count, maxCandidates));
        foreach (var candidate in ordered)
        {
            var key = $"{candidate.RuleSet.Mode}|{string.Concat(candidate.RuleSet.SegmentDelimiters)}|{candidate.RuleSet.AdvancedRegexPattern}|{candidate.RuleSet.LotId.Kind}:{candidate.RuleSet.LotId.SegmentIndex}";
            if (!seen.Add(key))
            {
                continue;
            }

            result.Add(candidate with { Rank = result.Count + 1 });
            if (result.Count >= maxCandidates)
            {
                break;
            }
        }

        return result;
    }

    private static List<SampleEntry> BuildSampleList(
        string primaryFileName,
        string primaryStem,
        FilenameCandidateGenerationRequest request)
    {
        var list = new List<SampleEntry> { new(primaryFileName, primaryStem, request.Selections, null) };
        if (request.AdditionalSamples is not null)
        {
            foreach (var add in request.AdditionalSamples)
            {
                if (!string.IsNullOrWhiteSpace(add.FileName))
                {
                    list.Add(new(Path.GetFileName(add.FileName.Trim()), string.Empty, add.Selections, add.ExpectedRole));
                }
            }
        }

        return list;
    }

    private static IReadOnlyList<string> ResolveAcceptedExtensions(FilenameCandidateGenerationRequest request)
    {
        var list = new List<string>();
        if (request.ExistingRules?.AcceptedExtensions is { Count: > 0 } existing)
        {
            list.AddRange(existing);
        }

        if (request.AdditionalSamples is not null)
        {
            foreach (var sample in request.AdditionalSamples)
            {
                var ext = InferExtension(Path.GetFileName(sample.FileName.Trim()));
                if (ext is not null && !list.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(ext);
                }
            }
        }

        return list;
    }

    private static char[] ResolveDelimiters(FilenameCandidateGenerationRequest request) =>
        request.PreferredDelimiters is { Count: > 0 } pref
            ? pref.Distinct().ToArray()
            : (request.ExistingRules?.SegmentDelimiters is { Count: > 0 } existing
                ? existing.Distinct().ToArray()
                : DefaultDelimiters);

    private static bool ValidateSelections(string stem, IReadOnlyList<VisualRoleSelection> selections, out string? error)
    {
        var seenRoles = new HashSet<VisualFilenameRole>();
        foreach (var sel in selections)
        {
            if (!seenRoles.Add(sel.Role))
            {
                error = $"Duplicate selection for role '{sel.Role}'.";
                return false;
            }

            if (sel.StartIndex < 0 || sel.Length <= 0 || sel.StartIndex + sel.Length > stem.Length)
            {
                error = $"Selection for role '{sel.Role}' is out of range for filename stem '{stem}'.";
                return false;
            }

            var actualSlice = stem.Substring(sel.StartIndex, sel.Length);
            if (!string.Equals(actualSlice, sel.SelectedText, StringComparison.Ordinal))
            {
                error = $"Selection text '{sel.SelectedText}' does not match '{actualSlice}' at index {sel.StartIndex}.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static string? MatchLongestExtension(string fileName, IReadOnlyList<string> extensions)
    {
        foreach (var ext in extensions.OrderByDescending(e => e.Length))
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return ext;
            }
        }

        return null;
    }

    private static string? InferExtension(string fileName)
    {
        var outerExt = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(outerExt) || outerExt.Length < 2)
        {
            return null;
        }

        if (CompoundArchiveSuffixes.Any(s => string.Equals(s, outerExt, StringComparison.OrdinalIgnoreCase)))
        {
            var innerStem = fileName[..^outerExt.Length];
            var innerExt = Path.GetExtension(innerStem);
            if (!string.IsNullOrEmpty(innerExt)
                && innerExt.Length is >= 2 and <= 10
                && !innerExt.Skip(1).All(char.IsDigit))
            {
                return innerExt + outerExt;
            }
        }

        return outerExt;
    }

    private static (int Start, int Length)[] ComputeSegmentOffsets(string[] segments)
    {
        var result = new (int Start, int Length)[segments.Length];
        var pos = 0;
        for (var i = 0; i < segments.Length; i++)
        {
            result[i] = (pos, segments[i].Length);
            pos += segments[i].Length + 1;
        }

        return result;
    }

    private static bool TryFindContainingSegment(
        (int Start, int Length)[] offsets,
        int startIndex,
        int length,
        out int segmentIndex,
        out int localStart)
    {
        for (var i = 0; i < offsets.Length; i++)
        {
            var (segStart, segLen) = offsets[i];
            if (startIndex >= segStart && startIndex + length <= segStart + segLen)
            {
                segmentIndex = i;
                localStart = startIndex - segStart;
                return true;
            }
        }

        segmentIndex = -1;
        localStart = -1;
        return false;
    }

    private sealed record SampleEntry(
        string FileName,
        string Stem,
        IReadOnlyList<VisualRoleSelection> Selections,
        FtTestRole? ExpectedRole);

    private sealed class SpanNode(VisualRoleSelection selection)
    {
        public VisualRoleSelection Selection { get; } = selection;
        public List<VisualRoleSelection> Children { get; } = [];
    }
}
