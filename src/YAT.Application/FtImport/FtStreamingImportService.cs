using System.Diagnostics;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;

namespace YAT.Application.FtImport;

// FT-03.3 Streaming Import Engine.
// Streams all selected source files from an immutable FtPreparedImportPlan through DatalogRowParser
// into a single atomic Worksheet transaction via IAtomicWorksheetCreator / IRawDataRowWriter.
//
// Progress observer contract and limitations:
//   - Synchronous IProgress<FtImportProgress> observers: exceptions thrown during Report() are caught and isolated
//     (recorded as a single non-fatal Warning diagnostic with FtImportDiagnosticCode.ProgressObserverFailed)
//     so a faulty observer can neither abort an active transaction nor misreport a committed import as failed.
//   - Asynchronous Progress<FtImportProgress> (posting to a SynchronizationContext or ThreadPool): exceptions thrown
//     later on the captured target context occur asynchronously outside SafeReport and cannot be caught here.
//   - Reentrancy prohibition: observers MUST NOT synchronously re-enter project database or MainWindowSession
//     operations while callbacks run, as the session and database gates are held during streaming and commit.
public sealed class FtStreamingImportService
{
    private const long ProgressMinIntervalMs = 100;

    private static readonly FtImportVerificationResult DisabledVerificationResult = new(
        Status: FtImportVerificationStatus.Disabled,
        FailureKind: FtImportVerificationFailureKind.None,
        IsComplete: true,
        CheckedSourceFileCount: 0,
        Metrics: new FtImportVerificationMetrics(0, 0, 0, 0, 0, 0, 0, TimeSpan.Zero),
        TotalMismatchCount: 0,
        RepresentativeMismatches: Array.AsReadOnly(Array.Empty<FtImportVerificationMismatch>()),
        SourceParsingErrors: Array.AsReadOnly(Array.Empty<string>()),
        SourceIntegrityErrors: Array.AsReadOnly(Array.Empty<string>()),
        Limitations: FtImportVerificationResult.StandardLimitations,
        SummaryMessage: "Verification not enabled.");

    private readonly DatalogRowParser _parser;
    private readonly FtImportVerificationService _verifier;

    public FtStreamingImportService(DatalogRowParser? parser = null, FtImportVerificationService? verifier = null)
    {
        _parser = parser ?? new DatalogRowParser();
        _verifier = verifier ?? new FtImportVerificationService();
    }

    // Test-only hook for deterministic digest fault injection (e.g., missing/incomplete digest). Always null in production.
    internal Func<int, FtSourceDigest?, FtSourceDigest?>? DigestCaptureHook { get; set; }

    public Task<FtStreamingImportResult> ImportAsync(
        IAtomicWorksheetCreator worksheetCreator,
        Guid projectId,
        string worksheetName,
        FtPreparedImportPlan preparedPlan,
        IProgress<FtImportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool verifyImportedData = false,
        FtImportRecoveryMode recoveryMode = FtImportRecoveryMode.Strict)
    {
        ArgumentNullException.ThrowIfNull(worksheetCreator);
        return ImportCoreAsync(
            (name, columns, writeRows, verifyBeforeCommit, ct) =>
                verifyBeforeCommit is null
                    ? worksheetCreator.CreateWorksheetAsync(
                        new AtomicWorksheetCreateRequest(projectId, name, columns),
                        writeRows,
                        ct)
                    : worksheetCreator.CreateWorksheetAsync(
                        new AtomicWorksheetCreateRequest(projectId, name, columns),
                        writeRows,
                        verifyBeforeCommit,
                        ct),
            worksheetName,
            preparedPlan,
            progress,
            verifyImportedData,
            recoveryMode,
            cancellationToken);
    }

    public Task<FtStreamingImportResult> ImportAsync(
        Func<string, IReadOnlyList<WorksheetColumnDefinition>, Action<IRawDataRowWriter>, CancellationToken, Task<CreatedWorksheetResult>> createWorksheetAsync,
        string worksheetName,
        FtPreparedImportPlan preparedPlan,
        IProgress<FtImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(createWorksheetAsync);
        return ImportCoreAsync(
            (name, columns, writeRows, _, ct) => createWorksheetAsync(name, columns, writeRows, ct),
            worksheetName,
            preparedPlan,
            progress,
            verifyImportedData: false,
            FtImportRecoveryMode.Strict,
            cancellationToken);
    }

    public Task<FtStreamingImportResult> ImportAsync(
        Func<string, IReadOnlyList<WorksheetColumnDefinition>, Action<IRawDataRowWriter>, Action<IWorksheetVerificationReader, CancellationToken>?, CancellationToken, Task<CreatedWorksheetResult>> createWorksheetAsync,
        string worksheetName,
        FtPreparedImportPlan preparedPlan,
        IProgress<FtImportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool verifyImportedData = false,
        FtImportRecoveryMode recoveryMode = FtImportRecoveryMode.Strict)
    {
        ArgumentNullException.ThrowIfNull(createWorksheetAsync);
        return ImportCoreAsync(
            createWorksheetAsync,
            worksheetName,
            preparedPlan,
            progress,
            verifyImportedData,
            recoveryMode,
            cancellationToken);
    }

    private async Task<FtStreamingImportResult> ImportCoreAsync(
        Func<string, IReadOnlyList<WorksheetColumnDefinition>, Action<IRawDataRowWriter>, Action<IWorksheetVerificationReader, CancellationToken>?, CancellationToken, Task<CreatedWorksheetResult>> createWorksheetAsync,
        string worksheetName,
        FtPreparedImportPlan preparedPlan,
        IProgress<FtImportProgress>? progress,
        bool verifyImportedData,
        FtImportRecoveryMode recoveryMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createWorksheetAsync);
        ArgumentNullException.ThrowIfNull(preparedPlan);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<FtImportDiagnostic>();
        var warnings = new List<FtImportDiagnostic>();
        var observerWarningRecorded = false;

