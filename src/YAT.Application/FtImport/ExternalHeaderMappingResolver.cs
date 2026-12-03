using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport;

/// <summary>
/// Authoritative single-pass resolver and validator for External Header Mapping.
/// Shared by both plan preparation (actual import) and UI display/preview metadata.
/// </summary>
public static class ExternalHeaderMappingResolver
{
    public static HashSet<string> BuildProtectedColumnNameSet(
        ImportProfile profile,
        IReadOnlyList<FtScannedSourceFile> scannedFiles)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(scannedFiles);

        var protectedNames = new HashSet<string>(
            FtOutputSchemaColumns.FixedExternalMappingProtectedNames,
            StringComparer.OrdinalIgnoreCase);

        AddSelectorIfNamed(profile.StructureRules.BinColumn, protectedNames);
        AddSelectorIfNamed(profile.StructureRules.SiteColumn, protectedNames);
        foreach (var ignored in profile.StructureRules.IgnoredColumns)
        {
            AddSelectorIfNamed(ignored, protectedNames);
        }

        foreach (var scanned in scannedFiles)
        {
            if (scanned.Structure.BinColumn is { } binCol && !string.IsNullOrWhiteSpace(binCol.Name))
            {
                protectedNames.Add(binCol.Name.Trim());
            }

            if (scanned.Structure.SiteColumn is { } siteCol && !string.IsNullOrWhiteSpace(siteCol.Name))
            {
                protectedNames.Add(siteCol.Name.Trim());
            }

            foreach (var ignoredCol in scanned.Structure.IgnoredColumns)
            {
                if (!string.IsNullOrWhiteSpace(ignoredCol.Name))
                {
                    protectedNames.Add(ignoredCol.Name.Trim());
                }
            }
        }

