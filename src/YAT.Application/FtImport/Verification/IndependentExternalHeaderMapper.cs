using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport.Verification;

/// <summary>
/// Independently resolves External Header Replace/Combine mapping from raw mapping options,
/// raw profile selectors, and independently scanned structural column names, without calling
/// ExternalHeaderMappingResolver.
/// </summary>
internal static class IndependentExternalHeaderMapper
{
    public static bool TryResolveFinalMeasurementNames(
        IReadOnlyList<string> selectedIdentities,
        ImportProfile profile,
        IReadOnlyCollection<string> scannedStructuralColumnNames,
        ExternalHeaderMappingOptions? options,
        out string[] finalNames,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(selectedIdentities);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(scannedStructuralColumnNames);

        finalNames = new string[selectedIdentities.Count];
        error = null;

        var mode = options?.Mode ?? ExternalHeaderMappingMode.Disabled;
        if (mode == ExternalHeaderMappingMode.Disabled)
        {
            for (var i = 0; i < selectedIdentities.Count; i++)
            {
                finalNames[i] = selectedIdentities[i];
            }

            return true;
        }

        if (options?.Spec is not { } spec)
        {
            error = $"External header mapping mode '{mode}' requires a raw external header mapping specification.";
            return false;
        }

        var protectedNames = BuildProtectedNameSet(profile, scannedStructuralColumnNames);
        var mappingByOriginal = new Dictionary<string, string>(spec.Entries.Count, StringComparer.Ordinal);

        foreach (var entry in spec.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.OriginalHeader))
            {
                error = $"External header mapping at column {entry.ColumnIndex + 1} has an empty OriginalHeader.";
                return false;
            }

            var orig = entry.OriginalHeader.Trim();
            var mapped = entry.NewHeader.Trim();
            if (HasControlChar(mapped))
            {
                error = $"External header mapping for '{orig}' contains unsupported control characters.";
                return false;
            }

            if (!mappingByOriginal.TryAdd(orig, mapped))
            {
                error = $"Duplicate external header mapping entry for '{orig}'.";
                return false;
            }
        }

        var seenFinalIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < selectedIdentities.Count; i++)
        {
            var original = selectedIdentities[i];
            string resolved;
            var wasMapped = false;

            if (protectedNames.Contains(original)
                || !mappingByOriginal.TryGetValue(original, out var newName)
                || newName.Length == 0
                || string.Equals(original, newName, StringComparison.Ordinal))
            {
                resolved = original;
            }
            else
            {
                resolved = mode == ExternalHeaderMappingMode.Replace
                    ? newName
                    : $"{original}_{newName}";
                wasMapped = true;
            }

            if (wasMapped && protectedNames.Contains(resolved))
            {
                error = $"Mapped external header '{resolved}' for '{original}' conflicts with a protected column name.";
                return false;
            }

            if (!seenFinalIgnoreCase.Add(resolved))
            {
                error = $"Final mapped measurement header '{resolved}' collides with another selected column name.";
                return false;
            }

            finalNames[i] = resolved;
        }

        return true;
    }

    private static HashSet<string> BuildProtectedNameSet(
        ImportProfile profile,
        IReadOnlyCollection<string> scannedStructuralColumnNames)
    {
        var set = new HashSet<string>(
            FtOutputSchemaColumns.FixedExternalMappingProtectedNames,
            StringComparer.OrdinalIgnoreCase);

        AddIfNamed(profile.StructureRules.BinColumn, set);
        AddIfNamed(profile.StructureRules.SiteColumn, set);
        foreach (var ignored in profile.StructureRules.IgnoredColumns)
        {
            AddIfNamed(ignored, set);
        }

        foreach (var name in scannedStructuralColumnNames)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                set.Add(name.Trim());
            }
        }

        return set;
    }

    private static void AddIfNamed(ColumnSelector? selector, HashSet<string> set)
    {
        if (selector is { Kind: ColumnSelectorKind.HeaderName } && !string.IsNullOrWhiteSpace(selector.HeaderName))
        {
            set.Add(selector.HeaderName.Trim());
        }
    }

    private static bool HasControlChar(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i]))
            {
                return true;
            }
        }

        return false;
    }
}
