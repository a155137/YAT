using YAT.Application.Abstractions.Persistence;
using YAT.Application.ImportProfiles;
using YAT.Domain.Enums;

namespace YAT.Application.FtImport;

// Orchestrates FT-03.2 multi-file structure scanning, Multi-Lot Union Schema construction,
// per-file measurement column mapping, and FT/RT Bin retention policy resolution.
// Reuses DatalogStreamOpener, DatalogStructureScanner, and DatalogRowParser without creating a second parser.
public sealed class FtSchemaPreparationService
{
    private readonly DatalogStreamOpener _opener;
    private readonly DatalogStructureScanner _scanner;
    private readonly ImportProfileValidator _validator;

    public FtSchemaPreparationService(
        DatalogStreamOpener? opener = null,
        DatalogStructureScanner? scanner = null,
        ImportProfileValidator? validator = null)
    {
        _opener = opener ?? new DatalogStreamOpener();
        _scanner = scanner ?? new DatalogStructureScanner();
        _validator = validator ?? new ImportProfileValidator();
    }

    public FtSchemaScanResult ScanUnionSchema(
        FtImportPlan importPlan,
        CancellationToken cancellationToken = default) =>
        ScanUnionSchema(importPlan, FtImportRecoveryMode.Strict, cancellationToken);

