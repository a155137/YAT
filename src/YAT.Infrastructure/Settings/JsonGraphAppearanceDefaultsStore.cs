using System.Text.Json;
using YAT.Application.Abstractions.Settings;
using YAT.Application.Graphs;

namespace YAT.Infrastructure.Settings;

/// <summary>
/// Stores user default graph font sizes in %APPDATA%\YAT\graph-appearance-defaults.json.
/// </summary>
public sealed class JsonGraphAppearanceDefaultsStore : IGraphAppearanceDefaultsStore
{
    public const string FileName = "graph-appearance-defaults.json";
    public const int CurrentSchemaVersion = 1;

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;

    public JsonGraphAppearanceDefaultsStore()
        : this(DefaultFilePath)
    {
    }

    public JsonGraphAppearanceDefaultsStore(string filePath, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static string DefaultFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YAT", FileName);

    public string FilePath { get; }

    public GraphFontSizes Load()
    {
        lock (_gate)
        {
            var (fontSizes, _) = LoadCore();
            return fontSizes;
        }
    }

    public bool Save(GraphFontSizes fontSizes)
    {
        ArgumentNullException.ThrowIfNull(fontSizes);
        if (!fontSizes.IsValid)
        {
            return false;
        }

        lock (_gate)
        {
            var (_, isNewerSchema) = LoadCore();
            if (isNewerSchema)
            {
                return false;
            }

            try
            {
                WriteCore(fontSizes.NormalizedOrNull() ?? GraphFontSizes.Default);
                return true;
            }
            catch (Exception ex) when (IsFileSystemFailure(ex))
            {
                return false;
            }
        }
    }

    private (GraphFontSizes FontSizes, bool IsNewerSchema) LoadCore()
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(FilePath) || IsReparsePoint(FilePath))
            {
                return (GraphFontSizes.Default, false);
            }

            bytes = File.ReadAllBytes(FilePath);
        }
        catch (Exception ex) when (IsFileSystemFailure(ex))
        {
            return (GraphFontSizes.Default, false);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            BackupCorruptFile();
            return (GraphFontSizes.Default, false);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                BackupCorruptFile();
                return (GraphFontSizes.Default, false);
            }

            var isNewerSchema = false;
            if (document.RootElement.TryGetProperty("schemaVersion", out var schemaEl))
            {
                if (schemaEl.ValueKind != JsonValueKind.Number || !schemaEl.TryGetInt32(out var version) || version < 1)
                {
                    BackupCorruptFile();
                    return (GraphFontSizes.Default, false);
                }

                isNewerSchema = version > CurrentSchemaVersion;
            }

            if (!document.RootElement.TryGetProperty("fontSizes", out var fontsEl) || fontsEl.ValueKind != JsonValueKind.Object)
            {
                return (GraphFontSizes.Default, isNewerSchema);
            }

            var loaded = new GraphFontSizes(
                Title: ReadSize(fontsEl, "title"),
                XAxisTitle: ReadSize(fontsEl, "xAxisTitle"),
                YAxisTitle: ReadSize(fontsEl, "yAxisTitle"),
                XTickLabel: ReadSize(fontsEl, "xTickLabel"),
                YTickLabel: ReadSize(fontsEl, "yTickLabel"),
                Legend: ReadSize(fontsEl, "legend"),
                Statistics: ReadSize(fontsEl, "statistics"),
                PanelTitle: ReadSize(fontsEl, "panelTitle"),
                ReferenceLineLabel: ReadSize(fontsEl, "referenceLineLabel"));

            return (loaded, isNewerSchema);
        }
    }

    private static float? ReadSize(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        if (!element.TryGetSingle(out var value) || !GraphFontSizes.IsValidSize(value))
        {
            return null;
        }

        return value;
    }

    private void WriteCore(GraphFontSizes fontSizes)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = Path.Combine(dir ?? ".", $"{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var payload = new
            {
                schemaVersion = CurrentSchemaVersion,
                fontSizes = new
                {
                    title = fontSizes.Title,
                    xAxisTitle = fontSizes.XAxisTitle,
                    yAxisTitle = fontSizes.YAxisTitle,
                    xTickLabel = fontSizes.XTickLabel,
                    yTickLabel = fontSizes.YTickLabel,
                    legend = fontSizes.Legend,
                    statistics = fontSizes.Statistics,
                    panelTitle = fontSizes.PanelTitle,
                    referenceLineLabel = fontSizes.ReferenceLineLabel
                }
            };

            var json = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = true });
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(json, 0, json.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (!File.Exists(FilePath) || IsReparsePoint(FilePath))
            {
                return;
            }

            var stamp = _timeProvider.GetUtcNow().ToString("yyyyMMddHHmmssfff");
            var dir = Path.GetDirectoryName(FilePath) ?? ".";
            var backupPath = Path.Combine(dir, $"graph-appearance-defaults.corrupt-{stamp}.json");
            File.Move(FilePath, backupPath, overwrite: false);
        }
        catch
        {
            // Ignore backup failures during forgiving load.
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsFileSystemFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
