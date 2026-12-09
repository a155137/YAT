using YAT.Infrastructure.Settings;

namespace YAT.Infrastructure.Tests;

public sealed class JsonForceLotIdPatternStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "YAT_ForcePatternStoreTests_" + Guid.NewGuid().ToString("N"));

    public JsonForceLotIdPatternStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Store_PersistsIsolatesAndClearsPatternsPerProfile()
    {
        var path = Path.Combine(_tempDir, "force-lot-id-patterns.json");
        var store = new JsonForceLotIdPatternStore(path);
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();

        Assert.Null(store.GetPattern(p1));
        store.SavePattern(p1, @"LOT\d+");
        store.SavePattern(p2, @"(?<lot_id>L\d{4})");

        // Reload from disk in a fresh store instance
        var reloaded = new JsonForceLotIdPatternStore(path);
        Assert.Equal(@"LOT\d+", reloaded.GetPattern(p1));
        Assert.Equal(@"(?<lot_id>L\d{4})", reloaded.GetPattern(p2));

        // Invalid regex is never persisted
        reloaded.SavePattern(p1, "[broken");
        Assert.Equal(@"LOT\d+", reloaded.GetPattern(p1));

        // Clearing p1 preserves p2
        reloaded.SavePattern(p1, null);
        Assert.Null(reloaded.GetPattern(p1));
        Assert.Equal(@"(?<lot_id>L\d{4})", reloaded.GetPattern(p2));
    }

    [Fact]
    public void Store_HandlesCorruptJsonWithoutThrowing()
    {
        var path = Path.Combine(_tempDir, "force-lot-id-patterns.json");
        File.WriteAllText(path, "{ invalid json");

        var store = new JsonForceLotIdPatternStore(path);
        Assert.Null(store.GetPattern(Guid.NewGuid()));
    }
}