    public FtSchemaScanResult ScanUnionSchema(
        FtImportPlan importPlan,
        FtImportRecoveryMode recoveryMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(importPlan);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<FtImportDiagnostic>();
        var warnings = new List<FtImportDiagnostic>();
        var excludedLots = new List<FtExcludedLotSummary>();

        var planSnapshot = CloneImportPlan(importPlan);
        var profileSnapshot = planSnapshot.ProfileSnapshot;

        ValidateProfile(profileSnapshot, errors);
        ValidateImportPlanInvariants(planSnapshot, errors);

        if (planSnapshot.Diagnostics is not null)
        {
            foreach (var diag in planSnapshot.Diagnostics)
            {
                if (diag.Severity == FtImportDiagnosticSeverity.Error)
                {
                    errors.Add(diag);
                }
                else
                {
                    warnings.Add(diag);
                }
            }
        }

        if (errors.Count > 0)
        {
            return BuildScanFailure(errors, warnings);
        }

        var scannedFiles = new List<FtScannedSourceFile>(planSnapshot.OrderedFiles.Count);
        var unionHeaders = new List<string>();
        var unionHeaderSet = new HashSet<string>(StringComparer.Ordinal);
        var survivingLots = new List<FtPlannedLot>(planSnapshot.Lots.Count);

        if (recoveryMode == FtImportRecoveryMode.ExcludeAffectedLot)
        {
            foreach (var lot in planSnapshot.Lots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lotScanned = new List<FtScannedSourceFile>(lot.OrderedFiles.Count);
                var lotWarnings = new List<FtImportDiagnostic>();
                FtExcludedLotSummary? lotFailure = null;

                foreach (var file in lot.OrderedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var stampBefore = TryCaptureFileStamp(file.SourcePath);
                    try
                    {
                        DatalogStructureScanResult scanResult;
                        string? archiveEntryName;
                        using (var opened = _opener.Open(file.SourcePath, cancellationToken))
                        {
                            archiveEntryName = opened.ArchiveEntryName;
                            scanResult = _scanner.Scan(profileSnapshot, opened.Reader, cancellationToken);
                        }

                        var stampAfter = TryCaptureFileStamp(file.SourcePath);
                        if (stampBefore is null || stampAfter is null || stampBefore != stampAfter)
                        {
                            var reason = $"Source '{file.FileName}' changed or became inaccessible while scanning its structure.";
                            lotFailure = new FtExcludedLotSummary(
                                lot.LotId,
                                lot.TestStage,
                                FtImportFailurePhase.StructureScan,
                                file.FileName,
                                Array.AsReadOnly(lot.OrderedFiles.Select(f => f.FileName).ToArray()),
                                SourceRowNumber: null,
                                ColumnHeader: null,
                                FtImportDiagnosticCode.SourceFileChangedDuringScan,
                                FtImportDiagnosticSanitizer.SanitizeReason(reason, file.SourcePath, file.FileName));
                            break;
                        }

                        if (!scanResult.IsSuccess)
                        {
                            var firstDiag = scanResult.Diagnostics.Count > 0 ? scanResult.Diagnostics[0] : null;
                            if (!TryClassifyRecoverableScanFailure(firstDiag, out var code))
                            {
                                var fatalMsg = firstDiag?.Message ?? "Datalog structure scan failed due to a non-recoverable error.";
                                errors.Add(new FtImportDiagnostic(
                                    FtImportDiagnosticSeverity.Error,
                                    firstDiag?.Code == DatalogScanErrorCode.InvalidProfile
                                        ? FtImportDiagnosticCode.InvalidProfile
                                        : FtImportDiagnosticCode.StructureScanFailed,
                                    fatalMsg,
                                    SourcePath: file.SourcePath,
                                    LotId: file.LotId,
                                    TestStage: file.TestStage));
                                return BuildScanFailure(errors, warnings, excludedLots);
                            }

                            var reason = FtImportDiagnosticSanitizer.SanitizeReason(
                                firstDiag?.Message ?? "Datalog structure scan failed.",
                                file.SourcePath,
                                file.FileName);
                            lotFailure = new FtExcludedLotSummary(
                                lot.LotId,
                                lot.TestStage,
                                FtImportFailurePhase.StructureScan,
                                file.FileName,
                                Array.AsReadOnly(lot.OrderedFiles.Select(f => f.FileName).ToArray()),
                                SourceRowNumber: firstDiag?.SourceRowNumber,
                                ColumnHeader: null,
                                code,
                                reason);
                            break;
                        }

                        var frozenStructure = FreezeStructure(scanResult);
                        if (frozenStructure.ReservedIgnoredColumns.Count > 0)
                        {
                            lotWarnings.Add(new FtImportDiagnostic(
                                FtImportDiagnosticSeverity.Warning,
                                FtImportDiagnosticCode.ReservedHeadersIgnored,
                                BuildReservedHeadersIgnoredWarning(file.FileName, frozenStructure.ReservedIgnoredColumns),
                                SourcePath: file.SourcePath,
                                LotId: file.LotId,
                                TestStage: file.TestStage));
                        }

                        if (frozenStructure.NormalizedMeasurementHeaders.Count > 0)
                        {
                            lotWarnings.Add(new FtImportDiagnostic(
                                FtImportDiagnosticSeverity.Warning,
                                FtImportDiagnosticCode.MeasurementHeadersNormalized,
                                BuildMeasurementHeadersNormalizedWarning(file.FileName, frozenStructure.NormalizedMeasurementHeaders),
                                SourcePath: file.SourcePath,
                                LotId: file.LotId,
                                TestStage: file.TestStage));
                        }

                        if (frozenStructure.RenamedDuplicateMeasurementHeaders.Count > 0)
                        {
                            lotWarnings.Add(new FtImportDiagnostic(
                                FtImportDiagnosticSeverity.Warning,
                                FtImportDiagnosticCode.DuplicateMeasurementHeadersRenamed,
                                BuildDuplicateMeasurementHeadersRenamedWarning(file.FileName, frozenStructure.RenamedDuplicateMeasurementHeaders),
                                SourcePath: file.SourcePath,
                                LotId: file.LotId,
                                TestStage: file.TestStage));
                        }

                        var availableHeaders = new string[frozenStructure.AvailableTestHeaders.Count];
                        for (var i = 0; i < frozenStructure.AvailableTestHeaders.Count; i++)
                        {
                            availableHeaders[i] = frozenStructure.AvailableTestHeaders[i].Name;
                        }

                        lotScanned.Add(new FtScannedSourceFile(
                            SourceFile: file,
                            Structure: frozenStructure,
                            ArchiveEntryName: archiveEntryName,
                            FileStamp: stampAfter,
                            AvailableMeasurementHeaders: Array.AsReadOnly(availableHeaders)));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (DatalogOpenException ex) when (IsRecoverableOpenError(ex.ErrorCode))
                    {
                        lotFailure = new FtExcludedLotSummary(
                            lot.LotId,
                            lot.TestStage,
                            FtImportFailurePhase.StructureScan,
                            file.FileName,
                            Array.AsReadOnly(lot.OrderedFiles.Select(f => f.FileName).ToArray()),
                            SourceRowNumber: null,
                            ColumnHeader: null,
                            FtImportDiagnosticCode.SourceOpenFailed,
                            FtImportDiagnosticSanitizer.SanitizeReason(ex.Message, file.SourcePath, file.FileName));
                        break;
                    }
                }

                if (lotFailure is not null)
                {
                    excludedLots.Add(lotFailure);
                    var rowPart = lotFailure.SourceRowNumber is { } r ? $" (row {r})" : string.Empty;
                    warnings.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Warning,
                        FtImportDiagnosticCode.LotExcludedDuringRecovery,
                        $"Excluded Lot '{lotFailure.LotId}' ({lotFailure.AffectedFileNames.Count} file(s)) during structure scan because '{lotFailure.TriggerFileName}'{rowPart} failed: {lotFailure.Reason}",
                        SourcePath: null,
                        LotId: lotFailure.LotId,
                        TestStage: lotFailure.TestStage));
                    continue;
                }

                survivingLots.Add(lot);
                warnings.AddRange(lotWarnings);
                foreach (var scanned in lotScanned)
                {
                    scannedFiles.Add(scanned);
                    foreach (var header in scanned.AvailableMeasurementHeaders)
                    {
                        if (unionHeaderSet.Add(header))
                        {
                            unionHeaders.Add(header);
                        }
                    }
                }
            }

            if (survivingLots.Count == 0)
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.AllLotsExcluded,
                    $"All {excludedLots.Count} selected Lot(s) were excluded due to source errors during structure scan."));
                return BuildScanFailure(errors, warnings, excludedLots);
            }

            planSnapshot = planSnapshot with
            {
                Lots = Array.AsReadOnly(survivingLots.ToArray()),
                OrderedFiles = Array.AsReadOnly(survivingLots.SelectMany(l => l.OrderedFiles).ToArray())
            };
        }
        else
        {
            foreach (var file in planSnapshot.OrderedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var stampBefore = TryCaptureFileStamp(file.SourcePath);
                try
                {
                    DatalogStructureScanResult scanResult;
                    string? archiveEntryName;
                    using (var opened = _opener.Open(file.SourcePath, cancellationToken))
                    {
                        archiveEntryName = opened.ArchiveEntryName;
                        scanResult = _scanner.Scan(profileSnapshot, opened.Reader, cancellationToken);
                    }

                    var stampAfter = TryCaptureFileStamp(file.SourcePath);
                    if (stampBefore is null || stampAfter is null || stampBefore != stampAfter)
                    {
                        errors.Add(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Error,
                            FtImportDiagnosticCode.SourceFileChangedDuringScan,
                            $"Source '{file.FileName}' changed or became inaccessible while scanning its structure.",
                            SourcePath: file.SourcePath,
                            LotId: file.LotId,
                            TestStage: file.TestStage));
                        continue;
                    }

                    if (!scanResult.IsSuccess)
                    {
                        foreach (var diag in scanResult.Diagnostics)
                        {
                            var code = diag.Code == DatalogScanErrorCode.DuplicateHeader
                                ? FtImportDiagnosticCode.DuplicateMeasurementHeader
                                : FtImportDiagnosticCode.StructureScanFailed;
                            var rowContext = diag.SourceRowNumber is { } row ? $" (row {row})" : string.Empty;
                            errors.Add(new FtImportDiagnostic(
                                FtImportDiagnosticSeverity.Error,
                                code,
                                $"Source '{file.FileName}'{rowContext}: {diag.Message}",
                                SourcePath: file.SourcePath,
                                LotId: file.LotId,
                                TestStage: file.TestStage));
                        }

                        continue;
                    }

                    var frozenStructure = FreezeStructure(scanResult);
                    if (frozenStructure.ReservedIgnoredColumns.Count > 0)
                    {
                        warnings.Add(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Warning,
                            FtImportDiagnosticCode.ReservedHeadersIgnored,
                            BuildReservedHeadersIgnoredWarning(file.FileName, frozenStructure.ReservedIgnoredColumns),
                            SourcePath: file.SourcePath,
                            LotId: file.LotId,
                            TestStage: file.TestStage));
                    }

                    if (frozenStructure.NormalizedMeasurementHeaders.Count > 0)
                    {
                        warnings.Add(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Warning,
                            FtImportDiagnosticCode.MeasurementHeadersNormalized,
                            BuildMeasurementHeadersNormalizedWarning(file.FileName, frozenStructure.NormalizedMeasurementHeaders),
                            SourcePath: file.SourcePath,
                            LotId: file.LotId,
                            TestStage: file.TestStage));
                    }

                    if (frozenStructure.RenamedDuplicateMeasurementHeaders.Count > 0)
                    {
                        warnings.Add(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Warning,
                            FtImportDiagnosticCode.DuplicateMeasurementHeadersRenamed,
                            BuildDuplicateMeasurementHeadersRenamedWarning(file.FileName, frozenStructure.RenamedDuplicateMeasurementHeaders),
                            SourcePath: file.SourcePath,
                            LotId: file.LotId,
                            TestStage: file.TestStage));
                    }

                    var availableHeaders = new string[frozenStructure.AvailableTestHeaders.Count];
                    for (var i = 0; i < frozenStructure.AvailableTestHeaders.Count; i++)
                    {
                        var header = frozenStructure.AvailableTestHeaders[i].Name;
                        availableHeaders[i] = header;
                        if (unionHeaderSet.Add(header))
                        {
                            unionHeaders.Add(header);
                        }
                    }

                    scannedFiles.Add(new FtScannedSourceFile(
                        SourceFile: file,
                        Structure: frozenStructure,
                        ArchiveEntryName: archiveEntryName,
                        FileStamp: stampAfter,
                        AvailableMeasurementHeaders: Array.AsReadOnly(availableHeaders)));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (DatalogOpenException ex)
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.SourceOpenFailed,
                        $"Source '{file.FileName}': {ex.Message}",
                        SourcePath: file.SourcePath,
                        LotId: file.LotId,
                        TestStage: file.TestStage));
                }
            }
        }

        if (errors.Count > 0)
        {
            return BuildScanFailure(errors, warnings);
        }

        ValidateCrossFileDuplicateConsistency(scannedFiles, errors);
        if (errors.Count > 0)
        {
            return BuildScanFailure(errors, warnings);
        }

        ValidateCrossFileDuplicateConsistency(scannedFiles, errors);
        if (errors.Count > 0)
        {
            return BuildScanFailure(errors, warnings);
        }

        if (unionHeaders.Count == 0)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.NoAvailableMeasurementHeaders,
                "None of the selected datalog files contain any available measurement headers."));
            return BuildScanFailure(errors, warnings);
        }

        var warningSnapshot = Array.AsReadOnly(warnings.ToArray());
        var unionSchema = new FtUnionSchema(
            ImportPlan: planSnapshot,
            ProfileSnapshot: profileSnapshot,
            ScannedFiles: Array.AsReadOnly(scannedFiles.ToArray()),
            UnionMeasurementHeaders: Array.AsReadOnly(unionHeaders.ToArray()),
            Diagnostics: warningSnapshot);

        return new FtSchemaScanResult(
            IsSuccess: true,
            UnionSchema: unionSchema,
            Errors: Array.AsReadOnly(Array.Empty<FtImportDiagnostic>()),
            Warnings: warningSnapshot,
            AllDiagnostics: warningSnapshot,
            ExcludedLots: Array.AsReadOnly(excludedLots.ToArray()));
    }

    public FtPreparedImportPlanResult PrepareImportPlan(
        FtTestItemSelectionModel selectionModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectionModel);
        return PrepareImportPlan(
            selectionModel.UnionSchema,
            selectionModel.GetSelectedHeaders(),
            externalHeaderMapping: null,
            cancellationToken);
    }

    public FtPreparedImportPlanResult PrepareImportPlan(
        FtTestItemSelectionModel selectionModel,
        ExternalHeaderMappingOptions? externalHeaderMapping,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectionModel);
        return PrepareImportPlan(
            selectionModel.UnionSchema,
            selectionModel.GetSelectedHeaders(),
            externalHeaderMapping,
            cancellationToken);
    }

    public FtPreparedImportPlanResult PrepareImportPlan(
        FtUnionSchema unionSchema,
        IReadOnlyList<string> selectedMeasurementHeaders,
        CancellationToken cancellationToken = default)
    {
        return PrepareImportPlan(
            unionSchema,
            selectedMeasurementHeaders,
            externalHeaderMapping: null,
            cancellationToken);
    }

    public FtPreparedImportPlanResult PrepareImportPlan(
        FtUnionSchema unionSchema,
        IReadOnlyList<string> selectedMeasurementHeaders,
        ExternalHeaderMappingOptions? externalHeaderMapping,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(unionSchema);
        ArgumentNullException.ThrowIfNull(selectedMeasurementHeaders);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<FtImportDiagnostic>();
        var warnings = new List<FtImportDiagnostic>();

        var planSnapshot = CloneImportPlan(unionSchema.ImportPlan);
        var profileSnapshot = FtImportProfileCloner.Clone(unionSchema.ProfileSnapshot);

        ValidateProfile(profileSnapshot, errors);
        ValidateImportPlanInvariants(planSnapshot, errors);

        if (unionSchema.Diagnostics is not null)
        {
            foreach (var diag in unionSchema.Diagnostics)
            {
                if (diag.Severity == FtImportDiagnosticSeverity.Error)
                {
                    errors.Add(diag);
                }
                else
                {
                    warnings.Add(diag);
                }
            }
        }

        var unionHeadersArray = unionSchema.UnionMeasurementHeaders.ToArray();
        var unionHeaderSet = new HashSet<string>(unionHeadersArray, StringComparer.Ordinal);

        if (selectedMeasurementHeaders.Count == 0)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.EmptyMeasurementSelection,
                "At least one measurement header must be selected to prepare an FT import plan."));
        }

        var selectedSet = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < selectedMeasurementHeaders.Count; i++)
        {
            var header = selectedMeasurementHeaders[i];
            if (header is null || !unionHeaderSet.Contains(header))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.UnknownSelectedMeasurement,
                    $"Selected measurement header '{header ?? "<null>"}' does not exist in the Union Schema."));
                continue;
            }

            if (!selectedSet.Add(header))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.DuplicateSelectedMeasurement,
                    $"Selected measurement header '{header}' was specified more than once."));
                continue;
            }

            if (FtOutputSchemaColumns.IsReservedColumnName(header))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.ReservedColumnNameConflict,
                    $"Selected measurement header '{header}' conflicts with a reserved output metadata column name ({string.Join(", ", FtOutputSchemaColumns.MetadataColumnNames)})."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(header))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.IncompatibleWorksheetColumnName,
                    $"Selected measurement header at index {i} is empty or whitespace-only, which is not permitted as a Worksheet column name."));
                continue;
            }

            if (!string.Equals(header, header.Trim(), StringComparison.Ordinal))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.IncompatibleWorksheetColumnName,
                    $"Selected measurement header '{header}' contains leading or trailing whitespace, which is incompatible with Worksheet column naming because Worksheet persistence trims column names."));
            }
        }

        if (errors.Count > 0)
        {
            return BuildPrepareFailure(errors, warnings);
        }

        // Preserve deterministic union first-seen order in the final selected measurement schema.
        var orderedSelected = new string[selectedSet.Count];
        var selIdx = 0;
        foreach (var header in unionHeadersArray)
        {
            if (selectedSet.Contains(header))
            {
                orderedSelected[selIdx++] = header;
            }
        }

        var orderedSelectedReadOnly = Array.AsReadOnly(orderedSelected);
        var externalMode = externalHeaderMapping?.Mode ?? ExternalHeaderMappingMode.Disabled;
        var protectedNames = externalMode == ExternalHeaderMappingMode.Disabled
            ? null
            : ExternalHeaderMappingResolver.BuildProtectedColumnNameSet(profileSnapshot, unionSchema.ScannedFiles);
        var resolution = externalMode == ExternalHeaderMappingMode.Disabled
            ? ExternalHeaderMappingResolver.Resolve(
                orderedSelectedReadOnly,
                unionHeaderSet,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                externalHeaderMapping)
            : ExternalHeaderMappingResolver.Resolve(
                orderedSelectedReadOnly,
                unionHeaderSet,
                protectedNames!,
                externalHeaderMapping);

        warnings.AddRange(resolution.Warnings);
        if (!resolution.IsValid)
        {
            errors.AddRange(resolution.Errors);
            return BuildPrepareFailure(errors, warnings, resolution.PreviewRows);
        }

        // Build final ordered Worksheet column definitions: Lot_ID, Bin, Site, Test_Role, followed by Numeric measurements.
        var finalMeasurementNames = resolution.FinalHeaders;
        var outputColumns = new WorksheetColumnDefinition[FtOutputSchemaColumns.MetadataColumns.Count + orderedSelected.Length];
        for (var i = 0; i < FtOutputSchemaColumns.MetadataColumns.Count; i++)
        {
            outputColumns[i] = FtOutputSchemaColumns.MetadataColumns[i];
        }

        for (var i = 0; i < orderedSelected.Length; i++)
        {
            outputColumns[FtOutputSchemaColumns.MetadataColumns.Count + i] = new WorksheetColumnDefinition(
                Name: finalMeasurementNames[i],
                DataType: WorksheetDataType.Numeric,
                SemanticType: ColumnSemanticType.TestParameter);
        }

        // Build shared immutable Bin retention policies once for the entire prepared plan.
        var retainAllPolicy = FtSourceBinRetentionPolicy.CreateRetainAll();
        var filteredPolicy = FtSourceBinRetentionPolicy.CreateFiltered(profileSnapshot.BinRules);

        var lotsByKey = new Dictionary<(string LotId, string TestStage), FtPlannedLot>(planSnapshot.Lots.Count);
        foreach (var lot in planSnapshot.Lots)
        {
            lotsByKey[(lot.LotId, lot.TestStage)] = lot;
        }

        var preparedSources = new List<FtPreparedSourceFile>(unionSchema.ScannedFiles.Count);
        foreach (var scanned in unionSchema.ScannedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var frozenStructure = FreezeStructure(scanned.Structure);
            if (!DatalogRowParser.TryResolveSelectedColumns(
                frozenStructure,
                orderedSelectedReadOnly,
                scanned.SourceFile.FileName,
                out var rawParserMapping,
                out var parseError))
            {
                var isRoleConflict = parseError?.ColumnHeader is not null
                    && frozenStructure.AllHeaders.Contains(parseError.ColumnHeader, StringComparer.Ordinal);
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    isRoleConflict ? FtImportDiagnosticCode.MeasurementColumnRoleConflict : FtImportDiagnosticCode.StructureScanFailed,
                    $"Source '{scanned.SourceFile.FileName}': {parseError?.Message ?? "Failed to resolve selected measurement columns."}",
                    SourcePath: scanned.SourceFile.SourcePath,
                    LotId: scanned.SourceFile.LotId,
                    TestStage: scanned.SourceFile.TestStage));
                continue;
            }

            var mapping = BuildFrozenSourceMapping(rawParserMapping!);
            if (!lotsByKey.TryGetValue((scanned.SourceFile.LotId, scanned.SourceFile.TestStage), out var lot))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Source '{scanned.SourceFile.FileName}' references Lot '{scanned.SourceFile.LotId}' ({scanned.SourceFile.TestStage}) which is not present in FtImportPlan.Lots.",
                    SourcePath: scanned.SourceFile.SourcePath,
                    LotId: scanned.SourceFile.LotId,
                    TestStage: scanned.SourceFile.TestStage));
                continue;
            }

            FtSourceBinRetentionPolicy retentionPolicy;
            if (unionSchema.ImportPlan.ForceImport)
            {
                retentionPolicy = retainAllPolicy;
            }
            else
            {
                try
                {
                    retentionPolicy = FtBinRetentionPolicyResolver.ResolveForFile(
                        lot,
                        scanned.SourceFile,
                        retainAllPolicy,
                        filteredPolicy);
                }
                catch (InvalidOperationException ex)
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.AmbiguousMixedRetestRounds,
                        ex.Message,
                        SourcePath: scanned.SourceFile.SourcePath,
                        LotId: scanned.SourceFile.LotId,
                        TestStage: scanned.SourceFile.TestStage));
                    continue;
                }
            }

            preparedSources.Add(new FtPreparedSourceFile(
                SourceFile: scanned.SourceFile with { },
                Structure: frozenStructure,
                ArchiveEntryName: scanned.ArchiveEntryName,
                FileStamp: scanned.FileStamp is null ? null : scanned.FileStamp with { },
                MeasurementMapping: mapping,
                BinRetentionPolicy: retentionPolicy));
        }

        if (errors.Count > 0)
        {
            return BuildPrepareFailure(errors, warnings, resolution.PreviewRows);
        }

        var warningSnapshot = Array.AsReadOnly(warnings.ToArray());
        var rawExternalMappingSnapshot = CloneExternalHeaderMapping(externalHeaderMapping);
        var rawUserSelectedSnapshot = Array.AsReadOnly(selectedMeasurementHeaders.ToArray());
        var preparedPlan = new FtPreparedImportPlan(
            ImportPlan: planSnapshot,
            ProfileSnapshot: profileSnapshot,
            UnionMeasurementHeaders: Array.AsReadOnly(unionHeadersArray),
            SelectedMeasurementHeaders: orderedSelectedReadOnly,
            OutputColumns: Array.AsReadOnly(outputColumns),
            Sources: Array.AsReadOnly(preparedSources.ToArray()),
            Diagnostics: warningSnapshot,
            ExternalHeaderMode: externalMode,
            HeaderMappings: resolution.PreviewRows,
            RawExternalHeaderMapping: rawExternalMappingSnapshot,
            RawUserSelectedMeasurements: rawUserSelectedSnapshot);

        return new FtPreparedImportPlanResult(
            IsValid: true,
            Plan: preparedPlan,
            Errors: Array.AsReadOnly(Array.Empty<FtImportDiagnostic>()),
            Warnings: warningSnapshot,
            AllDiagnostics: warningSnapshot,
            HeaderMappings: resolution.PreviewRows);
    }

    private static ExternalHeaderMappingOptions CloneExternalHeaderMapping(ExternalHeaderMappingOptions? options)
    {
        if (options is null || options.Mode == ExternalHeaderMappingMode.Disabled)
        {
            return ExternalHeaderMappingOptions.Disabled;
        }

        if (options.Spec is not { } spec)
        {
            return new ExternalHeaderMappingOptions(options.Mode, null);
        }

        var entriesCopy = new ExternalHeaderMappingEntry[spec.Entries.Count];
        for (var i = 0; i < spec.Entries.Count; i++)
        {
            entriesCopy[i] = spec.Entries[i] with { };
        }

        return new ExternalHeaderMappingOptions(
            options.Mode,
            new ExternalHeaderMappingSpec(
                spec.Format,
                spec.SourceLabel,
                Array.AsReadOnly(entriesCopy),
                spec.TotalFieldCount));
    }

    private void ValidateProfile(ImportProfile profile, List<FtImportDiagnostic> errors)
    {
        var validation = _validator.Validate(profile);
        if (!validation.IsValid)
        {
            foreach (var err in validation.Errors)
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidProfile,
                    $"{err.Field}: {err.Message}"));
            }
        }
    }

    private static void ValidateImportPlanInvariants(FtImportPlan plan, List<FtImportDiagnostic> errors)
    {
        if (plan.OrderedFiles.Count == 0 || plan.Lots.Count == 0)
        {
            errors.Add(new FtImportDiagnostic(
                FtImportDiagnosticSeverity.Error,
                FtImportDiagnosticCode.InvalidImportPlan,
                "FtImportPlan must contain at least one selected Lot and one selected source file."));
            return;
        }

        var lotKeys = new HashSet<(string LotId, string TestStage)>();
        foreach (var lot in plan.Lots)
        {
            lotKeys.Add((lot.LotId, lot.TestStage));

            var hasNumberedRetest = lot.OrderedFiles.Any(f => f.TestRole == FtTestRole.Retest && f.RetestRound.HasValue);
            var hasUnnumberedRetest = lot.OrderedFiles.Any(f => f.TestRole == FtTestRole.Retest && !f.RetestRound.HasValue);

            if (plan.ForceImport)
            {
                continue;
            }

            if (hasNumberedRetest && hasUnnumberedRetest)
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.AmbiguousMixedRetestRounds,
                    $"Lot '{lot.LotId}' ({lot.TestStage}) mixes numbered Retest Round(s) and unnumbered Retest file(s).",
                    LotId: lot.LotId,
                    TestStage: lot.TestStage));
                continue;
            }

            if (lot.LatestRetestKind == FtLatestRetestKind.None && (hasNumberedRetest || hasUnnumberedRetest))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Lot '{lot.LotId}' ({lot.TestStage}) declares LatestRetestKind=None but contains Retest file(s).",
                    LotId: lot.LotId,
                    TestStage: lot.TestStage));
            }
            else if (lot.LatestRetestKind == FtLatestRetestKind.NumberedRound && (!lot.LatestSelectedRetestRound.HasValue || hasUnnumberedRetest || !hasNumberedRetest))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Lot '{lot.LotId}' ({lot.TestStage}) declares LatestRetestKind=NumberedRound with inconsistent Retest metadata.",
                    LotId: lot.LotId,
                    TestStage: lot.TestStage));
            }
            else if (lot.LatestRetestKind == FtLatestRetestKind.UnnumberedGroup && (lot.LatestSelectedRetestRound.HasValue || hasNumberedRetest || !hasUnnumberedRetest))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Lot '{lot.LotId}' ({lot.TestStage}) declares LatestRetestKind=UnnumberedGroup with inconsistent Retest metadata.",
                    LotId: lot.LotId,
                    TestStage: lot.TestStage));
            }
        }

        foreach (var file in plan.OrderedFiles)
        {
            if (!lotKeys.Contains((file.LotId, file.TestStage)))
            {
                errors.Add(new FtImportDiagnostic(
                    FtImportDiagnosticSeverity.Error,
                    FtImportDiagnosticCode.InvalidImportPlan,
                    $"Selected source file '{file.FileName}' references Lot '{file.LotId}' ({file.TestStage}) which is missing from FtImportPlan.Lots.",
                    SourcePath: file.SourcePath,
                    LotId: file.LotId,
                    TestStage: file.TestStage));
            }
        }
    }

    private static FtSourceFileStamp? TryCaptureFileStamp(string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                return null;
            }

            return new FtSourceFileStamp(info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static FtSourceMeasurementMapping BuildFrozenSourceMapping(SelectedMeasurementMapping parserMapping)
    {
        var count = parserMapping.Columns.Count;
        var columns = new FtSourceMeasurementColumnMapping[count];
        var frozenParserColumns = new ResolvedMeasurementColumn[count];
        var presentIndices = new List<int>(count);
        var absentIndices = new List<int>();
        var absentHeaders = new List<string>();
        var metadataOffset = FtOutputSchemaColumns.MetadataColumns.Count;

        for (var i = 0; i < count; i++)
        {
            var srcCol = parserMapping.Columns[i];
            frozenParserColumns[i] = srcCol with { };
            var presence = srcCol.IsPresentInSource
                ? FtSourceMeasurementColumnPresence.PresentInSource
                : FtSourceMeasurementColumnPresence.AbsentFromSource;

            columns[i] = new FtSourceMeasurementColumnMapping(
                SelectedMeasurementIndex: i,
                OutputWorksheetColumnIndex: metadataOffset + i,
                Header: srcCol.Header,
                Presence: presence,
                SourceColumnIndex: srcCol.SourceColumnIndex,
                ParserMeasurementIndex: i);

            if (srcCol.IsPresentInSource)
            {
                presentIndices.Add(i);
            }
            else
            {
                absentIndices.Add(i);
                absentHeaders.Add(srcCol.Header);
            }
        }

        var frozenAbsentHeaders = Array.AsReadOnly(absentHeaders.ToArray());
        var frozenParserMapping = new SelectedMeasurementMapping(
            Array.AsReadOnly(frozenParserColumns),
            frozenAbsentHeaders);

        return new FtSourceMeasurementMapping(
            Columns: Array.AsReadOnly(columns),
            PresentMeasurementIndices: Array.AsReadOnly(presentIndices.ToArray()),
            AbsentMeasurementIndices: Array.AsReadOnly(absentIndices.ToArray()),
            AbsentHeaders: frozenAbsentHeaders,
            ParserMapping: frozenParserMapping);
    }

    // Defensive deep freeze of DatalogStructureScanResult so callers cannot mutate underlying arrays or lists.
    private static DatalogStructureScanResult FreezeStructure(DatalogStructureScanResult structure)
    {
        var frozenComposites = new ResolvedCompositePlan[structure.CompositePlans.Count];
        for (var i = 0; i < structure.CompositePlans.Count; i++)
        {
            var plan = structure.CompositePlans[i];
            frozenComposites[i] = new ResolvedCompositePlan(
                plan.RawColumnIndex,
                plan.Separator,
                Array.AsReadOnly(plan.OutputNames.ToArray()),
                plan.SplitMode);
        }

        return new DatalogStructureScanResult(
            IsSuccess: structure.IsSuccess,
            RowPositions: structure.RowPositions is null ? null : structure.RowPositions with { },
            RawHeaders: Array.AsReadOnly(structure.RawHeaders.ToArray()),
            AllHeaders: Array.AsReadOnly(structure.AllHeaders.ToArray()),
            CompositePlans: Array.AsReadOnly(frozenComposites),
            BinColumn: structure.BinColumn is null ? null : structure.BinColumn with { },
            SiteColumn: structure.SiteColumn is null ? null : structure.SiteColumn with { },
            HasConfiguredSiteColumn: structure.HasConfiguredSiteColumn,
            IgnoredColumns: Array.AsReadOnly(structure.IgnoredColumns.Select(c => c with { }).ToArray()),
            AvailableTestHeaders: Array.AsReadOnly(structure.AvailableTestHeaders.Select(c => c with { }).ToArray()),
            RowsScanned: structure.RowsScanned,
            Diagnostics: Array.AsReadOnly(structure.Diagnostics.Select(d => d with { }).ToArray()),
            ReservedIgnoredColumns: Array.AsReadOnly(structure.ReservedIgnoredColumns.Select(c => c with { }).ToArray()),
            NormalizedMeasurementHeaders: Array.AsReadOnly(structure.NormalizedMeasurementHeaders.Select(c => c with { }).ToArray()),
            RenamedDuplicateMeasurementHeaders: Array.AsReadOnly(structure.RenamedDuplicateMeasurementHeaders.Select(c => c with { }).ToArray()));
    }

    private static string BuildDuplicateMeasurementHeadersRenamedWarning(
        string fileName,
        IReadOnlyList<RenamedDuplicateHeaderColumn> renamedColumns)
    {
        const int maxDisplayedExamples = 5;
        var renamedCount = renamedColumns.Count;
        var groupCount = renamedColumns.Select(c => c.NormalizedBaseName).Distinct(StringComparer.Ordinal).Count();
        var colNoun = renamedCount == 1 ? "header" : "headers";
        var groupNoun = groupCount == 1 ? "group" : "groups";
        var examples = string.Join(
            ", ",
            renamedColumns
                .Take(maxDisplayedExamples)
                .Select(c => $"{c.NormalizedBaseName} (column {c.PhysicalColumnIndex + 1}) -> {c.UniqueIdentity}"));
        var suffix = renamedCount > maxDisplayedExamples ? ", ..." : string.Empty;
        return $"Source '{fileName}': Renamed {renamedCount} duplicate measurement {colNoun} across {groupCount} {groupNoun}: {examples}{suffix}.";
    }

    private static void ValidateCrossFileDuplicateConsistency(
        IReadOnlyList<FtScannedSourceFile> scannedFiles,
        List<FtImportDiagnostic> errors)
    {
        if (scannedFiles.Count <= 1)
        {
            return;
        }

        // Collect all normalized base names that are duplicated in at least one scanned file.
        var duplicateBaseNames = new List<string>();
        var duplicateBaseNameSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in scannedFiles)
        {
            foreach (var renamed in file.Structure.RenamedDuplicateMeasurementHeaders)
            {
                if (duplicateBaseNameSet.Add(renamed.NormalizedBaseName))
                {
                    duplicateBaseNames.Add(renamed.NormalizedBaseName);
                }
            }
        }

        if (duplicateBaseNames.Count == 0)
        {
            return;
        }

        // Precompute per-file physical index maps and occurrence layouts (O(total headers across files)).
        var layoutsByFile = new Dictionary<string, (int[] Physical, int[] Expanded)>[scannedFiles.Count];
        var generatedNamesByFile = new HashSet<string>[scannedFiles.Count];
        var nonGeneratedNamesByFileIgnoreCase = new HashSet<string>[scannedFiles.Count];
        var excludedStructuralNamesByFile = new HashSet<string>[scannedFiles.Count];

        for (var fIdx = 0; fIdx < scannedFiles.Count; fIdx++)
        {
            var structure = scannedFiles[fIdx].Structure;
            var physicalByExpanded = BuildPhysicalIndexMap(structure);
            var renamedByExpanded = new Dictionary<int, RenamedDuplicateHeaderColumn>(structure.RenamedDuplicateMeasurementHeaders.Count);
            var genSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in structure.RenamedDuplicateMeasurementHeaders)
            {
                renamedByExpanded[r.ExpandedColumnIndex] = r;
                genSet.Add(r.UniqueIdentity);
            }

            var nonGenSetIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var occurrences = new Dictionary<string, List<(int Physical, int Expanded)>>(StringComparer.Ordinal);
            foreach (var col in structure.AvailableTestHeaders)
            {
                string baseName;
                if (renamedByExpanded.TryGetValue(col.ColumnIndex, out var renamed))
                {
                    baseName = renamed.NormalizedBaseName;
                }
                else
                {
                    baseName = col.Name;
                    nonGenSetIgnoreCase.Add(col.Name);
                }

                if (!occurrences.TryGetValue(baseName, out var list))
                {
                    list = new List<(int Physical, int Expanded)>(1);
                    occurrences[baseName] = list;
                }

                list.Add((physicalByExpanded[col.ColumnIndex], col.ColumnIndex));
            }

            var layoutMap = new Dictionary<string, (int[] Physical, int[] Expanded)>(occurrences.Count, StringComparer.Ordinal);
            foreach (var kv in occurrences)
            {
                layoutMap[kv.Key] = (kv.Value.Select(p => p.Physical).ToArray(), kv.Value.Select(p => p.Expanded).ToArray());
            }

            var excludedNames = new HashSet<string>(StringComparer.Ordinal);
            if (structure.BinColumn is { } binCol) excludedNames.Add(binCol.Name.Trim());
            if (structure.SiteColumn is { } siteCol) excludedNames.Add(siteCol.Name.Trim());
            foreach (var ign in structure.IgnoredColumns) excludedNames.Add(ign.Name.Trim());

            layoutsByFile[fIdx] = layoutMap;
            generatedNamesByFile[fIdx] = genSet;
            nonGeneratedNamesByFileIgnoreCase[fIdx] = nonGenSetIgnoreCase;
            excludedStructuralNamesByFile[fIdx] = excludedNames;
        }

        foreach (var baseName in duplicateBaseNames)
        {
            var refFileIdx = -1;
            int[] refPhysical = [];
            int[] refExpanded = [];
            for (var fIdx = 0; fIdx < scannedFiles.Count; fIdx++)
            {
                if (layoutsByFile[fIdx].TryGetValue(baseName, out var layout) && layout.Physical.Length > 1)
                {
                    refFileIdx = fIdx;
                    refPhysical = layout.Physical;
                    refExpanded = layout.Expanded;
                    break;
                }
            }

            if (refFileIdx < 0)
            {
                continue;
            }

            var refFile = scannedFiles[refFileIdx].SourceFile;
            var refCount = refPhysical.Length;
            var refPosText = string.Join(", ", refPhysical.Select(p => p + 1));

            for (var fIdx = 0; fIdx < scannedFiles.Count; fIdx++)
            {
                if (fIdx == refFileIdx)
                {
                    continue;
                }

                var file = scannedFiles[fIdx].SourceFile;
                if (excludedStructuralNamesByFile[fIdx].Contains(baseName))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.DuplicateMeasurementHeader,
                        $"Source '{file.FileName}' uses '{baseName}' as a Bin, Site, or Ignored column, which conflicts with duplicate measurement '{baseName}' ({refCount} occurrences at 1-based columns {refPosText}) in '{refFile.FileName}'.",
                        SourcePath: file.SourcePath,
                        LotId: file.LotId,
                        TestStage: file.TestStage));
                    continue;
                }

                for (var occ = 2; occ <= refCount; occ++)
                {
                    var genName = $"{baseName}__{occ}";
                    if (nonGeneratedNamesByFileIgnoreCase[fIdx].Contains(genName)
                        || (generatedNamesByFile[fIdx].Contains(genName) && !layoutsByFile[fIdx].ContainsKey(baseName)))
                    {
                        errors.Add(new FtImportDiagnostic(
                            FtImportDiagnosticSeverity.Error,
                            FtImportDiagnosticCode.DuplicateMeasurementHeader,
                            $"Source '{file.FileName}' contains measurement header colliding with generated duplicate identity '{genName}' from '{refFile.FileName}'.",
                            SourcePath: file.SourcePath,
                            LotId: file.LotId,
                            TestStage: file.TestStage));
                    }
                }

                if (!layoutsByFile[fIdx].TryGetValue(baseName, out var fileLayout))
                {
                    // Completely absent duplicate group falls back to existing missing-column semantics.
                    continue;
                }

                var fileCount = fileLayout.Physical.Length;
                var filePosText = string.Join(", ", fileLayout.Physical.Select(p => p + 1));
                if (fileCount != refCount)
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.DuplicateMeasurementHeader,
                        $"Inconsistent duplicate measurement count for '{baseName}': '{refFile.FileName}' has {refCount} occurrences (1-based columns {refPosText}), but '{file.FileName}' has {fileCount} occurrence(s) (1-based columns {filePosText}).",
                        SourcePath: file.SourcePath,
                        LotId: file.LotId,
                        TestStage: file.TestStage));
                }
                else if (!fileLayout.Physical.SequenceEqual(refPhysical) || !fileLayout.Expanded.SequenceEqual(refExpanded))
                {
                    errors.Add(new FtImportDiagnostic(
                        FtImportDiagnosticSeverity.Error,
                        FtImportDiagnosticCode.DuplicateMeasurementHeader,
                        $"Inconsistent duplicate measurement column positions for '{baseName}': '{refFile.FileName}' has 1-based physical columns [{refPosText}] (expanded [{string.Join(", ", refExpanded.Select(e => e + 1))}]), but '{file.FileName}' has [{filePosText}] (expanded [{string.Join(", ", fileLayout.Expanded.Select(e => e + 1))}]).",
                        SourcePath: file.SourcePath,
                        LotId: file.LotId,
                        TestStage: file.TestStage));
                }
            }
        }
    }

    private static int[] BuildPhysicalIndexMap(DatalogStructureScanResult structure)
    {
        var map = new int[structure.AllHeaders.Count];
        if (structure.CompositePlans.Count == 0)
        {
            for (var i = 0; i < map.Length; i++)
            {
                map[i] = i;
            }

            return map;
        }

        var plansByRawIdx = structure.CompositePlans.ToDictionary(p => p.RawColumnIndex);
        var outCursor = 0;
        for (var rawIdx = 0; rawIdx < structure.RawHeaders.Count; rawIdx++)
        {
            if (plansByRawIdx.TryGetValue(rawIdx, out var plan))
            {
                for (var k = 0; k < plan.OutputNames.Count; k++)
                {
                    map[outCursor++] = rawIdx;
                }
            }
            else
            {
                map[outCursor++] = rawIdx;
            }
        }

        return map;
    }

    private static string BuildMeasurementHeadersNormalizedWarning(string fileName, IReadOnlyList<NormalizedHeaderColumn> normalizedColumns)
    {
        const int maxDisplayedExamples = 5;
        var count = normalizedColumns.Count;
        var noun = count == 1 ? "header" : "headers";
        var examples = string.Join(
            ", ",
            normalizedColumns
                .Take(maxDisplayedExamples)
                .Select(c => $"{FormatVisibleWhitespace(c.OriginalName, c.NormalizedName)} -> {c.NormalizedName} (col {c.PhysicalColumnIndex + 1})"));
        var suffix = count > maxDisplayedExamples ? ", ..." : string.Empty;
        return $"Source '{fileName}': Removed leading or trailing whitespace from {count} measurement {noun}: {examples}{suffix}.";
    }

    private static string FormatVisibleWhitespace(string original, string normalized)
    {
        var leading = 0;
        while (leading < original.Length && char.IsWhiteSpace(original[leading]))
        {
            leading++;
        }

        var trailing = 0;
        while (trailing < original.Length - leading && char.IsWhiteSpace(original[original.Length - 1 - trailing]))
        {
            trailing++;
        }

        var leadText = leading > 0 ? $"[{leading} leading {(leading == 1 ? "space" : "spaces")}]" : string.Empty;
        var trailText = trailing > 0 ? $"[{trailing} trailing {(trailing == 1 ? "space" : "spaces")}]" : string.Empty;
        return $"{leadText}{normalized}{trailText}";
    }

    private static string BuildReservedHeadersIgnoredWarning(string fileName, IReadOnlyList<ResolvedHeaderColumn> reservedColumns)
    {
        var blankCols = reservedColumns.Where(c => DatalogStructureScanner.IsBlankHeader(c.Name)).ToArray();
        var minusOneCols = reservedColumns.Where(c => DatalogStructureScanner.IsMinusOneReservedHeader(c.Name)).ToArray();

        if (blankCols.Length == 0)
        {
            return $"Source '{fileName}': Automatically ignored {FormatCategorySummary(minusOneCols, "named '-1'")}.";
        }

        if (minusOneCols.Length == 0)
        {
            return $"Source '{fileName}': Automatically ignored {FormatCategorySummary(blankCols, "blank")}.";
        }

        var blankNoun = blankCols.Length == 1 ? "header" : "headers";
        var minusOneNoun = minusOneCols.Length == 1 ? "header" : "headers";
        return $"Source '{fileName}': Automatically ignored {reservedColumns.Count} reserved columns: " +
               $"{blankCols.Length} blank {blankNoun} ({FormatBoundedPositions(blankCols)}) and " +
               $"{minusOneCols.Length} '-1' {minusOneNoun} ({FormatBoundedPositions(minusOneCols)}).";
    }

    private static string FormatCategorySummary(IReadOnlyList<ResolvedHeaderColumn> columns, string categoryLabel)
    {
        var count = columns.Count;
        var noun = count == 1 ? "column" : "columns";
        var qualifier = categoryLabel == "blank" ? $"blank {noun}" : $"{noun} {categoryLabel}";
        return $"{count} {qualifier} ({FormatBoundedPositions(columns)})";
    }

    private static string FormatBoundedPositions(IReadOnlyList<ResolvedHeaderColumn> columns)
    {
        const int maxDisplayedColumns = 10;
        var count = columns.Count;
        var noun = count == 1 ? "column" : "columns";
        if (count <= maxDisplayedColumns)
        {
            var positions = string.Join(", ", columns.Select(c => c.ColumnIndex + 1));
            return $"1-based {noun} {positions}";
        }

        var firstPositions = string.Join(", ", columns.Take(maxDisplayedColumns).Select(c => c.ColumnIndex + 1));
        return $"first {maxDisplayedColumns} 1-based columns: {firstPositions}, ...";
    }

    // Defensive deep clone of FtImportPlan so even manually constructed plans with mutable lists cannot mutate snapshots.
    private static FtImportPlan CloneImportPlan(FtImportPlan plan)
    {
        var clonedProfile = FtImportProfileCloner.Clone(plan.ProfileSnapshot);
        var clonedLots = plan.Lots
            .Select(lot => new FtPlannedLot(
                LotId: lot.LotId,
                TestStage: lot.TestStage,
                HasOriginalFiles: lot.HasOriginalFiles,
                HasRetestFiles: lot.HasRetestFiles,
                LatestRetestKind: lot.LatestRetestKind,
                SelectedRetestRounds: Array.AsReadOnly(lot.SelectedRetestRounds.ToArray()),
                LatestSelectedRetestRound: lot.LatestSelectedRetestRound,
                OriginalFiles: Array.AsReadOnly(lot.OriginalFiles.Select(f => f with { }).ToArray()),
                RetestRounds: Array.AsReadOnly(lot.RetestRounds
                    .Select(r => new FtPlannedRetestRound(
                        r.RetestRound,
                        Array.AsReadOnly(r.Files.Select(f => f with { }).ToArray()),
                        Array.AsReadOnly(r.FileParts.ToArray())))
                    .ToArray()),
                OrderedFiles: Array.AsReadOnly(lot.OrderedFiles.Select(f => f with { }).ToArray()),
                ForcedFiles: lot.ForcedFiles is null ? null : Array.AsReadOnly(lot.ForcedFiles.Select(f => f with { }).ToArray())))
            .ToArray();

        return new FtImportPlan(
            ProfileSnapshot: clonedProfile,
            TestStage: plan.TestStage,
            Lots: Array.AsReadOnly(clonedLots),
            OrderedFiles: Array.AsReadOnly(plan.OrderedFiles.Select(f => f with { }).ToArray()),
            Diagnostics: Array.AsReadOnly(plan.Diagnostics.Select(d => d with { }).ToArray()),
            IgnoreFilenameCase: plan.IgnoreFilenameCase,
            ForceImport: plan.ForceImport);
    }

    private static FtSchemaScanResult BuildScanFailure(
        List<FtImportDiagnostic> errors,
        List<FtImportDiagnostic> warnings,
        List<FtExcludedLotSummary>? excludedLots = null)
    {
        var errArr = Array.AsReadOnly(errors.ToArray());
        var warnArr = Array.AsReadOnly(warnings.ToArray());
        var all = new List<FtImportDiagnostic>(errors.Count + warnings.Count);
        all.AddRange(errors);
        all.AddRange(warnings);
        return new FtSchemaScanResult(
            IsSuccess: false,
            UnionSchema: null,
            Errors: errArr,
            Warnings: warnArr,
            AllDiagnostics: Array.AsReadOnly(all.ToArray()),
            ExcludedLots: excludedLots is null ? null : Array.AsReadOnly(excludedLots.ToArray()));
    }

    private static bool TryClassifyRecoverableScanFailure(
        DatalogDiagnostic? firstDiag,
        out FtImportDiagnosticCode diagnosticCode)
    {
        if (firstDiag is null)
        {
            diagnosticCode = FtImportDiagnosticCode.StructureScanFailed;
            return false;
        }

        switch (firstDiag.Code)
        {
            case DatalogScanErrorCode.RecordTooLarge:
                diagnosticCode = FtImportDiagnosticCode.RecordTooLarge;
                return true;
            case DatalogScanErrorCode.DuplicateHeader:
                diagnosticCode = FtImportDiagnosticCode.DuplicateMeasurementHeader;
                return true;
            case DatalogScanErrorCode.InvalidEncoding:
            case DatalogScanErrorCode.ScanLimitExceeded:
            case DatalogScanErrorCode.MissingRequiredRow:
            case DatalogScanErrorCode.AmbiguousRowMatch:
            case DatalogScanErrorCode.InvalidRowOrdering:
            case DatalogScanErrorCode.MissingBinColumn:
            case DatalogScanErrorCode.MissingSiteColumn:
            case DatalogScanErrorCode.MissingIgnoredColumn:
            case DatalogScanErrorCode.AmbiguousColumnReference:
            case DatalogScanErrorCode.InvalidCompositeField:
            case DatalogScanErrorCode.UnsupportedQuotedField:
                diagnosticCode = FtImportDiagnosticCode.StructureScanFailed;
                return true;
            case DatalogScanErrorCode.InvalidProfile:
            default:
                diagnosticCode = FtImportDiagnosticCode.StructureScanFailed;
                return false;
        }
    }

    private static bool IsRecoverableOpenError(DatalogOpenErrorCode errorCode) => errorCode switch
    {
        DatalogOpenErrorCode.FileNotFound => true,
        DatalogOpenErrorCode.Unreadable => true,
        DatalogOpenErrorCode.CorruptArchive => true,
        DatalogOpenErrorCode.EmptyArchive => true,
        DatalogOpenErrorCode.AmbiguousArchive => true,
        DatalogOpenErrorCode.InvalidEncoding => true,
        _ => false
    };

    private static FtPreparedImportPlanResult BuildPrepareFailure(
        List<FtImportDiagnostic> errors,
        List<FtImportDiagnostic> warnings,
        IReadOnlyList<ExternalHeaderPreviewRow>? headerMappings = null)
    {
        var errArr = Array.AsReadOnly(errors.ToArray());
        var warnArr = Array.AsReadOnly(warnings.ToArray());
        var all = new List<FtImportDiagnostic>(errors.Count + warnings.Count);
        all.AddRange(errors);
        all.AddRange(warnings);
        return new FtPreparedImportPlanResult(
            IsValid: false,
            Plan: null,
            Errors: errArr,
            Warnings: warnArr,
            AllDiagnostics: Array.AsReadOnly(all.ToArray()),
            HeaderMappings: headerMappings);
    }
}
