using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport;

public sealed record ResolvedRowPositions(
    int HeaderRowNumber,
    int? UnitRowNumber,
    int? TargetRowNumber,
    int? LslRowNumber,
    int? UslRowNumber,
    int DataStartRowNumber);

public sealed record ResolvedHeaderColumn(
    int ColumnIndex,
    string Name);

public sealed record NormalizedHeaderColumn(
    int PhysicalColumnIndex,
    int ExpandedColumnIndex,
    string OriginalName,
    string NormalizedName);

public sealed record RenamedDuplicateHeaderColumn(
    int PhysicalColumnIndex,
    int ExpandedColumnIndex,
    string OriginalName,
    string NormalizedBaseName,
    int OccurrenceNumber,
    string UniqueIdentity);

public sealed record DatalogStructureScanResult(
    bool IsSuccess,
    ResolvedRowPositions? RowPositions,
    IReadOnlyList<string> RawHeaders,
    IReadOnlyList<string> AllHeaders,
    IReadOnlyList<ResolvedCompositePlan> CompositePlans,
    ResolvedHeaderColumn? BinColumn,
    ResolvedHeaderColumn? SiteColumn,
    bool HasConfiguredSiteColumn,
    IReadOnlyList<ResolvedHeaderColumn> IgnoredColumns,
    IReadOnlyList<ResolvedHeaderColumn> AvailableTestHeaders,
    long RowsScanned,
    IReadOnlyList<DatalogDiagnostic> Diagnostics,
    IReadOnlyList<ResolvedHeaderColumn>? ReservedIgnoredColumns = null,
    IReadOnlyList<NormalizedHeaderColumn>? NormalizedMeasurementHeaders = null,
    IReadOnlyList<RenamedDuplicateHeaderColumn>? RenamedDuplicateMeasurementHeaders = null)
{
    public IReadOnlyList<ResolvedHeaderColumn> ReservedIgnoredColumns { get; } = ReservedIgnoredColumns ?? [];

    public IReadOnlyList<NormalizedHeaderColumn> NormalizedMeasurementHeaders { get; } = NormalizedMeasurementHeaders ?? [];

    public IReadOnlyList<RenamedDuplicateHeaderColumn> RenamedDuplicateMeasurementHeaders { get; } = RenamedDuplicateMeasurementHeaders ?? [];

    public static DatalogStructureScanResult Failure(long rowsScanned, params DatalogDiagnostic[] diagnostics) =>
        new(false, null, [], [], [], null, null, false, [], [], rowsScanned, diagnostics, [], [], []);
}

// Streaming datalog structure scanner (FT-01B).
// Row numbering convention: 1-based source line numbers (matching RowIdentifier.RowNumber >= 1).
// Stops immediately once all structural roles up to DataStartRow are resolved; never reads the entire datalog.
public sealed class DatalogStructureScanner
{
    public const int DefaultMaxKeywordScanRows = 50_000;

    private readonly ImportProfileValidator _validator = new();
    private readonly DatalogRecordTokenizer _tokenizer;
    private readonly int _maxKeywordScanRows;

