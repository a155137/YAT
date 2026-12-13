using YAT.Application.Graphs;
using YAT.Infrastructure.Settings;

namespace YAT.Infrastructure.Tests;

public class JsonGraphAppearanceDefaultsStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "yat-font-defaults-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MissingFileReturnsFactoryDefaults()
    {
        var store = new JsonGraphAppearanceDefaultsStore(Path.Combine(_tempDir, "graph-appearance-defaults.json"));
        Assert.Equal(GraphFontSizes.Default, store.Load());
    }

    [Fact]
    public void SaveAndLoadRoundTripsAllNineFontSizesAtomically()
    {
        var path = Path.Combine(_tempDir, "graph-appearance-defaults.json");
        var store = new JsonGraphAppearanceDefaultsStore(path);
        var expected = new GraphFontSizes(
            Title: 22f,
            XAxisTitle: 14.5f,
            YAxisTitle: 15f,
            XTickLabel: 9.5f,
            YTickLabel: 10.5f,
            Legend: 13f,
            Statistics: 10f,
            PanelTitle: 18.5f,
            ReferenceLineLabel: 12.5f);

        Assert.True(store.Save(expected));
        Assert.True(File.Exists(path));
        Assert.Equal(expected, new JsonGraphAppearanceDefaultsStore(path).Load());
    }

    [Fact]
    public void CorruptFileIsBackedUpAndReturnsFactoryDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "graph-appearance-defaults.json");
        File.WriteAllText(path, "{ not valid json");

        var store = new JsonGraphAppearanceDefaultsStore(path);
        Assert.Equal(GraphFontSizes.Default, store.Load());
        Assert.NotEmpty(Directory.GetFiles(_tempDir, "graph-appearance-defaults.corrupt-*.json"));
    }

    [Fact]
    public void NewerSchemaIsReadSafelyAndRefusesOverwrite()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "graph-appearance-defaults.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 99,
              "fontSizes": {
                "title": 20
              }
            }
            """);

        var store = new JsonGraphAppearanceDefaultsStore(path);
        var loaded = store.Load();
        Assert.Equal(20f, loaded.Title);
        Assert.False(store.Save(new GraphFontSizes(Title: 18f)));
    }
}
