using System.Globalization;
using System.IO.Compression;
using System.Text;
using YAT.Application.ImportProfiles;

namespace YAT.Application.FtImport.Verification;

internal sealed record IndependentHeaderSummary(
    int HeaderRowNumber,
    int DataStartRowNumber,
    int ExpandedColumnCount,
    int BinColumnIndex,
    string BinColumnName,
    int SiteColumnIndex,
    string? SiteColumnName,
    IReadOnlyList<string> IgnoredColumnNames,
    IReadOnlyList<string> AvailableMeasurementIdentities);

internal readonly ref struct IndependentExpectedRow
{
    public IndependentExpectedRow(
        int sourceRowNumber,
        string bin,
        string? site,
        ReadOnlySpan<double?> measurements,
        ReadOnlySpan<bool> isColumnPresentInSource)
    {
        SourceRowNumber = sourceRowNumber;
        Bin = bin;
        Site = site;
        Measurements = measurements;
        IsColumnPresentInSource = isColumnPresentInSource;
    }

    public int SourceRowNumber { get; }
    public string Bin { get; }
    public string? Site { get; }
    public ReadOnlySpan<double?> Measurements { get; }
    public ReadOnlySpan<bool> IsColumnPresentInSource { get; }
}

internal delegate void IndependentExpectedRowCallback(IndependentExpectedRow row);

internal sealed record IndependentSourceStreamOutcome(
    bool IsSuccess,
    long ProcessedRowCount,
    long RetainedRowCount,
    FtSourceDigest? Digest,
    string? ErrorMessage,
    bool IsHeaderConsistencyFailure = false);

/// <summary>
/// Completely independent forward-only FT datalog reader for verification.
/// Uses only BCL file/ZIP/encoding/double.TryParse primitives and raw ImportProfile rules.
/// Never calls DatalogStreamOpener, DatalogRecordTokenizer, DatalogStructureScanner,
/// DatalogRowParser, or NumericCellParser.
/// </summary>
internal sealed class IndependentFtDatalogReader
{
    private const int StreamBufferSize = 65_536;
    private const int MaxRecordChars = 4 * 1024 * 1024;
    private const int DefaultMaxKeywordScanRows = 50_000;
    private const int ColumnCancellationStride = 1_024;

    private readonly int _maxKeywordScanRows;