    public DatalogStructureScanner(
        DatalogRecordTokenizer? tokenizer = null,
        int maxKeywordScanRows = DefaultMaxKeywordScanRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxKeywordScanRows, 1);
        _tokenizer = tokenizer ?? new DatalogRecordTokenizer();
        _maxKeywordScanRows = maxKeywordScanRows;
    }

    public DatalogStructureScanResult Scan(
        ImportProfile profile,
        TextReader reader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(reader);

        var validation = _validator.Validate(profile);
        if (!validation.IsValid)
        {
            return DatalogStructureScanResult.Failure(
                0,
                new DatalogDiagnostic(DatalogScanErrorCode.InvalidProfile, null, validation.Errors[0].Message));
        }

        var rules = profile.StructureRules;
        var roles = new (string Name, RowIdentifier? Identifier, bool Required)[]
        {
            (nameof(DatalogStructureRuleSet.HeaderRow), rules.HeaderRow, true),
            (nameof(DatalogStructureRuleSet.UnitRow), rules.UnitRow, false),
            (nameof(DatalogStructureRuleSet.TargetRow), rules.TargetRow, false),
            (nameof(DatalogStructureRuleSet.LslRow), rules.LslRow, false),
            (nameof(DatalogStructureRuleSet.UslRow), rules.UslRow, false),
            (nameof(DatalogStructureRuleSet.DataStartRow), rules.DataStartRow, true)
        };

        var matchedRows = new Dictionary<string, int>(StringComparer.Ordinal);
        string[]? rawHeaderFields = null;
        var rowNumber = 0;

        // If all roles are FixedRowIndex, we never need to read past DataStartRow.
        int? maxFixedRow = roles.Where(r => r.Identifier is { Kind: RowMatchKind.FixedRowIndex })
            .Select(r => r.Identifier!.RowNumber!.Value)
            .DefaultIfEmpty(0)
            .Max();
        var hasKeywordRole = roles.Any(r => r.Identifier is { Kind: RowMatchKind.KeywordMatch });
        var scanCap = hasKeywordRole ? _maxKeywordScanRows : Math.Max(1, maxFixedRow.Value);

        try
        {
            while (rowNumber < scanCap)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = _tokenizer.ReadBoundedLine(reader, cancellationToken);
                if (line is null)
                {
                    break;
                }

                rowNumber++;
                if (!DatalogRecordTokenizer.TrySplitFields(line, rules.Delimiter, rowNumber, out var fields, out var splitError))
                {
                    return DatalogStructureScanResult.Failure(rowNumber, splitError!);
                }

                foreach (var (roleName, identifier, _) in roles)
                {
                    if (identifier is null || !MatchesRow(identifier, rowNumber, fields))
                    {
                        continue;
                    }

                    if (matchedRows.TryGetValue(roleName, out var firstMatch))
                    {
                        // Duplicate match for DataStartRow once already found isn't possible if we stop at DataStartRow,
                        // but for Header / metadata roles a second match before DataStartRow is ambiguous.
                        return DatalogStructureScanResult.Failure(
                            rowNumber,
                            new DatalogDiagnostic(
                                DatalogScanErrorCode.AmbiguousRowMatch,
                                rowNumber,
                                $"{roleName} matched multiple rows ({firstMatch} and {rowNumber})."));
                    }

                    matchedRows[roleName] = rowNumber;
                    if (roleName == nameof(DatalogStructureRuleSet.HeaderRow))
                    {
                        rawHeaderFields = fields;
                    }
                }

                // Stop as soon as DataStartRow is reached AND all configured roles have been resolved
                // (or DataStartRow has been reached so no further preamble roles can appear).
                if (matchedRows.ContainsKey(nameof(DatalogStructureRuleSet.DataStartRow)))
                {
                    break;
                }
            }
        }
        catch (DatalogOpenException ex)
        {
            return DatalogStructureScanResult.Failure(
                rowNumber,
                new DatalogDiagnostic(DatalogScanErrorCode.InvalidEncoding, rowNumber + 1, ex.Message));
        }
        catch (DatalogRecordLimitException ex)
        {
            return DatalogStructureScanResult.Failure(
                rowNumber,
                new DatalogDiagnostic(DatalogScanErrorCode.RecordTooLarge, rowNumber + 1, ex.Message));
        }

        // Check missing required rows.
        foreach (var (roleName, identifier, required) in roles)
        {
            if (required && identifier is not null && !matchedRows.ContainsKey(roleName))
            {
                var code = hasKeywordRole && rowNumber >= _maxKeywordScanRows
                    ? DatalogScanErrorCode.ScanLimitExceeded
                    : DatalogScanErrorCode.MissingRequiredRow;
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(code, null, $"Required structural role '{roleName}' was not found within {rowNumber} scanned rows."));
            }
        }

        var headerNum = matchedRows[nameof(DatalogStructureRuleSet.HeaderRow)];
        var dataStartNum = matchedRows[nameof(DatalogStructureRuleSet.DataStartRow)];
        if (dataStartNum <= headerNum)
        {
            return DatalogStructureScanResult.Failure(
                rowNumber,
                new DatalogDiagnostic(
                    DatalogScanErrorCode.InvalidRowOrdering,
                    dataStartNum,
                    $"DataStartRow ({dataStartNum}) must appear after HeaderRow ({headerNum})."));
        }

        int? GetOptionalRow(string name) => matchedRows.TryGetValue(name, out var n) ? n : null;
        var unitNum = GetOptionalRow(nameof(DatalogStructureRuleSet.UnitRow));
        var targetNum = GetOptionalRow(nameof(DatalogStructureRuleSet.TargetRow));
        var lslNum = GetOptionalRow(nameof(DatalogStructureRuleSet.LslRow));
        var uslNum = GetOptionalRow(nameof(DatalogStructureRuleSet.UslRow));

        var seenMetadataRows = new Dictionary<int, string>();
        foreach (var (name, optNum) in new[]
        {
            (nameof(DatalogStructureRuleSet.UnitRow), unitNum),
            (nameof(DatalogStructureRuleSet.TargetRow), targetNum),
            (nameof(DatalogStructureRuleSet.LslRow), lslNum),
            (nameof(DatalogStructureRuleSet.UslRow), uslNum)
        })
        {
            if (optNum is not { } n)
            {
                continue;
            }

            if (n == headerNum || n >= dataStartNum)
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.InvalidRowOrdering,
                        n,
                        $"Optional metadata row '{name}' ({n}) cannot be HeaderRow ({headerNum}) and must precede DataStartRow ({dataStartNum})."));
            }

            if (!seenMetadataRows.TryAdd(n, name))
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.InvalidRowOrdering,
                        n,
                        $"Optional metadata row '{name}' cannot share row {n} with '{seenMetadataRows[n]}'."));
            }
        }

        var positions = new ResolvedRowPositions(headerNum, unitNum, targetNum, lslNum, uslNum, dataStartNum);

        // Reject CompositeField rules that explicitly target a reserved ignored physical header (blank or '-1').
        for (var i = 0; i < rules.CompositeFields.Count; i++)
        {
            var cf = rules.CompositeFields[i];
            var targetName = cf.Column.Kind == ColumnSelectorKind.Index && cf.Column.ColumnIndex is { } colIdx && colIdx >= 0 && colIdx < rawHeaderFields!.Length
                ? rawHeaderFields[colIdx]
                : cf.Column.HeaderName;
            if (IsReservedIgnoredHeader(targetName))
            {
                var reason = IsBlankHeader(targetName) ? "blank header" : "reserved ignored header '-1'";
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.InvalidCompositeField,
                        headerNum,
                        $"CompositeFields[{i}] cannot use {reason}."));
            }
        }

        // Expand composite headers if configured.
        if (!DatalogRecordTokenizer.TryExpandCompositeHeaders(
            rawHeaderFields!,
            rules.CompositeFields,
            out var allHeaders,
            out var compositePlans,
            out var compositeError))
        {
            return DatalogStructureScanResult.Failure(rowNumber, compositeError!);
        }

        // Map expanded allHeaders indices back to physical source column indices and distinguish composite outputs.
        var isCompositeOutput = new bool[allHeaders.Length];
        var physicalIndexByExpandedIndex = new int[allHeaders.Length];
        if (compositePlans.Count == 0)
        {
            for (var i = 0; i < allHeaders.Length; i++)
            {
                physicalIndexByExpandedIndex[i] = i;
            }
        }
        else
        {
            var plansByRawIdx = compositePlans.ToDictionary(p => p.RawColumnIndex);
            var outCursor = 0;
            for (var rawIdx = 0; rawIdx < rawHeaderFields!.Length; rawIdx++)
            {
                if (plansByRawIdx.TryGetValue(rawIdx, out var plan))
                {
                    for (var k = 0; k < plan.OutputNames.Count; k++)
                    {
                        isCompositeOutput[outCursor] = true;
                        physicalIndexByExpandedIndex[outCursor] = rawIdx;
                        outCursor++;
                    }
                }
                else
                {
                    physicalIndexByExpandedIndex[outCursor] = rawIdx;
                    outCursor++;
                }
            }
        }

        // Validate duplicate Composite output names across rules (verbatim and trimmed); Composite outputs are never exempted.
        var seenCompositeOutputs = new HashSet<string>(StringComparer.Ordinal);
        var seenCompositeOutputsNormalized = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < allHeaders.Length; i++)
        {
            if (!isCompositeOutput[i])
            {
                continue;
            }

            if (!seenCompositeOutputs.Add(allHeaders[i]) || !seenCompositeOutputsNormalized.Add(allHeaders[i].Trim()))
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.DuplicateHeader,
                        headerNum,
                        $"Duplicate composite output header '{allHeaders[i]}' detected at column {i + 1}."));
            }
        }

        // Resolve Bin column (required).
        if (!TryResolveColumn(allHeaders, rules.BinColumn, "BinColumn", DatalogScanErrorCode.MissingBinColumn, headerNum, out var binColumn, out var binError))
        {
            return DatalogStructureScanResult.Failure(rowNumber, binError!);
        }

        if (!isCompositeOutput[binColumn!.ColumnIndex] && IsReservedIgnoredHeader(binColumn.Name))
        {
            var reason = IsBlankHeader(binColumn.Name) ? "blank header" : "reserved ignored header '-1'";
            return DatalogStructureScanResult.Failure(
                rowNumber,
                new DatalogDiagnostic(
                    DatalogScanErrorCode.MissingBinColumn,
                    headerNum,
                    $"BinColumn at 1-based column {physicalIndexByExpandedIndex[binColumn.ColumnIndex] + 1} cannot target {reason}."));
        }

        // Resolve optional Site column (explicitly distinguish configured-but-absent vs intentionally not configured).
        var hasConfiguredSite = rules.SiteColumn is not null;
        ResolvedHeaderColumn? siteColumn = null;
        if (rules.SiteColumn is not null)
        {
            if (!TryResolveColumn(allHeaders, rules.SiteColumn, "SiteColumn", DatalogScanErrorCode.MissingSiteColumn, headerNum, out siteColumn, out var siteError))
            {
                return DatalogStructureScanResult.Failure(rowNumber, siteError!);
            }

            if (!isCompositeOutput[siteColumn!.ColumnIndex] && IsReservedIgnoredHeader(siteColumn.Name))
            {
                var reason = IsBlankHeader(siteColumn.Name) ? "blank header" : "reserved ignored header '-1'";
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.MissingSiteColumn,
                        headerNum,
                        $"SiteColumn at 1-based column {physicalIndexByExpandedIndex[siteColumn.ColumnIndex] + 1} cannot target {reason}."));
            }
        }

        // Resolve Ignored columns.
        var ignoredColumns = new List<ResolvedHeaderColumn>(rules.IgnoredColumns.Count);
        var excludedIndices = new HashSet<int> { binColumn!.ColumnIndex };
        if (siteColumn is not null)
        {
            excludedIndices.Add(siteColumn.ColumnIndex);
        }

        for (var i = 0; i < rules.IgnoredColumns.Count; i++)
        {
            var selector = rules.IgnoredColumns[i];
            if (selector.Kind == ColumnSelectorKind.HeaderName && IsReservedIgnoredHeader(selector.HeaderName))
            {
                var matchedAny = false;
                for (var colIdx = 0; colIdx < allHeaders.Length; colIdx++)
                {
                    if (!isCompositeOutput[colIdx] && IsReservedIgnoredHeader(allHeaders[colIdx]))
                    {
                        ignoredColumns.Add(new ResolvedHeaderColumn(colIdx, allHeaders[colIdx]));
                        excludedIndices.Add(colIdx);
                        matchedAny = true;
                    }
                }

                if (matchedAny)
                {
                    continue;
                }
            }

            if (!TryResolveColumn(allHeaders, selector, $"IgnoredColumns[{i}]", DatalogScanErrorCode.MissingIgnoredColumn, headerNum, out var ignoredCol, out var ignoredError))
            {
                return DatalogStructureScanResult.Failure(rowNumber, ignoredError!);
            }

            ignoredColumns.Add(ignoredCol!);
            excludedIndices.Add(ignoredCol!.ColumnIndex);
        }

        // Record all reserved physical source columns (blank and '-1') without duplicate counting,
        // ensure they are excluded, and collect eligible measurement columns.
        var reservedIgnoredColumns = new List<ResolvedHeaderColumn>();
        var eligibleIndices = new List<int>(allHeaders.Length);
        var actualNormalizedMeasurementNames = new HashSet<string>(StringComparer.Ordinal);
        var actualNormalizedMeasurementNamesIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < allHeaders.Length; i++)
        {
            if (!isCompositeOutput[i] && IsReservedIgnoredHeader(allHeaders[i]))
            {
                reservedIgnoredColumns.Add(new ResolvedHeaderColumn(physicalIndexByExpandedIndex[i], allHeaders[i]));
                excludedIndices.Add(i);
                continue;
            }

            if (excludedIndices.Contains(i))
            {
                continue;
            }

            eligibleIndices.Add(i);
            var trimmed = allHeaders[i].Trim();
            actualNormalizedMeasurementNames.Add(trimmed);
            actualNormalizedMeasurementNamesIgnoreCase.Add(trimmed);
        }

        // Reject structural/Composite-vs-measurement collisions and assign deterministic unique identities
        // for duplicate eligible measurement headers (first: <name>, subsequent: <name>__2, <name>__3, ...).
        var binTrimmed = binColumn!.Name.Trim();
        var siteTrimmed = siteColumn?.Name.Trim();
        var availableTests = new List<ResolvedHeaderColumn>(eligibleIndices.Count);
        var normalizedMeasurementHeaders = new List<NormalizedHeaderColumn>();
        var renamedDuplicateMeasurementHeaders = new List<RenamedDuplicateHeaderColumn>();
        var occurrenceCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var assignedUniqueNames = new HashSet<string>(StringComparer.Ordinal);
        var assignedGeneratedNamesIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCompositeNormalizedNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var i in eligibleIndices)
        {
            var rawName = allHeaders[i];
            var normalizedBase = rawName.Trim();
            var physicalIndex = physicalIndexByExpandedIndex[i];

            if (string.Equals(normalizedBase, binTrimmed, StringComparison.Ordinal)
                || (siteTrimmed is not null && string.Equals(normalizedBase, siteTrimmed, StringComparison.Ordinal)))
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.DuplicateHeader,
                        headerNum,
                        $"Measurement header '{normalizedBase}' at 1-based column {physicalIndex + 1} collides with required Bin or Site column."));
            }

            if (isCompositeOutput[i])
            {
                seenCompositeNormalizedNames.Add(normalizedBase);
            }
            else if (seenCompositeNormalizedNames.Contains(normalizedBase))
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.DuplicateHeader,
                        headerNum,
                        $"Physical measurement header '{normalizedBase}' at 1-based column {physicalIndex + 1} collides with a Composite Field output column."));
            }

            var occurrence = occurrenceCounts.TryGetValue(normalizedBase, out var prevCount) ? prevCount + 1 : 1;
            occurrenceCounts[normalizedBase] = occurrence;

            if (occurrence > 1 && isCompositeOutput[i])
            {
                return DatalogStructureScanResult.Failure(
                    rowNumber,
                    new DatalogDiagnostic(
                        DatalogScanErrorCode.DuplicateHeader,
                        headerNum,
                        $"Composite Field output header '{normalizedBase}' at expanded column {i + 1} collides with an earlier measurement column."));
            }

            var uniqueIdentity = occurrence == 1 ? normalizedBase : $"{normalizedBase}__{occurrence}";
            if (occurrence > 1)
            {
                if (actualNormalizedMeasurementNames.Contains(uniqueIdentity)
                    || actualNormalizedMeasurementNamesIgnoreCase.Contains(uniqueIdentity))
                {
                    return DatalogStructureScanResult.Failure(
                        rowNumber,
                        new DatalogDiagnostic(
                            DatalogScanErrorCode.DuplicateHeader,
                            headerNum,
                            $"Generated duplicate measurement header '{uniqueIdentity}' for 1-based column {physicalIndex + 1} collides with an existing measurement header."));
                }

                if (!assignedUniqueNames.Add(uniqueIdentity) || !assignedGeneratedNamesIgnoreCase.Add(uniqueIdentity))
                {
                    return DatalogStructureScanResult.Failure(
                        rowNumber,
                        new DatalogDiagnostic(
                            DatalogScanErrorCode.DuplicateHeader,
                            headerNum,
                            $"Generated duplicate measurement header '{uniqueIdentity}' for 1-based column {physicalIndex + 1} collides with another generated header."));
                }

                if (FtOutputSchemaColumns.IsReservedColumnName(uniqueIdentity))
                {
                    return DatalogStructureScanResult.Failure(
                        rowNumber,
                        new DatalogDiagnostic(
                            DatalogScanErrorCode.DuplicateHeader,
                            headerNum,
                            $"Generated duplicate measurement header '{uniqueIdentity}' for 1-based column {physicalIndex + 1} conflicts with a reserved output metadata column name."));
                }

                renamedDuplicateMeasurementHeaders.Add(new RenamedDuplicateHeaderColumn(
                    physicalIndex,
                    i,
                    rawName,
                    normalizedBase,
                    occurrence,
                    uniqueIdentity));
            }
            else
            {
                assignedUniqueNames.Add(uniqueIdentity);
            }

            availableTests.Add(new ResolvedHeaderColumn(i, uniqueIdentity));
            if (!string.Equals(rawName, normalizedBase, StringComparison.Ordinal))
            {
                normalizedMeasurementHeaders.Add(new NormalizedHeaderColumn(physicalIndex, i, rawName, normalizedBase));
            }
        }

        return new DatalogStructureScanResult(
            IsSuccess: true,
            RowPositions: positions,
            RawHeaders: rawHeaderFields!,
            AllHeaders: allHeaders,
            CompositePlans: compositePlans,
            BinColumn: binColumn,
            SiteColumn: siteColumn,
            HasConfiguredSiteColumn: hasConfiguredSite,
            IgnoredColumns: ignoredColumns,
            AvailableTestHeaders: availableTests,
            RowsScanned: rowNumber,
            Diagnostics: [],
            ReservedIgnoredColumns: reservedIgnoredColumns,
            NormalizedMeasurementHeaders: normalizedMeasurementHeaders,
            RenamedDuplicateMeasurementHeaders: renamedDuplicateMeasurementHeaders);
    }

    private static bool MatchesRow(RowIdentifier identifier, int rowNumber, string[] fields)
    {
        if (identifier.Kind == RowMatchKind.FixedRowIndex)
        {
            return rowNumber == identifier.RowNumber;
        }

        var keyword = identifier.Keyword!;
        if (identifier.ColumnIndex == -1)
        {
            foreach (var cell in fields)
            {
                if (MatchesKeyword(cell, keyword, identifier.MatchMode))
                {
                    return true;
                }
            }

            return false;
        }

        return identifier.ColumnIndex < fields.Length
            && MatchesKeyword(fields[identifier.ColumnIndex], keyword, identifier.MatchMode);
    }

    private static bool MatchesKeyword(string cell, string keyword, KeywordMatchMode mode) => mode switch
    {
        KeywordMatchMode.Exact => string.Equals(cell, keyword, StringComparison.Ordinal),
        KeywordMatchMode.StartsWith => cell.StartsWith(keyword, StringComparison.Ordinal),
        KeywordMatchMode.Contains => cell.Contains(keyword, StringComparison.Ordinal),
        _ => false
    };

    private static bool TryResolveColumn(
        string[] headers,
        ColumnSelector selector,
        string roleName,
        DatalogScanErrorCode missingCode,
        int headerRowNumber,
        out ResolvedHeaderColumn? resolved,
        out DatalogDiagnostic? error)
    {
        resolved = null;
        error = null;

        if (selector.Kind == ColumnSelectorKind.Index)
        {
            var idx = selector.ColumnIndex!.Value;
            if (idx < 0 || idx >= headers.Length)
            {
                error = new DatalogDiagnostic(
                    missingCode,
                    headerRowNumber,
                    $"{roleName} index {idx} is out of range (header count: {headers.Length}).");
                return false;
            }

            resolved = new ResolvedHeaderColumn(idx, headers[idx]);
            return true;
        }

        var matches = new List<int>();
        for (var i = 0; i < headers.Length; i++)
        {
            if (string.Equals(headers[i], selector.HeaderName, StringComparison.Ordinal))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 0 && !string.IsNullOrWhiteSpace(selector.HeaderName))
        {
            var trimmedTarget = selector.HeaderName.Trim();
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i].Trim(), trimmedTarget, StringComparison.Ordinal))
                {
                    matches.Add(i);
                }
            }
        }

        if (matches.Count == 0)
        {
            error = new DatalogDiagnostic(
                missingCode,
                headerRowNumber,
                $"{roleName} header '{selector.HeaderName}' was not found in the datalog header row.");
            return false;
        }

        if (matches.Count > 1)
        {
            error = new DatalogDiagnostic(
                DatalogScanErrorCode.AmbiguousColumnReference,
                headerRowNumber,
                $"{roleName} header '{selector.HeaderName}' matched multiple columns.");
            return false;
        }

        resolved = new ResolvedHeaderColumn(matches[0], headers[matches[0]]);
        return true;
    }

    internal static bool IsBlankHeader(string? header) =>
        header is not null && string.IsNullOrWhiteSpace(header);

    internal static bool IsMinusOneReservedHeader(string? header) =>
        header is not null && string.Equals(header.Trim(), "-1", StringComparison.Ordinal);

    internal static bool IsReservedIgnoredHeader(string? header) =>
        IsBlankHeader(header) || IsMinusOneReservedHeader(header);
}