        return protectedNames;
    }

    /// <summary>
    /// Resolves display items for all available union headers once per mapping-state change
    /// using the exact same authoritative naming logic as <see cref="Resolve"/>.
    /// </summary>
    public static IReadOnlyList<ExternalHeaderDisplayItem> ResolveDisplayItems(
        IReadOnlyList<string> unionHeaders,
        HashSet<string> protectedColumnNames,
        ExternalHeaderMappingOptions? options)
    {
        ArgumentNullException.ThrowIfNull(unionHeaders);
        ArgumentNullException.ThrowIfNull(protectedColumnNames);

        var mode = options?.Mode ?? ExternalHeaderMappingMode.Disabled;
        if (mode == ExternalHeaderMappingMode.Disabled || options?.Spec is not { } spec)
        {
            var plain = new ExternalHeaderDisplayItem[unionHeaders.Count];
            for (var i = 0; i < unionHeaders.Count; i++)
            {
                var h = unionHeaders[i];
                plain[i] = new ExternalHeaderDisplayItem(h, null, h, ExternalHeaderPreviewStatus.Unmapped);
            }

            return Array.AsReadOnly(plain);
        }

        var entryByOriginal = new Dictionary<string, ExternalHeaderMappingEntry>(spec.Entries.Count, StringComparer.Ordinal);
        var ambiguousOriginals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawEntry in spec.Entries)
        {
            var normalizedOriginal = rawEntry.OriginalHeader.Trim();
            if (string.IsNullOrWhiteSpace(normalizedOriginal)
                || protectedColumnNames.Contains(normalizedOriginal))
            {
                continue;
            }

            var normalizedNew = rawEntry.NewHeader.Trim();
            if (ContainsControlChars(normalizedNew))
            {
                continue;
            }

            if (!entryByOriginal.TryAdd(normalizedOriginal, rawEntry with { NewHeader = normalizedNew }))
            {
                ambiguousOriginals.Add(normalizedOriginal);
            }
        }

        var items = new ExternalHeaderDisplayItem[unionHeaders.Count];
        for (var i = 0; i < unionHeaders.Count; i++)
        {
            var header = unionHeaders[i];
            if (ambiguousOriginals.Contains(header))
            {
                items[i] = new ExternalHeaderDisplayItem(header, null, header, ExternalHeaderPreviewStatus.Conflict);
            }
            else
            {
                items[i] = ResolveSingleHeader(header, mode, protectedColumnNames, entryByOriginal);
            }
        }

        return Array.AsReadOnly(items);
    }

    public static ExternalHeaderResolutionResult Resolve(
        IReadOnlyList<string> orderedSelectedHeaders,
        HashSet<string> unionHeaderSet,
        HashSet<string> protectedColumnNames,
        ExternalHeaderMappingOptions? options)
    {
        ArgumentNullException.ThrowIfNull(orderedSelectedHeaders);
        ArgumentNullException.ThrowIfNull(unionHeaderSet);
        ArgumentNullException.ThrowIfNull(protectedColumnNames);

        var mode = options?.Mode ?? ExternalHeaderMappingMode.Disabled;
        if (mode == ExternalHeaderMappingMode.Disabled)
        {
            return new ExternalHeaderResolutionResult(
                IsValid: true,
                FinalHeaders: orderedSelectedHeaders,
                PreviewRows: Array.AsReadOnly(Array.Empty<ExternalHeaderPreviewRow>()),
                Errors: Array.AsReadOnly(Array.Empty<FtImportDiagnostic>()),
                Warnings: Array.AsReadOnly(Array.Empty<FtImportDiagnostic>()));
        }

        var errors = new List<FtImportDiagnostic>();
        var warnings = new List<FtImportDiagnostic>();
        var entryByOriginal = new Dictionary<string, ExternalHeaderMappingEntry>(StringComparer.Ordinal);
        var ignoredProtectedCount = 0;

        if (options?.Spec is not { } spec)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.ExternalHeaderMappingInvalid,
                $"External header mapping mode '{mode}' requires a loaded external header mapping specification."));
        }
        else
        {
            foreach (var rawEntry in spec.Entries)
            {
                if (string.IsNullOrWhiteSpace(rawEntry.OriginalHeader))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ExternalHeaderMappingInvalid,
                        $"External header mapping at column {rawEntry.ColumnIndex + 1} has an empty Original Header."));
                    continue;
                }

                var normalizedNew = rawEntry.NewHeader.Trim();
                if (ContainsControlChars(normalizedNew))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ExternalHeaderMappingInvalid,
                        $"External header '{normalizedNew}' for '{rawEntry.OriginalHeader}' contains unsupported control characters."));
                    continue;
                }

                var normalizedOriginal = rawEntry.OriginalHeader.Trim();
                var entry = rawEntry with { OriginalHeader = normalizedOriginal, NewHeader = normalizedNew };
                if (!entryByOriginal.TryAdd(normalizedOriginal, entry))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ExternalHeaderMappingInvalid,
                        $"Duplicate external header mapping for Original Header '{normalizedOriginal}' (at column {rawEntry.ColumnIndex + 1})."));
                    continue;
                }

                // UAT-03: Automatically exclude protected original-header mappings without error or unused warning.
                if (protectedColumnNames.Contains(normalizedOriginal))
                {
                    ignoredProtectedCount++;
                    continue;
                }

                // UAT-04: Distinguish valid unselected mappings from extra mappings absent from the union schema.
                if (!unionHeaderSet.Contains(normalizedOriginal))
                {
                    warnings.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Warning,
                        FtImportDiagnosticCode.ExternalHeaderUnused,
                        $"External header mapping for '{rawEntry.OriginalHeader}' did not match any measurement column in the scanned datalog files and was ignored."));
                }
            }
        }

        var count = orderedSelectedHeaders.Count;
        var finalHeaders = new string[count];
        var statuses = new ExternalHeaderPreviewStatus[count];
        var externalHeaders = new string?[count];
        var rowMessages = new string?[count];
        var indicesByFinalName = new Dictionary<string, List<int>>(count, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < count; i++)
        {
            var resolved = ResolveSingleHeader(orderedSelectedHeaders[i], mode, protectedColumnNames, entryByOriginal);
            finalHeaders[i] = resolved.FinalHeader;
            externalHeaders[i] = resolved.ExternalHeader;
            statuses[i] = resolved.Status;

            // UAT-04 / UAT-05: Validate actual resolved final name ONLY for selected output columns.
            // Preserve unchanged legacy/protected original identities (Status != Mapped).
            if (resolved.Status == ExternalHeaderPreviewStatus.Mapped && protectedColumnNames.Contains(resolved.FinalHeader))
            {
                var msg = $"Final column name '{resolved.FinalHeader}' for '{resolved.OriginalHeader}' conflicts with a protected system or structural column name.";
                statuses[i] = ExternalHeaderPreviewStatus.Conflict;
                rowMessages[i] = msg;
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.ReservedColumnNameConflict,
                    msg));
            }

            if (!indicesByFinalName.TryGetValue(resolved.FinalHeader, out var indexList))
            {
                indexList = new List<int>(1);
                indicesByFinalName[resolved.FinalHeader] = indexList;
            }

            indexList.Add(i);
        }

        foreach (var (finalName, indexList) in indicesByFinalName)
        {
            if (indexList.Count <= 1)
            {
                continue;
            }

            var originals = string.Join(", ", indexList.Select(idx => $"'{orderedSelectedHeaders[idx]}'"));
            var msg = $"Duplicate final Worksheet column name '{finalName}' produced by selected measurement(s): {originals}.";
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.DuplicateFinalColumnName,
                msg));

            foreach (var idx in indexList)
            {
                statuses[idx] = ExternalHeaderPreviewStatus.Conflict;
                rowMessages[idx] = rowMessages[idx] is null ? msg : $"{rowMessages[idx]} {msg}";
            }
        }

        var previewRows = new ExternalHeaderPreviewRow[count];
        for (var i = 0; i < count; i++)
        {
            previewRows[i] = new ExternalHeaderPreviewRow(
                orderedSelectedHeaders[i],
                externalHeaders[i],
                finalHeaders[i],
                statuses[i],
                rowMessages[i]);
        }

        return new ExternalHeaderResolutionResult(
            IsValid: errors.Count == 0,
            FinalHeaders: Array.AsReadOnly(finalHeaders),
            PreviewRows: Array.AsReadOnly(previewRows),
            Errors: Array.AsReadOnly(errors.ToArray()),
            Warnings: Array.AsReadOnly(warnings.ToArray()),
            IgnoredProtectedCount: ignoredProtectedCount);
    }

    private static ExternalHeaderDisplayItem ResolveSingleHeader(
        string original,
        ExternalHeaderMappingMode mode,
        HashSet<string> protectedColumnNames,
        Dictionary<string, ExternalHeaderMappingEntry> entryByOriginal)
    {
        if (protectedColumnNames.Contains(original))
        {
            return new ExternalHeaderDisplayItem(original, null, original, ExternalHeaderPreviewStatus.Unmapped);
        }

        if (!entryByOriginal.TryGetValue(original, out var entry))
        {
            return new ExternalHeaderDisplayItem(original, null, original, ExternalHeaderPreviewStatus.Unmapped);
        }

        if (entry.NewHeader.Length == 0)
        {
            return new ExternalHeaderDisplayItem(original, entry.NewHeader, original, ExternalHeaderPreviewStatus.PreservedEmptyNewHeader);
        }

        if (string.Equals(original, entry.NewHeader, StringComparison.Ordinal))
        {
            return new ExternalHeaderDisplayItem(original, entry.NewHeader, original, ExternalHeaderPreviewStatus.PreservedIdentical);
        }

        var finalHeader = mode == ExternalHeaderMappingMode.Replace
            ? entry.NewHeader
            : $"{original}_{entry.NewHeader}";
        return new ExternalHeaderDisplayItem(original, entry.NewHeader, finalHeader, ExternalHeaderPreviewStatus.Mapped);
    }

    private static bool ContainsControlChars(string value)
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

    private static void AddSelectorIfNamed(ColumnSelector? selector, HashSet<string> set)
    {
        if (selector is { Kind: ColumnSelectorKind.HeaderName } && !string.IsNullOrWhiteSpace(selector.HeaderName))
        {
            set.Add(selector.HeaderName.Trim());
        }
    }
}
