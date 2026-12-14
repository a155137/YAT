using YAT.Application.Abstractions.Persistence;
using YAT.Domain.Entities;
using YAT.Domain.Enums;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class FtLotRecoveryFeasibilityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "yat-ft-e06b-b1-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private (DuckDbProjectDatabase Db, Guid ProjectId, DuckDbAtomicWorksheetCreator Creator) CreateDatabase()
    {
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.duckdb");
        var db = DuckDbProjectDatabase.Create(new DuckDbRawDataStoreSettings(dbPath), isTemporary: false, workingDirectory: _tempDir);
        var projectRepo = new DuckDbProjectRepository(db);
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "B1Project",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        projectRepo.AddAsync(project, CancellationToken.None).GetAwaiter().GetResult();
        var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
        return (db, project.Id, creator);
    }

    [Fact]
    public async Task AppenderCloseDeleteReopenCommitLeavesNoResidualRowsAndContinuousRowIndex()
    {
        var (db, projectId, creator) = CreateDatabase();
        using var _ = db;

        var columns = new[]
        {
            new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
            new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, null)
        };

        var created = await creator.CreateWorksheetAsync(
            new AtomicWorksheetCreateRequest(projectId, "WS_B1", columns),
            writer =>
            {
                var lotWriter = Assert.IsAssignableFrom<ILotScopedRawDataRowWriter>(writer);

                // Lot 1: 3 rows -> commit
                lotWriter.BeginLot();
                for (var i = 0; i < 3; i++)
                {
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_A");
                    lotWriter.WriteDouble(1.0 + i);
                    lotWriter.EndRow();
                }
                lotWriter.CommitLot();

                // Lot 2: 5000 rows -> discard mid-transaction
                lotWriter.BeginLot();
                for (var i = 0; i < 5000; i++)
                {
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_BAD");
                    lotWriter.WriteDouble(99.0 + i);
                    lotWriter.EndRow();
                }
                lotWriter.DiscardLot();

                // Lot 3: 4 rows -> commit
                lotWriter.BeginLot();
                for (var i = 0; i < 4; i++)
                {
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_C");
                    lotWriter.WriteDouble(20.0 + i);
                    lotWriter.EndRow();
                }
                lotWriter.CommitLot();
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(7, created.Worksheet.RowCount);

        // Independently read raw block table directly via DuckDB SQL
        var rows = db.Execute(conn =>
        {
            string tableName;
            using (var blkCmd = conn.CreateCommand())
            {
                blkCmd.CommandText = "SELECT table_name FROM raw_block WHERE worksheet_id = $wsId";
                blkCmd.Parameters.Add(new DuckDB.NET.Data.DuckDBParameter("wsId", created.Worksheet.Id));
                tableName = (string)blkCmd.ExecuteScalar()!;
            }

            var list = new List<(long RowIndex, string LotId, double Value)>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT \"row_index\", {DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(created.Columns[0].Id))}, {DuckDbIdentifiers.Quote(DuckDbIdentifiers.ValueColumn(created.Columns[1].Id))} FROM {DuckDbIdentifiers.Quote(tableName)} ORDER BY \"row_index\"";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add((reader.GetInt64(0), reader.GetString(1), reader.GetDouble(2)));
            }

            return list;
        });

        Assert.Equal(7, rows.Count);
        Assert.Equal([0L, 1L, 2L, 3L, 4L, 5L, 6L], rows.Select(r => r.RowIndex));
        Assert.DoesNotContain(rows, r => r.LotId == "LOT_BAD");
        Assert.Equal(["LOT_A", "LOT_A", "LOT_A", "LOT_C", "LOT_C", "LOT_C", "LOT_C"], rows.Select(r => r.LotId));
        Assert.Equal([1.0, 2.0, 3.0, 20.0, 21.0, 22.0, 23.0], rows.Select(r => r.Value));
    }

    [Fact]
    public async Task CancellationAfterLotDiscardRollsBackEntireTransactionCleanly()
    {
        var (db, projectId, creator) = CreateDatabase();
        using var _ = db;
        using var cts = new CancellationTokenSource();

        var columns = new[]
        {
            new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
            new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, null)
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(projectId, "WS_Cancel", columns),
                writer =>
                {
                    var lotWriter = (ILotScopedRawDataRowWriter)writer;
                    lotWriter.BeginLot();
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_A");
                    lotWriter.WriteDouble(1.0);
                    lotWriter.EndRow();
                    lotWriter.CommitLot();

                    lotWriter.BeginLot();
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_BAD");
                    lotWriter.WriteDouble(2.0);
                    lotWriter.EndRow();
                    lotWriter.DiscardLot();

                    cts.Cancel();
                    cts.Token.ThrowIfCancellationRequested();
                },
                cts.Token));

        var wsRepo = new DuckDbWorksheetRepository(db);
        var worksheets = await wsRepo.GetByProjectIdAsync(projectId, TestContext.Current.CancellationToken);
        Assert.Empty(worksheets);
    }

    [Fact]
    public async Task ExceptionAfterLotDiscardRollsBackEntireTransactionAndKeepsDatabaseHealthy()
    {
        var (db, projectId, creator) = CreateDatabase();
        using var _ = db;

        var columns = new[]
        {
            new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
            new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, null)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(projectId, "WS_Fail", columns),
                writer =>
                {
                    var lotWriter = (ILotScopedRawDataRowWriter)writer;
                    lotWriter.BeginLot();
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_A");
                    lotWriter.WriteDouble(1.0);
                    lotWriter.EndRow();
                    lotWriter.CommitLot();

                    lotWriter.BeginLot();
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_BAD");
                    lotWriter.WriteDouble(2.0);
                    lotWriter.EndRow();
                    lotWriter.DiscardLot();

                    throw new InvalidOperationException("Simulated fatal error after discard.");
                },
                TestContext.Current.CancellationToken));

        Assert.False(db.IsFaulted);
        var wsRepo = new DuckDbWorksheetRepository(db);
        Assert.Empty(await wsRepo.GetByProjectIdAsync(projectId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DiscardLot_WithOpenRow_ThrowsAndRollsBackCleanly()
    {
        var (db, projectId, creator) = CreateDatabase();
        using var _ = db;

        var columns = new[]
        {
            new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
            new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, null)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(projectId, "WS_OpenRowDiscard", columns),
                writer =>
                {
                    var lotWriter = (ILotScopedRawDataRowWriter)writer;
                    lotWriter.BeginLot();
                    lotWriter.BeginRow();
                    lotWriter.WriteString("LOT_PARTIAL");
                    // Deliberately leave row open and call DiscardLot
                    lotWriter.DiscardLot();
                },
                TestContext.Current.CancellationToken));

        Assert.False(db.IsFaulted);
        var wsRepo = new DuckDbWorksheetRepository(db);
        Assert.Empty(await wsRepo.GetByProjectIdAsync(projectId, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardLot_FailureBeforeDeleteOrBeforeReopen_DoesNotDoubleDisposeAndKeepsDatabaseHealthy(bool failBeforeDelete)
    {
        var (db, projectId, creator) = CreateDatabase();
        using var _ = db;

        var columns = new[]
        {
            new WorksheetColumnDefinition("Lot_ID", WorksheetDataType.String, ColumnSemanticType.Lot),
            new WorksheetColumnDefinition("Vth", WorksheetDataType.Numeric, null)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            creator.CreateWorksheetAsync(
                new AtomicWorksheetCreateRequest(projectId, "WS_DiscardFault", columns),
                writer =>
                {
                    var rawWriter = (DuckDbRawRowWriter)writer;
                    if (failBeforeDelete)
                    {
                        rawWriter.BeforeDeleteHook = () => throw new InvalidOperationException("Simulated DELETE fault.");
                    }
                    else
                    {
                        rawWriter.BeforeReopenAppenderHook = () => throw new InvalidOperationException("Simulated CreateAppender fault.");
                    }

                    rawWriter.BeginLot();
                    rawWriter.BeginRow();
                    rawWriter.WriteString("LOT_BAD");
                    rawWriter.WriteDouble(1.0);
                    rawWriter.EndRow();
                    rawWriter.DiscardLot();
                },
                TestContext.Current.CancellationToken));

        // Previous appender was cleanly closed & disposed without double-dispose; rollback succeeded and DB stays healthy.
        Assert.False(db.IsFaulted);
        var wsRepo = new DuckDbWorksheetRepository(db);
        Assert.Empty(await wsRepo.GetByProjectIdAsync(projectId, TestContext.Current.CancellationToken));
    }
}
