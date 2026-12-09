using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport.Verification;

internal enum IndependentRetentionRule
{
    RetainAll = 0,
    RetainGoodAndNonRetestFailOnly = 1
}

internal sealed record IndependentSourceRetentionDecision(
    IndependentRetentionRule Rule,
    IReadOnlySet<string>? AllowedBins)
{
    public bool ShouldRetain(string binValue)
    {
        if (string.IsNullOrWhiteSpace(binValue))
        {
            return false;
        }

        return Rule == IndependentRetentionRule.RetainAll
            || (AllowedBins is not null && AllowedBins.Contains(binValue));
    }
}

/// <summary>
/// Independently computes per-source Original/Retest bin retention rules from raw identified source
/// metadata and raw profile BinRuleSet, without calling FtBinRetentionPolicy or FtBinRetentionPolicyResolver.
/// </summary>
internal static class IndependentFtRetentionEvaluator
{
    public static bool TryEvaluate(
        IReadOnlyList<FtImportVerificationSourceInput> sources,
        BinRuleSet binRules,
        out IndependentSourceRetentionDecision[] decisions,
        out string? error) =>
        TryEvaluate(sources, binRules, ignoreFilenameCase: false, out decisions, out error);

    public static bool TryEvaluate(
        IReadOnlyList<FtImportVerificationSourceInput> sources,
        BinRuleSet binRules,
        bool ignoreFilenameCase,
        out IndependentSourceRetentionDecision[] decisions,
        out string? error) =>
        TryEvaluate(sources, binRules, ignoreFilenameCase, forceImport: false, out decisions, out error);

    public static bool TryEvaluate(
        IReadOnlyList<FtImportVerificationSourceInput> sources,
        BinRuleSet binRules,
        bool ignoreFilenameCase,
        bool forceImport,
        out IndependentSourceRetentionDecision[] decisions,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(binRules);

        decisions = new IndependentSourceRetentionDecision[sources.Count];
        error = null;

        var allowedBins = new HashSet<string>(StringComparer.Ordinal);
        if (binRules.GoodBins is not null)
        {
            foreach (var bin in binRules.GoodBins)
            {
                if (!string.IsNullOrWhiteSpace(bin))
                {
                    allowedBins.Add(bin);
                }
            }
        }

        if (binRules.NonRetestFailBins is not null)
        {
            foreach (var bin in binRules.NonRetestFailBins)
            {
                if (!string.IsNullOrWhiteSpace(bin))
                {
                    allowedBins.Add(bin);
                }
            }
        }

        var retainAll = new IndependentSourceRetentionDecision(IndependentRetentionRule.RetainAll, null);
        var filtered = new IndependentSourceRetentionDecision(IndependentRetentionRule.RetainGoodAndNonRetestFailOnly, allowedBins);

        if (forceImport)
        {
            for (var i = 0; i < sources.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(sources[i].LotId) || string.IsNullOrWhiteSpace(sources[i].TestStage))
                {
                    error = $"Source '{sources[i].FileName}' is missing required LotId or TestStage semantics.";
                    return false;
                }

                decisions[i] = retainAll;
            }

            return true;
        }

        // Group source indices by (LotId, TestStage), case-insensitively when IgnoreFilenameCase is enabled.
        var groups = new Dictionary<(string LotId, string TestStage), List<int>>(
            ignoreFilenameCase ? LotStageKeyComparer.OrdinalIgnoreCase : LotStageKeyComparer.Ordinal);
        for (var i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (string.IsNullOrWhiteSpace(src.LotId) || string.IsNullOrWhiteSpace(src.TestStage))
            {
                error = $"Source '{src.FileName}' is missing required LotId or TestStage semantics.";
                return false;
            }

            var key = (src.LotId, src.TestStage);
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
            }

            list.Add(i);
        }

        foreach (var ((lotId, stage), indices) in groups)
        {
            var hasNumberedRetest = false;
            var hasUnnumberedRetest = false;
            var maxRound = int.MinValue;

            foreach (var idx in indices)
            {
                var src = sources[idx];
                if (src.TestRole == FtTestRole.Retest)
                {
                    if (src.RetestRound.HasValue)
                    {
                        hasNumberedRetest = true;
                        if (src.RetestRound.Value > maxRound)
                        {
                            maxRound = src.RetestRound.Value;
                        }
                    }
                    else
                    {
                        hasUnnumberedRetest = true;
                    }
                }
            }

            if (hasNumberedRetest && hasUnnumberedRetest)
            {
                error = $"Lot '{lotId}' ({stage}) mixes numbered and unnumbered Retest files, which is ambiguous and unsupported.";
                return false;
            }

            if (!hasNumberedRetest && !hasUnnumberedRetest)
            {
                // Original only (no subsequent retest): retain all applicable records.
                foreach (var idx in indices)
                {
                    decisions[idx] = retainAll;
                }

                continue;
            }

            if (hasNumberedRetest)
            {
                // Original and earlier retest rounds -> Good + NonRetestFail; latest retest round -> RetainAll.
                foreach (var idx in indices)
                {
                    var src = sources[idx];
                    decisions[idx] = src.TestRole == FtTestRole.Retest && src.RetestRound == maxRound
                        ? retainAll
                        : filtered;
                }
            }
            else
            {
                // Unnumbered retest group: Original -> Good + NonRetestFail; unnumbered Retest -> RetainAll.
                foreach (var idx in indices)
                {
                    var src = sources[idx];
                    decisions[idx] = src.TestRole == FtTestRole.Retest
                        ? retainAll
                        : filtered;
                }
            }
        }

        return true;
    }

    private sealed class LotStageKeyComparer(StringComparer comparer) : IEqualityComparer<(string LotId, string TestStage)>
    {
        public static readonly LotStageKeyComparer Ordinal = new(StringComparer.Ordinal);
        public static readonly LotStageKeyComparer OrdinalIgnoreCase = new(StringComparer.OrdinalIgnoreCase);

        public bool Equals((string LotId, string TestStage) x, (string LotId, string TestStage) y) =>
            comparer.Equals(x.LotId, y.LotId) && comparer.Equals(x.TestStage, y.TestStage);

        public int GetHashCode((string LotId, string TestStage) obj) =>
            HashCode.Combine(comparer.GetHashCode(obj.LotId), comparer.GetHashCode(obj.TestStage));
    }
}
