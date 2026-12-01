using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport;

/// <summary>
/// Authoritative single-pass resolver and validator for External Header Mapping.
/// Shared by both plan preparation (actual import) and UI preview metadata.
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

                var entry = rawEntry with { NewHeader = normalizedNew };

                if (!entryByOriginal.TryAdd(entry.OriginalHeader, entry))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ExternalHeaderMappingInvalid,
                        $"Duplicate external header mapping for Original Header '{entry.OriginalHeader}'."));
                    continue;
                }

                if (protectedColumnNames.Contains(entry.OriginalHeader))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ReservedColumnNameConflict,
                        $"External header mapping cannot target protected system or structural column '{entry.OriginalHeader}'."));
                    continue;
                }

                if (normalizedNew.Length > 0 && protectedColumnNames.Contains(normalizedNew))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.ReservedColumnNameConflict,
                        $"External header '{normalizedNew}' for '{entry.OriginalHeader}' conflicts with a protected system or structural column name."));
                    continue;
                }

                // Distinguish extra mappings (absent from union schema) from valid mappings targeting unselected columns.
                if (!unionHeaderSet.Contains(entry.OriginalHeader))
                {
                    warnings.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Warning,
                        FtImportDiagnosticCode.ExternalHeaderUnused,
                        $"External header mapping for '{entry.OriginalHeader}' did not match any measurement column in the scanned datalog files and was ignored."));
                }
            }
        }

        var count = orderedSelectedHeaders.Count;
        var finalHeaders = new string[count];
        var statuses = new ExternalHeaderPreviewStatus[count];
        var externalHeaders = new string?[count];
        var rowMessages = new string?[count];

        // Track first-seen and all indices per FinalHeader (OrdinalIgnoreCase) so all colliding rows are flagged.
        var indicesByFinalName = new Dictionary<string, List<int>>(count, StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < count; i++)
        {
            var original = orderedSelectedHeaders[i];
            string? externalHeader = null;
            string finalHeader;
            ExternalHeaderPreviewStatus status;

            if (entryByOriginal.TryGetValue(original, out var entry))
            {
                externalHeader = entry.NewHeader;
                if (entry.NewHeader.Length == 0)
                {
                    finalHeader = original;
                    status = ExternalHeaderPreviewStatus.PreservedEmptyNewHeader;
                }
                else if (string.Equals(original, entry.NewHeader, StringComparison.Ordinal))
                {
                    finalHeader = original;
                    status = ExternalHeaderPreviewStatus.PreservedIdentical;
                }
                else
                {
                    finalHeader = mode == ExternalHeaderMappingMode.Replace
                        ? entry.NewHeader
                        : $"{original}_{entry.NewHeader}";
                    status = ExternalHeaderPreviewStatus.Mapped;
                }
            }
            else
            {
                finalHeader = original;
                status = ExternalHeaderPreviewStatus.Unmapped;
            }

            finalHeaders[i] = finalHeader;
            externalHeaders[i] = externalHeader;
            statuses[i] = status;

            if (protectedColumnNames.Contains(finalHeader))
            {
                var msg = $"Final column name '{finalHeader}' conflicts with a protected system or structural column name.";
                statuses[i] = ExternalHeaderPreviewStatus.Conflict;
                rowMessages[i] = msg;
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.ReservedColumnNameConflict,
                    msg));
            }

            if (!indicesByFinalName.TryGetValue(finalHeader, out var indexList))
            {
                indexList = new List<int>(1);
                indicesByFinalName[finalHeader] = indexList;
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
            Warnings: Array.AsReadOnly(warnings.ToArray()));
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
