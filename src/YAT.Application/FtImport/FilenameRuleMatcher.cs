using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport;

public enum FtTestRole
{
    Original,
    Retest
}

public sealed record MatchedDatalogFilename(
    string FileName,
    string MatchedExtension,
    string LotId,
    string TestStage,
    FtTestRole TestRole,
    int? RetestRound,
    int? FilePart);

public enum FilenameMatchErrorCode
{
    InvalidProfile,
    InvalidFileName,
    ExtensionNotAccepted,
    SegmentOutOfRange,
    FieldExtractionFailed,
    AmbiguousMatch,
    InvalidNumericField,
    UnmatchedRetestRule,
    RegexTimeout,
    PatternMismatch
}

public sealed record FilenameRuleDiagnosticRef(string Id, string Name);

public sealed record FilenameMatchResult(
    bool IsSuccess,
    MatchedDatalogFilename? Value,
    FilenameMatchErrorCode? ErrorCode,
    string? ErrorMessage,
    FilenameRuleDiagnosticRef? MatchedRule = null,
    IReadOnlyList<FilenameRuleDiagnosticRef>? ConflictingRules = null)
{
    public static FilenameMatchResult Success(
        MatchedDatalogFilename value,
        FilenameRuleDiagnosticRef? matchedRule = null) =>
        new(true, value, null, null, matchedRule, null);

    public static FilenameMatchResult Failure(
        FilenameMatchErrorCode code,
        string message,
        FilenameRuleDiagnosticRef? matchedRule = null,
        IReadOnlyList<FilenameRuleDiagnosticRef>? conflictingRules = null) =>
        new(false, null, code, message, matchedRule, conflictingRules);
}

public sealed record FilenameSegmentBreakdown(
    string FileName,
    string? MatchedExtension,
    string Stem,
    IReadOnlyList<string> Segments);

public sealed record FilenameMatchOptions(
    bool IgnoreFilenameCase = false,
    bool ForceImport = false,
    string? ForceLotIdPattern = null,
    IReadOnlyList<string>? KnownLotIds = null);

// Deterministic filename identifier supporting Structured (delimiter + marker occurrence) and advanced Regex modes.
// Contains no OSAT-specific hardcoded rules.
public sealed class FilenameRuleMatcher
{
    public const string ForcedTestStage = "(Forced)";
    private const int MaxCachedRegexCount = 256;
    private static readonly TimeSpan DefaultRegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DefaultPerFilenameBudget = TimeSpan.FromSeconds(1);
    private readonly ImportProfileValidator _validator = new();
    private readonly TimeSpan _regexTimeout;
    private readonly TimeSpan _perFilenameBudget;
    private readonly Lock _regexCacheLock = new();
    private readonly Dictionary<(string Pattern, RegexOptions Options, bool FullString), Regex> _regexCache = new();

    public FilenameRuleMatcher()
        : this(DefaultRegexTimeout, DefaultPerFilenameBudget)
    {
    }

    public FilenameRuleMatcher(TimeSpan regexTimeout, TimeSpan? perFilenameBudget = null)
    {
        _regexTimeout = regexTimeout;
        _perFilenameBudget = perFilenameBudget ?? DefaultPerFilenameBudget;
    }

    public FilenameMatchResult Match(
        ImportProfile profile,
        string fileNameOrPath,
        FilenameMatchOptions? options = null) =>
        MatchWithCancellation(profile, fileNameOrPath, CancellationToken.None, options);

    public FilenameMatchResult MatchWithCancellation(
        ImportProfile profile,
        string fileNameOrPath,
        CancellationToken cancellationToken,
        FilenameMatchOptions? options = null)
    {
        var ignoreFilenameCase = options?.IgnoreFilenameCase ?? false;
        var forceImport = options?.ForceImport ?? false;
        var forceLotIdPattern = options?.ForceLotIdPattern;
        var knownLotIds = options?.KnownLotIds;
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        var validation = _validator.Validate(profile);
        if (!validation.IsValid)
        {
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.InvalidProfile,
                validation.Errors[0].Message);
        }

