using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class FtLotRecoveryIntegrationTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 14, 1, 0, 0, TimeSpan.Zero);

    private readonly string _tempRoot;
    private readonly DuckDbProjectStorage _storage;
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly FtStreamingImportService _importer = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtLotRecoveryIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e06b-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "storage"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed record DatabaseSnapshot(
        long ProjectCount,
        long WorksheetCount,
        long ColumnCount,
        long RawBlockCount,
        long RawColumnCount,
        long BlockTableCount);

    private static DatabaseSnapshot CaptureSnapshot(DuckDbProjectDatabase db) =>
        db.Execute(connection => new DatabaseSnapshot(
            Count(connection, "SELECT count(*) FROM project"),
            Count(connection, "SELECT count(*) FROM worksheet"),
            Count(connection, "SELECT count(*) FROM worksheet_column"),
            Count(connection, "SELECT count(*) FROM raw_block"),
            Count(connection, "SELECT count(*) FROM raw_column"),
            Count(connection, "SELECT count(*) FROM duckdb_tables() WHERE database_name = current_database() AND schema_name = 'main' AND table_name LIKE 'blk_%'")));

    private static long Count(DuckDB.NET.Data.DuckDBConnection connection, string sql) =>
        Convert.ToInt64(DuckDbRawCatalog.Scalar(connection, sql), CultureInfo.InvariantCulture);

    private async Task<(DuckDbProjectDatabase Db, Project Project)> CreateProjectAsync()
    {
        var db = _storage.CreateTemporary();
        var projectRepo = new DuckDbProjectRepository(db);
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "FT_E06B_Project",
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };
        await projectRepo.AddAsync(project, Token);
        return (db, project);
    }

    private static ImportProfile CreateProfile(
        MissingValuePolicy missingPolicy = MissingValuePolicy.UseMissing)
    {
        return new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "FT_E06B_Profile",
            SchemaVersion = ImportProfile.CurrentSchemaVersion,
            FilenameRules = new FilenameRuleSet
            {
                AcceptedExtensions = [".csv", ".Reg.zip", ".zip"],
                Mode = FilenameRuleMode.Structured,
                SegmentDelimiters = ['.', '_'],
                LotId = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 2 },
                TestStage = new FilenameFieldRule { Kind = FilenameFieldKind.FixedRange, SegmentIndex = 4, StartIndex = 0, Length = 2 },
                Retest = new FilenameRetestRule
                {
                    RoleField = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 4 },
                    RetestMarker = "R",
                    RetestRoundField = new FilenameFieldRule { Kind = FilenameFieldKind.MarkerAfter, SegmentIndex = 4, Marker = "R" }
                },
                FilePart = new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 5 }
            },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SOFT_BIN" },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_NUM" },
                IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT_ID" }]
            },
            BinRules = new BinRuleSet
            {
                GoodBins = ["01"],
                NonRetestFailBins = ["99"]
            },
            MissingValueRules = new MissingValueRuleSet
            {
                Markers = ["", "N/A"],
                Policy = missingPolicy
            }
        };
    }

    private static string NameOf(string lot, string stageSeg, int part, string ext = ".csv") =>
        $"E320BD-262.20261123111219.{lot}_TQB01RXAA1_{stageSeg}_{part}_20261122171516_20261123110911{ext}";

    private string WritePlain(string subDir, string fileName, params string[] lines)
    {
        var dir = Path.Combine(_tempRoot, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private string WriteZip(string subDir, string fileName, string entryName, params string[] lines)
    {
        var dir = Path.Combine(_tempRoot, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        foreach (var line in lines)
        {
            writer.Write(line);
            writer.Write('\n');
        }

        return path;
    }

    private string WriteZipWithOversizedRowAt(string subDir, string fileName, string entryName, int targetRowNumber)
    {
        var dir = Path.Combine(_tempRoot, subDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        // Row 1: header
        writer.Write("UNIT_ID,SOFT_BIN,SITE_NUM,M1,M2\n");
        // Rows 2 .. targetRowNumber-1: valid rows
        for (var r = 2; r < targetRowNumber; r++)
        {
            writer.Write("U");
            writer.Write(r);
            writer.Write(",01,1,1.5,2.5\n");
        }

        // Row targetRowNumber: exceeds 4,194,304 characters without newline
        writer.Write("U_BAD,01,1,");
        var chunk = new string('9', 65536);
        for (var i = 0; i < 65; i++) // 65 * 65536 = 4,259,840 > 4,194,304
        {
            writer.Write(chunk);
        }

        writer.Write(",2.5\n");
        return path;
    }

    private sealed record ReadbackRow(
        long RowIndex,
        string LotId,
        string Bin,
        string? Site,
        string TestRole,
        double?[] Measurements);

    private static List<ReadbackRow> ReadWorksheetRows(
        DuckDbProjectDatabase db,
        Guid worksheetId,
        IReadOnlyList<WorksheetColumn> columns)
    {
        return db.Execute(conn =>
        {
            using var blkCmd = conn.CreateCommand();
            blkCmd.CommandText = "SELECT table_name FROM raw_block WHERE worksheet_id = $ws";
            blkCmd.Parameters.Add(new DuckDB.NET.Data.DuckDBParameter("ws", worksheetId.ToString("D")));
            var rawTableName = Convert.ToString(blkCmd.ExecuteScalar(), CultureInfo.InvariantCulture)!;
            var tableName = DuckDbIdentifiers.Quote(rawTableName);

            var colSelects = new List<string> { "\"row_index\"" };
            foreach (var col in columns.OrderBy(c => c.Index))
            {
                colSelects.Add(DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(col.Id)));
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {string.Join(", ", colSelects)} FROM {tableName} ORDER BY \"row_index\"";
            using var reader = cmd.ExecuteReader();
            var rows = new List<ReadbackRow>();
            while (reader.Read())
            {
                var rowIndex = reader.GetInt64(0);
                var lotId = reader.GetString(1);
                var bin = reader.GetString(2);
                var site = reader.IsDBNull(3) ? null : reader.GetString(3);
                var role = reader.GetString(4);
                var meas = new double?[columns.Count - 4];
                for (var m = 0; m < meas.Length; m++)
                {
                    meas[m] = reader.IsDBNull(5 + m) ? null : reader.GetDouble(5 + m);
                }

                rows.Add(new ReadbackRow(rowIndex, lotId, bin, site, role, meas));
            }

            return rows;
        });
    }

    private static void AssertContinuousRowIndices(IReadOnlyList<ReadbackRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.Equal(i, rows[i].RowIndex);
        }
    }

    private (FtPreparedImportPlan Plan, FtSchemaScanResult ScanResult) DiscoverScanAndPrepare(
        ImportProfile profile,
        string subDir,
        FtImportRecoveryMode recoveryMode,
        bool ignoreFilenameCase = false,
        bool forceImport = false,
        string? forceLotIdPattern = null)
    {
        var dir = Path.Combine(_tempRoot, subDir);
        var discovery = _discovery.DiscoverFolder(
            profile,
            dir,
            Token,
            ignoreFilenameCase: ignoreFilenameCase,
            forceImport: forceImport,
            forceLotIdPattern: forceLotIdPattern);
        var selection = new FtImportSelectionModel(discovery);
        var planRes = selection.BuildImportPlan();
        Assert.True(planRes.IsValid, string.Join(" | ", planRes.Errors.Select(e => e.Message)));

        var scanRes = _schemaPrep.ScanUnionSchema(planRes.Plan!, recoveryMode, Token);
        Assert.True(scanRes.IsSuccess, string.Join(" | ", scanRes.Errors.Select(e => e.Message)));

        var prepRes = _schemaPrep.PrepareImportPlan(
            scanRes.UnionSchema!,
            scanRes.UnionSchema!.UnionMeasurementHeaders,
            Token);
        Assert.True(prepRes.IsValid, string.Join(" | ", prepRes.Errors.Select(e => e.Message)));
        return (prepRes.Plan!, scanRes);
    }

    [Fact]
    public async Task LateRecordTooLargeAtRow75480_StrictRollsBack_RecoveryExcludesAffectedLotAndVerifies()
    {
        var profile = CreateProfile();
        var subDir = "late-75480";
        WriteZip(subDir, NameOf("LOT01", "F1", 1, ".Reg.zip"), "lot01.reg",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M2",
            "U1,01,1,10.5,20.5",
            "U2,01,2,11.5,21.5");
        var badZipPath = WriteZipWithOversizedRowAt(subDir, NameOf("LOT02", "F1", 1, ".Reg.zip"), "lot02.reg", 75480);
        WriteZip(subDir, NameOf("LOT03", "F1", 1, ".Reg.zip"), "lot03.reg",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M2",
            "U3,01,1,30.5,40.5",
            "U4,01,2,31.5,41.5");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.Strict);

        using var created = (await CreateProjectAsync()).Db;
        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        // 1. Strict mode: fails and rolls back completely.
        var beforeStrict = CaptureSnapshot(db);
        var strictResult = await _importer.ImportAsync(
            creator, project.Id, "WS_Strict", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.Strict,
            cancellationToken: Token);

        Assert.False(strictResult.IsSuccess);
        Assert.Equal(FtImportOutcomeStatus.Failed, strictResult.EffectiveOutcomeStatus);
        Assert.Contains(strictResult.Errors, e => e.Code == FtImportDiagnosticCode.RecordTooLarge);
        Assert.Equal(beforeStrict, CaptureSnapshot(db));

        // 2. Recovery mode: excludes LOT02, commits LOT01 and LOT03 with verification ON.
        var recoveryResult = await _importer.ImportAsync(
            creator, project.Id, "WS_Recovered", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(recoveryResult.IsSuccess, string.Join(" | ", recoveryResult.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, recoveryResult.EffectiveOutcomeStatus);
        Assert.NotNull(recoveryResult.VerificationResult);
        Assert.Equal(FtImportVerificationStatus.Passed, recoveryResult.VerificationResult!.Status);
        Assert.Equal(4, recoveryResult.TotalRetainedRowCount);

        var excluded = Assert.Single(recoveryResult.ExcludedLots!);
        Assert.Equal("LOT02", excluded.LotId);
        Assert.Equal(FtImportFailurePhase.Streaming, excluded.Phase);
        Assert.Equal(75480, excluded.SourceRowNumber);
        Assert.Equal(FtImportDiagnosticCode.RecordTooLarge, excluded.ErrorCode);
        Assert.Equal(Path.GetFileName(badZipPath), excluded.TriggerFileName);
        Assert.DoesNotContain(_tempRoot, excluded.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("99999999", excluded.Reason, StringComparison.Ordinal);

        // User-facing warning must not expose absolute paths or raw record text.
        var recoveryWarn = Assert.Single(recoveryResult.Warnings, w => w.Code == FtImportDiagnosticCode.LotExcludedDuringRecovery);
        Assert.DoesNotContain(_tempRoot, recoveryWarn.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("99999999", recoveryWarn.Message, StringComparison.Ordinal);

        // Independent DuckDB readback: no LOT02 rows, continuous row_index 0..3.
        var rows = ReadWorksheetRows(db, recoveryResult.Worksheet!.Id, recoveryResult.Columns);
        Assert.Equal(4, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.DoesNotContain(rows, r => r.LotId == "LOT02");
        Assert.Equal(["LOT01", "LOT01", "LOT03", "LOT03"], rows.Select(r => r.LotId).ToArray());
        Assert.Equal([10.5, 11.5, 30.5, 31.5], rows.Select(r => r.Measurements[0]).ToArray());
    }

    [Fact]
    public async Task EarlySchemaScanError_ExcludesEntireLotAndCommitsValidLots()
    {
        var profile = CreateProfile();
        var subDir = "early-scan";
        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.25");
        // Corrupt zip in LOT02 (early scan failure) + valid sibling file in LOT02
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,2.25");
        var corruptZipPath = Path.Combine(_tempRoot, subDir, NameOf("LOT02", "F1", 2, ".Reg.zip"));
        File.WriteAllBytes(corruptZipPath, [0x50, 0x4B, 0x03, 0x04, 0xFF, 0x00, 0xDE, 0xAD]);
        WritePlain(subDir, NameOf("LOT03", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,3.25");

        var dir = Path.Combine(_tempRoot, subDir);
        var discovery = _discovery.DiscoverFolder(profile, dir, Token);
        var planRes = new FtImportSelectionModel(discovery).BuildImportPlan();
        Assert.True(planRes.IsValid);

        // Strict schema scan fails.
        var strictScan = _schemaPrep.ScanUnionSchema(planRes.Plan!, FtImportRecoveryMode.Strict, Token);
        Assert.False(strictScan.IsSuccess);

        // Recovery schema scan excludes entire LOT02 (both part 1 and part 2).
        var recoveryScan = _schemaPrep.ScanUnionSchema(planRes.Plan!, FtImportRecoveryMode.ExcludeAffectedLot, Token);
        Assert.True(recoveryScan.IsSuccess, string.Join(" | ", recoveryScan.Errors.Select(e => e.Message)));
        var excluded = Assert.Single(recoveryScan.ExcludedLots!);
        Assert.Equal("LOT02", excluded.LotId);
        Assert.Equal(FtImportFailurePhase.StructureScan, excluded.Phase);
        Assert.Equal(2, excluded.AffectedFileNames.Count);
        Assert.DoesNotContain(_tempRoot, excluded.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, recoveryScan.UnionSchema!.ScannedFiles.Count);

        var prep = _schemaPrep.PrepareImportPlan(
            recoveryScan.UnionSchema!,
            recoveryScan.UnionSchema!.UnionMeasurementHeaders,
            Token);
        Assert.True(prep.IsValid);

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));
        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_EarlyRecovery", prep.Plan!,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);
        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        Assert.Equal(2, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.Equal(["LOT01", "LOT03"], rows.Select(r => r.LotId).ToArray());
    }

    [Fact]
    public async Task SplitOriginalAndRetestFiles_FailureInRetestExcludesEntireLotNoPartialGroup()
    {
        var profile = CreateProfile();
        var subDir = "split-orig-retest";

        // LOT01: 2 Original parts + 1 Retest R1 where Retest R1 has invalid numeric value on row 3
        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,10.0",
            "U2,05,1,11.0");
        WritePlain(subDir, NameOf("LOT01", "F1", 2),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,2,12.0");
        WritePlain(subDir, NameOf("LOT01", "F1R1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U4,01,1,13.0",
            "U5,01,1,NOT_A_NUMBER");

        // LOT02: valid Original + Retest R1 (bin 05 in Original should be filtered out, bin 01 & 99 retained, R1 all retained)
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U6,01,1,20.0",
            "U7,05,1,21.0",
            "U8,99,1,22.0");
        WritePlain(subDir, NameOf("LOT02", "F1R1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U9,01,2,23.0",
            "U10,05,2,24.0");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_SplitRetest", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, result.EffectiveOutcomeStatus);
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);

        var excluded = Assert.Single(result.ExcludedLots!);
        Assert.Equal("LOT01", excluded.LotId);
        Assert.Equal(3, excluded.AffectedFileNames.Count);
        Assert.Equal(3, excluded.SourceRowNumber);
        Assert.Equal("M1", excluded.ColumnHeader);
        Assert.DoesNotContain("NOT_A_NUMBER", excluded.Reason, StringComparison.Ordinal);

        // Verify LOT01 has ZERO rows and LOT02 has exact 4 retained rows (2 Original + 2 Retest).
        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        Assert.Equal(4, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.All(rows, r => Assert.Equal("LOT02", r.LotId));
        Assert.Equal(["Original", "Original", "Retest", "Retest"], rows.Select(r => r.TestRole).ToArray());
        Assert.Equal(["01", "99", "01", "05"], rows.Select(r => r.Bin).ToArray());
    }

    [Fact]
    public async Task ForceImportMode_WithRecoveryMode_ExcludesBadLotAndRetainsAllAsOriginal()
    {
        var profile = CreateProfile();
        var subDir = "force-recovery";

        // Structurally damaged filenames; Force Mode with explicit Lot ID pattern extracts LOT_A and LOT_B.
        WritePlain(subDir, "damaged_LOT_A_part1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0",
            "U2,05,1,2.0"); // bin 05 retained in Force Mode!
        WritePlain(subDir, "damaged_LOT_B_bad.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,BAD_VAL");

        var (plan, _) = DiscoverScanAndPrepare(
            profile,
            subDir,
            FtImportRecoveryMode.ExcludeAffectedLot,
            ignoreFilenameCase: true,
            forceImport: true,
            forceLotIdPattern: @"LOT_[A-Z]");

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_ForceRecovery", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, result.EffectiveOutcomeStatus);
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);
        var excluded = Assert.Single(result.ExcludedLots!);
        Assert.Equal("LOT_B", excluded.LotId);

        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        Assert.Equal(2, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.All(rows, r =>
        {
            Assert.Equal("LOT_A", r.LotId);
            Assert.Equal("Original", r.TestRole);
        });
        Assert.Equal(["01", "05"], rows.Select(r => r.Bin).ToArray());
    }

    [Fact]
    public async Task SourceMutationBeforeStreaming_RecoveryExcludesMutatedLotAndCommitsValidLot()
    {
        var profile = CreateProfile();
        var subDir = "source-mutation";

        var lot1Path = WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,5.0");
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,6.0");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);

        // Mutate LOT01 on disk after plan preparation.
        File.AppendAllText(lot1Path, "U99,01,1,99.0\n");

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_MutationRecovery", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, result.EffectiveOutcomeStatus);
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);

        var excluded = Assert.Single(result.ExcludedLots!);
        Assert.Equal("LOT01", excluded.LotId);
        Assert.Equal(FtImportDiagnosticCode.SourceFileStaleOrMissing, excluded.ErrorCode);

        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        var singleRow = Assert.Single(rows);
        AssertContinuousRowIndices(rows);
        Assert.Equal("LOT02", singleRow.LotId);
    }

    [Fact]
    public async Task AllLotsExcluded_EarlyScanAndLateStreaming_BothFailAndRollBackCleanly()
    {
        var profile = CreateProfile();

        // 1. All Lots fail during early schema scan.
        var earlyDir = "all-excluded-early";
        var bad1 = Path.Combine(_tempRoot, earlyDir, NameOf("LOT01", "F1", 1, ".Reg.zip"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, earlyDir));
        File.WriteAllBytes(bad1, [0x00, 0x01, 0x02]);

        var earlyDisc = _discovery.DiscoverFolder(profile, Path.Combine(_tempRoot, earlyDir), Token);
        var earlyPlan = new FtImportSelectionModel(earlyDisc).BuildImportPlan();
        Assert.True(earlyPlan.IsValid);
        var earlyScan = _schemaPrep.ScanUnionSchema(earlyPlan.Plan!, FtImportRecoveryMode.ExcludeAffectedLot, Token);
        Assert.False(earlyScan.IsSuccess);
        Assert.Contains(earlyScan.Errors, e => e.Code == FtImportDiagnosticCode.AllLotsExcluded);
        Assert.Single(earlyScan.ExcludedLots!);

        // 2. All Lots fail during late streaming.
        var lateDir = "all-excluded-late";
        WritePlain(lateDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0",
            "U2,01,1,BAD_NUM");
        WritePlain(lateDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,BAD_NUM_2");

        var (latePlan, _) = DiscoverScanAndPrepare(profile, lateDir, FtImportRecoveryMode.ExcludeAffectedLot);

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var before = CaptureSnapshot(db);
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_AllExcluded", latePlan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(FtImportOutcomeStatus.Failed, result.EffectiveOutcomeStatus);
        Assert.Contains(result.Errors, e => e.Code == FtImportDiagnosticCode.AllLotsExcluded);
        Assert.Equal(2, result.ExcludedLots!.Count);
        Assert.Equal(before, CaptureSnapshot(db));
    }

    [Fact]
    public async Task ColumnsExclusiveToExcludedLots_PreservedWithZeroFillAndReportedAndVerified()
    {
        var profile = CreateProfile();
        var subDir = "exclusive-cols";

        // LOT01 supplies M1 and M_EXCL_ONLY, but fails on row 3.
        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M_EXCL_ONLY",
            "U1,01,1,10.0,99.0",
            "U2,01,1,BAD_VALUE,88.0");

        // LOT02 only supplies M1.
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,20.0",
            "U4,01,2,21.0");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_ZeroFill", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);
        Assert.Equal(["M_EXCL_ONLY"], result.ColumnsExclusiveToExcludedLots!.ToArray());
        Assert.Contains(result.Warnings, w => w.Code == FtImportDiagnosticCode.ColumnsExclusiveToExcludedLots);

        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        Assert.Equal(2, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.All(rows, r => Assert.Equal(0.0, r.Measurements[1]));
    }

    [Fact]
    public async Task VerificationOffCommits_AndVerificationFailureRollsBackEvenInRecoveryMode()
    {
        var profile = CreateProfile();
        var subDir = "verify-on-off";

        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,10.0");
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,BAD_VAL");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);
        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        // 1. Verification OFF succeeds.
        var offResult = await _importer.ImportAsync(
            creator, project.Id, "WS_VerifyOff", plan,
            verifyImportedData: false,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);
        Assert.True(offResult.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Disabled, offResult.VerificationResult!.Status);

        // 2. Verification failure (tampered row in DuckDB before verification) remains FATAL and rolls back cleanly.
        var beforeTamper = CaptureSnapshot(db);
        creator.PreVerificationMutationHook = (conn, wsId, _, tableName) =>
        {
            var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
            var measCol = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[4].Id));
            var quotedTable = DuckDbIdentifiers.Quote(tableName);
            DuckDbRawCatalog.Execute(conn, $"UPDATE {quotedTable} SET {measCol} = 9999.0 WHERE \"row_index\" = 0");
        };
        var failResult = await _importer.ImportAsync(
            creator, project.Id, "WS_VerifyFail", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.False(failResult.IsSuccess);
        Assert.Equal(FtImportOutcomeStatus.Failed, failResult.EffectiveOutcomeStatus);
        Assert.Equal(FtImportVerificationStatus.Mismatch, failResult.VerificationResult!.Status);
        Assert.Equal(beforeTamper, CaptureSnapshot(db));
    }

    [Fact]
    public async Task CancellationMidRecovery_RollsBackEntireTransactionCleanly()
    {
        var profile = CreateProfile();
        var subDir = "cancel-recovery";

        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0");
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,BAD_VAL");
        WritePlain(subDir, NameOf("LOT03", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,3.0");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);
        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var before = CaptureSnapshot(db);
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        using var cts = new CancellationTokenSource();
        var progress = new SynchronousProgress<FtImportProgress>(p =>
        {
            if (p.Phase == FtImportProgressPhase.StreamingSource && p.CurrentFileIndex >= 3)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _importer.ImportAsync(
                creator, project.Id, "WS_Cancelled", plan,
                progress: progress,
                verifyImportedData: true,
                recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
                cancellationToken: cts.Token));

        Assert.Equal(before, CaptureSnapshot(db));
    }

    [Fact]
    public async Task ZeroFailureWorkload_RecoveryMatchesStrictPerformanceAndData()
    {
        var profile = CreateProfile();
        var subDir = "perf-parity";

        const int lotCount = 4;
        const int rowsPerLot = 2500;
        for (var lot = 1; lot <= lotCount; lot++)
        {
            var lines = new string[rowsPerLot + 1];
            lines[0] = "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M2,M3,M4";
            for (var r = 1; r <= rowsPerLot; r++)
            {
                lines[r] = $"U{r},01,{(r % 4) + 1},{r * 0.1:F2},{r * 0.2:F2},{r * 0.3:F2},{r * 0.4:F2}";
            }

            WritePlain(subDir, NameOf($"LOT{lot:D2}", "F1", 1), lines);
        }

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.Strict);
        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var swStrict = Stopwatch.StartNew();
        var strictRes = await _importer.ImportAsync(
            creator, project.Id, "WS_PerfStrict", plan,
            verifyImportedData: false,
            recoveryMode: FtImportRecoveryMode.Strict,
            cancellationToken: Token);
        swStrict.Stop();

        var swRecovery = Stopwatch.StartNew();
        var recoveryRes = await _importer.ImportAsync(
            creator, project.Id, "WS_PerfRecovery", plan,
            verifyImportedData: false,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);
        swRecovery.Stop();

        Assert.True(strictRes.IsSuccess);
        Assert.True(recoveryRes.IsSuccess);
        Assert.Equal(FtImportOutcomeStatus.Succeeded, strictRes.EffectiveOutcomeStatus);
        Assert.Equal(FtImportOutcomeStatus.Succeeded, recoveryRes.EffectiveOutcomeStatus);
        Assert.Equal(lotCount * rowsPerLot, strictRes.TotalRetainedRowCount);
        Assert.Equal(lotCount * rowsPerLot, recoveryRes.TotalRetainedRowCount);
        Assert.Empty(recoveryRes.ExcludedLots!);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"10K rows x 4 Lots (no failures): Strict={swStrict.ElapsedMilliseconds} ms, Recovery={swRecovery.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task IgnoreFilenameCaseOn_MixedCaseLotsAndMultipartFiles_ExcludesFailedLotAndCommitsCanonicalLot()
    {
        var profile = CreateProfile();
        var subDir = "ignore-case-recovery";

        // Mixed-case LOT01/lot01 across Original part 1 + part 2 where part 2 fails -> entire canonical Lot excluded.
        WritePlain(subDir, NameOf("lot01", "f1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0");
        WritePlain(subDir, NameOf("LOT01", "F1", 2),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,BAD_NUM");

        // Mixed-case LOT02/lot02 across Original + Retest -> canonical Lot survives and passes verification.
        WritePlain(subDir, NameOf("Lot02", "f1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,10.0",
            "U4,05,1,11.0");
        WritePlain(subDir, NameOf("LOT02", "F1R1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U5,01,2,12.0");

        var (plan, _) = DiscoverScanAndPrepare(
            profile,
            subDir,
            FtImportRecoveryMode.ExcludeAffectedLot,
            ignoreFilenameCase: true);

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var result = await _importer.ImportAsync(
            creator, project.Id, "WS_IgnoreCaseRecovery", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Errors.Select(e => e.Message)));
        Assert.Equal(FtImportOutcomeStatus.SucceededWithExcludedLots, result.EffectiveOutcomeStatus);
        Assert.Equal(FtImportVerificationStatus.Passed, result.VerificationResult!.Status);

        var excluded = Assert.Single(result.ExcludedLots!);
        Assert.Equal(2, excluded.AffectedFileNames.Count);
        Assert.Equal("lot01", excluded.LotId, StringComparer.OrdinalIgnoreCase);

        var rows = ReadWorksheetRows(db, result.Worksheet!.Id, result.Columns);
        Assert.Equal(2, rows.Count);
        AssertContinuousRowIndices(rows);
        Assert.Equal(rows[0].LotId, rows[1].LotId); // Canonical Lot_ID across mixed-case files
        Assert.Equal("Lot02", rows[0].LotId, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Original", "Retest"], rows.Select(r => r.TestRole).ToArray());
    }

    [Fact]
    public async Task RecoveredSchemaVerification_StillCatchesSchemaMismatchAndExclusiveColumnValueTampering()
    {
        var profile = CreateProfile();
        var subDir = "recovered-verify-strictness";

        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1,M_EXCL_ONLY",
            "U1,01,1,10.0,99.0",
            "U2,01,1,BAD_NUM,88.0");
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U3,01,1,20.0");

        var (plan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);
        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        // 1. Tamper schema (rename column) under recovered-schema verification -> must fail & roll back.
        var beforeSchemaTamper = CaptureSnapshot(db);
        creator.PreVerificationMutationHook = (conn, wsId, _, _) =>
        {
            var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
            DuckDbRawCatalog.Execute(conn, "UPDATE worksheet_column SET name = 'TAMPERED' WHERE id = $id", ("id", cols[5].Id));
        };
        var schemaFail = await _importer.ImportAsync(
            creator, project.Id, "WS_SchemaTamper", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);
        Assert.False(schemaFail.IsSuccess);
        Assert.Equal(FtImportVerificationStatus.Mismatch, schemaFail.VerificationResult!.Status);
        Assert.Contains(schemaFail.VerificationResult.RepresentativeMismatches, m => m.ActualValue == "TAMPERED");
        Assert.Equal(beforeSchemaTamper, CaptureSnapshot(db));

        // 2. Tamper exclusive-column zero-fill value (0.0 -> 1.0) -> must fail & roll back.
        var beforeValueTamper = CaptureSnapshot(db);
        creator.PreVerificationMutationHook = (conn, wsId, _, tableName) =>
        {
            var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
            var exclCol = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[5].Id));
            var quotedTable = DuckDbIdentifiers.Quote(tableName);
            DuckDbRawCatalog.Execute(conn, $"UPDATE {quotedTable} SET {exclCol} = 1.0 WHERE \"row_index\" = 0");
        };
        var valueFail = await _importer.ImportAsync(
            creator, project.Id, "WS_ExclValTamper", plan,
            verifyImportedData: true,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);
        Assert.False(valueFail.IsSuccess);
        Assert.Equal(FtImportVerificationFailureKind.DataMismatch, valueFail.VerificationResult!.FailureKind);
        Assert.Equal(beforeValueTamper, CaptureSnapshot(db));
    }

    [Fact]
    public async Task NonRecoverableConfigurationErrors_AreNeverRecoveredInScanOrStreaming()
    {
        var profile = CreateProfile();
        var subDir = "non-recoverable";
        WritePlain(subDir, NameOf("LOT01", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U1,01,1,1.0");
        WritePlain(subDir, NameOf("LOT02", "F1", 1),
            "UNIT_ID,SOFT_BIN,SITE_NUM,M1",
            "U2,01,1,2.0");

        // 1. Invalid profile in ScanUnionSchema Recovery mode -> fails immediately with InvalidProfile, 0 excluded lots.
        var dir = Path.Combine(_tempRoot, subDir);
        var discovery = _discovery.DiscoverFolder(profile, dir, Token);
        var planRes = new FtImportSelectionModel(discovery).BuildImportPlan();
        Assert.True(planRes.IsValid);

        var brokenProfile = new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "Broken_Profile",
            SchemaVersion = ImportProfile.CurrentSchemaVersion,
            FilenameRules = profile.FilenameRules,
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = "", // Invalid profile
                HeaderRow = profile.StructureRules.HeaderRow,
                DataStartRow = profile.StructureRules.DataStartRow,
                BinColumn = profile.StructureRules.BinColumn
            },
            BinRules = profile.BinRules,
            MissingValueRules = profile.MissingValueRules
        };
        var brokenPlan = planRes.Plan! with { ProfileSnapshot = brokenProfile };
        var scanRes = _schemaPrep.ScanUnionSchema(brokenPlan, FtImportRecoveryMode.ExcludeAffectedLot, Token);
        Assert.False(scanRes.IsSuccess);
        Assert.Contains(scanRes.Errors, e => e.Code == FtImportDiagnosticCode.InvalidProfile);
        Assert.True(scanRes.ExcludedLots is null || scanRes.ExcludedLots.Count == 0);

        // 2. Non-contiguous Lot sources in PreparedImportPlan -> rejected with InvalidImportPlan (not recovered).
        var (validPlan, _) = DiscoverScanAndPrepare(profile, subDir, FtImportRecoveryMode.ExcludeAffectedLot);
        var nonContiguousSources = new[]
        {
            validPlan.Sources![0],
            validPlan.Sources[1],
            validPlan.Sources[0]
        };
        var badOrderPlan = validPlan with { Sources = Array.AsReadOnly(nonContiguousSources) };

        var (db, project) = await CreateProjectAsync();
        using var _ = db;
        var before = CaptureSnapshot(db);
        var creator = new DuckDbAtomicWorksheetCreator(db, new FixedTimeProvider(BaseTime));

        var streamRes = await _importer.ImportAsync(
            creator, project.Id, "WS_BadOrder", badOrderPlan,
            verifyImportedData: false,
            recoveryMode: FtImportRecoveryMode.ExcludeAffectedLot,
            cancellationToken: Token);
        Assert.False(streamRes.IsSuccess);
        Assert.Contains(streamRes.Errors, e => e.Code == FtImportDiagnosticCode.InvalidImportPlan);
        Assert.Equal(before, CaptureSnapshot(db));
    }
}
