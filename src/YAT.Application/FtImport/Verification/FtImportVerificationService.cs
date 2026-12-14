using System.Diagnostics;
using System.Globalization;
using YAT.Application.Abstractions.Persistence;
using YAT.Domain.Entities;
using YAT.Domain.Enums;

namespace YAT.Application.FtImport.Verification;

/// <summary>
/// Independent streaming verification engine for FT datalog imports (FT-E04B).
/// Independently reconstructs expected schema, retention decisions, and expected rows from raw
/// profile rules and raw user intent, and compares them sequentially against persisted worksheet
/// data through <see cref="IWorksheetVerificationReader"/>.
/// </summary>
public sealed class FtImportVerificationService
{
    private const int ProgressRowStride = 4_096;

    private readonly IndependentFtDatalogReader _reader;

    public FtImportVerificationService()
    {
        _reader = new IndependentFtDatalogReader();
    }

    public FtImportVerificationResult Verify(
        FtImportVerificationRequest request,
        IWorksheetVerificationReader worksheetReader,
        IProgress<FtImportVerificationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(worksheetReader);

        var sw = Stopwatch.StartNew();

        if (!request.IsEnabled)
        {
            return new FtImportVerificationResult(
                Status: FtImportVerificationStatus.Disabled,
                FailureKind: FtImportVerificationFailureKind.None,
                IsComplete: true,
                CheckedSourceFileCount: 0,
                Metrics: new FtImportVerificationMetrics(0, 0, 0, 0, 0, 0, 0, sw.Elapsed),
                TotalMismatchCount: 0,
                RepresentativeMismatches: Array.AsReadOnly(Array.Empty<FtImportVerificationMismatch>()),
                SourceParsingErrors: Array.AsReadOnly(Array.Empty<string>()),
                SourceIntegrityErrors: Array.AsReadOnly(Array.Empty<string>()),
                Limitations: FtImportVerificationResult.StandardLimitations,
                SummaryMessage: "Verification not enabled.");
        }

        var maxDetails = Math.Max(0, request.MaxMismatchDetails);
        var mismatches = new List<FtImportVerificationMismatch>(Math.Min(maxDetails, 20));
        var parsingErrors = new List<string>();
        var integrityErrors = new List<string>();

        long totalMismatchCount = 0;
        long processedSourceRows = 0;
        long expectedRetainedRows = 0;
        long actualRowCount = 0;
        long comparedRowCount = 0;
        long checkedColumnCount = 0;
        long checkedCellCount = 0;
        var checkedSourceFiles = 0;
        var singleRowBufferCols = request.SelectedMeasurementIdentities?.Count ?? 0;

        void RecordMismatch(FtImportVerificationMismatch detail)
        {
            totalMismatchCount++;
            if (mismatches.Count < maxDetails)
            {
                mismatches.Add(detail);
            }
        }

        FtImportVerificationResult BuildResult(
            FtImportVerificationStatus status,
            FtImportVerificationFailureKind failureKind,
            bool isComplete,
            string summary) =>
            new(
                Status: status,
                FailureKind: failureKind,
                IsComplete: isComplete,
                CheckedSourceFileCount: checkedSourceFiles,
                Metrics: new FtImportVerificationMetrics(
                    processedSourceRows,
                    expectedRetainedRows,
                    actualRowCount,
                    comparedRowCount,
                    checkedColumnCount,
                    checkedCellCount,
                    singleRowBufferCols,
                    sw.Elapsed),
                TotalMismatchCount: totalMismatchCount,
                RepresentativeMismatches: Array.AsReadOnly(mismatches.ToArray()),
                SourceParsingErrors: Array.AsReadOnly(parsingErrors.ToArray()),
                SourceIntegrityErrors: Array.AsReadOnly(integrityErrors.ToArray()),
                Limitations: FtImportVerificationResult.StandardLimitations,
                SummaryMessage: summary);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 1. Basic raw request validation.
            if (string.IsNullOrWhiteSpace(request.ExpectedWorksheetName))
            {
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.ExecutionFailed,
                    isComplete: false,
                    "Expected worksheet name must not be empty.");
            }