        void SafeReport(FtImportProgress snapshot)
        {
            if (progress is null)
            {
                return;
            }

            try
            {
                progress.Report(snapshot);
            }
            catch (Exception ex)
            {
                if (!observerWarningRecorded)
                {
                    observerWarningRecorded = true;
                    warnings.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Warning,
                        FtImportDiagnosticCode.ProgressObserverFailed,
                        $"Progress observer threw {ex.GetType().Name}: {ex.Message}"));
                }
            }
        }

        // 1. Pre-transaction validation (no database transaction acquired if invalid or stale).
        if (string.IsNullOrWhiteSpace(worksheetName))
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.WorksheetCreationFailed,
                "Worksheet name must not be empty."));
        }

        if (preparedPlan.Sources is null || preparedPlan.Sources.Count == 0)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.InvalidImportPlan,
                "Prepared import plan must contain at least one source file."));
        }

        if (preparedPlan.OutputColumns is null
            || preparedPlan.OutputColumns.Count != FtOutputSchemaColumns.MetadataColumns.Count + preparedPlan.SelectedMeasurementHeaders.Count)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.InvalidImportPlan,
                "Prepared import plan output column definitions do not match the selected measurement schema."));
        }

        if (errors.Count > 0)
        {
            return BuildFailure(errors, warnings);
        }

        var sources = preparedPlan.Sources!;
        var totalFiles = sources.Count;
        SafeReport(new FtImportProgress(FtImportProgressPhase.Validating, 0, totalFiles, null, 0, 0, 0));

        // Pre-build validated per-source column execution plans ordered explicitly by OutputWorksheetColumnIndex.
        var executionPlans = new FtSourceMeasurementColumnMapping[totalFiles][];
        for (var i = 0; i < totalFiles; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sources[i];

            if (!source.Structure.IsSuccess)
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Source '{source.SourceFile.FileName}' does not have a valid resolved structure. Rescan is required.",
                    SourcePath: source.SourceFile.SourcePath,
                    LotId: source.SourceFile.LotId,
                    TestStage: source.SourceFile.TestStage));
                continue;
            }

            if (recoveryMode == FtImportRecoveryMode.Strict &&
                !TryValidateSourceStamp(source, "before import", out var stampDiag))
            {
                errors.Add(stampDiag!);
                continue;
            }

            if (!TryBuildOrderedColumnPlan(source, preparedPlan.SelectedMeasurementHeaders.Count, out var orderedCols, out var mapDiag))
            {
                errors.Add(mapDiag!);
                continue;
            }

            executionPlans[i] = orderedCols!;
        }

        List<LotSpan>? lotSpans = null;
        if (recoveryMode == FtImportRecoveryMode.ExcludeAffectedLot &&
            !TryBuildContiguousLotSpans(sources, preparedPlan.ImportPlan.IgnoreFilenameCase, out lotSpans, out var lotSpanError))
        {
            errors.Add(lotSpanError!);
        }

        if (errors.Count > 0)
        {
            return BuildFailure(errors, warnings);
        }

        // Preserve any non-error diagnostics from the prepared plan.
        if (preparedPlan.Diagnostics is not null)
        {
            foreach (var diag in preparedPlan.Diagnostics)
            {
                if (diag.Severity != FtImportDiagnosticSeverity.Error)
                {
                    warnings.Add(diag);
                }
            }
        }

        // 2. Single atomic Worksheet transaction across all selected source files.
        long totalProcessed = 0;
        long totalRetained = 0;
        long totalFiltered = 0;
        var sourceSummaries = new List<FtSourceImportSummary>(totalFiles);
        var survivingSourceIndices = new List<int>(totalFiles);
        var excludedLots = new List<FtExcludedLotSummary>();
        var columnsExclusiveToExcludedLots = new List<string>();
        var capturedDigests = verifyImportedData ? new FtSourceDigest?[totalFiles] : null;
        FtImportVerificationResult? capturedVerificationResult = verifyImportedData ? null : DisabledVerificationResult;
        var lastProgressTick = Stopwatch.GetTimestamp();
        var minProgressTicks = Stopwatch.Frequency * ProgressMinIntervalMs / 1000;

        Action<IWorksheetVerificationReader, CancellationToken>? verifyBeforeCommit = null;
        if (verifyImportedData)
        {
            verifyBeforeCommit = (verificationReader, ct) =>
            {
                ct.ThrowIfCancellationRequested();

                // Verify every surviving source produced a complete import-side digest before running verification.
                var survivingCount = survivingSourceIndices.Count;
                var sourceInputs = new FtImportVerificationSourceInput[survivingCount];
                for (var s = 0; s < survivingCount; s++)
                {
                    var i = survivingSourceIndices[s];
                    var src = sources[i];
                    var digest = capturedDigests![i];
                    if (digest is null || !digest.IsComplete)
                    {
                        var reason = digest is null
                            ? $"Import-side SHA-256 digest is missing for source '{src.SourceFile.FileName}'."
                            : $"Import-side SHA-256 digest is incomplete for source '{src.SourceFile.FileName}'.";
                        capturedVerificationResult = new FtImportVerificationResult(
                            Status: FtImportVerificationStatus.Failed,
                            FailureKind: FtImportVerificationFailureKind.SourceIntegrityFailed,
                            IsComplete: false,
                            CheckedSourceFileCount: 0,
                            Metrics: new FtImportVerificationMetrics(0, 0, 0, 0, 0, 0, 0, TimeSpan.Zero),
                            TotalMismatchCount: 0,
                            RepresentativeMismatches: Array.AsReadOnly(Array.Empty<FtImportVerificationMismatch>()),
                            SourceParsingErrors: Array.AsReadOnly(Array.Empty<string>()),
                            SourceIntegrityErrors: Array.AsReadOnly([reason]),
                            Limitations: FtImportVerificationResult.StandardLimitations,
                            SummaryMessage: reason);
                        throw new FtImportAbortException(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Error,
                            FtImportDiagnosticCode.VerificationSourceIntegrityFailed,
                            reason,
                            SourcePath: src.SourceFile.SourcePath,
                            LotId: src.SourceFile.LotId,
                            TestStage: src.SourceFile.TestStage));
                    }

                    sourceInputs[s] = new FtImportVerificationSourceInput(
                        SourcePath: src.SourceFile.SourcePath,
                        FileName: src.SourceFile.FileName,
                        LotId: src.SourceFile.LotId,
                        TestStage: src.SourceFile.TestStage,
                        TestRole: src.SourceFile.TestRole,
                        RetestRound: src.SourceFile.RetestRound,
                        ExpectedFileStamp: src.FileStamp!,
                        ExpectedDigest: digest);
                }

                SafeReport(new FtImportProgress(
                    FtImportProgressPhase.Verifying,
                    0,
                    survivingCount,
                    null,
                    totalProcessed,
                    totalRetained,
                    totalFiltered));
                lastProgressTick = Stopwatch.GetTimestamp();

                IProgress<FtImportVerificationProgress>? verProgress = progress is null
                    ? null
                    : new InlineProgress<FtImportVerificationProgress>(vp =>
                    {
                        var now = Stopwatch.GetTimestamp();
                        if (now - lastProgressTick < minProgressTicks)
                        {
                            return;
                        }

                        lastProgressTick = now;
                        SafeReport(new FtImportProgress(
                            FtImportProgressPhase.Verifying,
                            vp.CurrentFileIndex,
                            vp.TotalFileCount,
                            vp.CurrentFileName,
                            totalProcessed,
                            totalRetained,
                            totalFiltered,
                            vp.VerifiedRowCount,
                            vp.CheckedMeasurementValueCount));
                    });

                var hasExcludedLots = excludedLots.Count > 0;
                var verificationRequest = new FtImportVerificationRequest(
                    ExpectedWorksheetName: worksheetName,
                    Profile: preparedPlan.ProfileSnapshot,
                    SelectedMeasurementIdentities: hasExcludedLots
                        ? preparedPlan.SelectedMeasurementHeaders
                        : (preparedPlan.RawUserSelectedMeasurements ?? preparedPlan.SelectedMeasurementHeaders),
                    ExternalHeaderMapping: preparedPlan.RawExternalHeaderMapping ?? ExternalHeaderMappingOptions.Disabled,
                    Sources: sourceInputs,
                    IsEnabled: true,
                    IgnoreFilenameCase: preparedPlan.ImportPlan.IgnoreFilenameCase,
                    ForceImport: preparedPlan.ImportPlan.ForceImport,
                    PreserveSelectedMeasurementOrderForRecoveredImport: hasExcludedLots);

                var verResult = _verifier.Verify(verificationRequest, verificationReader, verProgress, ct);
                capturedVerificationResult = verResult;

                if (verResult.Status == FtImportVerificationStatus.Cancelled)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new OperationCanceledException("Verification was cancelled before commit.", ct);
                }

                if (verResult.Status != FtImportVerificationStatus.Passed || !verResult.IsComplete)
                {
                    var code = verResult.Status == FtImportVerificationStatus.Mismatch
                        ? FtImportDiagnosticCode.VerificationMismatch
                        : verResult.FailureKind == FtImportVerificationFailureKind.SourceIntegrityFailed
                            ? FtImportDiagnosticCode.VerificationSourceIntegrityFailed
                            : FtImportDiagnosticCode.VerificationFailed;

                    throw new FtImportAbortException(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        code,
                        verResult.SummaryMessage));
                }

                // Post-verification pre-commit safety: recheck all surviving source stamps and cancellation before commit.
                foreach (var i in survivingSourceIndices)
                {
                    if (!TryValidateSourceStamp(sources[i], "after verification before commit", out var postVerStampDiag))
                    {
                        capturedVerificationResult = verResult with
                        {
                            Status = FtImportVerificationStatus.Failed,
                            FailureKind = FtImportVerificationFailureKind.SourceIntegrityFailed,
                            IsComplete = false,
                            SourceIntegrityErrors = Array.AsReadOnly(verResult.SourceIntegrityErrors.Append(postVerStampDiag!.Message).ToArray()),
                            SummaryMessage = postVerStampDiag.Message
                        };
                        throw new FtImportAbortException(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Error,
                            FtImportDiagnosticCode.VerificationSourceIntegrityFailed,
                            postVerStampDiag.Message,
                            SourcePath: postVerStampDiag.SourcePath,
                            LotId: postVerStampDiag.LotId,
                            TestStage: postVerStampDiag.TestStage));
                    }
                }

                ct.ThrowIfCancellationRequested();

                SafeReport(new FtImportProgress(
                    FtImportProgressPhase.Committing,
                    totalFiles,
                    totalFiles,
                    null,
                    totalProcessed,
                    totalRetained,
                    totalFiltered));
            };
        }

        CreatedWorksheetResult committedResult;
        try
        {
            committedResult = await createWorksheetAsync(
                worksheetName,
                preparedPlan.OutputColumns!,
                writer =>
                {
                    if (recoveryMode == FtImportRecoveryMode.Strict)
                    {
                        for (var i = 0; i < totalFiles; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            var source = sources[i];
                            var orderedCols = executionPlans[i];
                            var fileNumber = i + 1;

                            // Verify source file stamp immediately before opening this source.
                            if (!TryValidateSourceStamp(source, "before streaming", out var preStampDiag))
                            {
                                throw new FtImportAbortException(preStampDiag!);
                            }

                            SafeReport(new FtImportProgress(
                                FtImportProgressPhase.StreamingSource,
                                fileNumber,
                                totalFiles,
                                source.SourceFile.FileName,
                                totalProcessed,
                                totalRetained,
                                totalFiltered));
                            lastProgressTick = Stopwatch.GetTimestamp();

                            var lotId = source.SourceFile.LotId;
                            var testRoleText = FormatTestRole(source.SourceFile.TestRole);
                            var baseProcessed = totalProcessed;
                            var baseRetained = totalRetained;
                            var baseFiltered = totalFiltered;

                            IProgress<DatalogParseProgress>? parserProgress = progress is null
                                ? null
                                : new InlineProgress<DatalogParseProgress>(p =>
                                {
                                    var now = Stopwatch.GetTimestamp();
                                    if (now - lastProgressTick < minProgressTicks)
                                    {
                                        return;
                                    }

                                    lastProgressTick = now;
                                    var curProcessed = baseProcessed + p.ProcessedRowCount;
                                    var curRetained = baseRetained + p.RetainedRowCount;
                                    var curFiltered = baseFiltered + (p.ProcessedRowCount - p.RetainedRowCount);
                                    SafeReport(new FtImportProgress(
                                        FtImportProgressPhase.StreamingSource,
                                        fileNumber,
                                        totalFiles,
                                        source.SourceFile.FileName,
                                        curProcessed,
                                        curRetained,
                                        curFiltered));
                                });

                            var parseResult = StreamSingleSource(
                                writer,
                                source,
                                orderedCols,
                                preparedPlan.ProfileSnapshot,
                                preparedPlan.SelectedMeasurementHeaders,
                                lotId,
                                testRoleText,
                                parserProgress,
                                verifyImportedData,
                                cancellationToken);

                            // Explicitly fail and roll back on any unsuccessful parser result.
                            if (!parseResult.IsSuccess)
                            {
                                var parseDiag = parseResult.Diagnostics.Count > 0 ? parseResult.Diagnostics[0] : null;
                                var rowPart = parseDiag?.SourceRowNumber is { } r ? $" (row {r})" : string.Empty;
                                var colPart = !string.IsNullOrEmpty(parseDiag?.ColumnHeader) ? $" [column '{parseDiag.ColumnHeader}']" : string.Empty;
                                var msg = $"Source '{source.SourceFile.FileName}'{rowPart}{colPart}: {parseDiag?.Message ?? "Datalog row parsing failed."}";
                                var diagCode = parseDiag?.Code switch
                                {
                                    DatalogParseErrorCode.InvalidStructure => FtImportDiagnosticCode.SourceFileStaleOrMissing,
                                    DatalogParseErrorCode.RecordTooLarge => FtImportDiagnosticCode.RecordTooLarge,
                                    _ => FtImportDiagnosticCode.RowParseFailed
                                };
                                throw new FtImportAbortException(new FtImportDiagnostic(
                                    FtImportDiagnosticSeverity.Error,
                                    diagCode,
                                    msg,
                                    SourcePath: source.SourceFile.SourcePath,
                                    LotId: source.SourceFile.LotId,
                                    TestStage: source.SourceFile.TestStage));
                            }

                            // Verify source file stamp immediately after streaming this source.
                            if (!TryValidateSourceStamp(source, "after streaming", out var postStampDiag))
                            {
                                throw new FtImportAbortException(postStampDiag!);
                            }

                            if (verifyImportedData)
                            {
                                var captured = DigestCaptureHook is not null
                                    ? DigestCaptureHook(i, parseResult.SourceDigest)
                                    : parseResult.SourceDigest;
                                capturedDigests![i] = captured;
                            }

                            var sourceFiltered = parseResult.ProcessedRowCount - parseResult.RetainedRowCount;
                            totalProcessed += parseResult.ProcessedRowCount;
                            totalRetained += parseResult.RetainedRowCount;
                            totalFiltered += sourceFiltered;

                            survivingSourceIndices.Add(i);
                            sourceSummaries.Add(new FtSourceImportSummary(
                                source.SourceFile,
                                parseResult.ProcessedRowCount,
                                parseResult.RetainedRowCount,
                                sourceFiltered));
                        }
                    }
                    else
                    {
                        if (writer is not ILotScopedRawDataRowWriter lotWriter)
                        {
                            throw new InvalidOperationException(
                                "Lot-level import recovery requires an ILotScopedRawDataRowWriter implementation.");
                        }

                        var spans = lotSpans!;
                        for (var spanIdx = 0; spanIdx < spans.Count; spanIdx++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var span = spans[spanIdx];
                            lotWriter.BeginLot();

                            long lotProcessed = 0;
                            long lotRetained = 0;
                            long lotFiltered = 0;
                            var lotSummaries = new List<FtSourceImportSummary>(span.Count);
                            var lotDigests = verifyImportedData
                                ? new List<(int SourceIndex, FtSourceDigest? Digest)>(span.Count)
                                : null;
                            FtExcludedLotSummary? lotFailure = null;

                            for (var offset = 0; offset < span.Count; offset++)
                            {
                                cancellationToken.ThrowIfCancellationRequested();

                                var i = span.StartIndex + offset;
                                var source = sources[i];
                                var orderedCols = executionPlans[i];
                                var fileNumber = i + 1;

                                if (!TryValidateSourceStamp(source, "before streaming", out var preStampDiag))
                                {
                                    lotFailure = BuildExcludedLotSummary(
                                        span,
                                        sources,
                                        source,
                                        FtImportFailurePhase.Streaming,
                                        FtImportDiagnosticCode.SourceFileStaleOrMissing,
                                        sourceRowNumber: null,
                                        columnHeader: null,
                                        reason: FtImportDiagnosticSanitizer.SanitizeReason(
                                            preStampDiag!.Message,
                                            source.SourceFile.SourcePath,
                                            source.SourceFile.FileName));
                                    break;
                                }

                                SafeReport(new FtImportProgress(
                                    FtImportProgressPhase.StreamingSource,
                                    fileNumber,
                                    totalFiles,
                                    source.SourceFile.FileName,
                                    totalProcessed + lotProcessed,
                                    totalRetained + lotRetained,
                                    totalFiltered + lotFiltered));
                                lastProgressTick = Stopwatch.GetTimestamp();

                                var lotId = source.SourceFile.LotId;
                                var testRoleText = FormatTestRole(source.SourceFile.TestRole);
                                var baseProcessed = totalProcessed + lotProcessed;
                                var baseRetained = totalRetained + lotRetained;
                                var baseFiltered = totalFiltered + lotFiltered;

                                IProgress<DatalogParseProgress>? parserProgress = progress is null
                                    ? null
                                    : new InlineProgress<DatalogParseProgress>(p =>
                                    {
                                        var now = Stopwatch.GetTimestamp();
                                        if (now - lastProgressTick < minProgressTicks)
                                        {
                                            return;
                                        }

                                        lastProgressTick = now;
                                        var curProcessed = baseProcessed + p.ProcessedRowCount;
                                        var curRetained = baseRetained + p.RetainedRowCount;
                                        var curFiltered = baseFiltered + (p.ProcessedRowCount - p.RetainedRowCount);
                                        SafeReport(new FtImportProgress(
                                            FtImportProgressPhase.StreamingSource,
                                            fileNumber,
                                            totalFiles,
                                            source.SourceFile.FileName,
                                            curProcessed,
                                            curRetained,
                                            curFiltered));
                                    });

                                var parseResult = StreamSingleSource(
                                    writer,
                                    source,
                                    orderedCols,
                                    preparedPlan.ProfileSnapshot,
                                    preparedPlan.SelectedMeasurementHeaders,
                                    lotId,
                                    testRoleText,
                                    parserProgress,
                                    verifyImportedData,
                                    cancellationToken);

                                if (!parseResult.IsSuccess)
                                {
                                    var parseDiag = parseResult.Diagnostics.Count > 0 ? parseResult.Diagnostics[0] : null;
                                    if (!TryClassifyRecoverableParseFailure(parseDiag, out var recoverableCode))
                                    {
                                        var rowPart = parseDiag?.SourceRowNumber is { } r ? $" (row {r})" : string.Empty;
                                        var colPart = !string.IsNullOrEmpty(parseDiag?.ColumnHeader) ? $" [column '{parseDiag.ColumnHeader}']" : string.Empty;
                                        var fatalMsg = $"Source '{source.SourceFile.FileName}'{rowPart}{colPart}: {parseDiag?.Message ?? "Datalog row parsing failed."}";
                                        throw new FtImportAbortException(new FtImportDiagnostic(
                                            FtImportDiagnosticSeverity.Error,
                                            FtImportDiagnosticCode.RowParseFailed,
                                            fatalMsg,
                                            SourcePath: source.SourceFile.SourcePath,
                                            LotId: source.SourceFile.LotId,
                                            TestStage: source.SourceFile.TestStage));
                                    }

                                    lotFailure = BuildExcludedLotSummary(
                                        span,
                                        sources,
                                        source,
                                        FtImportFailurePhase.Streaming,
                                        recoverableCode,
                                        sourceRowNumber: parseDiag?.SourceRowNumber,
                                        columnHeader: parseDiag?.ColumnHeader,
                                        reason: BuildSafeRecoverableReason(parseDiag, source.SourceFile.SourcePath, source.SourceFile.FileName));
                                    break;
                                }

                                if (!TryValidateSourceStamp(source, "after streaming", out var postStampDiag))
                                {
                                    lotFailure = BuildExcludedLotSummary(
                                        span,
                                        sources,
                                        source,
                                        FtImportFailurePhase.Streaming,
                                        FtImportDiagnosticCode.SourceFileStaleOrMissing,
                                        sourceRowNumber: null,
                                        columnHeader: null,
                                        reason: FtImportDiagnosticSanitizer.SanitizeReason(
                                            postStampDiag!.Message,
                                            source.SourceFile.SourcePath,
                                            source.SourceFile.FileName));
                                    break;
                                }

                                if (verifyImportedData)
                                {
                                    var captured = DigestCaptureHook is not null
                                        ? DigestCaptureHook(i, parseResult.SourceDigest)
                                        : parseResult.SourceDigest;
                                    lotDigests!.Add((i, captured));
                                }

                                var sourceFiltered = parseResult.ProcessedRowCount - parseResult.RetainedRowCount;
                                lotProcessed += parseResult.ProcessedRowCount;
                                lotRetained += parseResult.RetainedRowCount;
                                lotFiltered += sourceFiltered;

                                lotSummaries.Add(new FtSourceImportSummary(
                                    source.SourceFile,
                                    parseResult.ProcessedRowCount,
                                    parseResult.RetainedRowCount,
                                    sourceFiltered));
                            }

                            if (lotFailure is not null)
                            {
                                // Discard all rows already written for this Lot; any cleanup/DB failure propagates as fatal.
                                lotWriter.DiscardLot();
                                excludedLots.Add(lotFailure);

                                var rowSuffix = lotFailure.SourceRowNumber is { } r ? $" at row {r}" : string.Empty;
                                var colSuffix = !string.IsNullOrEmpty(lotFailure.ColumnHeader) ? $" [column '{lotFailure.ColumnHeader}']" : string.Empty;
                                var stageSuffix = !string.IsNullOrEmpty(lotFailure.TestStage) ? $" ({lotFailure.TestStage})" : string.Empty;
                                warnings.Add(new FtImportDiagnostic(
                                    FtImportDiagnosticSeverity.Warning,
                                    FtImportDiagnosticCode.LotExcludedDuringRecovery,
                                    $"Lot '{lotFailure.LotId}'{stageSuffix} was excluded during streaming due to '{lotFailure.TriggerFileName}'{rowSuffix}{colSuffix}: {lotFailure.Reason}",
                                    LotId: lotFailure.LotId,
                                    TestStage: lotFailure.TestStage));
                            }
                            else
                            {
                                lotWriter.CommitLot();
                                for (var offset = 0; offset < span.Count; offset++)
                                {
                                    survivingSourceIndices.Add(span.StartIndex + offset);
                                }

                                totalProcessed += lotProcessed;
                                totalRetained += lotRetained;
                                totalFiltered += lotFiltered;
                                sourceSummaries.AddRange(lotSummaries);
                                if (verifyImportedData && lotDigests is not null)
                                {
                                    foreach (var (idx, digest) in lotDigests)
                                    {
                                        capturedDigests![idx] = digest;
                                    }
                                }
                            }
                        }

                        if (survivingSourceIndices.Count == 0)
                        {
                            throw new FtImportAbortException(new FtImportDiagnostic(
                                FtImportDiagnosticSeverity.Error,
                                FtImportDiagnosticCode.AllLotsExcluded,
                                $"All {excludedLots.Count} Lot(s) were excluded due to source errors during streaming; no Worksheet was created."));
                        }

                        if (excludedLots.Count > 0)
                        {
                            columnsExclusiveToExcludedLots.AddRange(ComputeColumnsExclusiveToExcludedLots(
                                preparedPlan.SelectedMeasurementHeaders,
                                executionPlans,
                                survivingSourceIndices));
                            if (columnsExclusiveToExcludedLots.Count > 0)
                            {
                                warnings.Add(new FtImportDiagnostic(
                                    FtImportDiagnosticSeverity.Warning,
                                    FtImportDiagnosticCode.ColumnsExclusiveToExcludedLots,
                                    $"{columnsExclusiveToExcludedLots.Count} selected measurement column(s) were supplied exclusively by excluded Lot(s) and are retained with 0.0 fill values."));
                            }
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    // Reject zero total retained rows without creating an empty FT Worksheet.
                    if (totalRetained == 0)
                    {
                        throw new FtImportAbortException(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Error,
                            FtImportDiagnosticCode.ZeroRetainedRows,
                            "No datalog rows were retained after applying FT/RT Bin filtering; no Worksheet was created."));
                    }

                    // Final source stamp verification before producer completion and transaction commit (surviving sources only).
                    for (var s = 0; s < survivingSourceIndices.Count; s++)
                    {
                        var i = survivingSourceIndices[s];
                        if (!TryValidateSourceStamp(sources[i], "before commit", out var finalStampDiag))
                        {
                            throw new FtImportAbortException(finalStampDiag!);
                        }
                    }

                    // Streaming completed; if verification is disabled, transaction is about to commit.
                    if (!verifyImportedData)
                    {
                        SafeReport(new FtImportProgress(
                            FtImportProgressPhase.Committing,
                            totalFiles,
                            totalFiles,
                            null,
                            totalProcessed,
                            totalRetained,
                            totalFiltered));
                    }
                },
                verifyBeforeCommit,
                cancellationToken);
        }
        catch (FtImportAbortException ex)
        {
            errors.Add(ex.Diagnostic);
            return BuildFailure(errors, warnings, capturedVerificationResult, excludedLots, columnsExclusiveToExcludedLots);
        }
        catch (ValidationException ex)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.WorksheetCreationFailed,
                ex.Message));
            return BuildFailure(errors, warnings, capturedVerificationResult, excludedLots, columnsExclusiveToExcludedLots);
        }

        // 3. Post-commit boundary: transaction is durably committed.
        // Always return the committed result even if cancellation or progress observer errors occur here.
        SafeReport(new FtImportProgress(
            FtImportProgressPhase.Completed,
            totalFiles,
            totalFiles,
            null,
            totalProcessed,
            totalRetained,
            totalFiltered));

        var warningSnapshot = Array.AsReadOnly(warnings.ToArray());
        var excludedSnapshot = Array.AsReadOnly(excludedLots.ToArray());
        var exclusiveColumnsSnapshot = Array.AsReadOnly(columnsExclusiveToExcludedLots.ToArray());
        var outcomeStatus = excludedLots.Count > 0
            ? FtImportOutcomeStatus.SucceededWithExcludedLots
            : FtImportOutcomeStatus.Succeeded;
        return new FtStreamingImportResult(
            IsSuccess: true,
            Worksheet: committedResult.Worksheet,
            Columns: Array.AsReadOnly(committedResult.Columns.ToArray()),
            TotalProcessedRowCount: totalProcessed,
            TotalRetainedRowCount: totalRetained,
            TotalFilteredRowCount: totalFiltered,
            SourceSummaries: Array.AsReadOnly(sourceSummaries.ToArray()),
            Errors: Array.AsReadOnly(Array.Empty<FtImportDiagnostic>()),
            Warnings: warningSnapshot,
            AllDiagnostics: warningSnapshot,
            VerificationResult: capturedVerificationResult,
            OutcomeStatus: outcomeStatus,
            ExcludedLots: excludedSnapshot,
            ColumnsExclusiveToExcludedLots: exclusiveColumnsSnapshot);
    }

    // Best-effort source stamp check (Length + LastWriteTimeUtc).
    // FT-05A-R01: same-length/same-timestamp data-only mutations may remain undetected without full-file hashing;
    // source files must remain unchanged during import. Header consistency is additionally verified during streaming.
    private static bool TryValidateSourceStamp(
        FtPreparedSourceFile source,
        string stageLabel,
        out FtImportDiagnostic? error)
    {
        error = null;
        var expected = source.FileStamp;
        if (expected is null)
        {
            error = new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.SourceFileStaleOrMissing,
                $"Source '{source.SourceFile.FileName}' is missing a prepared file stamp ({stageLabel}). Rescan the selected files before importing.",
                SourcePath: source.SourceFile.SourcePath,
                LotId: source.SourceFile.LotId,
                TestStage: source.SourceFile.TestStage);
            return false;
        }

        try
        {
            var info = new FileInfo(source.SourceFile.SourcePath);
            if (!info.Exists)
            {
                error = new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.SourceFileStaleOrMissing,
                    $"Source '{source.SourceFile.FileName}' was not found ({stageLabel}). Rescan the selected files before importing.",
                    SourcePath: source.SourceFile.SourcePath,
                    LotId: source.SourceFile.LotId,
                    TestStage: source.SourceFile.TestStage);
                return false;
            }

            var current = new FtSourceFileStamp(info.Length, info.LastWriteTimeUtc);
            if (current != expected)
            {
                error = new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.SourceFileStaleOrMissing,
                    $"Source '{source.SourceFile.FileName}' changed on disk since schema preparation ({stageLabel}). Rescan the selected files before importing.",
                    SourcePath: source.SourceFile.SourcePath,
                    LotId: source.SourceFile.LotId,
                    TestStage: source.SourceFile.TestStage);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.SourceFileStaleOrMissing,
                $"Source '{source.SourceFile.FileName}' is inaccessible ({stageLabel}): {ex.Message}. Rescan the selected files before importing.",
                SourcePath: source.SourceFile.SourcePath,
                LotId: source.SourceFile.LotId,
                TestStage: source.SourceFile.TestStage);
            return false;
        }
    }

    private static bool TryBuildOrderedColumnPlan(
        FtPreparedSourceFile source,
        int expectedMeasurementCount,
        out FtSourceMeasurementColumnMapping[]? ordered,
        out FtImportDiagnostic? error)
    {
        ordered = null;
        error = null;

        var cols = source.MeasurementMapping.Columns;
        if (cols.Count != expectedMeasurementCount)
        {
            error = new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.InvalidImportPlan,
                $"Source '{source.SourceFile.FileName}' measurement mapping count ({cols.Count}) does not match selected measurement count ({expectedMeasurementCount}).",
                SourcePath: source.SourceFile.SourcePath,
                LotId: source.SourceFile.LotId,
                TestStage: source.SourceFile.TestStage);
            return false;
        }

        var metadataOffset = FtOutputSchemaColumns.MetadataColumns.Count;
        var result = new FtSourceMeasurementColumnMapping[expectedMeasurementCount];
        var filled = new bool[expectedMeasurementCount];

        for (var i = 0; i < cols.Count; i++)
        {
            var col = cols[i];
            var slot = col.OutputWorksheetColumnIndex - metadataOffset;
            if (slot < 0 || slot >= expectedMeasurementCount || filled[slot])
            {
                error = new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Source '{source.SourceFile.FileName}' has an invalid or duplicate OutputWorksheetColumnIndex ({col.OutputWorksheetColumnIndex}) for header '{col.Header}'.",
                    SourcePath: source.SourceFile.SourcePath,
                    LotId: source.SourceFile.LotId,
                    TestStage: source.SourceFile.TestStage);
                return false;
            }

            if (col.ParserMeasurementIndex < 0 || col.ParserMeasurementIndex >= expectedMeasurementCount)
            {
                error = new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Source '{source.SourceFile.FileName}' has an out-of-range ParserMeasurementIndex ({col.ParserMeasurementIndex}) for header '{col.Header}'.",
                    SourcePath: source.SourceFile.SourcePath,
                    LotId: source.SourceFile.LotId,
                    TestStage: source.SourceFile.TestStage);
                return false;
            }

            filled[slot] = true;
            result[slot] = col;
        }

        ordered = result;
        return true;
    }

    private DatalogParseResult StreamSingleSource(
        IRawDataRowWriter writer,
        FtPreparedSourceFile source,
        FtSourceMeasurementColumnMapping[] orderedCols,
        ImportProfile profileSnapshot,
        IReadOnlyList<string> selectedMeasurementHeaders,
        string lotId,
        string testRoleText,
        IProgress<DatalogParseProgress>? parserProgress,
        bool verifyImportedData,
        CancellationToken cancellationToken)
    {
        return _parser.ParseFile(
            filePath: source.SourceFile.SourcePath,
            profile: profileSnapshot,
            structure: source.Structure,
            selectedHeaders: selectedMeasurementHeaders,
            onRow: row =>
            {
                writer.BeginRow();
                writer.WriteString(lotId);
                writer.WriteString(row.Bin);
                if (row.Site is null)
                {
                    writer.WriteNull();
                }
                else
                {
                    writer.WriteString(row.Site);
                }

                writer.WriteString(testRoleText);

                var measurements = row.Measurements.Span;
                for (var c = 0; c < orderedCols.Length; c++)
                {
                    var col = orderedCols[c];
                    if (col.Presence == FtSourceMeasurementColumnPresence.AbsentFromSource)
                    {
                        writer.WriteDouble(0.0);
                    }
                    else
                    {
                        var value = measurements[col.ParserMeasurementIndex];
                        if (value.HasValue)
                        {
                            writer.WriteDouble(value.Value);
                        }
                        else
                        {
                            writer.WriteNull();
                        }
                    }
                }

                writer.EndRow();
            },
            includeBin: source.BinRetentionPolicy.IncludeBinPredicate,
            progress: parserProgress,
            cancellationToken: cancellationToken,
            maxDataRows: null,
            captureSourceDigest: verifyImportedData);
    }

    private static string FormatTestRole(FtTestRole role) => role switch
    {
        FtTestRole.Original => "Original",
        FtTestRole.Retest => "Retest",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported FT test role.")
    };

    private static bool TryBuildContiguousLotSpans(
        IReadOnlyList<FtPreparedSourceFile> sources,
        bool ignoreFilenameCase,
        out List<LotSpan>? spans,
        out FtImportDiagnostic? error)
    {
        spans = new List<LotSpan>();
        error = null;
        var comparison = ignoreFilenameCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var seen = new HashSet<(string LotId, string TestStage)>(
            ignoreFilenameCase ? CanonicalLotKeyComparer.OrdinalIgnoreCase : CanonicalLotKeyComparer.Ordinal);

        var i = 0;
        while (i < sources.Count)
        {
            var lotId = sources[i].SourceFile.LotId;
            var testStage = sources[i].SourceFile.TestStage ?? string.Empty;
            var key = (lotId, testStage);
            if (!seen.Add(key))
            {
                error = new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Sources for Lot '{lotId}' ({testStage}) are not contiguous in the prepared import plan; per-Lot recovery requires contiguous Lot boundaries.",
                    LotId: lotId,
                    TestStage: testStage);
                spans = null;
                return false;
            }

            var start = i;
            i++;
            while (i < sources.Count &&
                   string.Equals(sources[i].SourceFile.LotId, lotId, comparison) &&
                   string.Equals(sources[i].SourceFile.TestStage ?? string.Empty, testStage, comparison))
            {
                i++;
            }

            spans.Add(new LotSpan(lotId, testStage, start, i - start));
        }

        return true;
    }

    private sealed class CanonicalLotKeyComparer(StringComparer stringComparer)
        : IEqualityComparer<(string LotId, string TestStage)>
    {
        public static readonly CanonicalLotKeyComparer Ordinal = new(StringComparer.Ordinal);
        public static readonly CanonicalLotKeyComparer OrdinalIgnoreCase = new(StringComparer.OrdinalIgnoreCase);

        public bool Equals((string LotId, string TestStage) x, (string LotId, string TestStage) y) =>
            stringComparer.Equals(x.LotId, y.LotId) && stringComparer.Equals(x.TestStage, y.TestStage);

        public int GetHashCode((string LotId, string TestStage) obj) =>
            HashCode.Combine(stringComparer.GetHashCode(obj.LotId), stringComparer.GetHashCode(obj.TestStage));
    }

    private static bool TryClassifyRecoverableParseFailure(
        DatalogParseDiagnostic? parseDiag,
        out FtImportDiagnosticCode diagnosticCode)
    {
        if (parseDiag is null)
        {
            diagnosticCode = FtImportDiagnosticCode.RowParseFailed;
            return false;
        }

        switch (parseDiag.Code)
        {
            case DatalogParseErrorCode.RecordTooLarge:
                diagnosticCode = FtImportDiagnosticCode.RecordTooLarge;
                return true;
            case DatalogParseErrorCode.InvalidStructure:
                diagnosticCode = FtImportDiagnosticCode.SourceFileStaleOrMissing;
                return true;
            case DatalogParseErrorCode.CorruptInput:
            case DatalogParseErrorCode.InvalidEncoding:
            case DatalogParseErrorCode.UnsupportedQuotedField:
            case DatalogParseErrorCode.InvalidRecordWidth:
            case DatalogParseErrorCode.InvalidCompositeField:
            case DatalogParseErrorCode.MissingRequiredBin:
            case DatalogParseErrorCode.MissingValueRejected:
            case DatalogParseErrorCode.InvalidNumericValue:
            case DatalogParseErrorCode.NumericOverflow:
                diagnosticCode = FtImportDiagnosticCode.RowParseFailed;
                return true;
            case DatalogParseErrorCode.InvalidProfile:
            case DatalogParseErrorCode.InvalidColumnMapping:
            case DatalogParseErrorCode.Cancelled:
            default:
                diagnosticCode = FtImportDiagnosticCode.RowParseFailed;
                return false;
        }
    }

    private static string BuildSafeRecoverableReason(
        DatalogParseDiagnostic? parseDiag,
        string sourcePath,
        string fileName)
    {
        if (parseDiag is null)
        {
            return "Source datalog row parsing failed.";
        }

        return parseDiag.Code switch
        {
            DatalogParseErrorCode.RecordTooLarge =>
                FtImportDiagnosticSanitizer.SanitizeReason(parseDiag.Message, sourcePath, fileName),
            DatalogParseErrorCode.InvalidEncoding =>
                "Source file contains invalid character encoding.",
            DatalogParseErrorCode.CorruptInput =>
                "Source file could not be read or archive is corrupt.",
            DatalogParseErrorCode.InvalidStructure =>
                "Source file structure or headers changed or became invalid during streaming.",
            DatalogParseErrorCode.UnsupportedQuotedField =>
                "Source row contains an unsupported quoted field.",
            DatalogParseErrorCode.InvalidRecordWidth =>
                "Source row does not have the expected number of columns.",
            DatalogParseErrorCode.InvalidCompositeField =>
                "Source row contains an invalid composite field.",
            DatalogParseErrorCode.MissingRequiredBin =>
                "Source row is missing a required Bin value.",
            DatalogParseErrorCode.MissingValueRejected =>
                "Source row contains a missing measurement value rejected by the profile.",
            DatalogParseErrorCode.InvalidNumericValue =>
                "Source row contains a non-numeric measurement value rejected by the profile.",
            DatalogParseErrorCode.NumericOverflow =>
                "Source row contains a numeric measurement value that overflows double precision.",
            _ => FtImportDiagnosticSanitizer.SanitizeReason(parseDiag.Message, sourcePath, fileName)
        };
    }

    private static FtExcludedLotSummary BuildExcludedLotSummary(
        LotSpan span,
        IReadOnlyList<FtPreparedSourceFile> sources,
        FtPreparedSourceFile triggerSource,
        FtImportFailurePhase phase,
        FtImportDiagnosticCode errorCode,
        int? sourceRowNumber,
        string? columnHeader,
        string reason)
    {
        var affectedFiles = new string[span.Count];
        for (var offset = 0; offset < span.Count; offset++)
        {
            affectedFiles[offset] = sources[span.StartIndex + offset].SourceFile.FileName;
        }

        return new FtExcludedLotSummary(
            LotId: span.LotId,
            TestStage: span.TestStage,
            Phase: phase,
            TriggerFileName: triggerSource.SourceFile.FileName,
            AffectedFileNames: Array.AsReadOnly(affectedFiles),
            SourceRowNumber: sourceRowNumber,
            ColumnHeader: columnHeader,
            ErrorCode: errorCode,
            Reason: reason);
    }

    private static List<string> ComputeColumnsExclusiveToExcludedLots(
        IReadOnlyList<string> selectedMeasurementHeaders,
        FtSourceMeasurementColumnMapping[][] executionPlans,
        List<int> survivingSourceIndices)
    {
        var colCount = selectedMeasurementHeaders.Count;
        var survivingPresent = new bool[colCount];
        var excludedPresent = new bool[colCount];
        var survivingSet = new HashSet<int>(survivingSourceIndices);

        for (var i = 0; i < executionPlans.Length; i++)
        {
            var isSurviving = survivingSet.Contains(i);
            var cols = executionPlans[i];
            for (var c = 0; c < colCount; c++)
            {
                if (cols[c].Presence == FtSourceMeasurementColumnPresence.PresentInSource)
                {
                    if (isSurviving)
                    {
                        survivingPresent[c] = true;
                    }
                    else
                    {
                        excludedPresent[c] = true;
                    }
                }
            }
        }

        var exclusive = new List<string>();
        for (var c = 0; c < colCount; c++)
        {
            if (!survivingPresent[c] && excludedPresent[c])
            {
                exclusive.Add(selectedMeasurementHeaders[c]);
            }
        }

        return exclusive;
    }

    private static FtStreamingImportResult BuildFailure(
        List<FtImportDiagnostic> errors,
        List<FtImportDiagnostic> warnings,
        FtImportVerificationResult? verificationResult = null,
        List<FtExcludedLotSummary>? excludedLots = null,
        List<string>? columnsExclusiveToExcludedLots = null)
    {
        var errArr = Array.AsReadOnly(errors.ToArray());
        var warnArr = Array.AsReadOnly(warnings.ToArray());
        var all = new List<FtImportDiagnostic>(errors.Count + warnings.Count);
        all.AddRange(errors);
        all.AddRange(warnings);
        return new FtStreamingImportResult(
            IsSuccess: false,
            Worksheet: null,
            Columns: Array.AsReadOnly(Array.Empty<WorksheetColumn>()),
            TotalProcessedRowCount: 0,
            TotalRetainedRowCount: 0,
            TotalFilteredRowCount: 0,
            SourceSummaries: Array.AsReadOnly(Array.Empty<FtSourceImportSummary>()),
            Errors: errArr,
            Warnings: warnArr,
            AllDiagnostics: Array.AsReadOnly(all.ToArray()),
            VerificationResult: verificationResult,
            OutcomeStatus: FtImportOutcomeStatus.Failed,
            ExcludedLots: excludedLots is { Count: > 0 }
                ? Array.AsReadOnly(excludedLots.ToArray())
                : Array.AsReadOnly(Array.Empty<FtExcludedLotSummary>()),
            ColumnsExclusiveToExcludedLots: columnsExclusiveToExcludedLots is { Count: > 0 }
                ? Array.AsReadOnly(columnsExclusiveToExcludedLots.ToArray())
                : Array.AsReadOnly(Array.Empty<string>()));
    }

    private readonly record struct LotSpan(string LotId, string TestStage, int StartIndex, int Count);

    private sealed class FtImportAbortException(FtImportDiagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public FtImportDiagnostic Diagnostic { get; } = diagnostic;
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