    public IndependentFtDatalogReader(int maxKeywordScanRows = DefaultMaxKeywordScanRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxKeywordScanRows, 1);
        _maxKeywordScanRows = maxKeywordScanRows;
    }

    /// <summary>
    /// Scans only preamble/header rows up to DataStartRow to independently discover structural column
    /// names and available measurement identities before row-level verification begins.
    /// </summary>
    public bool TryScanHeaderSummary(
        string sourcePath,
        ImportProfile profile,
        CancellationToken cancellationToken,
        out IndependentHeaderSummary? summary,
        out string? error)
    {
        summary = null;
        error = null;

        try
        {
            using var handle = OpenSourceStream(sourcePath, computeDigest: false, cancellationToken);
            if (!TryLocateStructureAndHeaders(
                handle.Reader,
                profile.StructureRules,
                cancellationToken,
                out var resolved,
                out _,
                out error))
            {
                return false;
            }

            summary = new IndependentHeaderSummary(
                resolved!.HeaderRowNumber,
                resolved.DataStartRowNumber,
                resolved.ExpandedColumnCount,
                resolved.BinColumnIndex,
                resolved.BinColumnName,
                resolved.SiteColumnIndex,
                resolved.SiteColumnName,
                resolved.IgnoredColumnNames,
                resolved.MeasurementIndexByIdentity.Keys.ToArray());
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException or NotSupportedException)
        {
            error = $"Failed to read source header for '{Path.GetFileName(sourcePath)}': {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Streams a single source file from byte 0 through EOF in one pass, capturing a complete SHA-256
    /// digest of raw/decompressed bytes while independently parsing and emitting each retained row
    /// into a caller-owned reusable measurement buffer.
    /// </summary>
    public IndependentSourceStreamOutcome StreamExpectedRows(
        string sourcePath,
        ImportProfile profile,
        IndependentHeaderSummary expectedHeaderSummary,
        IReadOnlyList<string> selectedMeasurementIdentities,
        IndependentSourceRetentionDecision retentionDecision,
        double?[] reusableMeasurementBuffer,
        bool[] reusablePresenceBuffer,
        IndependentExpectedRowCallback onRetainedRow,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(expectedHeaderSummary);
        ArgumentNullException.ThrowIfNull(selectedMeasurementIdentities);
        ArgumentNullException.ThrowIfNull(retentionDecision);
        ArgumentNullException.ThrowIfNull(reusableMeasurementBuffer);
        ArgumentNullException.ThrowIfNull(reusablePresenceBuffer);
        ArgumentNullException.ThrowIfNull(onRetainedRow);

        long processedRows = 0;
        long retainedRows = 0;
        var inCallback = false;
        OpenedVerificationStream? handle = null;

        try
        {
            handle = OpenSourceStream(sourcePath, computeDigest: true, cancellationToken);
            var rules = profile.StructureRules;

            if (!TryLocateStructureAndHeaders(
                handle.Reader,
                rules,
                cancellationToken,
                out var resolved,
                out var firstDataRowFields,
                out var structureError))
            {
                return new IndependentSourceStreamOutcome(false, 0, 0, handle.TryCompleteDigest(), structureError);
            }

            if (!MatchesHeaderSummary(expectedHeaderSummary, resolved!))
            {
                return new IndependentSourceStreamOutcome(
                    false,
                    0,
                    0,
                    handle.TryCompleteDigest(),
                    $"Source '{Path.GetFileName(sourcePath)}' header or structure changed between header scan and full verification read.",
                    IsHeaderConsistencyFailure: true);
            }

            // Build per-selected-column source index array independently from the scanned header.
            var selectedCount = selectedMeasurementIdentities.Count;
            var sourceColIndices = new int[selectedCount];
            for (var i = 0; i < selectedCount; i++)
            {
                var identity = selectedMeasurementIdentities[i];
                if (resolved!.MeasurementIndexByIdentity.TryGetValue(identity, out var expandedIdx))
                {
                    sourceColIndices[i] = expandedIdx;
                    reusablePresenceBuffer[i] = true;
                }
                else
                {
                    // Guard: if the identity exists as a non-measurement structural column, reject.
                    if (resolved.ExcludedExpandedHeaderNames.Contains(identity))
                    {
                        return new IndependentSourceStreamOutcome(
                            false,
                            0,
                            0,
                            handle.TryCompleteDigest(),
                            $"Selected measurement '{identity}' in '{Path.GetFileName(sourcePath)}' targets a structural or ignored column.");
                    }

                    sourceColIndices[i] = -1;
                    reusablePresenceBuffer[i] = false;
                }
            }

            var missingMarkers = new HashSet<string>(profile.MissingValueRules.Markers, StringComparer.Ordinal);
            var missingPolicy = profile.MissingValueRules.Policy;
            var fileName = Path.GetFileName(sourcePath);

            // Process the DataStartRow itself (already read during structure scan) and then all subsequent lines.
            var currentRowNumber = resolved!.DataStartRowNumber;
            var pendingRawFields = firstDataRowFields;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string[] rawFields;
                if (pendingRawFields is not null)
                {
                    rawFields = pendingRawFields;
                    pendingRawFields = null;
                }
                else
                {
                    var line = ReadBoundedLine(handle.Reader, cancellationToken);
                    if (line is null)
                    {
                        break;
                    }

                    currentRowNumber++;
                    if (!TrySplitRow(line, rules.Delimiter, currentRowNumber, out rawFields, out var splitError))
                    {
                        return new IndependentSourceStreamOutcome(false, processedRows, retainedRows, handle.TryCompleteDigest(), splitError);
                    }
                }

                if (!TryExpandRow(rawFields, resolved.CompositeSteps, currentRowNumber, out var expandedFields, out var compError))
                {
                    return new IndependentSourceStreamOutcome(false, processedRows, retainedRows, handle.TryCompleteDigest(), compError);
                }

                if (expandedFields.Length != resolved.ExpandedColumnCount)
                {
                    return new IndependentSourceStreamOutcome(
                        false,
                        processedRows,
                        retainedRows,
                        handle.TryCompleteDigest(),
                        $"Source '{fileName}' row {currentRowNumber} has {expandedFields.Length} fields; expected {resolved.ExpandedColumnCount}.");
                }

                var binValue = expandedFields[resolved.BinColumnIndex];
                if (string.IsNullOrWhiteSpace(binValue))
                {
                    return new IndependentSourceStreamOutcome(
                        false,
                        processedRows,
                        retainedRows,
                        handle.TryCompleteDigest(),
                        $"Source '{fileName}' row {currentRowNumber} is missing a required Bin value in column '{resolved.BinColumnName}'.");
                }

                processedRows++;

                if (!retentionDecision.ShouldRetain(binValue))
                {
                    continue;
                }

                string? siteValue = null;
                if (resolved.SiteColumnIndex >= 0)
                {
                    var rawSite = expandedFields[resolved.SiteColumnIndex];
                    siteValue = rawSite.Length == 0 ? null : rawSite;
                }

                for (var c = 0; c < selectedCount; c++)
                {
                    if (c > 0 && c % ColumnCancellationStride == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    var srcIdx = sourceColIndices[c];
                    if (srcIdx < 0)
                    {
                        // Absent measurement column in this source file -> numeric 0.0 (frozen union semantics).
                        reusableMeasurementBuffer[c] = 0.0;
                        continue;
                    }

                    var rawCell = expandedFields[srcIdx];
                    if (!TryInterpretNumericCell(
                        rawCell,
                        missingMarkers,
                        missingPolicy,
                        fileName,
                        currentRowNumber,
                        selectedMeasurementIdentities[c],
                        out var parsedVal,
                        out var cellError))
                    {
                        return new IndependentSourceStreamOutcome(false, processedRows, retainedRows, handle.TryCompleteDigest(), cellError);
                    }

                    reusableMeasurementBuffer[c] = parsedVal;
                }

                retainedRows++;
                inCallback = true;
                try
                {
                    onRetainedRow(new IndependentExpectedRow(
                        currentRowNumber,
                        binValue,
                        siteValue,
                        reusableMeasurementBuffer.AsSpan(0, selectedCount),
                        reusablePresenceBuffer.AsSpan(0, selectedCount)));
                }
                finally
                {
                    inCallback = false;
                }
            }

            // Ensure the underlying digest stream has observed EOF completely.
            handle.DrainAndComplete(cancellationToken);
            var digest = handle.TryCompleteDigest();
            return new IndependentSourceStreamOutcome(true, processedRows, retainedRows, digest, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!inCallback && ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException or NotSupportedException or InvalidOperationException)
        {
            return new IndependentSourceStreamOutcome(
                false,
                processedRows,
                retainedRows,
                handle?.TryCompleteDigest(),
                $"Source '{Path.GetFileName(sourcePath)}' failed during independent reading: {ex.Message}");
        }
        finally
        {
            handle?.Dispose();
        }
    }

    private bool TryLocateStructureAndHeaders(
        TextReader reader,
        DatalogStructureRuleSet rules,
        CancellationToken cancellationToken,
        out IndependentResolvedStructure? resolved,
        out string[]? dataStartRawFields,
        out string? error)
    {
        resolved = null;
        dataStartRawFields = null;
        error = null;

        if (string.IsNullOrEmpty(rules.Delimiter))
        {
            error = "Profile delimiter must not be empty.";
            return false;
        }

        var roles = new (string Name, RowIdentifier? Id, bool Required)[]
        {
            ("HeaderRow", rules.HeaderRow, true),
            ("UnitRow", rules.UnitRow, false),
            ("TargetRow", rules.TargetRow, false),
            ("LslRow", rules.LslRow, false),
            ("UslRow", rules.UslRow, false),
            ("DataStartRow", rules.DataStartRow, true)
        };

        var hasKeyword = false;
        var maxFixed = 1;
        foreach (var (_, id, _) in roles)
        {
            if (id is null)
            {
                continue;
            }

            if (id.Kind == RowMatchKind.KeywordMatch)
            {
                hasKeyword = true;
            }
            else if (id.RowNumber is { } rn && rn > maxFixed)
            {
                maxFixed = rn;
            }
        }

        var scanCap = hasKeyword ? _maxKeywordScanRows : maxFixed;
        var matchedRowByRole = new Dictionary<string, int>(StringComparer.Ordinal);
        string[]? rawHeaderFields = null;
        var currentRow = 0;

        while (currentRow < scanCap)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = ReadBoundedLine(reader, cancellationToken);
            if (line is null)
            {
                break;
            }

            currentRow++;
            if (!TrySplitRow(line, rules.Delimiter, currentRow, out var fields, out error))
            {
                return false;
            }

            foreach (var (roleName, id, _) in roles)
            {
                if (id is null || !MatchesRowIdentifier(id, currentRow, fields))
                {
                    continue;
                }

                if (matchedRowByRole.TryGetValue(roleName, out var priorRow))
                {
                    error = $"Structural role '{roleName}' matched multiple rows ({priorRow} and {currentRow}).";
                    return false;
                }

                matchedRowByRole[roleName] = currentRow;
                if (roleName == "HeaderRow")
                {
                    rawHeaderFields = fields;
                }
                else if (roleName == "DataStartRow")
                {
                    dataStartRawFields = fields;
                }
            }

            if (matchedRowByRole.ContainsKey("DataStartRow"))
            {
                break;
            }
        }

        if (!matchedRowByRole.TryGetValue("HeaderRow", out var headerRowNum) || rawHeaderFields is null)
        {
            error = $"Required HeaderRow was not found within {currentRow} scanned rows.";
            return false;
        }

        if (!matchedRowByRole.TryGetValue("DataStartRow", out var dataStartRowNum) || dataStartRawFields is null)
        {
            error = $"Required DataStartRow was not found within {currentRow} scanned rows.";
            return false;
        }

        if (dataStartRowNum <= headerRowNum)
        {
            error = $"DataStartRow ({dataStartRowNum}) must appear after HeaderRow ({headerRowNum}).";
            return false;
        }

        // Validate optional metadata rows do not equal HeaderRow, precede DataStartRow, and do not collide.
        var seenOptionalRows = new Dictionary<int, string>();
        foreach (var optName in new[] { "UnitRow", "TargetRow", "LslRow", "UslRow" })
        {
            if (!matchedRowByRole.TryGetValue(optName, out var optRowNum))
            {
                continue;
            }

            if (optRowNum == headerRowNum || optRowNum >= dataStartRowNum)
            {
                error = $"Optional metadata row '{optName}' ({optRowNum}) cannot equal HeaderRow ({headerRowNum}) and must precede DataStartRow ({dataStartRowNum}).";
                return false;
            }

            if (!seenOptionalRows.TryAdd(optRowNum, optName))
            {
                error = $"Optional metadata row '{optName}' cannot share row {optRowNum} with '{seenOptionalRows[optRowNum]}'.";
                return false;
            }
        }

        if (!TryExpandHeaderRow(
            rawHeaderFields,
            rules.CompositeFields,
            out var expandedHeaders,
            out var physicalIndexByExpanded,
            out var isCompositeOutput,
            out var compositeSteps,
            out error))
        {
            return false;
        }

        if (!TrySelectColumn(expandedHeaders, rules.BinColumn, "BinColumn", headerRowNum, out var binIdx, out error))
        {
            return false;
        }

        if (!isCompositeOutput[binIdx] && IsReservedIgnored(expandedHeaders[binIdx]))
        {
            error = $"BinColumn at column {physicalIndexByExpanded[binIdx] + 1} targets a blank or reserved '-1' header.";
            return false;
        }

        var siteIdx = -1;
        string? siteName = null;
        if (rules.SiteColumn is not null)
        {
            if (!TrySelectColumn(expandedHeaders, rules.SiteColumn, "SiteColumn", headerRowNum, out siteIdx, out error))
            {
                return false;
            }

            if (!isCompositeOutput[siteIdx] && IsReservedIgnored(expandedHeaders[siteIdx]))
            {
                error = $"SiteColumn at column {physicalIndexByExpanded[siteIdx] + 1} targets a blank or reserved '-1' header.";
                return false;
            }

            siteName = expandedHeaders[siteIdx];
        }

        var excludedIndices = new HashSet<int> { binIdx };
        if (siteIdx >= 0)
        {
            excludedIndices.Add(siteIdx);
        }

        var ignoredNames = new List<string>();
        for (var i = 0; i < rules.IgnoredColumns.Count; i++)
        {
            var sel = rules.IgnoredColumns[i];
            if (sel.Kind == ColumnSelectorKind.HeaderName && IsReservedIgnored(sel.HeaderName))
            {
                var anyReserved = false;
                for (var col = 0; col < expandedHeaders.Length; col++)
                {
                    if (!isCompositeOutput[col] && IsReservedIgnored(expandedHeaders[col]))
                    {
                        excludedIndices.Add(col);
                        ignoredNames.Add(expandedHeaders[col]);
                        anyReserved = true;
                    }
                }

                if (anyReserved)
                {
                    continue;
                }
            }

            if (!TrySelectColumn(expandedHeaders, sel, $"IgnoredColumns[{i}]", headerRowNum, out var igIdx, out error))
            {
                return false;
            }

            excludedIndices.Add(igIdx);
            ignoredNames.Add(expandedHeaders[igIdx]);
        }

        var eligible = new List<int>(expandedHeaders.Length);
        var normalizedAllSet = new HashSet<string>(StringComparer.Ordinal);
        var normalizedAllIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < expandedHeaders.Length; i++)
        {
            if (!isCompositeOutput[i] && IsReservedIgnored(expandedHeaders[i]))
            {
                excludedIndices.Add(i);
                continue;
            }

            if (excludedIndices.Contains(i))
            {
                continue;
            }

            eligible.Add(i);
            var trimmed = expandedHeaders[i].Trim();
            normalizedAllSet.Add(trimmed);
            normalizedAllIgnoreCase.Add(trimmed);
        }

        var binTrimmed = expandedHeaders[binIdx].Trim();
        var siteTrimmed = siteName?.Trim();
        var occurrenceCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var assignedUnique = new HashSet<string>(StringComparer.Ordinal);
        var assignedGeneratedIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCompositeNames = new HashSet<string>(StringComparer.Ordinal);
        var measurementIndexByIdentity = new Dictionary<string, int>(eligible.Count, StringComparer.Ordinal);

        foreach (var i in eligible)
        {
            var normalizedBase = expandedHeaders[i].Trim();
            var physicalCol = physicalIndexByExpanded[i] + 1;

            if (string.Equals(normalizedBase, binTrimmed, StringComparison.Ordinal)
                || (siteTrimmed is not null && string.Equals(normalizedBase, siteTrimmed, StringComparison.Ordinal)))
            {
                error = $"Measurement header '{normalizedBase}' at column {physicalCol} collides with Bin or Site column.";
                return false;
            }

            if (isCompositeOutput[i])
            {
                seenCompositeNames.Add(normalizedBase);
            }
            else if (seenCompositeNames.Contains(normalizedBase))
            {
                error = $"Physical measurement header '{normalizedBase}' at column {physicalCol} collides with a composite output column.";
                return false;
            }

            var occurrence = occurrenceCounts.TryGetValue(normalizedBase, out var prev) ? prev + 1 : 1;
            occurrenceCounts[normalizedBase] = occurrence;

            if (occurrence > 1 && isCompositeOutput[i])
            {
                error = $"Composite output header '{normalizedBase}' at expanded column {i + 1} collides with an earlier measurement column.";
                return false;
            }

            var uniqueIdentity = occurrence == 1 ? normalizedBase : $"{normalizedBase}__{occurrence}";
            if (occurrence > 1)
            {
                if (normalizedAllSet.Contains(uniqueIdentity)
                    || normalizedAllIgnoreCase.Contains(uniqueIdentity)
                    || !assignedUnique.Add(uniqueIdentity)
                    || !assignedGeneratedIgnoreCase.Add(uniqueIdentity)
                    || FtOutputSchemaColumns.IsReservedColumnName(uniqueIdentity))
                {
                    error = $"Generated duplicate measurement identity '{uniqueIdentity}' at column {physicalCol} has a naming conflict.";
                    return false;
                }
            }
            else
            {
                assignedUnique.Add(uniqueIdentity);
            }

            measurementIndexByIdentity[uniqueIdentity] = i;
        }

        var excludedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exIdx in excludedIndices)
        {
            excludedNames.Add(expandedHeaders[exIdx]);
            excludedNames.Add(expandedHeaders[exIdx].Trim());
        }

        resolved = new IndependentResolvedStructure(
            HeaderRowNumber: headerRowNum,
            DataStartRowNumber: dataStartRowNum,
            ExpandedColumnCount: expandedHeaders.Length,
            BinColumnIndex: binIdx,
            BinColumnName: expandedHeaders[binIdx],
            SiteColumnIndex: siteIdx,
            SiteColumnName: siteName,
            IgnoredColumnNames: ignoredNames,
            ExcludedExpandedHeaderNames: excludedNames,
            CompositeSteps: compositeSteps,
            MeasurementIndexByIdentity: measurementIndexByIdentity);

        return true;
    }

    private static bool TryExpandHeaderRow(
        string[] rawHeaders,
        IReadOnlyList<CompositeFieldRule> rules,
        out string[] expandedHeaders,
        out int[] physicalIndexByExpanded,
        out bool[] isCompositeOutput,
        out List<CompositeExpansionStep> steps,
        out string? error)
    {
        expandedHeaders = [];
        physicalIndexByExpanded = [];
        isCompositeOutput = [];
        steps = [];
        error = null;

        if (rules.Count == 0)
        {
            expandedHeaders = rawHeaders;
            physicalIndexByExpanded = new int[rawHeaders.Length];
            isCompositeOutput = new bool[rawHeaders.Length];
            for (var i = 0; i < rawHeaders.Length; i++)
            {
                physicalIndexByExpanded[i] = i;
            }

            return true;
        }

        var ruleByRawCol = new Dictionary<int, CompositeFieldRule>();
        foreach (var rule in rules)
        {
            if (rule.OutputNames.Count < 2 || rule.OutputNames.Any(string.IsNullOrWhiteSpace))
            {
                error = "Composite field rule must define at least 2 non-empty output names.";
                return false;
            }

            if (rule.OutputNames.Distinct(StringComparer.Ordinal).Count() != rule.OutputNames.Count)
            {
                error = "Composite field rule contains duplicate output names.";
                return false;
            }

            if (!TrySelectColumn(rawHeaders, rule.Column, "CompositeField", 0, out var rawIdx, out error))
            {
                return false;
            }

            if (IsReservedIgnored(rawHeaders[rawIdx]))
            {
                error = $"CompositeField cannot target blank or reserved '-1' header at column {rawIdx + 1}.";
                return false;
            }

            if (!ruleByRawCol.TryAdd(rawIdx, rule))
            {
                error = $"Column {rawIdx} is targeted by multiple composite field rules.";
                return false;
            }
        }

        var seenCompositeVerbatim = new HashSet<string>(StringComparer.Ordinal);
        var seenCompositeTrimmed = new HashSet<string>(StringComparer.Ordinal);
        var expList = new List<string>(rawHeaders.Length + rules.Count);
        var physList = new List<int>(rawHeaders.Length + rules.Count);
        var compFlags = new List<bool>(rawHeaders.Length + rules.Count);

        for (var i = 0; i < rawHeaders.Length; i++)
        {
            if (ruleByRawCol.TryGetValue(i, out var rule))
            {
                steps.Add(new CompositeExpansionStep(i, rule.Separator, rule.OutputNames.Count, rule.SplitMode));
                for (var k = 0; k < rule.OutputNames.Count; k++)
                {
                    var outName = rule.OutputNames[k];
                    if (!seenCompositeVerbatim.Add(outName) || !seenCompositeTrimmed.Add(outName.Trim()))
                    {
                        error = $"Duplicate composite output header '{outName}' across composite field rules.";
                        return false;
                    }

                    expList.Add(outName);
                    physList.Add(i);
                    compFlags.Add(true);
                }
            }
            else
            {
                expList.Add(rawHeaders[i]);
                physList.Add(i);
                compFlags.Add(false);
            }
        }

        expandedHeaders = expList.ToArray();
        physicalIndexByExpanded = physList.ToArray();
        isCompositeOutput = compFlags.ToArray();
        return true;
    }

    private static bool TryExpandRow(
        string[] rawFields,
        List<CompositeExpansionStep> steps,
        int rowNumber,
        out string[] expandedFields,
        out string? error)
    {
        error = null;
        if (steps.Count == 0)
        {
            expandedFields = rawFields;
            return true;
        }

        var extra = 0;
        for (var s = 0; s < steps.Count; s++)
        {
            extra += steps[s].ExpectedPartCount - 1;
        }

        var output = new List<string>(rawFields.Length + extra);
        var stepIdx = 0;

        for (var i = 0; i < rawFields.Length; i++)
        {
            if (stepIdx < steps.Count && steps[stepIdx].RawColumnIndex == i)
            {
                var step = steps[stepIdx++];
                var parts = step.SplitMode == CompositeSplitMode.Whitespace
                    ? rawFields[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    : rawFields[i].Split(step.Separator, StringSplitOptions.None);

                if (parts.Length != step.ExpectedPartCount)
                {
                    expandedFields = [];
                    error = $"Row {rowNumber} composite column {i} split into {parts.Length} parts; expected {step.ExpectedPartCount}.";
                    return false;
                }

                output.AddRange(parts);
            }
            else
            {
                output.Add(rawFields[i]);
            }
        }

        expandedFields = output.ToArray();
        return true;
    }

    private static bool TryInterpretNumericCell(
        string cell,
        HashSet<string> missingMarkers,
        MissingValuePolicy policy,
        string fileName,
        int rowNumber,
        string columnName,
        out double? value,
        out string? error)
    {
        value = null;
        error = null;

        var isMissingMarker = missingMarkers.Contains(cell)
            || string.Equals(cell, "NaN", StringComparison.Ordinal)
            || string.Equals(cell, "Infinity", StringComparison.Ordinal)
            || string.Equals(cell, "-Infinity", StringComparison.Ordinal);

        if (isMissingMarker)
        {
            switch (policy)
            {
                case MissingValuePolicy.UseMissing:
                    value = null;
                    return true;

                case MissingValuePolicy.ReplaceWithZero:
                    value = 0.0;
                    return true;

                case MissingValuePolicy.StopImport:
                    error = $"Source '{fileName}' row {rowNumber} column '{columnName}' contains missing marker '{cell}' rejected by StopImport policy.";
                    return false;
            }
        }

        if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }

        if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var nonFinite)
            && double.IsInfinity(nonFinite)
            && cell.AsSpan().IndexOfAnyInRange('0', '9') >= 0)
        {
            error = $"Source '{fileName}' row {rowNumber} column '{columnName}' has numeric overflow '{cell}'.";
            return false;
        }

        error = $"Source '{fileName}' row {rowNumber} column '{columnName}' has invalid numeric value '{cell}'.";
        return false;
    }

    private static bool TrySelectColumn(
        string[] headers,
        ColumnSelector selector,
        string roleName,
        int headerRowNumber,
        out int columnIndex,
        out string? error)
    {
        columnIndex = -1;
        error = null;

        if (selector.Kind == ColumnSelectorKind.Index)
        {
            var idx = selector.ColumnIndex!.Value;
            if (idx < 0 || idx >= headers.Length)
            {
                error = $"{roleName} index {idx} is out of range (header count: {headers.Length}).";
                return false;
            }

            columnIndex = idx;
            return true;
        }

        var target = selector.HeaderName ?? string.Empty;
        var matches = new List<int>();
        for (var i = 0; i < headers.Length; i++)
        {
            if (string.Equals(headers[i], target, StringComparison.Ordinal))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 0 && !string.IsNullOrWhiteSpace(target))
        {
            var trimmed = target.Trim();
            for (var i = 0; i < headers.Length; i++)
            {
                if (string.Equals(headers[i].Trim(), trimmed, StringComparison.Ordinal))
                {
                    matches.Add(i);
                }
            }
        }

        if (matches.Count == 0)
        {
            error = $"{roleName} header '{target}' was not found in header row {headerRowNumber}.";
            return false;
        }

        if (matches.Count > 1)
        {
            error = $"{roleName} header '{target}' matched multiple columns in header row {headerRowNumber}.";
            return false;
        }

        columnIndex = matches[0];
        return true;
    }

    private static bool MatchesRowIdentifier(RowIdentifier id, int rowNumber, string[] fields)
    {
        if (id.Kind == RowMatchKind.FixedRowIndex)
        {
            return rowNumber == id.RowNumber;
        }

        var keyword = id.Keyword ?? string.Empty;
        if (id.ColumnIndex == -1)
        {
            for (var i = 0; i < fields.Length; i++)
            {
                if (MatchesKeyword(fields[i], keyword, id.MatchMode))
                {
                    return true;
                }
            }

            return false;
        }

        return id.ColumnIndex >= 0
            && id.ColumnIndex < fields.Length
            && MatchesKeyword(fields[id.ColumnIndex], keyword, id.MatchMode);
    }

    private static bool MatchesKeyword(string cell, string keyword, KeywordMatchMode mode) => mode switch
    {
        KeywordMatchMode.Exact => string.Equals(cell, keyword, StringComparison.Ordinal),
        KeywordMatchMode.StartsWith => cell.StartsWith(keyword, StringComparison.Ordinal),
        KeywordMatchMode.Contains => cell.Contains(keyword, StringComparison.Ordinal),
        _ => false
    };

    private static bool IsReservedIgnored(string? header) =>
        header is not null && (string.IsNullOrWhiteSpace(header) || string.Equals(header.Trim(), "-1", StringComparison.Ordinal));

    private static bool TrySplitRow(
        string line,
        string delimiter,
        int rowNumber,
        out string[] fields,
        out string? error)
    {
        fields = delimiter.Length == 1
            ? line.Split(delimiter[0])
            : line.Split(delimiter, StringSplitOptions.None);

        for (var i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            var quoteCount = 0;
            for (var j = 0; j < f.Length; j++)
            {
                if (f[j] == '"')
                {
                    quoteCount++;
                }
            }

            if ((quoteCount & 1) != 0)
            {
                error = $"Row {rowNumber} contains an unsupported quoted field split across delimiter '{delimiter}'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static string? ReadBoundedLine(TextReader reader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sb = new StringBuilder();
        while (true)
        {
            var ch = reader.Read();
            if (ch < 0)
            {
                return sb.Length == 0 ? null : sb.ToString();
            }

            if (ch == '\r')
            {
                if (reader.Peek() == '\n')
                {
                    _ = reader.Read();
                }

                return sb.ToString();
            }

            if (ch == '\n')
            {
                return sb.ToString();
            }

            if (sb.Length >= MaxRecordChars)
            {
                throw new InvalidOperationException($"A single datalog line exceeded the maximum allowed length of {MaxRecordChars} characters.");
            }

            sb.Append((char)ch);
        }
    }

    private static OpenedVerificationStream OpenSourceStream(
        string sourcePath,
        bool computeDigest,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Source datalog file '{fullPath}' was not found.", fullPath);
        }

        var fileStream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            StreamBufferSize,
            FileOptions.SequentialScan);

        if (fullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipArchive? archive = null;
            Stream? entryStream = null;
            StreamingSha256Stream? hashStream = null;
            try
            {
                archive = new ZipArchive(fileStream, ZipArchiveMode.Read, leaveOpen: false);
                var entries = archive.Entries
                    .Where(e => !string.IsNullOrEmpty(e.Name) && !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\'))
                    .ToArray();

                if (entries.Length == 0)
                {
                    throw new InvalidDataException($"ZIP archive '{Path.GetFileName(fullPath)}' contains no datalog entries.");
                }

                if (entries.Length > 1)
                {
                    throw new InvalidDataException($"ZIP archive '{Path.GetFileName(fullPath)}' contains {entries.Length} entries; a single datalog entry is required.");
                }

                var selected = entries[0];
                entryStream = selected.Open();
                Stream sourceForReader = entryStream;
                if (computeDigest)
                {
                    hashStream = new StreamingSha256Stream(entryStream, leaveOpen: false);
                    sourceForReader = hashStream;
                }

                var reader = CreateStrictEncodingReader(sourceForReader);
                return new OpenedVerificationStream(
                    FtSourceDigestScope.ZipEntryDecompressedBytes,
                    selected.FullName,
                    reader,
                    hashStream,
                    sourceForReader,
                    archive);
            }
            catch
            {
                hashStream?.Dispose();
                if (hashStream is null)
                {
                    entryStream?.Dispose();
                }

                archive?.Dispose();
                if (archive is null)
                {
                    fileStream.Dispose();
                }

                throw;
            }
        }

        StreamingSha256Stream? plainHash = null;
        try
        {
            Stream sourceForReader = fileStream;
            if (computeDigest)
            {
                plainHash = new StreamingSha256Stream(fileStream, leaveOpen: false);
                sourceForReader = plainHash;
            }

            var reader = CreateStrictEncodingReader(sourceForReader);
            return new OpenedVerificationStream(
                FtSourceDigestScope.PlainTextRawBytes,
                null,
                reader,
                plainHash,
                sourceForReader,
                archive: null);
        }
        catch
        {
            plainHash?.Dispose();
            if (plainHash is null)
            {
                fileStream.Dispose();
            }

            throw;
        }
    }

    private static StreamReader CreateStrictEncodingReader(Stream rawByteStream)
    {
        Span<byte> bom = stackalloc byte[3];
        var read = 0;
        while (read < bom.Length)
        {
            var n = rawByteStream.Read(bom[read..]);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        if (read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
        {
            return new StreamReader(
                rawByteStream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false,
                StreamBufferSize,
                leaveOpen: true);
        }

        if (read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE)
        {
            Stream effective = read > 2 ? new ReplayPrefixStream(bom[2..read].ToArray(), rawByteStream) : rawByteStream;
            return new StreamReader(
                effective,
                new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false,
                StreamBufferSize,
                leaveOpen: true);
        }

        if (read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF)
        {
            Stream effective = read > 2 ? new ReplayPrefixStream(bom[2..read].ToArray(), rawByteStream) : rawByteStream;
            return new StreamReader(
                effective,
                new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false,
                StreamBufferSize,
                leaveOpen: true);
        }

        Stream prefixed = read > 0 ? new ReplayPrefixStream(bom[..read].ToArray(), rawByteStream) : rawByteStream;
        return new StreamReader(
            prefixed,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false,
            StreamBufferSize,
            leaveOpen: true);
    }

    private static bool MatchesHeaderSummary(IndependentHeaderSummary expected, IndependentResolvedStructure actual)
    {
        if (expected.HeaderRowNumber != actual.HeaderRowNumber
            || expected.DataStartRowNumber != actual.DataStartRowNumber
            || expected.ExpandedColumnCount != actual.ExpandedColumnCount
            || expected.BinColumnIndex != actual.BinColumnIndex
            || !string.Equals(expected.BinColumnName, actual.BinColumnName, StringComparison.Ordinal)
            || expected.SiteColumnIndex != actual.SiteColumnIndex
            || !string.Equals(expected.SiteColumnName, actual.SiteColumnName, StringComparison.Ordinal)
            || expected.IgnoredColumnNames.Count != actual.IgnoredColumnNames.Count
            || expected.AvailableMeasurementIdentities.Count != actual.MeasurementIndexByIdentity.Count)
        {
            return false;
        }

        for (var i = 0; i < expected.IgnoredColumnNames.Count; i++)
        {
            if (!string.Equals(expected.IgnoredColumnNames[i], actual.IgnoredColumnNames[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        var idx = 0;
        foreach (var identity in actual.MeasurementIndexByIdentity.Keys)
        {
            if (!string.Equals(expected.AvailableMeasurementIdentities[idx], identity, StringComparison.Ordinal))
            {
                return false;
            }

            idx++;
        }

        return true;
    }

    private sealed record CompositeExpansionStep(
        int RawColumnIndex,
        string Separator,
        int ExpectedPartCount,
        CompositeSplitMode SplitMode);

    private sealed record IndependentResolvedStructure(
        int HeaderRowNumber,
        int DataStartRowNumber,
        int ExpandedColumnCount,
        int BinColumnIndex,
        string BinColumnName,
        int SiteColumnIndex,
        string? SiteColumnName,
        IReadOnlyList<string> IgnoredColumnNames,
        HashSet<string> ExcludedExpandedHeaderNames,
        List<CompositeExpansionStep> CompositeSteps,
        Dictionary<string, int> MeasurementIndexByIdentity);

    private sealed class OpenedVerificationStream(
        FtSourceDigestScope scope,
        string? archiveEntryName,
        StreamReader reader,
        StreamingSha256Stream? hashStream,
        Stream ownedStream,
        ZipArchive? archive) : IDisposable
    {
        private bool _disposed;

        public StreamReader Reader { get; } = reader;

        public void DrainAndComplete(CancellationToken cancellationToken)
        {
            hashStream?.DrainToEof(cancellationToken);
        }

        public FtSourceDigest? TryCompleteDigest() =>
            hashStream?.CompleteDigest(scope, archiveEntryName);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Reader.Dispose();
            ownedStream.Dispose();
            archive?.Dispose();
        }
    }

    private sealed class ReplayPrefixStream(byte[] prefix, Stream inner) : Stream
    {
        private int _offset;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset < prefix.Length)
            {
                var n = Math.Min(count, prefix.Length - _offset);
                Buffer.BlockCopy(prefix, _offset, buffer, offset, n);
                _offset += n;
                return n;
            }

            return inner.Read(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