        if (string.IsNullOrWhiteSpace(fileNameOrPath))
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.InvalidFileName, "File name must not be empty.");
        }

        var fileName = ExtractFileName(fileNameOrPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.InvalidFileName, "Could not extract a file name from the path.");
        }

        var rules = profile.FilenameRules;
        var matchedExt = MatchExtension(fileName, rules.AcceptedExtensions);
        if (matchedExt is null)
        {
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.ExtensionNotAccepted,
                $"File '{fileName}' does not match any accepted extension ({string.Join(", ", rules.AcceptedExtensions)}).");
        }

        var stem = fileName[..^matchedExt.Length];
        if (string.IsNullOrEmpty(stem))
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.InvalidFileName, $"File '{fileName}' has no name before extension '{matchedExt}'.");
        }

        var budgetStopwatch = Stopwatch.StartNew();

        // In Force Mode with an explicit ForceLotIdPattern, use it exclusively against the stem
        // and never override its result with normal filename matching.
        if (forceImport && !string.IsNullOrWhiteSpace(forceLotIdPattern))
        {
            return ExtractWithExplicitForcePattern(
                fileName,
                stem,
                matchedExt,
                forceLotIdPattern,
                ignoreFilenameCase,
                budgetStopwatch,
                cancellationToken);
        }

        var isSchemaV2 = profile.SchemaVersion >= ImportProfile.SchemaVersionV2;
        var result = rules.Mode switch
        {
            FilenameRuleMode.ManualRegex => MatchManualRegex(fileName, matchedExt, rules, ignoreFilenameCase, budgetStopwatch, cancellationToken),
            FilenameRuleMode.Regex => MatchRegex(fileName, stem, matchedExt, rules, isSchemaV2, ignoreFilenameCase),
            _ => MatchStructured(fileName, stem, matchedExt, rules, isSchemaV2, ignoreFilenameCase)
        };

        if (!forceImport)
        {
            return result;
        }

        if (IsSevereForceBlockingError(result.ErrorCode))
        {
            return result;
        }

        // Normal matching supplies Lot ID evidence only; in Force Mode ALL recognized files become Original,
        // and any truncated normal Lot ID is reconciled against full derived / two-pass candidates.
        var normalLotId = result.IsSuccess ? result.Value?.LotId : null;
        return TryAutomaticForceExtractLotId(
            fileName,
            stem,
            matchedExt,
            rules,
            ignoreFilenameCase,
            knownLotIds,
            normalLotId,
            result.MatchedRule,
            budgetStopwatch,
            cancellationToken,
            result);
    }

    public FilenameSegmentBreakdown ExtractSegments(
        string fileNameOrPath,
        IReadOnlyList<string> acceptedExtensions,
        IReadOnlyList<char> segmentDelimiters)
    {
        ArgumentNullException.ThrowIfNull(acceptedExtensions);
        ArgumentNullException.ThrowIfNull(segmentDelimiters);

        var fileName = ExtractFileName(fileNameOrPath);
        if (string.IsNullOrEmpty(fileName))
        {
            return new FilenameSegmentBreakdown(string.Empty, null, string.Empty, []);
        }

        var matchedExt = MatchExtension(fileName, acceptedExtensions);
        var stem = matchedExt is not null
            ? fileName[..^matchedExt.Length]
            : Path.GetFileNameWithoutExtension(fileName);

        if (string.IsNullOrEmpty(stem))
        {
            return new FilenameSegmentBreakdown(fileName, matchedExt, string.Empty, []);
        }

        var segments = SplitStemSegments(stem, segmentDelimiters);

        return new FilenameSegmentBreakdown(fileName, matchedExt, stem, segments);
    }

    private static string[] SplitStemSegments(string stem, IReadOnlyList<char> segmentDelimiters)
    {
        var delimiters = segmentDelimiters.ToArray();
        return delimiters.Length > 0
            ? stem.Split(delimiters, StringSplitOptions.None)
            : [stem];
    }

    private static string ExtractFileName(string fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
        {
            return string.Empty;
        }

        return Path.GetFileName(fileNameOrPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private static string? MatchExtension(string fileName, IReadOnlyList<string> acceptedExtensions)
    {
        // Longest extension first so compound extensions (e.g. ".Reg.zip") win over ".zip".
        foreach (var ext in acceptedExtensions.OrderByDescending(e => e.Length))
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return ext;
            }
        }

        return null;
    }

    private FilenameMatchResult MatchStructured(
        string fileName,
        string stem,
        string matchedExt,
        FilenameRuleSet rules,
        bool isSchemaV2,
        bool ignoreFilenameCase)
    {
        var segments = SplitStemSegments(stem, rules.SegmentDelimiters);

        if (!TryExtractField(segments, rules.LotId, nameof(FilenameRuleSet.LotId), ignoreFilenameCase, out var lotId, out var lotError))
        {
            return lotError!;
        }

        if (!TryExtractField(segments, rules.TestStage, nameof(FilenameRuleSet.TestStage), ignoreFilenameCase, out var testStage, out var stageError))
        {
            return stageError!;
        }

        int? filePart = null;
        if (rules.FilePart is not null)
        {
            if (!TryExtractField(segments, rules.FilePart, nameof(FilenameRuleSet.FilePart), ignoreFilenameCase, out var partText, out var partError))
            {
                return partError!;
            }

            if (!TryParsePositiveInt(partText!, nameof(FilenameRuleSet.FilePart), out var parsedPart, out var numError))
            {
                return numError!;
            }

            filePart = parsedPart;
        }

        if (!TryResolveStructuredRetest(segments, rules.Retest, ignoreFilenameCase, out var role, out var retestRound, out var retestError))
        {
            return retestError!;
        }

        if (!TryApplyRetestStageMapping(testStage!, role, isSchemaV2, rules.RetestStageMappings, ignoreFilenameCase, out var canonicalStage, out var mappingError))
        {
            return mappingError!;
        }

        return FilenameMatchResult.Success(new MatchedDatalogFilename(
            fileName,
            matchedExt,
            lotId!,
            canonicalStage,
            role,
            retestRound,
            filePart));
    }

    private bool TryExtractField(
        string[] segments,
        FilenameFieldRule rule,
        string fieldName,
        bool ignoreFilenameCase,
        out string? value,
        out FilenameMatchResult? error)
    {
        value = null;
        error = null;

        if (rule.Kind == FilenameFieldKind.RegexCapture)
        {
            var source = rule.SegmentIndex >= 0
                ? (rule.SegmentIndex < segments.Length ? segments[rule.SegmentIndex] : null)
                : string.Join(string.Empty, segments);
            if (source is null)
            {
                error = FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.SegmentOutOfRange,
                    $"{fieldName} requires segment {rule.SegmentIndex}, but filename only has {segments.Length} segments.");
                return false;
            }

            try
            {
                var regexOptions = ignoreFilenameCase
                    ? RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
                    : RegexOptions.None;
                var regex = new Regex(rule.Pattern!, regexOptions, _regexTimeout);
                var match = regex.Match(source);
                if (!match.Success)
                {
                    error = FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.FieldExtractionFailed,
                        $"{fieldName} pattern did not match '{source}'.");
                    return false;
                }

                value = match.Groups.Count > 1 ? match.Groups[1].Value : match.Value;
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = FilenameMatchResult.Failure(FilenameMatchErrorCode.FieldExtractionFailed, $"{fieldName} extracted an empty value.");
                    return false;
                }

                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                error = FilenameMatchResult.Failure(FilenameMatchErrorCode.RegexTimeout, $"{fieldName} regex evaluation timed out.");
                return false;
            }
        }

        if (rule.SegmentIndex < 0 || rule.SegmentIndex >= segments.Length)
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.SegmentOutOfRange,
                $"{fieldName} requires segment {rule.SegmentIndex}, but filename only has {segments.Length} segments.");
            return false;
        }

        var segment = segments[rule.SegmentIndex];
        switch (rule.Kind)
        {
            case FilenameFieldKind.WholeSegment:
                value = segment;
                break;

            case FilenameFieldKind.MarkerBefore:
                if (!TryFindMarkerOccurrence(segment, rule.Marker!, rule.MarkerOccurrence, ignoreFilenameCase, out var beforeIndex))
                {
                    error = FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.FieldExtractionFailed,
                        $"{fieldName} marker '{rule.Marker}' (occurrence {rule.MarkerOccurrence}) was not found in '{segment}'.");
                    return false;
                }

                value = segment[..beforeIndex];
                break;

            case FilenameFieldKind.MarkerAfter:
                if (!TryFindMarkerOccurrence(segment, rule.Marker!, rule.MarkerOccurrence, ignoreFilenameCase, out var afterIndex))
                {
                    error = FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.FieldExtractionFailed,
                        $"{fieldName} marker '{rule.Marker}' (occurrence {rule.MarkerOccurrence}) was not found in '{segment}'.");
                    return false;
                }

                value = segment[(afterIndex + rule.Marker!.Length)..];
                break;

            case FilenameFieldKind.FixedRange:
                var start = rule.StartIndex!.Value;
                var len = rule.Length!.Value;
                if (start + len > segment.Length)
                {
                    error = FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.FieldExtractionFailed,
                        $"{fieldName} fixed range [{start}..{start + len}] exceeds segment '{segment}' length {segment.Length}.");
                    return false;
                }

                value = segment.Substring(start, len);
                break;

            default:
                error = FilenameMatchResult.Failure(FilenameMatchErrorCode.FieldExtractionFailed, $"Unsupported field kind '{rule.Kind}'.");
                return false;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            error = FilenameMatchResult.Failure(FilenameMatchErrorCode.FieldExtractionFailed, $"{fieldName} extracted an empty value.");
            return false;
        }

        return true;
    }

    private static bool TryFindMarkerOccurrence(string text, string marker, int occurrence, bool ignoreFilenameCase, out int index)
    {
        index = -1;
        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var searchStart = 0;
        for (var i = 0; i < occurrence; i++)
        {
            var found = text.IndexOf(marker, searchStart, comparison);
            if (found < 0)
            {
                return false;
            }

            index = found;
            searchStart = found + marker.Length;
        }

        return index >= 0;
    }

    private bool TryResolveStructuredRetest(
        string[] segments,
        FilenameRetestRule retest,
        bool ignoreFilenameCase,
        out FtTestRole role,
        out int? retestRound,
        out FilenameMatchResult? error)
    {
        role = default;
        retestRound = null;
        error = null;

        string? roleSource = null;
        if (retest.RoleField is not null)
        {
            if (!TryExtractField(segments, retest.RoleField, "Retest.RoleField", ignoreFilenameCase, out roleSource, out error))
            {
                return false;
            }
        }
        else if (retest.RetestRoundField is { SegmentIndex: >= 0 } rf)
        {
            if (rf.SegmentIndex >= segments.Length)
            {
                error = FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.SegmentOutOfRange,
                    $"Retest segment {rf.SegmentIndex} is out of range (segment count: {segments.Length}).");
                return false;
            }

            roleSource = segments[rf.SegmentIndex];
        }

        if (roleSource is null)
        {
            error = FilenameMatchResult.Failure(FilenameMatchErrorCode.UnmatchedRetestRule, "Retest rule could not locate a target segment.");
            return false;
        }

        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var hasOriginalToken = !string.IsNullOrEmpty(retest.OriginalToken);
        var hasRetestMarker = !string.IsNullOrEmpty(retest.RetestMarker);
        var matchesOriginal = hasOriginalToken && string.Equals(roleSource, retest.OriginalToken, comparison);
        var matchesRetest = hasRetestMarker && roleSource.Contains(retest.RetestMarker!, comparison);

        if (matchesOriginal && matchesRetest)
        {
            error = FilenameMatchResult.Failure(FilenameMatchErrorCode.AmbiguousMatch, $"Retest token '{roleSource}' matches both Original and Retest rules.");
            return false;
        }

        if (matchesRetest)
        {
            role = FtTestRole.Retest;
            if (retest.RetestRoundField is not null)
            {
                if (!TryExtractField(segments, retest.RetestRoundField, "Retest.RetestRoundField", ignoreFilenameCase, out var roundText, out error))
                {
                    return false;
                }

                if (!TryParsePositiveInt(roundText!, "RetestRound", out var parsedRound, out error))
                {
                    return false;
                }

                retestRound = parsedRound;
            }

            return true;
        }

        if (hasOriginalToken)
        {
            if (!matchesOriginal)
            {
                error = FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.UnmatchedRetestRule,
                    $"Value '{roleSource}' matched neither OriginalToken '{retest.OriginalToken}' nor RetestMarker '{retest.RetestMarker}'.");
                return false;
            }

            role = FtTestRole.Original;
            return true;
        }

        // No explicit OriginalToken: absence of RetestMarker in a validated stage segment indicates Original.
        role = FtTestRole.Original;
        return true;
    }

    private FilenameMatchResult MatchRegex(
        string fileName,
        string stem,
        string matchedExt,
        FilenameRuleSet rules,
        bool isSchemaV2,
        bool ignoreFilenameCase)
    {
        Match match;
        Regex regex;
        try
        {
            var regexOptions = ignoreFilenameCase
                ? RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
                : RegexOptions.None;
            regex = new Regex(rules.AdvancedRegexPattern!, regexOptions, _regexTimeout);
            match = regex.Match(fileName);
            if (!match.Success)
            {
                match = regex.Match(stem);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.RegexTimeout, "Filename regex matching timed out.");
        }

        if (!match.Success)
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.PatternMismatch, $"Filename '{fileName}' did not match the configured Regex pattern.");
        }

        var lotId = match.Groups["lot_id"].Value;
        var testStage = match.Groups["test_stage"].Value;
        if (string.IsNullOrWhiteSpace(lotId) || string.IsNullOrWhiteSpace(testStage))
        {
            return FilenameMatchResult.Failure(FilenameMatchErrorCode.FieldExtractionFailed, "Regex match must capture non-empty 'lot_id' and 'test_stage' groups.");
        }

        int? filePart = null;
        var partGroup = match.Groups["file_part"];
        if (partGroup.Success && !string.IsNullOrEmpty(partGroup.Value))
        {
            if (!TryParsePositiveInt(partGroup.Value, "file_part", out var parsedPart, out var partError))
            {
                return partError!;
            }

            filePart = parsedPart;
        }

        var roundGroup = match.Groups["retest_round"];
        var roleGroup = match.Groups["retest"];
        FtTestRole role;
        int? retestRound = null;

        if (roundGroup.Success && !string.IsNullOrEmpty(roundGroup.Value))
        {
            if (!TryParsePositiveInt(roundGroup.Value, "retest_round", out var parsedRound, out var roundError))
            {
                return roundError!;
            }

            role = FtTestRole.Retest;
            retestRound = parsedRound;
        }
        else if (roleGroup.Success && !string.IsNullOrEmpty(roleGroup.Value))
        {
            var tokenComparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var matchesOriginal = string.Equals(roleGroup.Value, "Original", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(rules.Retest.OriginalToken)
                    && string.Equals(roleGroup.Value, rules.Retest.OriginalToken, tokenComparison));
            var matchesRetest = isSchemaV2
                && rules.Retest.AllowUnnumberedRegexRetest == true
                && !string.IsNullOrWhiteSpace(rules.Retest.RetestMarker)
                && string.Equals(roleGroup.Value, rules.Retest.RetestMarker, tokenComparison);

            if (matchesOriginal && matchesRetest)
            {
                return FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.AmbiguousMatch,
                    $"Regex 'retest' group '{roleGroup.Value}' matches both Original and Retest markers.");
            }

            if (matchesOriginal)
            {
                role = FtTestRole.Original;
            }
            else if (matchesRetest)
            {
                role = FtTestRole.Retest;
            }
            else
            {
                return FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.UnmatchedRetestRule,
                    $"Regex 'retest' group '{roleGroup.Value}' is ambiguous or missing 'retest_round'.");
            }
        }
        else if ((roleGroup.Success && string.IsNullOrEmpty(roleGroup.Value))
            || regex.GroupNumberFromName("retest_round") >= 0)
        {
            role = FtTestRole.Original;
        }
        else
        {
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.UnmatchedRetestRule,
                "Regex pattern must include 'retest' or 'retest_round' group to determine Original vs Retest.");
        }

        if (!TryApplyRetestStageMapping(testStage, role, isSchemaV2, rules.RetestStageMappings, ignoreFilenameCase, out var canonicalStage, out var mappingError))
        {
            return mappingError!;
        }

        return FilenameMatchResult.Success(new MatchedDatalogFilename(
            fileName,
            matchedExt,
            lotId,
            canonicalStage,
            role,
            retestRound,
            filePart));
    }

    private FilenameMatchResult MatchManualRegex(
        string fileName,
        string matchedExt,
        FilenameRuleSet rules,
        bool ignoreFilenameCase,
        Stopwatch budgetStopwatch,
        CancellationToken cancellationToken)
    {
        var enabledRules = rules.ManualRules!.Where(r => r.IsEnabled).ToArray();
        var matches = new List<(ManualFilenameRule Rule, Match Match)>();

        foreach (var rule in enabledRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budgetStopwatch.Elapsed >= _perFilenameBudget)
            {
                return FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.RegexTimeout,
                    $"Filename '{fileName}' exceeded the overall manual rule evaluation budget.",
                    new FilenameRuleDiagnosticRef(rule.Id, rule.Name));
            }

            var options = RegexOptions.CultureInvariant | ((ignoreFilenameCase || rule.IgnoreCase) ? RegexOptions.IgnoreCase : RegexOptions.None);
            var regex = GetOrCreateFullStringRegex(rule.Pattern, options);

            try
            {
                var match = regex.Match(fileName);
                if (budgetStopwatch.Elapsed >= _perFilenameBudget)
                {
                    return FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.RegexTimeout,
                        $"Filename '{fileName}' exceeded the overall manual rule evaluation budget.",
                        new FilenameRuleDiagnosticRef(rule.Id, rule.Name));
                }

                if (match.Success)
                {
                    matches.Add((rule, match));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.RegexTimeout,
                    $"Manual rule '{rule.Name}' ({rule.Id}) timed out while evaluating '{fileName}'.",
                    new FilenameRuleDiagnosticRef(rule.Id, rule.Name));
            }
        }

        if (matches.Count == 0)
        {
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.PatternMismatch,
                $"Filename '{fileName}' did not match any enabled manual rule.");
        }

        if (matches.Count > 1)
        {
            var conflicts = matches
                .Select(m => new FilenameRuleDiagnosticRef(m.Rule.Id, m.Rule.Name))
                .ToArray();
            var conflictDesc = string.Join(", ", conflicts.Select(c => $"{c.Name} ({c.Id})"));
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.AmbiguousMatch,
                $"Filename '{fileName}' matched multiple manual rules: {conflictDesc}.",
                conflictingRules: conflicts);
        }

        var (matchedRule, matched) = matches[0];
        var ruleRef = new FilenameRuleDiagnosticRef(matchedRule.Id, matchedRule.Name);

        if (!TryExtractStrictManualGroup(matched, "lot_id", ruleRef, required: true, out var lotId, out var lotError))
        {
            return lotError!;
        }

        string testStage;
        if (matchedRule.FixedTestStage is not null)
        {
            testStage = matchedRule.FixedTestStage;
        }
        else
        {
            if (!TryExtractStrictManualGroup(matched, "test_stage", ruleRef, required: true, out var capturedStage, out var stageError))
            {
                return stageError!;
            }

            testStage = capturedStage!;
        }

        int? filePart = null;
        if (!TryExtractStrictManualGroup(matched, "file_part", ruleRef, required: false, out var partText, out var partExtractError))
        {
            return partExtractError!;
        }

        if (partText is not null)
        {
            if (!TryParsePositiveInt(partText, "file_part", out var parsedPart, out var partNumError))
            {
                return partNumError! with { MatchedRule = ruleRef };
            }

            filePart = parsedPart;
        }

        FtTestRole role;
        int? retestRound = null;
        if (matchedRule.Role == ManualFilenameRuleRole.Original)
        {
            role = FtTestRole.Original;
        }
        else
        {
            role = FtTestRole.Retest;
            if (matchedRule.RetestSemantics == ManualRetestSemantics.Numbered)
            {
                if (!TryExtractStrictManualGroup(matched, "retest_round", ruleRef, required: true, out var roundText, out var roundExtractError))
                {
                    return roundExtractError!;
                }

                if (!TryParsePositiveInt(roundText!, "retest_round", out var parsedRound, out var roundNumError))
                {
                    return roundNumError! with { MatchedRule = ruleRef };
                }

                retestRound = parsedRound;
            }
        }

        if (!TryApplyRetestStageMapping(testStage, role, isSchemaV2: true, rules.RetestStageMappings, ignoreFilenameCase, out var canonicalStage, out var mappingError))
        {
            return mappingError! with { MatchedRule = ruleRef };
        }

        return FilenameMatchResult.Success(
            new MatchedDatalogFilename(
                fileName,
                matchedExt,
                lotId!,
                canonicalStage,
                role,
                retestRound,
                filePart),
            ruleRef);
    }

    internal static string BuildFullStringPattern(string pattern) => $@"\A(?:{pattern})\z";

    public static bool TryParsePastedForceLotIdPattern(string? rawText, out string? pattern, out string? errorMessage)
    {
        pattern = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawText))
        {
            errorMessage = "Clipboard does not contain a Force Lot ID regex pattern.";
            return false;
        }

        var trimmed = rawText.Trim();
        var fenceMatches = Regex.Matches(trimmed, @"```[^\r\n]*", RegexOptions.CultureInvariant);
        if (fenceMatches.Count > 0)
        {
            if (fenceMatches.Count != 2 || !trimmed.StartsWith("```", StringComparison.Ordinal) || !trimmed.EndsWith("```", StringComparison.Ordinal))
            {
                errorMessage = "Pasted text must contain either a plain regex or a single fenced regex block.";
                return false;
            }

            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline < 0)
            {
                errorMessage = "Fenced regex block is malformed.";
                return false;
            }

            var inner = trimmed[(firstNewline + 1)..^3].Trim();
            if (string.IsNullOrWhiteSpace(inner))
            {
                errorMessage = "Fenced regex block is empty.";
                return false;
            }

            trimmed = inner;
        }

        var nonEmptyLines = trimmed
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();

        if (nonEmptyLines.Length != 1)
        {
            errorMessage = "Force Lot ID pattern must be a single non-empty regex line.";
            return false;
        }

        var candidate = nonEmptyLines[0];
        if (!ValidateForceLotIdPattern(candidate, out errorMessage))
        {
            return false;
        }

        pattern = candidate;
        return true;
    }

    public static bool ValidateForceLotIdPattern(string? pattern, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        var trimmed = pattern.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            errorMessage = "Force Lot ID pattern must be a single line.";
            return false;
        }

        try
        {
            var compiled = new Regex(trimmed, RegexOptions.CultureInvariant, DefaultRegexTimeout);
            if (compiled.IsMatch(string.Empty))
            {
                errorMessage = "Force Lot ID pattern must not match an empty string.";
                return false;
            }

            return true;
        }
        catch (ArgumentException ex)
        {
            errorMessage = $"Invalid Force Lot ID regex pattern: {ex.Message}";
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            errorMessage = "Force Lot ID regex pattern timed out during validation.";
            return false;
        }
    }

    private static bool IsSevereForceBlockingError(FilenameMatchErrorCode? errorCode) =>
        errorCode is FilenameMatchErrorCode.InvalidProfile
            or FilenameMatchErrorCode.InvalidFileName
            or FilenameMatchErrorCode.ExtensionNotAccepted
            or FilenameMatchErrorCode.RegexTimeout;

    private FilenameMatchResult ExtractWithExplicitForcePattern(
        string fileName,
        string stem,
        string matchedExt,
        string forceLotIdPattern,
        bool ignoreFilenameCase,
        Stopwatch budgetStopwatch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var extraction = TryExtractUniqueLotIdFromPattern(
            fileName,
            stem,
            forceLotIdPattern.Trim(),
            ignoreFilenameCase,
            budgetStopwatch,
            cancellationToken);

        if (!extraction.IsSuccess)
        {
            return extraction.Error!;
        }

        return FilenameMatchResult.Success(new MatchedDatalogFilename(
            fileName,
            matchedExt,
            extraction.LotId!,
            ForcedTestStage,
            FtTestRole.Original,
            RetestRound: null,
            FilePart: null));
    }

    private FilenameMatchResult TryAutomaticForceExtractLotId(
        string fileName,
        string stem,
        string matchedExt,
        FilenameRuleSet rules,
        bool ignoreFilenameCase,
        IReadOnlyList<string>? knownLotIds,
        string? normalLotId,
        FilenameRuleDiagnosticRef? matchedRule,
        Stopwatch budgetStopwatch,
        CancellationToken cancellationToken,
        FilenameMatchResult originalResult)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var comparer = ignoreFilenameCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var candidates = new List<string>();
        var seen = new HashSet<string>(comparer);

        // Method A / B: Independent Structured characteristics or conservatively derived lot_id regex groups.
        if (rules.Mode == FilenameRuleMode.Structured)
        {
            if (rules.LotId.Kind == FilenameFieldKind.RegexCapture && !string.IsNullOrWhiteSpace(rules.LotId.Pattern))
            {
                if (IsSupportedStandaloneLotIdRegex(rules.LotId.Pattern))
                {
                    var res = TryExtractUniqueLotIdFromPattern(fileName, stem, rules.LotId.Pattern, ignoreFilenameCase, budgetStopwatch, cancellationToken);
                    if (!res.IsSuccess)
                    {
                        if (res.Error!.ErrorCode is FilenameMatchErrorCode.AmbiguousMatch or FilenameMatchErrorCode.RegexTimeout)
                        {
                            return res.Error;
                        }
                    }
                    else if (seen.Add(res.LotId!))
                    {
                        candidates.Add(res.LotId!);
                    }
                }
            }
            else if (rules.LotId.Kind is FilenameFieldKind.MarkerBefore or FilenameFieldKind.MarkerAfter
                && IsDistinctiveMarker(rules.LotId.Marker))
            {
                var segments = SplitStemSegments(stem, rules.SegmentDelimiters);
                var markerMatches = new List<string>();
                var markerSeen = new HashSet<string>(comparer);

                foreach (var seg in segments)
                {
                    if (!TryFindMarkerOccurrence(seg, rules.LotId.Marker!, rules.LotId.MarkerOccurrence, ignoreFilenameCase, out var idx))
                    {
                        continue;
                    }

                    var extracted = rules.LotId.Kind == FilenameFieldKind.MarkerBefore
                        ? seg[..idx]
                        : seg[(idx + rules.LotId.Marker!.Length)..];
                    if (string.IsNullOrWhiteSpace(extracted))
                    {
                        continue;
                    }

                    var trimmed = extracted.Trim();
                    if (markerSeen.Add(trimmed))
                    {
                        markerMatches.Add(trimmed);
                    }
                }

                if (markerMatches.Count > 1)
                {
                    return FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.AmbiguousMatch,
                        $"Structured marker '{rules.LotId.Marker}' matched multiple distinct Lot IDs in '{fileName}'.");
                }

                if (markerMatches.Count == 1 && seen.Add(markerMatches[0]))
                {
                    candidates.Add(markerMatches[0]);
                }
            }
        }
        else
        {
            var derivedPatterns = CollectSupportedDerivedLotIdPatterns(rules);
            foreach (var derived in derivedPatterns)
            {
                var res = TryExtractUniqueLotIdFromPattern(fileName, stem, derived, ignoreFilenameCase, budgetStopwatch, cancellationToken);
                if (!res.IsSuccess)
                {
                    if (res.Error!.ErrorCode is FilenameMatchErrorCode.AmbiguousMatch or FilenameMatchErrorCode.RegexTimeout)
                    {
                        return res.Error;
                    }
                }
                else if (seen.Add(res.LotId!))
                {
                    candidates.Add(res.LotId!);
                }
            }
        }

        // Method C: Boundary-aware two-pass search using known Lot IDs from normal matches.
        if (knownLotIds is { Count: > 0 })
        {
            if (!TryExtractKnownLotIdByBoundary(fileName, stem, knownLotIds, ignoreFilenameCase, out var knownLot, out var knownError))
            {
                return knownError!;
            }

            if (knownLot is not null && seen.Add(knownLot))
            {
                candidates.Add(knownLot);
            }
        }

        if (!string.IsNullOrWhiteSpace(normalLotId) && seen.Add(normalLotId))
        {
            candidates.Add(normalLotId);
        }

        if (candidates.Count > 1)
        {
            var reconciled = new List<string>(candidates.Count);
            foreach (var candidate in candidates)
            {
                var superseded = candidates.Any(other =>
                    !comparer.Equals(candidate, other)
                    && IsContainedInCandidateAtSameStemPosition(stem, candidate, other, ignoreFilenameCase));
                if (!superseded)
                {
                    reconciled.Add(candidate);
                }
            }

            candidates = reconciled;
        }

        if (candidates.Count > 1)
        {
            return FilenameMatchResult.Failure(
                FilenameMatchErrorCode.AmbiguousMatch,
                $"Conflicting Lot ID candidates extracted for '{fileName}': {string.Join(", ", candidates)}.");
        }

        if (candidates.Count == 1)
        {
            return FilenameMatchResult.Success(
                new MatchedDatalogFilename(
                    fileName,
                    matchedExt,
                    candidates[0],
                    ForcedTestStage,
                    FtTestRole.Original,
                    RetestRound: null,
                    FilePart: null),
                matchedRule);
        }

        return originalResult;
    }

    private static bool IsContainedInCandidateAtSameStemPosition(
        string stem,
        string shorterLotId,
        string longerLotId,
        bool ignoreFilenameCase)
    {
        if (shorterLotId.Length >= longerLotId.Length)
        {
            return false;
        }

        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (longerLotId.IndexOf(shorterLotId, comparison) < 0)
        {
            return false;
        }

        var longerSpans = new List<(int Start, int End)>();
        var searchIndex = 0;
        while (searchIndex <= stem.Length - longerLotId.Length)
        {
            var idx = stem.IndexOf(longerLotId, searchIndex, comparison);
            if (idx < 0)
            {
                break;
            }

            var end = idx + longerLotId.Length;
            var leftOk = idx == 0 || !char.IsLetterOrDigit(stem[idx - 1]);
            var rightOk = end == stem.Length || !char.IsLetterOrDigit(stem[end]);
            if (leftOk && rightOk)
            {
                longerSpans.Add((idx, end));
            }

            searchIndex = idx + 1;
        }

        if (longerSpans.Count == 0)
        {
            return false;
        }

        // Ensure shorterLotId does not also appear at a distinct, non-contained boundary-valid position in stem.
        searchIndex = 0;
        while (searchIndex <= stem.Length - shorterLotId.Length)
        {
            var idx = stem.IndexOf(shorterLotId, searchIndex, comparison);
            if (idx < 0)
            {
                break;
            }

            var end = idx + shorterLotId.Length;
            var leftOk = idx == 0 || !char.IsLetterOrDigit(stem[idx - 1]);
            var rightOk = end == stem.Length || !char.IsLetterOrDigit(stem[end]);
            if (leftOk && rightOk)
            {
                var containedInLonger = longerSpans.Any(s => idx >= s.Start && end <= s.End);
                if (!containedInLonger)
                {
                    return false;
                }
            }

            searchIndex = idx + 1;
        }

        return true;
    }

    private (bool IsSuccess, string? LotId, FilenameMatchResult? Error) TryExtractUniqueLotIdFromPattern(
        string fileName,
        string stem,
        string pattern,
        bool ignoreFilenameCase,
        Stopwatch budgetStopwatch,
        CancellationToken cancellationToken)
    {
        if (budgetStopwatch.Elapsed >= _perFilenameBudget)
        {
            return (false, null, FilenameMatchResult.Failure(
                FilenameMatchErrorCode.RegexTimeout,
                $"Filename '{fileName}' exceeded the cumulative regex evaluation budget."));
        }

        if (!ValidateForceLotIdPattern(pattern, out var validationError))
        {
            return (false, null, FilenameMatchResult.Failure(
                FilenameMatchErrorCode.InvalidProfile,
                validationError ?? "Invalid Force Lot ID regex pattern."));
        }

        var options = RegexOptions.CultureInvariant | (ignoreFilenameCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        Regex regex;
        try
        {
            regex = GetOrCreateRegex(pattern, options, fullString: false);
        }
        catch (ArgumentException ex)
        {
            return (false, null, FilenameMatchResult.Failure(
                FilenameMatchErrorCode.InvalidProfile,
                $"Invalid Force Lot ID regex pattern: {ex.Message}"));
        }

        try
        {
            var matches = regex.Matches(stem);
            var comparer = ignoreFilenameCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var candidates = new List<string>();
            var seen = new HashSet<string>(comparer);
            var hasNamedLotId = regex.GroupNumberFromName("lot_id") >= 0;
            var groupNumbers = regex.GetGroupNumbers();

            foreach (Match match in matches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (budgetStopwatch.Elapsed >= _perFilenameBudget)
                {
                    return (false, null, FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.RegexTimeout,
                        $"Filename '{fileName}' exceeded the Force Lot ID regex evaluation budget."));
                }

                if (!match.Success)
                {
                    continue;
                }

                string? candidate;
                if (hasNamedLotId)
                {
                    var g = match.Groups["lot_id"];
                    if (!g.Success || string.IsNullOrWhiteSpace(g.Value))
                    {
                        return (false, null, FilenameMatchResult.Failure(
                            FilenameMatchErrorCode.FieldExtractionFailed,
                            $"Force Lot ID pattern matched '{fileName}' but 'lot_id' group was empty."));
                    }

                    candidate = g.Value;
                }
                else if (groupNumbers.Length > 1)
                {
                    var capturedValues = new List<string>();
                    var capturedSeen = new HashSet<string>(comparer);
                    foreach (var gNum in groupNumbers)
                    {
                        if (gNum == 0)
                        {
                            continue;
                        }

                        var g = match.Groups[gNum];
                        if (g.Success && !string.IsNullOrWhiteSpace(g.Value) && capturedSeen.Add(g.Value))
                        {
                            capturedValues.Add(g.Value);
                        }
                    }

                    if (capturedValues.Count == 0)
                    {
                        return (false, null, FilenameMatchResult.Failure(
                            FilenameMatchErrorCode.FieldExtractionFailed,
                            $"Force Lot ID pattern matched '{fileName}' but captured an empty Lot ID."));
                    }

                    if (capturedValues.Count > 1)
                    {
                        return (false, null, FilenameMatchResult.Failure(
                            FilenameMatchErrorCode.AmbiguousMatch,
                            $"Force Lot ID pattern captured multiple distinct Lot ID values in '{fileName}'."));
                    }

                    candidate = capturedValues[0];
                }
                else
                {
                    candidate = match.Value;
                }

                if (string.IsNullOrWhiteSpace(candidate))
                {
                    return (false, null, FilenameMatchResult.Failure(
                        FilenameMatchErrorCode.FieldExtractionFailed,
                        $"Force Lot ID pattern matched an empty value in '{fileName}'."));
                }

                var normalizedCandidate = candidate.Trim();
                if (seen.Add(normalizedCandidate))
                {
                    candidates.Add(normalizedCandidate);
                }
            }

            if (candidates.Count == 0)
            {
                return (false, null, FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.FieldExtractionFailed,
                    $"Force Lot ID pattern did not match any Lot ID in '{fileName}'."));
            }

            if (candidates.Count > 1)
            {
                return (false, null, FilenameMatchResult.Failure(
                    FilenameMatchErrorCode.AmbiguousMatch,
                    $"Force Lot ID pattern matched multiple distinct Lot IDs in '{fileName}': {string.Join(", ", candidates)}."));
            }

            return (true, candidates[0], null);
        }
        catch (RegexMatchTimeoutException)
        {
            return (false, null, FilenameMatchResult.Failure(
                FilenameMatchErrorCode.RegexTimeout,
                $"Force Lot ID regex timed out while evaluating '{fileName}'."));
        }
    }

    private static bool TryExtractKnownLotIdByBoundary(
        string fileName,
        string stem,
        IReadOnlyList<string> knownLotIds,
        bool ignoreFilenameCase,
        out string? matchedLotId,
        out FilenameMatchResult? error)
    {
        matchedLotId = null;
        error = null;

        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = ignoreFilenameCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var claimedSpans = new List<(int Start, int End)>();
        var distinctMatched = new List<string>();
        var seen = new HashSet<string>(comparer);

        foreach (var lot in knownLotIds.OrderByDescending(l => l.Length))
        {
            if (string.IsNullOrEmpty(lot))
            {
                continue;
            }

            var searchIndex = 0;
            while (searchIndex <= stem.Length - lot.Length)
            {
                var idx = stem.IndexOf(lot, searchIndex, comparison);
                if (idx < 0)
                {
                    break;
                }

                var end = idx + lot.Length;
                var leftOk = idx == 0 || !char.IsLetterOrDigit(stem[idx - 1]);
                var rightOk = end == stem.Length || !char.IsLetterOrDigit(stem[end]);
                if (leftOk && rightOk && !OverlapsClaimed(claimedSpans, idx, end))
                {
                    claimedSpans.Add((idx, end));
                    if (seen.Add(lot))
                    {
                        distinctMatched.Add(lot);
                    }
                }

                searchIndex = idx + 1;
            }
        }

        if (distinctMatched.Count > 1)
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.AmbiguousMatch,
                $"Filename '{fileName}' matched multiple known Lot IDs: {string.Join(", ", distinctMatched)}.");
            return false;
        }

        if (distinctMatched.Count == 1)
        {
            matchedLotId = distinctMatched[0];
        }

        return true;
    }

    private static bool OverlapsClaimed(List<(int Start, int End)> spans, int start, int end)
    {
        foreach (var (s, e) in spans)
        {
            if (start < e && end > s)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDistinctiveMarker(string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker))
        {
            return false;
        }

        var trimmed = marker.Trim();
        // Require a multi-character marker with at least one letter (e.g. "LOT", "LOT-") rather than bare digits or 1-char tokens.
        return trimmed.Length >= 2 && trimmed.Any(char.IsLetter);
    }

    private static IReadOnlyList<string> CollectSupportedDerivedLotIdPatterns(FilenameRuleSet rules)
    {
        var patterns = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (rules.Mode == FilenameRuleMode.Regex && !string.IsNullOrWhiteSpace(rules.AdvancedRegexPattern))
        {
            if (TryExtractNamedLotIdGroup(rules.AdvancedRegexPattern, out var inner)
                && IsSupportedStandaloneLotIdRegex(inner!)
                && seen.Add(inner!))
            {
                patterns.Add(inner!);
            }
        }
        else if (rules.Mode == FilenameRuleMode.ManualRegex && rules.ManualRules is not null)
        {
            foreach (var rule in rules.ManualRules)
            {
                if (!rule.IsEnabled || string.IsNullOrWhiteSpace(rule.Pattern))
                {
                    continue;
                }

                if (TryExtractNamedLotIdGroup(rule.Pattern, out var inner)
                    && IsSupportedStandaloneLotIdRegex(inner!)
                    && seen.Add(inner!))
                {
                    patterns.Add(inner!);
                }
            }
        }

        return patterns;
    }

    internal static bool TryExtractNamedLotIdGroup(string fullPattern, out string? inner)
    {
        inner = null;
        if (string.IsNullOrWhiteSpace(fullPattern))
        {
            return false;
        }

        const string anglePrefix = "(?<lot_id>";
        const string quotePrefix = "(?'lot_id'";

        var inCharClass = false;
        var foundIndex = -1;
        var prefixLen = 0;

        for (var i = 0; i < fullPattern.Length; i++)
        {
            var c = fullPattern[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (inCharClass)
            {
                if (c == ']')
                {
                    inCharClass = false;
                }

                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
                continue;
            }

            if (fullPattern.AsSpan(i).StartsWith(anglePrefix, StringComparison.Ordinal))
            {
                if (foundIndex >= 0)
                {
                    return false;
                }

                foundIndex = i;
                prefixLen = anglePrefix.Length;
                break;
            }

            if (fullPattern.AsSpan(i).StartsWith(quotePrefix, StringComparison.Ordinal))
            {
                if (foundIndex >= 0)
                {
                    return false;
                }

                foundIndex = i;
                prefixLen = quotePrefix.Length;
                break;
            }
        }

        if (foundIndex < 0)
        {
            return false;
        }

        var depth = 1;
        inCharClass = false;
        var start = foundIndex + prefixLen;

        for (var i = start; i < fullPattern.Length; i++)
        {
            var c = fullPattern[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (inCharClass)
            {
                if (c == ']')
                {
                    inCharClass = false;
                }

                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    inner = fullPattern[start..i];
                    return !string.IsNullOrWhiteSpace(inner);
                }
            }
        }

        return false;
    }

    internal static bool IsSupportedStandaloneLotIdRegex(string inner)
    {
        if (string.IsNullOrWhiteSpace(inner))
        {
            return false;
        }

        var atomCount = 0;
        var literalCharCount = 0;
        var minLength = 0;
        var hasExactOrBoundedQuantifier = false;
        var inCharClass = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];

            if (inCharClass)
            {
                if (c == '\\')
                {
                    i++;
                    continue;
                }

                if (c == ']')
                {
                    inCharClass = false;
                    var mult = ReadQuantifierMin(inner, ref i, out var bounded);
                    hasExactOrBoundedQuantifier |= bounded;
                    minLength += mult;
                }

                continue;
            }

            if (c == '^' || c == '$' || c == '|')
            {
                return false;
            }

            if (c == '\\')
            {
                if (i + 1 >= inner.Length)
                {
                    return false;
                }

                var next = inner[++i];
                if (next is 'A' or 'z' or 'Z' or 'k' || (next >= '1' && next <= '9'))
                {
                    return false;
                }

                atomCount++;
                if (next is not ('d' or 'D' or 'w' or 'W' or 's' or 'S' or 'b' or 'B'))
                {
                    literalCharCount++;
                }

                var unitLen = next is 'b' or 'B' ? 0 : 1;
                var mult = ReadQuantifierMin(inner, ref i, out var bounded);
                hasExactOrBoundedQuantifier |= bounded;
                minLength += unitLen * mult;
                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
                atomCount++;
                continue;
            }

            if (c == '(')
            {
                if (i + 1 < inner.Length && inner[i + 1] == '?')
                {
                    if (!inner.AsSpan(i).StartsWith("(?:", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    i += 2;
                }

                atomCount++;
                continue;
            }

            if (c == ')')
            {
                var mult = ReadQuantifierMin(inner, ref i, out var bounded);
                hasExactOrBoundedQuantifier |= bounded;
                if (mult == 0)
                {
                    return false;
                }

                continue;
            }

            atomCount++;
            if (c != '.')
            {
                literalCharCount++;
            }

            var qMin = ReadQuantifierMin(inner, ref i, out var qBounded);
            hasExactOrBoundedQuantifier |= qBounded;
            minLength += qMin;
        }

        if (inCharClass)
        {
            return false;
        }

        var isUnboundedGenericOnly = atomCount <= 1 && literalCharCount == 0;
        return !isUnboundedGenericOnly
            && minLength >= 4
            && (literalCharCount >= 2 || (atomCount >= 2 && hasExactOrBoundedQuantifier));
    }

    private static int ReadQuantifierMin(string pattern, ref int index, out bool hasExactOrBounded)
    {
        hasExactOrBounded = false;
        if (index + 1 >= pattern.Length)
        {
            return 1;
        }

        var next = pattern[index + 1];
        if (next == '+' || next == '*')
        {
            index++;
            if (index + 1 < pattern.Length && pattern[index + 1] == '?')
            {
                index++;
            }

            return next == '+' ? 1 : 0;
        }

        if (next == '?')
        {
            index++;
            return 0;
        }

        if (next == '{')
        {
            var close = pattern.IndexOf('}', index + 2);
            if (close > index + 2)
            {
                var body = pattern[(index + 2)..close];
                var comma = body.IndexOf(',');
                var minPart = comma >= 0 ? body[..comma] : body;
                if (int.TryParse(minPart, NumberStyles.None, CultureInfo.InvariantCulture, out var minVal) && minVal >= 1)
                {
                    index = close;
                    if (index + 1 < pattern.Length && pattern[index + 1] == '?')
                    {
                        index++;
                    }

                    hasExactOrBounded = true;
                    return minVal;
                }
            }
        }

        return 1;
    }

    private Regex GetOrCreateFullStringRegex(string pattern, RegexOptions options) =>
        GetOrCreateRegex(pattern, options, fullString: true);

    private Regex GetOrCreateRegex(string pattern, RegexOptions options, bool fullString)
    {
        var key = (pattern, options, fullString);
        lock (_regexCacheLock)
        {
            if (_regexCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var actualPattern = fullString ? BuildFullStringPattern(pattern) : pattern;
        var compiled = new Regex(actualPattern, options, _regexTimeout);
        lock (_regexCacheLock)
        {
            if (_regexCache.Count >= MaxCachedRegexCount)
            {
                _regexCache.Clear();
            }

            _regexCache[key] = compiled;
        }

        return compiled;
    }

    private static bool TryExtractStrictManualGroup(
        Match match,
        string groupName,
        FilenameRuleDiagnosticRef ruleRef,
        bool required,
        out string? value,
        out FilenameMatchResult? error)
    {
        value = null;
        error = null;

        var group = match.Groups[groupName];
        if (!group.Success || string.IsNullOrEmpty(group.Value))
        {
            if (!required)
            {
                return true;
            }

            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.FieldExtractionFailed,
                $"Manual rule '{ruleRef.Name}' ({ruleRef.Id}) did not capture a non-empty '{groupName}' group.",
                ruleRef);
            return false;
        }

        if (group.Captures.Count > 1)
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.AmbiguousMatch,
                $"Manual rule '{ruleRef.Name}' ({ruleRef.Id}) captured '{groupName}' multiple times ({group.Captures.Count}).",
                ruleRef);
            return false;
        }

        var captured = group.Value;
        if (string.IsNullOrWhiteSpace(captured)
            || !string.Equals(captured, captured.Trim(), StringComparison.Ordinal))
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.FieldExtractionFailed,
                $"Manual rule '{ruleRef.Name}' ({ruleRef.Id}) captured invalid or untrimmed whitespace in '{groupName}'.",
                ruleRef);
            return false;
        }

        value = captured;
        return true;
    }

    public static string ApplyRetestStageMapping(
        string rawStage,
        FtTestRole role,
        bool isSchemaV2,
        IReadOnlyList<FilenameStageMapping>? mappings,
        bool ignoreFilenameCase = false)
    {
        return TryApplyRetestStageMapping(rawStage, role, isSchemaV2, mappings, ignoreFilenameCase, out var canonicalStage, out _)
            ? canonicalStage
            : rawStage;
    }

    internal static bool TryApplyRetestStageMapping(
        string rawStage,
        FtTestRole role,
        bool isSchemaV2,
        IReadOnlyList<FilenameStageMapping>? mappings,
        bool ignoreFilenameCase,
        out string canonicalStage,
        out FilenameMatchResult? error)
    {
        canonicalStage = rawStage;
        error = null;

        if (role != FtTestRole.Retest || !isSchemaV2 || mappings is null || mappings.Count == 0)
        {
            return true;
        }

        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        // 1. Exact match takes precedence over Prefix.
        if (!ignoreFilenameCase)
        {
            foreach (var mapping in mappings)
            {
                if (mapping.Kind == FilenameStageMappingKind.Exact
                    && string.Equals(rawStage, mapping.RetestStage, comparison))
                {
                    canonicalStage = mapping.CanonicalStage;
                    return true;
                }
            }
        }
        else
        {
            FilenameStageMapping? exactMatch = null;
            foreach (var mapping in mappings)
            {
                if (mapping.Kind == FilenameStageMappingKind.Exact
                    && string.Equals(rawStage, mapping.RetestStage, comparison))
                {
                    if (exactMatch is not null
                        && !string.Equals(exactMatch.CanonicalStage, mapping.CanonicalStage, StringComparison.OrdinalIgnoreCase))
                    {
                        error = FilenameMatchResult.Failure(
                            FilenameMatchErrorCode.AmbiguousMatch,
                            $"Retest stage '{rawStage}' matches multiple Exact stage mappings case-insensitively ('{exactMatch.RetestStage}' -> '{exactMatch.CanonicalStage}', '{mapping.RetestStage}' -> '{mapping.CanonicalStage}').");
                        return false;
                    }

                    exactMatch ??= mapping;
                }
            }

            if (exactMatch is not null)
            {
                canonicalStage = exactMatch.CanonicalStage;
                return true;
            }
        }

        // 2. Longest valid prefix takes precedence (requires a non-empty remaining suffix).
        FilenameStageMapping? bestPrefix = null;
        var hasAmbiguousBestPrefix = false;
        FilenameStageMapping? conflictingPrefix = null;

        foreach (var mapping in mappings)
        {
            if (mapping.Kind == FilenameStageMappingKind.Prefix
                && rawStage.Length > mapping.RetestStage.Length
                && rawStage.StartsWith(mapping.RetestStage, comparison))
            {
                if (bestPrefix is null || mapping.RetestStage.Length > bestPrefix.RetestStage.Length)
                {
                    bestPrefix = mapping;
                    hasAmbiguousBestPrefix = false;
                    conflictingPrefix = null;
                }
                else if (ignoreFilenameCase
                    && mapping.RetestStage.Length == bestPrefix.RetestStage.Length
                    && !string.Equals(bestPrefix.CanonicalStage, mapping.CanonicalStage, StringComparison.OrdinalIgnoreCase))
                {
                    hasAmbiguousBestPrefix = true;
                    conflictingPrefix = mapping;
                }
            }
        }

        if (hasAmbiguousBestPrefix && bestPrefix is not null && conflictingPrefix is not null)
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.AmbiguousMatch,
                $"Retest stage '{rawStage}' matches multiple Prefix stage mappings case-insensitively ('{bestPrefix.RetestStage}' -> '{bestPrefix.CanonicalStage}', '{conflictingPrefix.RetestStage}' -> '{conflictingPrefix.CanonicalStage}').");
            return false;
        }

        if (bestPrefix is not null)
        {
            canonicalStage = bestPrefix.CanonicalStage + rawStage[bestPrefix.RetestStage.Length..];
        }

        return true;
    }

    private static bool TryParsePositiveInt(string text, string fieldName, out int value, out FilenameMatchResult? error)
    {
        error = null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value <= 0)
        {
            error = FilenameMatchResult.Failure(
                FilenameMatchErrorCode.InvalidNumericField,
                $"{fieldName} value '{text}' is not a valid positive integer.");
            return false;
        }

        return true;
    }
}