            if (request.Sources is null || request.Sources.Count == 0)
            {
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.ExecutionFailed,
                    isComplete: false,
                    "Verification request must contain at least one source file.");
            }

            if (request.SelectedMeasurementIdentities is null || request.SelectedMeasurementIdentities.Count == 0)
            {
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.ExecutionFailed,
                    isComplete: false,
                    "Verification request must contain at least one selected measurement identity.");
            }

            // 2. Independently evaluate Original/Retest retention rules from raw source semantics.
            if (!IndependentFtRetentionEvaluator.TryEvaluate(
                request.Sources,
                request.Profile.BinRules,
                request.IgnoreFilenameCase,
                request.ForceImport,
                out var retentionDecisions,
                out var retentionError))
            {
                parsingErrors.Add(retentionError!);
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.SourceParsingFailed,
                    isComplete: false,
                    retentionError!);
            }

            // 3. Independent header-only scan across all sources to reconstruct structural column names
            //    and union measurement identities (without trusting production-derived mappings).
            var scannedStructuralNames = new HashSet<string>(StringComparer.Ordinal);
            var unionIdentities = new HashSet<string>(StringComparer.Ordinal);
            var unionIdentityOrder = new List<string>();
            var headerSummaries = new IndependentHeaderSummary[request.Sources.Count];

            for (var i = 0; i < request.Sources.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var src = request.Sources[i];

                if (!TryCheckFileStamp(src, "before header verification", out var stampErr))
                {
                    integrityErrors.Add(stampErr!);
                    return BuildResult(
                        FtImportVerificationStatus.Failed,
                        FtImportVerificationFailureKind.SourceIntegrityFailed,
                        isComplete: false,
                        stampErr!);
                }

                if (!_reader.TryScanHeaderSummary(src.SourcePath, request.Profile, cancellationToken, out var headerSummary, out var headerErr))
                {
                    parsingErrors.Add(headerErr!);
                    return BuildResult(
                        FtImportVerificationStatus.Failed,
                        FtImportVerificationFailureKind.SourceParsingFailed,
                        isComplete: false,
                        headerErr!);
                }

                headerSummaries[i] = headerSummary!;

                scannedStructuralNames.Add(headerSummary!.BinColumnName);
                if (headerSummary.SiteColumnName is not null)
                {
                    scannedStructuralNames.Add(headerSummary.SiteColumnName);
                }

                foreach (var ig in headerSummary.IgnoredColumnNames)
                {
                    scannedStructuralNames.Add(ig);
                }

                foreach (var meas in headerSummary.AvailableMeasurementIdentities)
                {
                    if (unionIdentities.Add(meas))
                    {
                        unionIdentityOrder.Add(meas);
                    }
                }
            }

            // Verify every selected measurement identity exists in at least one source and has no duplicates.
            var seenSelected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var identity in request.SelectedMeasurementIdentities)
            {
                if (string.IsNullOrWhiteSpace(identity) || !seenSelected.Add(identity))
                {
                    var err = $"Selected measurement identity '{identity}' is empty or duplicated.";
                    parsingErrors.Add(err);
                    return BuildResult(
                        FtImportVerificationStatus.Failed,
                        FtImportVerificationFailureKind.SourceParsingFailed,
                        isComplete: false,
                        err);
                }

                if (FtOutputSchemaColumns.IsReservedColumnName(identity))
                {
                    var err = $"Selected measurement identity '{identity}' conflicts with a reserved system column name.";
                    parsingErrors.Add(err);
                    return BuildResult(
                        FtImportVerificationStatus.Failed,
                        FtImportVerificationFailureKind.SourceParsingFailed,
                        isComplete: false,
                        err);
                }

                if (!request.PreserveSelectedMeasurementOrderForRecoveredImport &&
                    !unionIdentities.Contains(identity))
                {
                    var err = $"Selected measurement identity '{identity}' was not found in any selected source file.";
                    parsingErrors.Add(err);
                    return BuildResult(
                        FtImportVerificationStatus.Failed,
                        FtImportVerificationFailureKind.SourceParsingFailed,
                        isComplete: false,
                        err);
                }
            }

            // Independently derive deterministic union first-seen measurement order from raw user selection intent,
            // or preserve the pre-streaming selected column order when late Lot exclusion removed earlier/exclusive columns.
            string[] orderedSelectedIdentities;
            if (request.PreserveSelectedMeasurementOrderForRecoveredImport)
            {
                orderedSelectedIdentities = new string[request.SelectedMeasurementIdentities.Count];
                for (var i = 0; i < request.SelectedMeasurementIdentities.Count; i++)
                {
                    orderedSelectedIdentities[i] = request.SelectedMeasurementIdentities[i];
                }
            }
            else
            {
                orderedSelectedIdentities = new string[seenSelected.Count];
                var ordIdx = 0;
                for (var i = 0; i < unionIdentityOrder.Count; i++)
                {
                    var candidate = unionIdentityOrder[i];
                    if (seenSelected.Contains(candidate))
                    {
                        orderedSelectedIdentities[ordIdx++] = candidate;
                    }
                }
            }

            // 4. Independently apply external header mapping to determine expected worksheet column definitions.
            if (!IndependentExternalHeaderMapper.TryResolveFinalMeasurementNames(
                orderedSelectedIdentities,
                request.Profile,
                scannedStructuralNames,
                request.ExternalHeaderMapping,
                out var expectedFinalMeasurementNames,
                out var extHeaderError))
            {
                parsingErrors.Add(extHeaderError!);
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.SourceParsingFailed,
                    isComplete: false,
                    extHeaderError!);
            }

            var expectedColumns = BuildExpectedColumnDefinitions(expectedFinalMeasurementNames);
            checkedColumnCount = expectedColumns.Length;

            // 5. Inspect persisted worksheet snapshot (metadata, columns, physical correspondence).
            var snapshot = worksheetReader.GetSnapshot(cancellationToken);
            if (snapshot is null || snapshot.Worksheet is null || snapshot.Columns is null || snapshot.PhysicalColumnIds is null)
            {
                return BuildResult(
                    FtImportVerificationStatus.Failed,
                    FtImportVerificationFailureKind.ExecutionFailed,
                    isComplete: false,
                    "Worksheet verification reader returned an incomplete snapshot.");
            }

            var schemaCompatibleForRowRead = VerifySnapshotSchema(
                request.ExpectedWorksheetName.Trim(),
                expectedColumns,
                snapshot,
                RecordMismatch);

            if (!schemaCompatibleForRowRead)
            {
                return BuildResult(
                    FtImportVerificationStatus.Mismatch,
                    FtImportVerificationFailureKind.SchemaMismatch,
                    isComplete: false,
                    $"Worksheet schema or physical column correspondence mismatch detected ({totalMismatchCount:N0} issue(s)); row-level comparison aborted.");
            }

            // 6. Open sequential typed row cursor and stream every source file once from byte 0 to EOF.
            var orderedColumnIds = new Guid[snapshot.Columns.Count];
            for (var i = 0; i < snapshot.Columns.Count; i++)
            {
                orderedColumnIds[i] = snapshot.Columns[i].Id;
            }

            var selectedCount = orderedSelectedIdentities.Length;
            var expectedMeasBuffer = new double?[selectedCount];
            var presenceBuffer = new bool[selectedCount];
            var lastActualRowIndex = long.MinValue;
            var cursorExhausted = false;

            using (var cursor = worksheetReader.OpenRowCursor(orderedColumnIds, cancellationToken))
            {
                if (cursor.ColumnCount != expectedColumns.Length)
                {
                    RecordMismatch(new FtImportVerificationMismatch(
                        Category: "PhysicalColumnCorrespondence",
                        SourceFileName: null,
                        SourceRowNumber: null,
                        WorksheetRowIndex: null,
                        ColumnName: null,
                        ExpectedValue: expectedColumns.Length.ToString(CultureInfo.InvariantCulture),
                        ActualValue: cursor.ColumnCount.ToString(CultureInfo.InvariantCulture),
                        Message: $"Actual row cursor exposed {cursor.ColumnCount} columns; expected {expectedColumns.Length}."));

                    return BuildResult(
                        FtImportVerificationStatus.Mismatch,
                        FtImportVerificationFailureKind.SchemaMismatch,
                        isComplete: false,
                        $"Actual row cursor column count ({cursor.ColumnCount}) does not match expected schema ({expectedColumns.Length}).");
                }

                for (var s = 0; s < request.Sources.Count; s++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var src = request.Sources[s];
                    var fileIndex = s + 1;

                    if (!TryCheckFileStamp(src, "before data verification", out var preStampErr))
                    {
                        integrityErrors.Add(preStampErr!);
                        return BuildResult(
                            FtImportVerificationStatus.Failed,
                            FtImportVerificationFailureKind.SourceIntegrityFailed,
                            isComplete: false,
                            preStampErr!);
                    }

                    ReportProgressSafe(progress, new FtImportVerificationProgress(
                        fileIndex,
                        request.Sources.Count,
                        src.FileName,
                        comparedRowCount,
                        comparedRowCount * selectedCount));

                    var expectedLotId = src.LotId;
                    var expectedTestRole = src.TestRole switch
                    {
                        FtTestRole.Original => "Original",
                        FtTestRole.Retest => "Retest",
                        _ => throw new ArgumentOutOfRangeException(nameof(src.TestRole), src.TestRole, "Unsupported FT test role.")
                    };

                    var streamOutcome = _reader.StreamExpectedRows(
                        src.SourcePath,
                        request.Profile,
                        headerSummaries[s],
                        orderedSelectedIdentities,
                        retentionDecisions[s],
                        expectedMeasBuffer,
                        presenceBuffer,
                        expectedRow =>
                        {
                            var expectedRowIdx = expectedRetainedRows;
                            expectedRetainedRows++;

                            if (cursorExhausted || !cursor.MoveNext())
                            {
                                cursorExhausted = true;
                                RecordMismatch(new FtImportVerificationMismatch(
                                    Category: "MissingRow",
                                    SourceFileName: src.FileName,
                                    SourceRowNumber: expectedRow.SourceRowNumber,
                                    WorksheetRowIndex: expectedRowIdx,
                                    ColumnName: null,
                                    ExpectedValue: $"Row at index {expectedRowIdx} (Lot={expectedLotId}, Bin={expectedRow.Bin})",
                                    ActualValue: "<EOF>",
                                    Message: $"Expected retained row at worksheet index {expectedRowIdx} from '{src.FileName}' (source row {expectedRow.SourceRowNumber}) is missing from the persisted worksheet."));
                                return;
                            }

                            actualRowCount++;
                            comparedRowCount++;

                            // Verify exact row_index continuity (no negative, duplicate, skipped, or out-of-order indices).
                            var actualRowIdx = cursor.CurrentRowIndex;
                            if (actualRowIdx < 0 || actualRowIdx <= lastActualRowIndex || actualRowIdx != expectedRowIdx)
                            {
                                var detail = actualRowIdx < 0
                                    ? "negative row_index"
                                    : actualRowIdx == lastActualRowIndex
                                        ? "duplicate row_index"
                                        : actualRowIdx < lastActualRowIndex
                                            ? "out-of-order row_index"
                                            : "discontinuous row_index";

                                RecordMismatch(new FtImportVerificationMismatch(
                                    Category: "RowIndexContinuity",
                                    SourceFileName: src.FileName,
                                    SourceRowNumber: expectedRow.SourceRowNumber,
                                    WorksheetRowIndex: actualRowIdx,
                                    ColumnName: null,
                                    ExpectedValue: expectedRowIdx.ToString(CultureInfo.InvariantCulture),
                                    ActualValue: actualRowIdx.ToString(CultureInfo.InvariantCulture),
                                    Message: $"Persisted worksheet has {detail}: expected row_index {expectedRowIdx}, actual {actualRowIdx} (source '{src.FileName}' row {expectedRow.SourceRowNumber})."));
                            }

                            if (actualRowIdx > lastActualRowIndex)
                            {
                                lastActualRowIndex = actualRowIdx;
                            }

                            // Compare 4 system metadata columns.
                            CompareSystemStringCell(cursor, 0, FtOutputSchemaColumns.LotId, expectedLotId, src.FileName, expectedRow.SourceRowNumber, expectedRowIdx, RecordMismatch);
                            CompareSystemStringCell(cursor, 1, FtOutputSchemaColumns.Bin, expectedRow.Bin, src.FileName, expectedRow.SourceRowNumber, expectedRowIdx, RecordMismatch);
                            CompareSystemStringCell(cursor, 2, FtOutputSchemaColumns.Site, expectedRow.Site, src.FileName, expectedRow.SourceRowNumber, expectedRowIdx, RecordMismatch);
                            CompareSystemStringCell(cursor, 3, FtOutputSchemaColumns.TestRole, expectedTestRole, src.FileName, expectedRow.SourceRowNumber, expectedRowIdx, RecordMismatch);

                            // Compare all selected measurement columns.
                            var expectedSpan = expectedRow.Measurements;
                            var presentSpan = expectedRow.IsColumnPresentInSource;
                            for (var m = 0; m < selectedCount; m++)
                            {
                                var wsColIdx = 4 + m;
                                var colName = expectedColumns[wsColIdx].Name;
                                var expectedVal = expectedSpan[m];
                                var isPresentInSource = presentSpan[m];
                                var actualIsNull = cursor.IsNull(wsColIdx);

                                if (!expectedVal.HasValue)
                                {
                                    if (!actualIsNull)
                                    {
                                        var actualNum = cursor.GetDouble(wsColIdx);
                                        var cat = actualNum == 0.0 ? "NullVsZero" : "MeasurementValue";
                                        RecordMismatch(new FtImportVerificationMismatch(
                                            Category: cat,
                                            SourceFileName: src.FileName,
                                            SourceRowNumber: expectedRow.SourceRowNumber,
                                            WorksheetRowIndex: expectedRowIdx,
                                            ColumnName: colName,
                                            ExpectedValue: "NULL",
                                            ActualValue: FormatDouble(actualNum),
                                            Message: $"File '{src.FileName}' row {expectedRow.SourceRowNumber} -> worksheet row {expectedRowIdx}, column '{colName}': expected NULL (valid missing value), actual {FormatDouble(actualNum)}."));
                                    }
                                }
                                else if (actualIsNull)
                                {
                                    var cat = !isPresentInSource
                                        ? "MissingColumnZeroFill"
                                        : expectedVal.Value == 0.0
                                            ? "NullVsZero"
                                            : "MeasurementValue";
                                    var origin = !isPresentInSource ? "missing-column zero fill" : "source value";
                                    RecordMismatch(new FtImportVerificationMismatch(
                                        Category: cat,
                                        SourceFileName: src.FileName,
                                        SourceRowNumber: expectedRow.SourceRowNumber,
                                        WorksheetRowIndex: expectedRowIdx,
                                        ColumnName: colName,
                                        ExpectedValue: FormatDouble(expectedVal.Value),
                                        ActualValue: "NULL",
                                        Message: $"File '{src.FileName}' row {expectedRow.SourceRowNumber} -> worksheet row {expectedRowIdx}, column '{colName}': expected {FormatDouble(expectedVal.Value)} ({origin}), actual NULL."));
                                }
                                else
                                {
                                    var actualNum = cursor.GetDouble(wsColIdx);
                                    if (!double.IsFinite(actualNum))
                                    {
                                        RecordMismatch(new FtImportVerificationMismatch(
                                            Category: "NonFiniteNumeric",
                                            SourceFileName: src.FileName,
                                            SourceRowNumber: expectedRow.SourceRowNumber,
                                            WorksheetRowIndex: expectedRowIdx,
                                            ColumnName: colName,
                                            ExpectedValue: FormatDouble(expectedVal.Value),
                                            ActualValue: FormatDouble(actualNum),
                                            Message: $"File '{src.FileName}' row {expectedRow.SourceRowNumber} -> worksheet row {expectedRowIdx}, column '{colName}': persisted non-finite value {FormatDouble(actualNum)}; expected {FormatDouble(expectedVal.Value)}."));
                                    }
                                    else if (expectedVal.Value != actualNum)
                                    {
                                        // Exact IEEE-754 finite equality (-0.0 == +0.0 is true; all other distinct finite values fail).
                                        var cat = !isPresentInSource ? "MissingColumnZeroFill" : "MeasurementValue";
                                        RecordMismatch(new FtImportVerificationMismatch(
                                            Category: cat,
                                            SourceFileName: src.FileName,
                                            SourceRowNumber: expectedRow.SourceRowNumber,
                                            WorksheetRowIndex: expectedRowIdx,
                                            ColumnName: colName,
                                            ExpectedValue: FormatDouble(expectedVal.Value),
                                            ActualValue: FormatDouble(actualNum),
                                            Message: $"File '{src.FileName}' row {expectedRow.SourceRowNumber} -> worksheet row {expectedRowIdx}, column '{colName}': expected {FormatDouble(expectedVal.Value)}, actual {FormatDouble(actualNum)}."));
                                    }
                                }
                            }

                            checkedCellCount += expectedColumns.Length;

                            if (comparedRowCount % ProgressRowStride == 0)
                            {
                                ReportProgressSafe(progress, new FtImportVerificationProgress(
                                    fileIndex,
                                    request.Sources.Count,
                                    src.FileName,
                                    comparedRowCount,
                                    comparedRowCount * selectedCount));
                            }
                        },
                        cancellationToken);

                    processedSourceRows += streamOutcome.ProcessedRowCount;

                    if (!streamOutcome.IsSuccess)
                    {
                        var err = streamOutcome.ErrorMessage ?? $"Independent parsing failed for source '{src.FileName}'.";
                        if (streamOutcome.IsHeaderConsistencyFailure)
                        {
                            integrityErrors.Add(err);
                            return BuildResult(
                                FtImportVerificationStatus.Failed,
                                FtImportVerificationFailureKind.SourceIntegrityFailed,
                                isComplete: false,
                                err);
                        }

                        parsingErrors.Add(err);
                        return BuildResult(
                            FtImportVerificationStatus.Failed,
                            FtImportVerificationFailureKind.SourceParsingFailed,
                            isComplete: false,
                            err);
                    }

                    if (!TryCheckFileStamp(src, "after data verification", out var postStampErr))
                    {
                        integrityErrors.Add(postStampErr!);
                        return BuildResult(
                            FtImportVerificationStatus.Failed,
                            FtImportVerificationFailureKind.SourceIntegrityFailed,
                            isComplete: false,
                            postStampErr!);
                    }

                    if (!TryVerifySourceDigest(src, streamOutcome.Digest, out var digestErr))
                    {
                        integrityErrors.Add(digestErr!);
                        return BuildResult(
                            FtImportVerificationStatus.Failed,
                            FtImportVerificationFailureKind.SourceIntegrityFailed,
                            isComplete: false,
                            digestErr!);
                    }

                    checkedSourceFiles++;
                }

                // 7. Exhaust any unexpected trailing rows in the actual cursor.
                if (!cursorExhausted)
                {
                    while (cursor.MoveNext())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var trailingIdx = cursor.CurrentRowIndex;
                        var expectedOrdinal = actualRowCount;
                        actualRowCount++;

                        RecordMismatch(new FtImportVerificationMismatch(
                            Category: "ExtraRow",
                            SourceFileName: null,
                            SourceRowNumber: null,
                            WorksheetRowIndex: trailingIdx,
                            ColumnName: null,
                            ExpectedValue: "<EOF>",
                            ActualValue: $"Row at index {trailingIdx}",
                            Message: $"Persisted worksheet contains an unexpected trailing row at row_index {trailingIdx} (expected total rows: {expectedRetainedRows})."));

                        if (trailingIdx < 0 || trailingIdx <= lastActualRowIndex || trailingIdx != expectedOrdinal)
                        {
                            RecordMismatch(new FtImportVerificationMismatch(
                                Category: "RowIndexContinuity",
                                SourceFileName: null,
                                SourceRowNumber: null,
                                WorksheetRowIndex: trailingIdx,
                                ColumnName: null,
                                ExpectedValue: expectedOrdinal.ToString(CultureInfo.InvariantCulture),
                                ActualValue: trailingIdx.ToString(CultureInfo.InvariantCulture),
                                Message: $"Unexpected trailing row also violates row_index continuity (actual {trailingIdx})."));
                        }

                        if (trailingIdx > lastActualRowIndex)
                        {
                            lastActualRowIndex = trailingIdx;
                        }
                    }
                }
            }

            // 8. Final row-count consistency checks against both Worksheet metadata and PhysicalRowCount.
            if (expectedRetainedRows == 0)
            {
                RecordMismatch(new FtImportVerificationMismatch(
                    Category: "RowCount",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: null,
                    ExpectedValue: ">= 1",
                    ActualValue: "0",
                    Message: "Independent verification produced 0 retained rows; frozen FT import semantics forbid empty FT worksheets."));
            }

            if (snapshot.Worksheet.RowCount != expectedRetainedRows)
            {
                RecordMismatch(new FtImportVerificationMismatch(
                    Category: "WorksheetMetadata",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: null,
                    ExpectedValue: expectedRetainedRows.ToString(CultureInfo.InvariantCulture),
                    ActualValue: snapshot.Worksheet.RowCount.ToString(CultureInfo.InvariantCulture),
                    Message: $"Worksheet metadata RowCount ({snapshot.Worksheet.RowCount}) does not match expected retained rows ({expectedRetainedRows})."));
            }

            if (snapshot.PhysicalRowCount != expectedRetainedRows)
            {
                RecordMismatch(new FtImportVerificationMismatch(
                    Category: "RowCount",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: null,
                    ExpectedValue: expectedRetainedRows.ToString(CultureInfo.InvariantCulture),
                    ActualValue: snapshot.PhysicalRowCount.ToString(CultureInfo.InvariantCulture),
                    Message: $"Persisted physical row count ({snapshot.PhysicalRowCount}) does not match expected retained rows ({expectedRetainedRows})."));
            }

            if (actualRowCount != expectedRetainedRows)
            {
                RecordMismatch(new FtImportVerificationMismatch(
                    Category: "RowCount",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: null,
                    ExpectedValue: expectedRetainedRows.ToString(CultureInfo.InvariantCulture),
                    ActualValue: actualRowCount.ToString(CultureInfo.InvariantCulture),
                    Message: $"Streamed actual row count ({actualRowCount}) does not match expected retained rows ({expectedRetainedRows})."));
            }

            if (totalMismatchCount > 0)
            {
                return BuildResult(
                    FtImportVerificationStatus.Mismatch,
                    FtImportVerificationFailureKind.DataMismatch,
                    isComplete: true,
                    $"Verification mismatch detected: {totalMismatchCount:N0} discrepancy(ies) across {checkedSourceFiles} source file(s) and {comparedRowCount:N0} compared row(s).");
            }

            return BuildResult(
                FtImportVerificationStatus.Passed,
                FtImportVerificationFailureKind.None,
                isComplete: true,
                $"Verification passed: {comparedRowCount:N0} row(s) and {checkedCellCount:N0} cell(s) across {checkedSourceFiles} source file(s) matched exactly.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return BuildResult(
                FtImportVerificationStatus.Cancelled,
                FtImportVerificationFailureKind.Cancelled,
                isComplete: false,
                "Verification was cancelled before completion.");
        }
        catch (Exception ex)
        {
            return BuildResult(
                FtImportVerificationStatus.Failed,
                FtImportVerificationFailureKind.ExecutionFailed,
                isComplete: false,
                $"Verification failed due to an unexpected error ({ex.GetType().Name}): {ex.Message}");
        }
    }

    private static WorksheetColumnDefinition[] BuildExpectedColumnDefinitions(string[] finalMeasurementNames)
    {
        var result = new WorksheetColumnDefinition[4 + finalMeasurementNames.Length];
        result[0] = new WorksheetColumnDefinition(FtOutputSchemaColumns.LotId, WorksheetDataType.String, ColumnSemanticType.Lot, null);
        result[1] = new WorksheetColumnDefinition(FtOutputSchemaColumns.Bin, WorksheetDataType.String, ColumnSemanticType.Bin, null);
        result[2] = new WorksheetColumnDefinition(FtOutputSchemaColumns.Site, WorksheetDataType.String, ColumnSemanticType.Site, null);
        result[3] = new WorksheetColumnDefinition(FtOutputSchemaColumns.TestRole, WorksheetDataType.String, null, null);

        for (var i = 0; i < finalMeasurementNames.Length; i++)
        {
            result[4 + i] = new WorksheetColumnDefinition(
                finalMeasurementNames[i],
                WorksheetDataType.Numeric,
                ColumnSemanticType.TestParameter,
                null);
        }

        return result;
    }

    private static bool VerifySnapshotSchema(
        string expectedWorksheetName,
        WorksheetColumnDefinition[] expectedColumns,
        WorksheetVerificationSnapshot snapshot,
        Action<FtImportVerificationMismatch> recordMismatch)
    {
        var compatibleForRowRead = true;

        if (!string.Equals(snapshot.Worksheet.Name, expectedWorksheetName, StringComparison.Ordinal))
        {
            recordMismatch(new FtImportVerificationMismatch(
                Category: "WorksheetMetadata",
                SourceFileName: null,
                SourceRowNumber: null,
                WorksheetRowIndex: null,
                ColumnName: null,
                ExpectedValue: expectedWorksheetName,
                ActualValue: snapshot.Worksheet.Name,
                Message: $"Worksheet name mismatch: expected '{expectedWorksheetName}', actual '{snapshot.Worksheet.Name}'."));
        }

        if (snapshot.Worksheet.ColumnCount != expectedColumns.Length)
        {
            recordMismatch(new FtImportVerificationMismatch(
                Category: "WorksheetMetadata",
                SourceFileName: null,
                SourceRowNumber: null,
                WorksheetRowIndex: null,
                ColumnName: null,
                ExpectedValue: expectedColumns.Length.ToString(CultureInfo.InvariantCulture),
                ActualValue: snapshot.Worksheet.ColumnCount.ToString(CultureInfo.InvariantCulture),
                Message: $"Worksheet metadata ColumnCount ({snapshot.Worksheet.ColumnCount}) does not match expected ({expectedColumns.Length})."));
        }

        if (snapshot.Columns.Count != expectedColumns.Length)
        {
            compatibleForRowRead = false;
            recordMismatch(new FtImportVerificationMismatch(
                Category: "ColumnSchema",
                SourceFileName: null,
                SourceRowNumber: null,
                WorksheetRowIndex: null,
                ColumnName: null,
                ExpectedValue: expectedColumns.Length.ToString(CultureInfo.InvariantCulture),
                ActualValue: snapshot.Columns.Count.ToString(CultureInfo.InvariantCulture),
                Message: $"Persisted column metadata count ({snapshot.Columns.Count}) does not match expected ({expectedColumns.Length})."));
        }

        var checkLen = Math.Min(expectedColumns.Length, snapshot.Columns.Count);
        for (var i = 0; i < checkLen; i++)
        {
            var exp = expectedColumns[i];
            var act = snapshot.Columns[i];

            if (act.Index != i)
            {
                compatibleForRowRead = false;
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "ColumnSchema",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: exp.Name,
                    ExpectedValue: i.ToString(CultureInfo.InvariantCulture),
                    ActualValue: act.Index.ToString(CultureInfo.InvariantCulture),
                    Message: $"Column '{exp.Name}' has unexpected ordinal Index {act.Index}; expected {i}."));
            }

            if (!string.Equals(act.Name, exp.Name, StringComparison.Ordinal))
            {
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "ColumnSchema",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: exp.Name,
                    ExpectedValue: exp.Name,
                    ActualValue: act.Name,
                    Message: $"Column at index {i} has name '{act.Name}'; expected '{exp.Name}'."));
            }

            if (act.DataType != exp.DataType)
            {
                compatibleForRowRead = false;
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "ColumnSchema",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: exp.Name,
                    ExpectedValue: exp.DataType.ToString(),
                    ActualValue: act.DataType.ToString(),
                    Message: $"Column '{exp.Name}' at index {i} has DataType '{act.DataType}'; expected '{exp.DataType}'."));
            }

            if (act.SemanticType != exp.SemanticType)
            {
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "ColumnSchema",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: exp.Name,
                    ExpectedValue: exp.SemanticType?.ToString() ?? "<null>",
                    ActualValue: act.SemanticType?.ToString() ?? "<null>",
                    Message: $"Column '{exp.Name}' at index {i} has SemanticType '{act.SemanticType?.ToString() ?? "<null>"}'; expected '{exp.SemanticType?.ToString() ?? "<null>"}'."));
            }

            if (!string.Equals(act.Unit, exp.Unit, StringComparison.Ordinal))
            {
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "ColumnSchema",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: exp.Name,
                    ExpectedValue: exp.Unit ?? "<null>",
                    ActualValue: act.Unit ?? "<null>",
                    Message: $"Column '{exp.Name}' at index {i} has Unit '{act.Unit ?? "<null>"}'; expected '{exp.Unit ?? "<null>"}'."));
            }
        }

        // Verify physical column correspondence (exact count and ID match with metadata columns).
        if (snapshot.PhysicalColumnIds.Count != snapshot.Columns.Count)
        {
            compatibleForRowRead = false;
            recordMismatch(new FtImportVerificationMismatch(
                Category: "PhysicalColumnCorrespondence",
                SourceFileName: null,
                SourceRowNumber: null,
                WorksheetRowIndex: null,
                ColumnName: null,
                ExpectedValue: snapshot.Columns.Count.ToString(CultureInfo.InvariantCulture),
                ActualValue: snapshot.PhysicalColumnIds.Count.ToString(CultureInfo.InvariantCulture),
                Message: $"Physical stored column count ({snapshot.PhysicalColumnIds.Count}) does not match column metadata count ({snapshot.Columns.Count})."));
        }
        else
        {
            var physicalSet = new HashSet<Guid>(snapshot.PhysicalColumnIds);
            if (physicalSet.Count != snapshot.PhysicalColumnIds.Count)
            {
                compatibleForRowRead = false;
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "PhysicalColumnCorrespondence",
                    SourceFileName: null,
                    SourceRowNumber: null,
                    WorksheetRowIndex: null,
                    ColumnName: null,
                    ExpectedValue: "Distinct physical column IDs",
                    ActualValue: $"Duplicate IDs ({physicalSet.Count} unique of {snapshot.PhysicalColumnIds.Count})",
                    Message: "Physical raw catalog contains duplicate column IDs."));
            }

            for (var i = 0; i < snapshot.Columns.Count; i++)
            {
                var col = snapshot.Columns[i];
                if (!physicalSet.Contains(col.Id))
                {
                    compatibleForRowRead = false;
                    recordMismatch(new FtImportVerificationMismatch(
                        Category: "PhysicalColumnCorrespondence",
                        SourceFileName: null,
                        SourceRowNumber: null,
                        WorksheetRowIndex: null,
                        ColumnName: col.Name,
                        ExpectedValue: col.Id.ToString("D"),
                        ActualValue: "<missing>",
                        Message: $"Metadata column '{col.Name}' (ID {col.Id}) has no corresponding physical column in storage."));
                }
            }
        }

        return compatibleForRowRead;
    }

    private static void CompareSystemStringCell(
        IWorksheetVerificationRowCursor cursor,
        int columnIndex,
        string columnName,
        string? expected,
        string sourceFileName,
        int sourceRowNumber,
        long worksheetRowIndex,
        Action<FtImportVerificationMismatch> recordMismatch)
    {
        var actualIsNull = cursor.IsNull(columnIndex);
        if (expected is null)
        {
            if (!actualIsNull)
            {
                var actual = cursor.GetString(columnIndex);
                recordMismatch(new FtImportVerificationMismatch(
                    Category: "SystemColumnValue",
                    SourceFileName: sourceFileName,
                    SourceRowNumber: sourceRowNumber,
                    WorksheetRowIndex: worksheetRowIndex,
                    ColumnName: columnName,
                    ExpectedValue: "NULL",
                    ActualValue: actual,
                    Message: $"File '{sourceFileName}' row {sourceRowNumber} -> worksheet row {worksheetRowIndex}, column '{columnName}': expected NULL, actual '{actual}'."));
            }

            return;
        }

        if (actualIsNull)
        {
            recordMismatch(new FtImportVerificationMismatch(
                Category: "SystemColumnValue",
                SourceFileName: sourceFileName,
                SourceRowNumber: sourceRowNumber,
                WorksheetRowIndex: worksheetRowIndex,
                ColumnName: columnName,
                ExpectedValue: expected,
                ActualValue: "NULL",
                Message: $"File '{sourceFileName}' row {sourceRowNumber} -> worksheet row {worksheetRowIndex}, column '{columnName}': expected '{expected}', actual NULL."));
            return;
        }

        var actualStr = cursor.GetString(columnIndex);
        if (!string.Equals(expected, actualStr, StringComparison.Ordinal))
        {
            recordMismatch(new FtImportVerificationMismatch(
                Category: "SystemColumnValue",
                SourceFileName: sourceFileName,
                SourceRowNumber: sourceRowNumber,
                WorksheetRowIndex: worksheetRowIndex,
                ColumnName: columnName,
                ExpectedValue: expected,
                ActualValue: actualStr,
                Message: $"File '{sourceFileName}' row {sourceRowNumber} -> worksheet row {worksheetRowIndex}, column '{columnName}': expected '{expected}', actual '{actualStr}'."));
        }
    }

    private static bool TryCheckFileStamp(
        FtImportVerificationSourceInput source,
        string stageLabel,
        out string? error)
    {
        error = null;
        try
        {
            var info = new FileInfo(source.SourcePath);
            if (!info.Exists)
            {
                error = $"Source file '{source.FileName}' was not found ({stageLabel}).";
                return false;
            }

            var current = new FtSourceFileStamp(info.Length, info.LastWriteTimeUtc);
            if (current != source.ExpectedFileStamp)
            {
                error = $"Source file '{source.FileName}' changed on disk ({stageLabel}): expected length={source.ExpectedFileStamp.LengthBytes} / mtime={source.ExpectedFileStamp.LastWriteTimeUtc:O}, actual length={current.LengthBytes} / mtime={current.LastWriteTimeUtc:O}.";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = $"Source file '{source.FileName}' is inaccessible ({stageLabel}): {ex.Message}";
            return false;
        }
    }

    private static bool TryVerifySourceDigest(
        FtImportVerificationSourceInput source,
        FtSourceDigest? actualDigest,
        out string? error)
    {
        error = null;
        if (source.ExpectedDigest is not { } expected)
        {
            // No expected import-side digest provided (e.g., standalone engine invocation before FT-E04C).
            // Still ensure our own verification-side digest completed cleanly through EOF.
            if (actualDigest is null || !actualDigest.IsComplete)
            {
                error = $"Verification-side SHA-256 digest for '{source.FileName}' did not reach EOF cleanly.";
                return false;
            }

            return true;
        }

        if (!expected.IsComplete)
        {
            error = $"Import-side SHA-256 digest for '{source.FileName}' is marked incomplete and cannot be accepted as integrity evidence.";
            return false;
        }

        if (actualDigest is null || !actualDigest.IsComplete)
        {
            error = $"Verification-side SHA-256 digest for '{source.FileName}' is incomplete and cannot confirm source integrity.";
            return false;
        }

        if (expected.Scope != actualDigest.Scope)
        {
            error = $"Source digest scope mismatch for '{source.FileName}': expected {expected.Scope}, actual {actualDigest.Scope}.";
            return false;
        }

        if (!string.Equals(expected.ArchiveEntryName, actualDigest.ArchiveEntryName, StringComparison.Ordinal))
        {
            error = $"ZIP entry identity mismatch for '{source.FileName}': expected '{expected.ArchiveEntryName ?? "<none>"}', actual '{actualDigest.ArchiveEntryName ?? "<none>"}'.";
            return false;
        }

        if (expected.ByteCount != actualDigest.ByteCount)
        {
            error = $"Source byte-count mismatch for '{source.FileName}': expected {expected.ByteCount} bytes, actual {actualDigest.ByteCount} bytes.";
            return false;
        }

        if (!string.Equals(expected.Sha256Hex, actualDigest.Sha256Hex, StringComparison.Ordinal))
        {
            error = $"Source SHA-256 content mismatch for '{source.FileName}': file content changed between import and verification (same-length or in-place modification detected).";
            return false;
        }

        return true;
    }

    private static string FormatDouble(double value) =>
        value.ToString("G17", CultureInfo.InvariantCulture);

    private static void ReportProgressSafe(
        IProgress<FtImportVerificationProgress>? progress,
        FtImportVerificationProgress snapshot)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(snapshot);
        }
        catch
        {
            // Progress observer errors must never mask or corrupt verification results.
        }
    }
}
