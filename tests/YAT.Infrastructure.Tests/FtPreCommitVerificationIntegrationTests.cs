using System.Globalization;
using System.IO.Compression;
using System.Text;
using DuckDB.NET.Data;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.FtImport;
using YAT.Application.FtImport.Verification;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class FtPreCommitVerificationIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DuckDbProjectStorage _storage;
    private readonly FtFileDiscoveryService _discovery = new();
    private readonly FtSchemaPreparationService _schemaPrep = new();
    private readonly FtStreamingImportService _importer = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtPreCommitVerificationIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-ft-e04c-tests", Guid.NewGuid().ToString("N"));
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

    // =========================================================================
    // Positive & Disabled Controls
    // =========================================================================

    [Fact]
    public async Task Import_VerificationOff_InvokesZeroVerificationAndMatchesExistingBehavior()
    {
        var dir = CreateScenarioDir("off_ctrl");
        WriteFile(dir, "E320.2026.LOT01_T_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,01,1.25,0.001\n" +
            "U2,99,,1.30,N/A\n");

        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD", "IDD"]);
        var (db, project) = await CreateDbWithProjectAsync("off_ctrl");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            var mutationHookCalled = false;
            var afterVerificationCalled = false;
            creator.PreVerificationMutationHook = (_, _, _, _) => mutationHookCalled = true;
            creator.PhaseHook = p =>
            {
                if (p == DuckDbAtomicWorksheetPhase.AfterVerification)
                {
                    afterVerificationCalled = true;
                }
            };

            var result = await _importer.ImportAsync(creator, project.Id, "WS_OFF", prepared, cancellationToken: Token, verifyImportedData: false);

            Assert.True(result.IsSuccess);
            Assert.NotNull(result.VerificationResult);
            Assert.Equal(FtImportVerificationStatus.Disabled, result.VerificationResult!.Status);
            Assert.False(mutationHookCalled);
            Assert.False(afterVerificationCalled);
            Assert.Equal(2, result.TotalRetainedRowCount);
        }
    }

    [Fact]
    public async Task Import_VerificationOn_Csv_MultiLot_Retest_Multipart_ZeroFill_Null_MatchesOff_AndPersistsAcrossReopen()
    {
        var dir = CreateScenarioDir("on_csv_multilot");
        // LOT01 F1 Original part 1 & part 2 + R1 (so Original drops RetestFail "05", keeps "01" & "99"; R1 keeps all)
        WriteFile(dir, "E320.2026.LOT01_T_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,01,1.25,1.5e-12\n" +
            "U2,05,02,1.10,2.5e-12\n" +
            "U3,99,,1.30,N/A\n");
        WriteFile(dir, "E320.2026.LOT01_T_F1_2.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U4,01,03,1.20,\n");
        WriteFile(dir, "E320.2026.LOT01_T_F1R1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U2,05,02,1.11,3.5e-12\n");
        // LOT02 F1 Original only (no retest -> keeps all; IDD absent -> 0.0 zero fill)
        WriteFile(dir, "E320.2026.LOT02_T_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,05,01,1.18\n");

        var profile = CreateStructuredProfile();
        // Deliberately pass user selection in reverse order ["IDD", "VDD"] to prove raw user intent independence!
        var prepared = PrepareFolder(profile, dir, ["IDD", "VDD"]);

        var dbPath = Path.Combine(_tempRoot, "on_csv_multilot.yat");
        Guid projectId;
        Guid wsOnId;
        Guid wsOffId;
        using (var db = _storage.Create(dbPath))
        {
            var project = new Project { Id = Guid.NewGuid(), Name = "P", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await new DuckDbProjectRepository(db).AddAsync(project, Token);
            projectId = project.Id;
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            var phases = new List<FtImportProgressPhase>();
            var progress = new InlineProgress<FtImportProgress>(p => phases.Add(p.Phase));

            var resOff = await _importer.ImportAsync(creator, projectId, "WS_OFF", prepared, cancellationToken: Token, verifyImportedData: false);
            var resOn = await _importer.ImportAsync(creator, projectId, "WS_ON", prepared, progress: progress, cancellationToken: Token, verifyImportedData: true);

            Assert.True(resOff.IsSuccess);
            Assert.True(resOn.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, resOn.VerificationResult!.Status);
            Assert.True(resOn.VerificationResult.IsComplete);
            Assert.Equal(4, resOn.VerificationResult.CheckedSourceFileCount);
            Assert.Equal(5, resOn.VerificationResult.Metrics.ExpectedRetainedRowCount);
            Assert.Equal(5, resOn.VerificationResult.Metrics.ActualRowCount);
            Assert.Equal(30, resOn.VerificationResult.Metrics.CheckedCellCount);
            Assert.Contains(FtImportProgressPhase.Verifying, phases);
            Assert.Contains(FtImportProgressPhase.Committing, phases);

            wsOffId = resOff.Worksheet!.Id;
            wsOnId = resOn.Worksheet!.Id;
            await db.CheckpointAsync(Token);
        }

        // Reopen database and verify committed data matches independently authored expectations AND OFF == ON.
        using (var reopened = _storage.Open(dbPath))
        {
            var colRepo = new DuckDbWorksheetColumnRepository(reopened, TimeProvider.System);
            var rawStore = new DuckDbWorksheetRawDataStore(reopened);

            var colsOff = await colRepo.GetByWorksheetIdAsync(wsOffId, Token);
            var colsOn = await colRepo.GetByWorksheetIdAsync(wsOnId, Token);
            Assert.Equal(colsOff.Select(c => (c.Name, c.DataType)), colsOn.Select(c => (c.Name, c.DataType)));
            Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", "VDD", "IDD"], colsOn.Select(c => c.Name));

            var blockOn = await rawStore.ReadColumnsAsync(wsOnId, colsOn.Select(c => c.Id).ToArray(), 0, 10, Token);
            Assert.Equal(5, blockOn.RowCount);

            var lots = ((StringRawDataColumn)blockOn.Columns[0]).Values;
            var bins = ((StringRawDataColumn)blockOn.Columns[1]).Values;
            var sites = ((StringRawDataColumn)blockOn.Columns[2]).Values;
            var roles = ((StringRawDataColumn)blockOn.Columns[3]).Values;
            var vdds = ((NumericRawDataColumn)blockOn.Columns[4]).Values;
            var idds = ((NumericRawDataColumn)blockOn.Columns[5]).Values;

            Assert.Equal(["LOT01", "LOT01", "LOT01", "LOT01", "LOT02"], lots);
            Assert.Equal(["01", "99", "01", "05", "05"], bins);
            Assert.Equal(["01", null, "03", "02", "01"], sites);
            Assert.Equal(["Original", "Original", "Original", "Retest", "Original"], roles);
            Assert.Equal([1.25, 1.30, 1.20, 1.11, 1.18], vdds);
            Assert.Equal([1.5e-12, null, null, 3.5e-12, 0.0], idds);
        }
    }

    [Theory]
    [InlineData(ExternalHeaderMappingMode.Replace, "Vcore", "Vcore_2")]
    [InlineData(ExternalHeaderMappingMode.Combine, "VDD_Vcore", "VDD__2_Vcore_2")]
    public async Task Import_VerificationOn_Reg_Composite_DuplicateHeaders_ExternalHeaderReplaceAndCombine_Passes(
        ExternalHeaderMappingMode mode,
        string expectedCol1,
        string expectedCol2)
    {
        var dir = CreateScenarioDir($"on_reg_{mode}");
        WriteFile(dir, "E320.2026.LOT9_T_F2_1.reg",
            "META,Tester=V93000\n" +
            "HDR,BIN_SITE,,-1,VDD,VDD\n" +
            "UNIT,NA,,,V,V\n" +
            "DATA1,01/S1,x,y,1.01,2.02\n" +
            "DATA2,01/S2,x,y,1.03,2.04\n");

        var profile = CreateStructuredProfile() with
        {
            FilenameRules = CreateStructuredProfile().FilenameRules with { AcceptedExtensions = [".reg"] },
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "HDR", MatchMode = KeywordMatchMode.Exact },
                UnitRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "UNIT", MatchMode = KeywordMatchMode.Exact },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.KeywordMatch, ColumnIndex = 0, Keyword = "DATA", MatchMode = KeywordMatchMode.StartsWith },
                CompositeFields =
                [
                    new CompositeFieldRule(
                        new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN_SITE" },
                        "/",
                        ["BIN_OUT", "SITE_OUT"],
                        CompositeSplitMode.Literal)
                ],
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN_OUT" },
                SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE_OUT" },
                IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "HDR" }]
            }
        };

        var extOptions = new ExternalHeaderMappingOptions(
            mode,
            new ExternalHeaderMappingSpec(
                ExternalHeaderInputFormat.Csv,
                "map.csv",
                [
                    new ExternalHeaderMappingEntry(0, "VDD", "Vcore"),
                    new ExternalHeaderMappingEntry(1, "VDD__2", "Vcore_2")
                ],
                2));

        var prepared = PrepareFolder(profile, dir, ["VDD", "VDD__2"], extOptions);
        var (db, project) = await CreateDbWithProjectAsync($"reg_{mode}");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            var res = await _importer.ImportAsync(creator, project.Id, $"WS_{mode}", prepared, cancellationToken: Token, verifyImportedData: true);

            Assert.True(res.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
            Assert.Equal(["Lot_ID", "Bin", "Site", "Test_Role", expectedCol1, expectedCol2], res.Columns.Select(c => c.Name));
        }
    }

    [Fact]
    public async Task Import_VerificationOn_RegZip_UnnumberedRetest_Passes_AndPersistsAcrossReopen()
    {
        var dir = CreateScenarioDir("on_zip_unnum");
        WriteZipFile(dir, "E320.2026.LOTZ_T_F1_1.Reg.zip", "LOTZ_F1.Reg",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U1,01,1,1.80\n" +
            "U2,05,2,1.90\n"); // RetestFail excluded because unnumbered retest exists
        WriteZipFile(dir, "E320.2026.LOTZ_T_F1R_1.Reg.zip", "LOTZ_F1R.Reg",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n" +
            "U2,05,2,1.95\n"); // Unnumbered retest retains all

        var profile = CreateStructuredProfile();
        var prepared = PrepareFolder(profile, dir, ["VDD"]);

        var dbPath = Path.Combine(_tempRoot, "on_zip_unnum.yat");
        Guid wsId;
        using (var db = _storage.Create(dbPath))
        {
            var project = new Project { Id = Guid.NewGuid(), Name = "P", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await new DuckDbProjectRepository(db).AddAsync(project, Token);
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            var res = await _importer.ImportAsync(creator, project.Id, "WS_ZIP", prepared, cancellationToken: Token, verifyImportedData: true);
            Assert.True(res.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
            Assert.Equal(2, res.TotalRetainedRowCount);
            wsId = res.Worksheet!.Id;
            await db.CheckpointAsync(Token);
        }

        using (var reopened = _storage.Open(dbPath))
        {
            var rawStore = new DuckDbWorksheetRawDataStore(reopened);
            Assert.Equal(2, await rawStore.GetWorksheetRowCountAsync(wsId, Token));
        }
    }

    // =========================================================================
    // Actual Transaction Fault Injection (Real DuckDB Mutations)
    // =========================================================================

    [Theory]
    [InlineData("delete_row")]
    [InlineData("insert_trailing_row")]
    [InlineData("negative_row_index")]
    [InlineData("duplicate_row_index")]
    [InlineData("tiny_numeric_diff")]
    [InlineData("system_bin_leading_zero_lost")]
    [InlineData("null_replaced_with_zero")]
    [InlineData("swap_duplicate_columns")]
    [InlineData("tamper_external_header_metadata")]
    [InlineData("foreign_raw_column_block_id")]
    [InlineData("extra_physical_column")]
    [InlineData("missing_physical_column")]
    [InlineData("mistyped_physical_column")]
    [InlineData("drop_physical_table")]
    public async Task FaultInjection_RealDuckDbMutation_DetectsAndRollsBackWithoutOrphans(string mutationKind)
    {
        var dir = CreateScenarioDir($"fault_{mutationKind}");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,VDD,IDD\n" +
            "U1,01,01,1.11,2.22,1.0e-12\n" +
            "U2,01,02,1.33,2.44,N/A\n");

        var extOptions = new ExternalHeaderMappingOptions(
            ExternalHeaderMappingMode.Replace,
            new ExternalHeaderMappingSpec(
                ExternalHeaderInputFormat.Csv,
                "m.csv",
                [new ExternalHeaderMappingEntry(0, "VDD", "Vcore")],
                1));

        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD", "VDD__2", "IDD"], extOptions);
        var (db, project) = await CreateDbWithProjectAsync($"fault_{mutationKind}");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            creator.PreVerificationMutationHook = (conn, wsId, blockId, tableName) =>
            {
                var qt = DuckDbIdentifiers.Quote(tableName);
                var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
                var binCol = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[1].Id));
                var vdd1Col = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[4].Id));
                var vdd2Col = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[5].Id));
                var iddCol = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[6].Id));

                switch (mutationKind)
                {
                    case "delete_row":
                        DuckDbRawCatalog.Execute(conn, $"DELETE FROM {qt} WHERE row_index = 1");
                        DuckDbRawCatalog.Execute(conn, "UPDATE raw_block SET row_count = 1 WHERE block_id = $b", ("b", blockId));
                        break;
                    case "insert_trailing_row":
                        DuckDbRawCatalog.Execute(conn, $"INSERT INTO {qt} VALUES (2, 'LOT1', '01', '03', 'Original', 1.0, 2.0, 3.0)");
                        DuckDbRawCatalog.Execute(conn, "UPDATE raw_block SET row_count = 3 WHERE block_id = $b", ("b", blockId));
                        break;
                    case "negative_row_index":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET row_index = -1 WHERE row_index = 0");
                        break;
                    case "duplicate_row_index":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET row_index = 0 WHERE row_index = 1");
                        break;
                    case "tiny_numeric_diff":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET {iddCol} = 1.000001e-12 WHERE row_index = 0");
                        break;
                    case "system_bin_leading_zero_lost":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET {binCol} = '1' WHERE row_index = 0");
                        break;
                    case "null_replaced_with_zero":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET {iddCol} = 0.0 WHERE row_index = 1");
                        break;
                    case "swap_duplicate_columns":
                        DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET {vdd1Col} = 2.22, {vdd2Col} = 1.11 WHERE row_index = 0");
                        break;
                    case "tamper_external_header_metadata":
                        DuckDbRawCatalog.Execute(conn, "UPDATE worksheet_column SET name = 'WRONG_NAME' WHERE id = $id", ("id", cols[4].Id));
                        break;
                    case "foreign_raw_column_block_id":
                        DuckDbRawCatalog.Execute(conn, "UPDATE raw_column SET block_id = $b WHERE column_id = $id", ("b", Guid.NewGuid()), ("id", cols[4].Id));
                        break;
                    case "extra_physical_column":
                        DuckDbRawCatalog.Execute(conn, $"ALTER TABLE {qt} ADD COLUMN extra_orphan DOUBLE");
                        break;
                    case "missing_physical_column":
                        DuckDbRawCatalog.Execute(conn, $"ALTER TABLE {qt} DROP COLUMN {iddCol}");
                        break;
                    case "mistyped_physical_column":
                        DuckDbRawCatalog.Execute(conn, $"ALTER TABLE {qt} ALTER COLUMN {iddCol} TYPE VARCHAR");
                        break;
                    case "drop_physical_table":
                        DuckDbRawCatalog.Execute(conn, $"DROP TABLE {qt}");
                        break;
                }
            };

            var res = await _importer.ImportAsync(creator, project.Id, "WS_MUT", prepared, cancellationToken: Token, verifyImportedData: true);

            Assert.False(res.IsSuccess);
            Assert.Null(res.Worksheet);
            Assert.NotNull(res.VerificationResult);
            Assert.NotEqual(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
            AssertZeroOrphans(db, project.Id, expectedWorksheets: 0, expectedBlockTables: 0);
        }
    }

    [Fact]
    public async Task FaultInjection_MissingOrIncompleteDigest_And_SameLengthSourceModification_And_SourceRemoval_RollsBack()
    {
        // 1. Missing / incomplete expected digest inside real DuckDB pre-commit verification rolls back cleanly.
        {
            var dir = CreateScenarioDir("fault_digest_incomplete");
            var filePath = WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("fault_digest_incomplete");
            using (db)
            {
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
                var verifier = new FtImportVerificationService();
                var src = prepared.Sources[0];
                var incompleteDigest = new FtSourceDigest(FtSourceDigestScope.PlainTextRawBytes, null, new string('0', 64), 10, IsComplete: false);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    creator.CreateWorksheetAsync(
                        new AtomicWorksheetCreateRequest(project.Id, "WS_BAD_DIGEST", prepared.OutputColumns),
                        writer =>
                        {
                            writer.BeginRow();
                            writer.WriteString("LOT1");
                            writer.WriteString("01");
                            writer.WriteString("1");
                            writer.WriteString("Original");
                            writer.WriteDouble(1.25);
                            writer.EndRow();
                        },
                        (reader, ct) =>
                        {
                            var req = new FtImportVerificationRequest(
                                "WS_BAD_DIGEST",
                                prepared.ProfileSnapshot,
                                ["VDD"],
                                ExternalHeaderMappingOptions.Disabled,
                                [new FtImportVerificationSourceInput(filePath, src.SourceFile.FileName, src.SourceFile.LotId, src.SourceFile.TestStage, src.SourceFile.TestRole, src.SourceFile.RetestRound, src.FileStamp!, incompleteDigest)]);
                            var vr = verifier.Verify(req, reader, cancellationToken: ct);
                            Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, vr.FailureKind);
                            throw new InvalidOperationException(vr.SummaryMessage);
                        },
                        Token));

                AssertZeroOrphans(db, project.Id, 0, 0);
            }
        }

        // 3. Same-length, same-LastWriteTimeUtc source modification between streaming and verification
        {
            var dir = CreateScenarioDir("fault_same_len_mod");
            var filePath = WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
            var origMtime = File.GetLastWriteTimeUtc(filePath);
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("fault_same_len_mod");
            using (db)
            {
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
                creator.PreVerificationMutationHook = (_, _, _, _) =>
                {
                    File.WriteAllText(filePath, "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.26\n", new UTF8Encoding(false));
                    File.SetLastWriteTimeUtc(filePath, origMtime);
                };

                var res = await _importer.ImportAsync(creator, project.Id, "WS", prepared, cancellationToken: Token, verifyImportedData: true);

                Assert.False(res.IsSuccess);
                Assert.NotEqual(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
                AssertZeroOrphans(db, project.Id, 0, 0);
            }
        }

        // 4. Source removal before verification
        {
            var dir = CreateScenarioDir("fault_source_removed");
            var filePath = WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("fault_source_removed");
            using (db)
            {
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
                creator.PreVerificationMutationHook = (_, _, _, _) => File.Delete(filePath);

                var res = await _importer.ImportAsync(creator, project.Id, "WS", prepared, cancellationToken: Token, verifyImportedData: true);

                Assert.False(res.IsSuccess);
                Assert.Equal(FtImportVerificationFailureKind.SourceIntegrityFailed, res.VerificationResult!.FailureKind);
                AssertZeroOrphans(db, project.Id, 0, 0);
            }
        }
    }

    // =========================================================================
    // Rollback, Cancellation, Reader Lifetime, and Existing Worksheet Preservation
    // =========================================================================

    [Fact]
    public async Task Rollback_PreservesExistingUnrelatedWorksheet_LeavesZeroOrphans_AndDbRemainsUsable()
    {
        var dir = CreateScenarioDir("preserve_existing");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\nU2,01,2,1.35\n");
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);

        var (db, project) = await CreateDbWithProjectAsync("preserve_existing");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            // 1. Commit an existing unrelated worksheet first.
            var baseline = await _importer.ImportAsync(creator, project.Id, "Existing_WS", prepared, cancellationToken: Token, verifyImportedData: true);
            Assert.True(baseline.IsSuccess);

            // 2. Run a second import that fails verification via mutation -> must roll back cleanly.
            creator.PreVerificationMutationHook = (conn, wsId, _, tableName) =>
            {
                var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
                var vdd = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[4].Id));
                DuckDbRawCatalog.Execute(conn, $"UPDATE {DuckDbIdentifiers.Quote(tableName)} SET {vdd} = 999.0 WHERE row_index = 0");
            };

            var failed = await _importer.ImportAsync(creator, project.Id, "Failed_WS", prepared, cancellationToken: Token, verifyImportedData: true);
            Assert.False(failed.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Mismatch, failed.VerificationResult!.Status);
            AssertZeroOrphans(db, project.Id, expectedWorksheets: 1, expectedBlockTables: 1);

            // 3. Database remains usable for a subsequent valid import, and Existing_WS is untouched.
            creator.PreVerificationMutationHook = null;
            var recovered = await _importer.ImportAsync(creator, project.Id, "Recovered_WS", prepared, cancellationToken: Token, verifyImportedData: true);
            Assert.True(recovered.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, recovered.VerificationResult!.Status);
            AssertZeroOrphans(db, project.Id, expectedWorksheets: 2, expectedBlockTables: 2);

            var rawStore = new DuckDbWorksheetRawDataStore(db);
            var existingBlock = await rawStore.ReadColumnsAsync(baseline.Worksheet!.Id, baseline.Columns.Select(c => c.Id).ToArray(), 0, 10, Token);
            Assert.Equal([1.25, 1.35], ((NumericRawDataColumn)existingBlock.Columns[4]).Values);
        }
    }

    [Fact]
    public async Task Cancellation_DuringVerification_And_AfterVerificationBeforeCommit_RollsBackCleanly()
    {
        var dir = CreateScenarioDir("cancel_verif");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\nU2,01,2,1.35\n");
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);

        var (db, project) = await CreateDbWithProjectAsync("cancel_verif");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            // 1. Deterministic cancellation during Verifying phase.
            using (var cts = new CancellationTokenSource())
            {
                var progress = new InlineProgress<FtImportProgress>(p =>
                {
                    if (p.Phase == FtImportProgressPhase.Verifying)
                    {
                        cts.Cancel();
                    }
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    _importer.ImportAsync(creator, project.Id, "Cancel_During_Verif", prepared, progress: progress, cancellationToken: cts.Token, verifyImportedData: true));
                AssertZeroOrphans(db, project.Id, expectedWorksheets: 0, expectedBlockTables: 0);
            }

            // 2. Deterministic cancellation AFTER verification passed, BEFORE commit.
            using (var cts = new CancellationTokenSource())
            {
                creator.PhaseHook = phase =>
                {
                    if (phase == DuckDbAtomicWorksheetPhase.AfterVerification)
                    {
                        cts.Cancel();
                    }
                };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    _importer.ImportAsync(creator, project.Id, "Cancel_After_Verif", prepared, cancellationToken: cts.Token, verifyImportedData: true));
                AssertZeroOrphans(db, project.Id, expectedWorksheets: 0, expectedBlockTables: 0);
            }

            // 3. Reader cannot escape its transaction lifetime.
            creator.PhaseHook = null;
            IWorksheetVerificationReader? escapedReader = null;
            await creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(project.Id, "EscapeTest", prepared.OutputColumns),
                writer =>
                {
                    writer.BeginRow();
                    writer.WriteString("LOT1");
                    writer.WriteString("01");
                    writer.WriteString("1");
                    writer.WriteString("Original");
                    writer.WriteDouble(1.25);
                    writer.EndRow();
                },
                (reader, _) => escapedReader = reader,
                Token);

            Assert.NotNull(escapedReader);
            Assert.Throws<ObjectDisposedException>(() => escapedReader!.GetSnapshot(Token));
        }
    }

    // =========================================================================
    // C-R02..C-R06 Targeted Closure Controls
    // =========================================================================

    [Fact]
    public async Task C_R02_Import_VerificationOn_ReplaceWithZeroMissingPolicy_PassesAndPersistsAcrossReopen()
    {
        var dir = CreateScenarioDir("on_replace_zero");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv",
            "UNIT_ID,SOFT_BIN,SITE_NUM,VDD,IDD\n" +
            "U1,01,1,1.25,N/A\n" +
            "U2,01,2,1.30,\n");

        var baseProfile = CreateStructuredProfile();
        var profile = baseProfile with
        {
            MissingValueRules = new MissingValueRuleSet
            {
                Markers = ["", "N/A"],
                Policy = MissingValuePolicy.ReplaceWithZero
            }
        };

        var prepared = PrepareFolder(profile, dir, ["VDD", "IDD"]);
        var dbPath = Path.Combine(_tempRoot, "on_replace_zero.yat");
        Guid wsOffId;
        Guid wsOnId;
        using (var db = _storage.Create(dbPath))
        {
            var project = new Project { Id = Guid.NewGuid(), Name = "P", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await new DuckDbProjectRepository(db).AddAsync(project, Token);
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);

            var resOff = await _importer.ImportAsync(creator, project.Id, "WS_OFF", prepared, cancellationToken: Token, verifyImportedData: false);
            var resOn = await _importer.ImportAsync(creator, project.Id, "WS_ON", prepared, cancellationToken: Token, verifyImportedData: true);

            Assert.True(resOff.IsSuccess);
            Assert.True(resOn.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, resOn.VerificationResult!.Status);
            wsOffId = resOff.Worksheet!.Id;
            wsOnId = resOn.Worksheet!.Id;
            await db.CheckpointAsync(Token);
        }

        using (var reopened = _storage.Open(dbPath))
        {
            var colRepo = new DuckDbWorksheetColumnRepository(reopened, TimeProvider.System);
            var rawStore = new DuckDbWorksheetRawDataStore(reopened);
            var colsOff = await colRepo.GetByWorksheetIdAsync(wsOffId, Token);
            var colsOn = await colRepo.GetByWorksheetIdAsync(wsOnId, Token);
            var blockOff = await rawStore.ReadColumnsAsync(wsOffId, colsOff.Select(c => c.Id).ToArray(), 0, 10, Token);
            var blockOn = await rawStore.ReadColumnsAsync(wsOnId, colsOn.Select(c => c.Id).ToArray(), 0, 10, Token);

            Assert.Equal([1.25, 1.30], ((NumericRawDataColumn)blockOn.Columns[4]).Values);
            Assert.Equal([0.0, 0.0], ((NumericRawDataColumn)blockOn.Columns[5]).Values);
            Assert.Equal(((NumericRawDataColumn)blockOff.Columns[5]).Values, ((NumericRawDataColumn)blockOn.Columns[5]).Values);
        }
    }

    [Fact]
    public async Task C_R03_LegacyThreeArgCreator_SucceedsWhenOff_AndFailsClosedWhenOn()
    {
        var dir = CreateScenarioDir("cr03_legacy");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
        var legacyCreator = new LegacyThreeArgOnlyWorksheetCreator();

        var offResult = await _importer.ImportAsync(legacyCreator, Guid.NewGuid(), "WS_OFF", prepared, cancellationToken: Token, verifyImportedData: false);
        Assert.True(offResult.IsSuccess);
        Assert.Equal(1, legacyCreator.ThreeArgCallCount);
        Assert.Equal(FtImportVerificationStatus.Disabled, offResult.VerificationResult!.Status);

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            _importer.ImportAsync(legacyCreator, Guid.NewGuid(), "WS_ON", prepared, cancellationToken: Token, verifyImportedData: true));
    }

    [Fact]
    public async Task C_R04_VerificationMismatchFollowedByRollbackFailure_MarksDatabaseFaultedAndRejectsSubsequentOps()
    {
        var dir = CreateScenarioDir("cr04_rb_fail");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);

        var (db, project) = await CreateDbWithProjectAsync("cr04_rb_fail");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System)
            {
                PreVerificationMutationHook = (conn, wsId, _, tableName) =>
                {
                    var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
                    var vdd = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[4].Id));
                    DuckDbRawCatalog.Execute(conn, $"UPDATE {DuckDbIdentifiers.Quote(tableName)} SET {vdd} = 9.99 WHERE row_index = 0");
                },
                PhaseHook = phase =>
                {
                    if (phase == DuckDbAtomicWorksheetPhase.BeforeRollback)
                    {
                        throw new IOException("simulated-rollback-failure-after-verif-mismatch");
                    }
                }
            };

            var ex = await Assert.ThrowsAsync<ProjectStorageException>(() =>
                _importer.ImportAsync(creator, project.Id, "WS_RB_FAIL", prepared, cancellationToken: Token, verifyImportedData: true));

            Assert.Equal(ProjectStorageError.StorageFailure, ex.Error);
            Assert.Contains("rollback", ex.Message, StringComparison.OrdinalIgnoreCase);
            var agg = Assert.IsType<AggregateException>(ex.InnerException);
            Assert.Contains(agg.InnerExceptions, e => e is IOException && e.Message == "simulated-rollback-failure-after-verif-mismatch");

            // Subsequent database operations must be rejected because database is marked faulted.
            var repo = new DuckDbWorksheetRepository(db);
            var postFaultEx = await Assert.ThrowsAsync<ProjectStorageException>(() => repo.GetByProjectIdAsync(project.Id, Token));
            Assert.Equal(ProjectStorageError.StorageFailure, postFaultEx.Error);
        }
    }

    [Fact]
    public async Task C_R05_SourceModifiedAfterVerificationBeforeCommit_And_PostCommitCancellation_And_RowProcessingCancel()
    {
        // 1. Source stamp changed after verification passed and before commit -> rolls back cleanly.
        {
            var dir = CreateScenarioDir("cr05_post_verif_stamp");
            var filePath = WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("cr05_post_verif_stamp");
            using (db)
            {
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
                // Mutate source file immediately when verification cursor is disposed (after verification passes, before post-verification stamp check).
                var wrappedCreator = new OnCursorDisposeCreator(creator, () =>
                    File.WriteAllText(filePath, "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\nU2,01,1,1.35\n", new UTF8Encoding(false)));

                var res = await _importer.ImportAsync(wrappedCreator, project.Id, "WS_STAMP_POST_VERIF", prepared, cancellationToken: Token, verifyImportedData: true);
                Assert.False(res.IsSuccess);
                Assert.Contains(res.Errors, e => e.Code == FtImportDiagnosticCode.VerificationSourceIntegrityFailed);
                AssertZeroOrphans(db, project.Id, 0, 0);
            }
        }

        // 2. Cancellation during actual verification row processing (after >0 rows verified) -> rolls back cleanly.
        {
            var dir = CreateScenarioDir("cr05_cancel_mid_rows");
            var sb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n");
            for (var i = 0; i < 6_000; i++)
            {
                sb.Append($"U{i},01,1,1.25\n");
            }

            WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", sb.ToString());
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("cr05_cancel_mid_rows");
            using (db)
            {
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
                using var cts = new CancellationTokenSource();
                long verifiedAtCancel = 0;
                var progress = new InlineProgress<FtImportProgress>(_ => { });
                // Trigger cancellation once verification actually processed >= 4,096 rows via verification progress or reader hook.
                creator.PhaseHook = null;
                var verSvc = new FtImportVerificationService();
                var importerWithVerif = new FtStreamingImportService(verifier: verSvc);
                // Use AfterWorksheetFinalize + separate Progress<FtImportProgress> isn't granular inside transaction; test via IAtomicWorksheetCreator wrapper:
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    importerWithVerif.ImportAsync(
                        new RowCountingCancelCreator(creator, cancelAfterVerifiedRows: 4_096, cts, r => verifiedAtCancel = r),
                        project.Id,
                        "WS_CANCEL_ROWS",
                        prepared,
                        progress: progress,
                        cancellationToken: cts.Token,
                        verifyImportedData: true));

                Assert.True(verifiedAtCancel >= 4_096, $"Expected >= 4096 verified rows before cancel, got {verifiedAtCancel}.");
                AssertZeroOrphans(db, project.Id, 0, 0);
            }
        }

        // 3. Cancellation AFTER successful commit does NOT incorrectly report rollback.
        {
            var dir = CreateScenarioDir("cr05_post_commit_cancel");
            WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
            var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
            var (db, project) = await CreateDbWithProjectAsync("cr05_post_commit_cancel");
            using (db)
            {
                using var cts = new CancellationTokenSource();
                var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System)
                {
                    PhaseHook = phase =>
                    {
                        if (phase == DuckDbAtomicWorksheetPhase.AfterCommit)
                        {
                            cts.Cancel();
                        }
                    }
                };

                var res = await _importer.ImportAsync(creator, project.Id, "WS_COMMIT_THEN_CANCEL", prepared, cancellationToken: cts.Token, verifyImportedData: true);

                Assert.True(res.IsSuccess);
                Assert.NotNull(res.Worksheet);
                Assert.Equal(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
                AssertZeroOrphans(db, project.Id, 1, 1);
            }
        }
    }

    [Fact]
    public async Task C_R06_EscapedReaderAndEscapedCursor_AreRejectedWithObjectDisposedException()
    {
        var dir = CreateScenarioDir("cr06_escaped");
        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", "UNIT_ID,SOFT_BIN,SITE_NUM,VDD\nU1,01,1,1.25\n");
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
        var (db, project) = await CreateDbWithProjectAsync("cr06_escaped");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            IWorksheetVerificationReader? escapedReader = null;
            IWorksheetVerificationRowCursor? escapedCursor = null;

            var committed = await creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(project.Id, "WS_ESCAPE", prepared.OutputColumns),
                writer =>
                {
                    writer.BeginRow();
                    writer.WriteString("LOT1");
                    writer.WriteString("01");
                    writer.WriteString("1");
                    writer.WriteString("Original");
                    writer.WriteDouble(1.25);
                    writer.EndRow();
                },
                (reader, ct) =>
                {
                    escapedReader = reader;
                    var snap = reader.GetSnapshot(ct);
                    escapedCursor = reader.OpenRowCursor(snap.Columns.Select(c => c.Id).ToArray(), ct);
                    Assert.True(escapedCursor.MoveNext());
                },
                Token);

            Assert.NotNull(committed.Worksheet);
            Assert.NotNull(escapedReader);
            Assert.NotNull(escapedCursor);
            Assert.Throws<ObjectDisposedException>(() => escapedReader!.GetSnapshot(Token));
            Assert.Throws<ObjectDisposedException>(() => escapedCursor!.MoveNext());
            Assert.Throws<ObjectDisposedException>(() => escapedCursor!.CurrentRowIndex);
            Assert.Throws<ObjectDisposedException>(() => escapedCursor!.GetDouble(4));
        }
    }

    private sealed class LegacyThreeArgOnlyWorksheetCreator : IAtomicWorksheetCreator
    {
        public int ThreeArgCallCount { get; private set; }

        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            CancellationToken cancellationToken = default)
        {
            ThreeArgCallCount++;
            var ws = new Worksheet
            {
                Id = Guid.NewGuid(),
                ProjectId = request.ProjectId,
                Name = request.WorksheetName,
                RowCount = 1,
                ColumnCount = request.Columns.Count,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            var cols = request.Columns.Select((c, idx) => new WorksheetColumn
            {
                Id = Guid.NewGuid(),
                WorksheetId = ws.Id,
                Index = idx,
                Name = c.Name,
                DataType = c.DataType,
                SemanticType = c.SemanticType,
                Unit = c.Unit
            }).ToArray();
            return Task.FromResult(new CreatedWorksheetResult(ws, cols));
        }
    }

    private sealed class RowCountingCancelCreator(
        IAtomicWorksheetCreator inner,
        long cancelAfterVerifiedRows,
        CancellationTokenSource cts,
        Action<long> recordVerifiedRows) : IAtomicWorksheetCreator
    {
        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            CancellationToken cancellationToken = default) =>
            inner.CreateWorksheetAsync(request, writeRows, cancellationToken);

        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            Action<IWorksheetVerificationReader, CancellationToken>? verifyBeforeCommit,
            CancellationToken cancellationToken = default)
        {
            return inner.CreateWorksheetAsync(
                request,
                writeRows,
                verifyBeforeCommit is null
                    ? null
                    : (reader, ct) => verifyBeforeCommit(new CountingReader(reader, cancelAfterVerifiedRows, cts, recordVerifiedRows), ct),
                cancellationToken);
        }

        private sealed class CountingReader(
            IWorksheetVerificationReader innerReader,
            long threshold,
            CancellationTokenSource cts,
            Action<long> recordRows) : IWorksheetVerificationReader
        {
            public WorksheetVerificationSnapshot GetSnapshot(CancellationToken cancellationToken = default) =>
                innerReader.GetSnapshot(cancellationToken);

            public IWorksheetVerificationRowCursor OpenRowCursor(IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default) =>
                new CountingCursor(innerReader.OpenRowCursor(columnIds, cancellationToken), threshold, cts, recordRows);

            private sealed class CountingCursor(
                IWorksheetVerificationRowCursor innerCursor,
                long threshold,
                CancellationTokenSource cts,
                Action<long> recordRows) : IWorksheetVerificationRowCursor
            {
                private long _count;
                public int ColumnCount => innerCursor.ColumnCount;
                public long CurrentRowIndex => innerCursor.CurrentRowIndex;
                public bool IsNull(int columnIndex) => innerCursor.IsNull(columnIndex);
                public string GetString(int columnIndex) => innerCursor.GetString(columnIndex);
                public double GetDouble(int columnIndex) => innerCursor.GetDouble(columnIndex);
                public void Dispose() => innerCursor.Dispose();

                public bool MoveNext()
                {
                    var ok = innerCursor.MoveNext();
                    if (ok)
                    {
                        _count++;
                        if (_count == threshold)
                        {
                            recordRows(_count);
                            cts.Cancel();
                        }
                    }

                    return ok;
                }
            }
        }
    }

    private sealed class OnCursorDisposeCreator(
        IAtomicWorksheetCreator inner,
        Action onCursorDispose) : IAtomicWorksheetCreator
    {
        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            CancellationToken cancellationToken = default) =>
            inner.CreateWorksheetAsync(request, writeRows, cancellationToken);

        public Task<CreatedWorksheetResult> CreateWorksheetAsync(
            AtomicWorksheetCreateRequest request,
            Action<IRawDataRowWriter> writeRows,
            Action<IWorksheetVerificationReader, CancellationToken>? verifyBeforeCommit,
            CancellationToken cancellationToken = default) =>
            inner.CreateWorksheetAsync(
                request,
                writeRows,
                verifyBeforeCommit is null
                    ? null
                    : (reader, ct) => verifyBeforeCommit(new HookReader(reader, onCursorDispose), ct),
                cancellationToken);

        private sealed class HookReader(IWorksheetVerificationReader innerReader, Action onDispose) : IWorksheetVerificationReader
        {
            public WorksheetVerificationSnapshot GetSnapshot(CancellationToken cancellationToken = default) =>
                innerReader.GetSnapshot(cancellationToken);

            public IWorksheetVerificationRowCursor OpenRowCursor(IReadOnlyList<Guid> columnIds, CancellationToken cancellationToken = default) =>
                new HookCursor(innerReader.OpenRowCursor(columnIds, cancellationToken), onDispose);

            private sealed class HookCursor(IWorksheetVerificationRowCursor innerCursor, Action onDispose) : IWorksheetVerificationRowCursor
            {
                private bool _fired;
                public int ColumnCount => innerCursor.ColumnCount;
                public long CurrentRowIndex => innerCursor.CurrentRowIndex;
                public bool MoveNext() => innerCursor.MoveNext();
                public bool IsNull(int columnIndex) => innerCursor.IsNull(columnIndex);
                public string GetString(int columnIndex) => innerCursor.GetString(columnIndex);
                public double GetDouble(int columnIndex) => innerCursor.GetDouble(columnIndex);
                public void Dispose()
                {
                    innerCursor.Dispose();
                    if (!_fired)
                    {
                        _fired = true;
                        onDispose();
                    }
                }
            }
        }
    }

    // =========================================================================
    // FT-E04C-R Bounded-Range Window Boundary & Continuity Controls
    // =========================================================================

    [Theory]
    [InlineData(4_095, 1)]
    [InlineData(4_096, 1)]
    [InlineData(4_097, 2)]
    [InlineData(9_000, 3)]
    public async Task BoundedCursor_RowsBelowEqualAboveAndPartialFinalWindow_Passes(int rowCount, int expectedWindows)
    {
        var dir = CreateScenarioDir($"win_count_{rowCount}");
        var sb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n");
        for (var i = 0; i < rowCount; i++)
        {
            sb.Append($"U{i},01,{(i % 4) + 1},{(1.0 + i * 0.0001).ToString("F4", CultureInfo.InvariantCulture)}\n");
        }

        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", sb.ToString());
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
        var (db, project) = await CreateDbWithProjectAsync($"win_count_{rowCount}");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            var res = await _importer.ImportAsync(creator, project.Id, $"WS_{rowCount}", prepared, cancellationToken: Token, verifyImportedData: true);

            Assert.True(res.IsSuccess);
            Assert.Equal(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
            Assert.Equal(rowCount, res.TotalRetainedRowCount);

            var expectedCols = 5; // 4 metadata + 1 measurement
            var winSize = DuckDbTransactionWorksheetVerificationReader.ComputeWindowRows(expectedCols);
            var actualWindows = (int)Math.Ceiling((double)rowCount / winSize);
            Assert.Equal(expectedWindows, actualWindows);
        }
    }

    [Theory]
    [InlineData("balanced_dup_missing_across_boundary")]
    [InlineData("missing_at_boundary")]
    [InlineData("duplicate_at_boundary")]
    [InlineData("negative_at_boundary")]
    [InlineData("later_window_value_mismatch")]
    [InlineData("trailing_row_beyond_expected")]
    public async Task BoundedCursor_BoundaryMutations_DetectedAndRolledBack(string kind)
    {
        const int rows = 8_500; // spans 3 windows (4096 + 4096 + 308)
        var dir = CreateScenarioDir($"win_mut_{kind}");
        var sb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n");
        for (var i = 0; i < rows; i++)
        {
            sb.Append($"U{i},01,1,{(1.0 + i * 0.001).ToString("F3", CultureInfo.InvariantCulture)}\n");
        }

        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", sb.ToString());
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
        var (db, project) = await CreateDbWithProjectAsync($"win_mut_{kind}");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System)
            {
                PreVerificationMutationHook = (conn, wsId, blockId, tableName) =>
                {
                    var qt = DuckDbIdentifiers.Quote(tableName);
                    var cols = DuckDbWorksheetColumnRepository.GetByWorksheetId(conn, wsId);
                    var vddCol = DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(cols[4].Id));

                    switch (kind)
                    {
                        case "balanced_dup_missing_across_boundary":
                            // 0..4095, 4095, 4097..8499 -> MIN=0, MAX=8499, COUNT=8500 unchanged!
                            DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET row_index = 4095 WHERE row_index = 4096");
                            break;
                        case "missing_at_boundary":
                            DuckDbRawCatalog.Execute(conn, $"DELETE FROM {qt} WHERE row_index = 4095");
                            DuckDbRawCatalog.Execute(conn, "UPDATE raw_block SET row_count = $r WHERE block_id = $b", ("r", rows - 1), ("b", blockId));
                            break;
                        case "duplicate_at_boundary":
                            DuckDbRawCatalog.Execute(conn, $"INSERT INTO {qt} VALUES (4095, 'LOT1', '01', '1', 'Original', 1.0)");
                            DuckDbRawCatalog.Execute(conn, "UPDATE raw_block SET row_count = $r WHERE block_id = $b", ("r", rows + 1), ("b", blockId));
                            break;
                        case "negative_at_boundary":
                            DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET row_index = -1 WHERE row_index = 4096");
                            break;
                        case "later_window_value_mismatch":
                            DuckDbRawCatalog.Execute(conn, $"UPDATE {qt} SET {vddCol} = 999.999 WHERE row_index = 5000");
                            break;
                        case "trailing_row_beyond_expected":
                            DuckDbRawCatalog.Execute(conn, $"INSERT INTO {qt} VALUES ({rows}, 'LOT1', '01', '1', 'Original', 1.0)");
                            DuckDbRawCatalog.Execute(conn, "UPDATE raw_block SET row_count = $r WHERE block_id = $b", ("r", rows + 1), ("b", blockId));
                            break;
                    }
                }
            };

            var res = await _importer.ImportAsync(creator, project.Id, "WS_WIN_MUT", prepared, cancellationToken: Token, verifyImportedData: true);

            Assert.False(res.IsSuccess);
            Assert.NotNull(res.VerificationResult);
            Assert.NotEqual(FtImportVerificationStatus.Passed, res.VerificationResult!.Status);
            AssertZeroOrphans(db, project.Id, 0, 0);
        }
    }

    [Theory]
    [InlineData(4_096)] // exact window boundary
    [InlineData(5_500)] // inside second window
    public async Task BoundedCursor_CancelBetweenOrInsideLaterWindow_And_EarlyDispose_RollsBackCleanly(int cancelAtRow)
    {
        var dir = CreateScenarioDir($"win_cancel_{cancelAtRow}");
        var sb = new StringBuilder("UNIT_ID,SOFT_BIN,SITE_NUM,VDD\n");
        for (var i = 0; i < 8_500; i++)
        {
            sb.Append($"U{i},01,1,1.25\n");
        }

        WriteFile(dir, "E320.2026.LOT1_T_F1_1.csv", sb.ToString());
        var prepared = PrepareFolder(CreateStructuredProfile(), dir, ["VDD"]);
        var (db, project) = await CreateDbWithProjectAsync($"win_cancel_{cancelAtRow}");
        using (db)
        {
            var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
            using var cts = new CancellationTokenSource();
            long observed = 0;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _importer.ImportAsync(
                    new RowCountingCancelCreator(creator, cancelAtRow, cts, r => observed = r),
                    project.Id,
                    "WS_WIN_CANCEL",
                    prepared,
                    cancellationToken: cts.Token,
                    verifyImportedData: true));

            Assert.Equal(cancelAtRow, observed);
            AssertZeroOrphans(db, project.Id, 0, 0);

            // Early cursor disposal before complete exhaustion leaves database clean and rejects further cursor calls.
            IWorksheetVerificationRowCursor? disposedEarlyCursor = null;
            await creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(project.Id, "WS_EARLY_DISPOSE", prepared.OutputColumns),
                writer =>
                {
                    for (var i = 0; i < 5_000; i++)
                    {
                        writer.BeginRow();
                        writer.WriteString("LOT1");
                        writer.WriteString("01");
                        writer.WriteString("1");
                        writer.WriteString("Original");
                        writer.WriteDouble(1.25);
                        writer.EndRow();
                    }
                },
                (reader, ct) =>
                {
                    var snap = reader.GetSnapshot(ct);
                    var cursor = reader.OpenRowCursor(snap.Columns.Select(c => c.Id).ToArray(), ct);
                    Assert.True(cursor.MoveNext());
                    cursor.Dispose(); // dispose during window 0 before exhausting 5,000 rows
                    disposedEarlyCursor = cursor;
                },
                Token);

            Assert.NotNull(disposedEarlyCursor);
            Assert.Throws<ObjectDisposedException>(() => disposedEarlyCursor!.MoveNext());
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private string CreateScenarioDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WriteFile(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static string WriteZipFile(string dir, string zipName, string entryName, string content)
    {
        var path = Path.Combine(dir, zipName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(entryName);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
        return path;
    }

    private FtPreparedImportPlan PrepareFolder(
        ImportProfile profile,
        string dir,
        IReadOnlyList<string> selectedMeasurements,
        ExternalHeaderMappingOptions? extOptions = null)
    {
        var discovery = _discovery.DiscoverFolder(profile, dir, Token);
        var plan = new FtImportSelectionModel(discovery).BuildImportPlan().Plan!;
        var union = _schemaPrep.ScanUnionSchema(plan, Token).UnionSchema!;
        var prepared = _schemaPrep.PrepareImportPlan(union, selectedMeasurements, extOptions, Token);
        Assert.True(prepared.IsValid, string.Join("; ", prepared.Errors.Select(e => e.Message)));
        return prepared.Plan!;
    }

    private async Task<(DuckDbProjectDatabase Db, Project Project)> CreateDbWithProjectAsync(string label)
    {
        var db = _storage.Create(Path.Combine(_tempRoot, $"{label}.yat"));
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = label,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await new DuckDbProjectRepository(db).AddAsync(project, Token);
        return (db, project);
    }

    private static void AssertZeroOrphans(DuckDbProjectDatabase db, Guid projectId, int expectedWorksheets, int expectedBlockTables)
    {
        var (wsCount, colCount, blockCount, rawColCount, physicalBlkTables) = db.Execute(conn =>
        {
            var ws = Convert.ToInt32(DuckDbRawCatalog.Scalar(conn, "SELECT COUNT(*) FROM worksheet WHERE project_id = $p", ("p", projectId)), CultureInfo.InvariantCulture);
            var wc = Convert.ToInt32(DuckDbRawCatalog.Scalar(conn, "SELECT COUNT(*) FROM worksheet_column"), CultureInfo.InvariantCulture);
            var rb = Convert.ToInt32(DuckDbRawCatalog.Scalar(conn, "SELECT COUNT(*) FROM raw_block"), CultureInfo.InvariantCulture);
            var rc = Convert.ToInt32(DuckDbRawCatalog.Scalar(conn, "SELECT COUNT(*) FROM raw_column"), CultureInfo.InvariantCulture);
            var blk = Convert.ToInt32(DuckDbRawCatalog.Scalar(conn, "SELECT COUNT(*) FROM information_schema.tables WHERE table_name LIKE 'blk_%'"), CultureInfo.InvariantCulture);
            return (ws, wc, rb, rc, blk);
        }, Token);

        Assert.Equal(expectedWorksheets, wsCount);
        Assert.Equal(expectedBlockTables, blockCount);
        Assert.Equal(expectedBlockTables, physicalBlkTables);
        if (expectedWorksheets == 0)
        {
            Assert.Equal(0, colCount);
            Assert.Equal(0, rawColCount);
        }
    }

    private static ImportProfile CreateStructuredProfile() => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E04C_Structured",
        SchemaVersion = ImportProfile.CurrentSchemaVersion,
        FilenameRules = new FilenameRuleSet
        {
            AcceptedExtensions = [".csv", ".reg", ".Reg.zip"],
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
            CompositeFields = [],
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
            Policy = MissingValuePolicy.UseMissing
        }
    };

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
