using System.IO.Compression;
using System.Text;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.FtImport;
using YAT.Application.ImportProfiles;
using YAT.Domain.Entities;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

public sealed class FtE01kProductionIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public FtE01kProductionIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "yat-fte01k-int-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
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
        catch
        {
        }
    }

    [Fact]
    public async Task TestingHouseA_ProductionDiscoveryGroupingAndRetestRetention_RetainsExpectedRows()
    {
        var generator = new FilenameRuleCandidateGenerator();
        const string origSample = "E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip";
        const string retSample = "E320BD-B02.20261119100429.W01-1005_TQA0204AA1_F1B45678R1_1_20261119092717_20261119100107.Reg.zip";
        var gen = generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origSample,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origSample, "X2AA11.00-1001"),
                Select(VisualFilenameRole.TestStage, origSample, "F1"),
                new(VisualFilenameRole.FilePart, origSample.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retSample,
                [
                    Select(VisualFilenameRole.LotId, retSample, "W01-1005"),
                    Select(VisualFilenameRole.TestStage, retSample, "F1"),
                    new(VisualFilenameRole.RetestRole, retSample.IndexOf("R1_", StringComparison.Ordinal), 2, "R1"),
                    new(VisualFilenameRole.RetestRound, retSample.IndexOf("R1_", StringComparison.Ordinal) + 3, 1, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            PreferredDelimiters = ['_', '.', '-']
        });
        Assert.True(gen.IsSuccess, gen.ErrorMessage);
        var profile = BuildProfile(gen.Candidates[0].RuleSet, gen.Candidates[0].RequiredSchemaVersion);

        var dataDir = Path.Combine(_tempRoot, "house_a_batch");
        Directory.CreateDirectory(dataDir);

        // Same logical Lot X2AA11.00-1001 across different tester names & programs, plus an unsupported no-Stage special file:
        WriteRegZip(
            Path.Combine(dataDir, "E320BD-A01.20261119163320.X2AA11.00-1001_TQB01AJAA1_F1_1_20261118080627_20261119162949.Reg.zip"),
            "UNIT,BIN,SITE,VTH\nD1,1,1,10.1\nD2,5,2,10.2\nD3,99,1,10.3\n");
        WriteRegZip(
            Path.Combine(dataDir, "TESTER-XYZ-001.20261119173320.X2AA11.00-1001_TQB-99_F1_2_20261118090627_20261119172949.Reg.zip"),
            "UNIT,BIN,SITE,VTH\nD4,1,2,20.4\nD5,7,1,20.5\n");
        WriteRegZip(
            Path.Combine(dataDir, "E320BD-262.20261119183320.X2AA11.00-1001_12345_F1B45678R1_1_20261118100627_20261119182949.Reg.zip"),
            "UNIT,BIN,SITE,VTH\nD2,1,2,30.2\nD5,5,1,30.5\n");
        WriteRegZip(
            Path.Combine(dataDir, "ABC123.20261119193320.X2AA11.00-1001_TQA0204AA1_F1B99999R1_2_20261118110627_20261119192949.Reg.zip"),
            "UNIT,BIN,SITE,VTH\nD5,5,1,40.5\n");
        // Unsupported no-stage file in same batch: must be Unidentified and NOT block valid identified files.
        WriteRegZip(
            Path.Combine(dataDir, "E320BD-B06.20261122022607.N01-1009_TQB01S9AA1_20261122021856_20261122022248.Reg.zip"),
            "UNIT,BIN,SITE,VTH\nD9,1,1,999.9\n");

        var (discovery, cols, block) = await RunProductionImportAsync(profile, dataDir, "HouseA_Lot");

        // Verify discovery/grouping: 4 identified (2 Original parts ordered 1,2 + 2 Retest rounds ordered 1,2), 1 Unidentified excluded
        var identified = discovery.Files.Where(f => f.IsIdentified).Select(f => f.Match!).ToArray();
        Assert.Equal(4, identified.Length);
        Assert.Single(discovery.Files, f => !f.IsIdentified);
        Assert.All(identified, m => Assert.Equal("X2AA11.00-1001", m.LotId));
        Assert.All(identified, m => Assert.Equal("F1", m.TestStage));
        Assert.Equal([1, 2], identified.Where(m => m.TestRole == FtTestRole.Original).Select(m => m.FilePart!.Value).OrderBy(x => x).ToArray());
        Assert.Equal([1, 2], identified.Where(m => m.TestRole == FtTestRole.Retest).Select(m => m.RetestRound!.Value).OrderBy(x => x).ToArray());

        // Independent expected retention:
        // Original Part 1: D1 (Good bin 1 -> 10.1), D3 (NonRetestFail bin 99 -> 10.3) [D2 fail dropped]
        // Original Part 2: D4 (Good bin 1 -> 20.4) [D5 fail dropped]
        // Retest Round 1:  D2 (Good bin 1 -> 30.2) [D5 fail dropped]
        // Retest Round 2 (latest): D5 (Fail bin 5 -> 40.5, ALL rows from latest round retained)
        Assert.Equal(5, block.RowCount);
        var vthIdx = cols.Select((c, idx) => (c.Name, idx)).Single(x => x.Name == "VTH").idx;
        var roleIdx = cols.Select((c, idx) => (c.Name, idx)).Single(x => x.Name == "Test_Role").idx;

        Assert.Equal([10.1, 10.3, 20.4, 30.2, 40.5], Assert.IsType<NumericRawDataColumn>(block.Columns[vthIdx]).Values);
        Assert.Equal(["Original", "Original", "Original", "Retest", "Retest"], Assert.IsType<StringRawDataColumn>(block.Columns[roleIdx]).Values);
    }

    [Fact]
    public async Task TestingHouseB_ProductionDiscoveryGroupingAndRetestRetention_RetainsExpectedRows()
    {
        var generator = new FilenameRuleCandidateGenerator();
        const string origSample = "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg";
        const string retSample = "ABC123.1-1001_T6B367-Z01_RT_1_20261125034710_20261125151710.Reg";
        var gen = generator.Generate(new FilenameCandidateGenerationRequest
        {
            PrimarySampleFileName = origSample,
            Selections =
            [
                Select(VisualFilenameRole.LotId, origSample, "ABC123.1-1001"),
                Select(VisualFilenameRole.TestStage, origSample, "FT"),
                new(VisualFilenameRole.FilePart, origSample.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
            ],
            RetestSample = new AnnotatedSampleFilename(
                retSample,
                [
                    Select(VisualFilenameRole.LotId, retSample, "ABC123.1-1001"),
                    Select(VisualFilenameRole.TestStage, retSample, "RT"),
                    new(VisualFilenameRole.RetestRound, retSample.IndexOf("_1_", StringComparison.Ordinal) + 1, 1, "1")
                ],
                ExpectedRole: FtTestRole.Retest),
            ConfirmedStageMappings =
            [
                new FilenameStageMapping { Kind = FilenameStageMappingKind.Exact, RetestStage = "RT", CanonicalStage = "FT" }
            ],
            PreferredDelimiters = ['_', '.', '-']
        });
        Assert.True(gen.IsSuccess, gen.ErrorMessage);
        var profile = BuildProfile(gen.Candidates[0].RuleSet, gen.Candidates[0].RequiredSchemaVersion);

        var dataDir = Path.Combine(_tempRoot, "house_b_batch");
        Directory.CreateDirectory(dataDir);

        // Same logical Lot ABC123.1-1001 across varying internal Lot IDs:
        File.WriteAllText(
            Path.Combine(dataDir, "ABC123.1-1001_T6B367-Z01_FT_1_20261123034710_20261124151710.Reg"),
            "UNIT,BIN,SITE,VTH\nD1,1,1,11.1\nD2,5,2,11.2\n");
        File.WriteAllText(
            Path.Combine(dataDir, "ABC123.1-1001_T6B367Z01_FT_2_20261123044710_20261124161710.Reg"),
            "UNIT,BIN,SITE,VTH\nD3,99,1,22.3\nD4,5,2,22.4\n");
        File.WriteAllText(
            Path.Combine(dataDir, "ABC123.1-1001_T6-B367-Z01_RT_1_20261125034710_20261125151710.Reg"),
            "UNIT,BIN,SITE,VTH\nD2,1,2,33.2\nD4,5,2,33.4\n");
        File.WriteAllText(
            Path.Combine(dataDir, "ABC123.1-1001_12345_RT_2_20261126034710_20261126151710.Reg"),
            "UNIT,BIN,SITE,VTH\nD4,5,2,44.4\n");

        var (discovery, cols, block) = await RunProductionImportAsync(profile, dataDir, "HouseB_Lot");

        var identified = discovery.Files.Where(f => f.IsIdentified).Select(f => f.Match!).ToArray();
        Assert.Equal(4, identified.Length);
        Assert.All(identified, m => Assert.Equal("ABC123.1-1001", m.LotId));
        Assert.All(identified, m => Assert.Equal("FT", m.TestStage));
        Assert.Equal([1, 2], identified.Where(m => m.TestRole == FtTestRole.Original).Select(m => m.FilePart!.Value).OrderBy(x => x).ToArray());
        Assert.Equal([1, 2], identified.Where(m => m.TestRole == FtTestRole.Retest).Select(m => m.RetestRound!.Value).OrderBy(x => x).ToArray());

        Assert.Equal(4, block.RowCount);
        var vthIdx = cols.Select((c, idx) => (c.Name, idx)).Single(x => x.Name == "VTH").idx;
        var roleIdx = cols.Select((c, idx) => (c.Name, idx)).Single(x => x.Name == "Test_Role").idx;

        Assert.Equal([11.1, 22.3, 33.2, 44.4], Assert.IsType<NumericRawDataColumn>(block.Columns[vthIdx]).Values);
        Assert.Equal(["Original", "Original", "Retest", "Retest"], Assert.IsType<StringRawDataColumn>(block.Columns[roleIdx]).Values);
    }

    private async Task<(FtFileDiscoveryResult Discovery, IReadOnlyList<WorksheetColumn> Columns, RawDataBlock Block)> RunProductionImportAsync(
        ImportProfile profile,
        string dataDir,
        string worksheetName)
    {
        var discovery = new FtFileDiscoveryService().DiscoverFolder(profile, dataDir);
        Assert.Empty(discovery.Collisions);

        var selection = new FtImportSelectionModel(discovery);
        selection.SelectAll();
        var planRes = selection.BuildImportPlan();
        Assert.True(planRes.IsValid, string.Join("; ", planRes.Errors.Select(e => e.Message)));

        var schemaPrep = new FtSchemaPreparationService();
        var scanRes = schemaPrep.ScanUnionSchema(planRes.Plan!);
        Assert.True(scanRes.IsSuccess, string.Join("; ", scanRes.Errors.Select(e => e.Message)));

        var prepRes = schemaPrep.PrepareImportPlan(
            scanRes.UnionSchema!,
            scanRes.UnionSchema!.UnionMeasurementHeaders,
            ExternalHeaderMappingOptions.Disabled);
        Assert.True(prepRes.IsValid, string.Join("; ", prepRes.Errors.Select(e => e.Message)));

        var dbPath = Path.Combine(_tempRoot, worksheetName + ".yat");
        var storage = new DuckDbProjectStorage(Path.Combine(_tempRoot, "storage"));
        using var db = storage.Create(dbPath);
        var projectRepo = new DuckDbProjectRepository(db);
        var project = new Project { Id = Guid.NewGuid(), Name = "E01K", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        await projectRepo.AddAsync(project, Token);

        var creator = new DuckDbAtomicWorksheetCreator(db, TimeProvider.System);
        var streaming = new FtStreamingImportService();
        CreatedWorksheetResult? created = null;
        var importRes = await streaming.ImportAsync(
            async (name, cols, writeRows, ct) =>
            {
                created = await creator.CreateWorksheetAsync(new AtomicWorksheetCreateRequest(project.Id, name, cols), writeRows, ct);
                return created;
            },
            worksheetName,
            prepRes.Plan!,
            progress: null,
            Token);

        Assert.True(importRes.IsSuccess, string.Join("; ", importRes.Errors.Select(e => e.Message)));
        Assert.NotNull(created);

        var rawStore = new DuckDbWorksheetRawDataStore(db);
        var block = await rawStore.ReadColumnsAsync(
            created!.Worksheet.Id,
            created.Columns.Select(c => c.Id).ToArray(),
            0,
            int.MaxValue,
            Token);
        return (discovery, created.Columns, block);
    }

    private static void WriteRegZip(string zipPath, string csvContent)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("data.csv");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(csvContent);
    }

    private static VisualRoleSelection Select(VisualFilenameRole role, string fileName, string token)
    {
        var idx = fileName.IndexOf(token, StringComparison.Ordinal);
        return new(role, idx, token.Length, token);
    }

    private static ImportProfile BuildProfile(FilenameRuleSet rules, int schemaVersion) => new()
    {
        Id = Guid.NewGuid(),
        Name = "FT_E01K_Integration",
        SchemaVersion = schemaVersion,
        FilenameRules = rules,
        StructureRules = new DatalogStructureRuleSet
        {
            Delimiter = ",",
            HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1 },
            DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2 },
            BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "BIN" },
            SiteColumn = new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "SITE" },
            IgnoredColumns = [new ColumnSelector { Kind = ColumnSelectorKind.HeaderName, HeaderName = "UNIT" }]
        },
        BinRules = new BinRuleSet
        {
            GoodBins = ["1"],
            NonRetestFailBins = ["99"]
        },
        MissingValueRules = new MissingValueRuleSet
        {
            Markers = [""],
            Policy = MissingValuePolicy.UseMissing
        }
    };
}
