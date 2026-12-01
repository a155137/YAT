using System.Globalization;
using System.Text.Json;
using YAT.Application.Updates;

namespace YAT.Infrastructure.Updates;

// Lightweight JSON persistence for the last successful automatic startup update check date per installed version
// under %LOCALAPPDATA%\YAT\updates. Legacy date-only, corrupt, or unreadable state files are treated as "not checked
// yet" and never block startup.
public sealed class FileAutomaticUpdateCheckStateStore : IAutomaticUpdateCheckStateStore
{
    private const string FileName = "auto-check-state.json";
    private const string DatesByVersionProperty = "lastCheckedDatesByVersion";
    private readonly string _filePath;

    public FileAutomaticUpdateCheckStateStore(string? updatesRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(updatesRoot)
            ? UpdatePackageStore.DefaultRoot
            : updatesRoot;
        _filePath = Path.Combine(root, FileName);
    }

    public DateOnly? ReadLastCheckedDate(string installedVersion)
    {
        if (string.IsNullOrWhiteSpace(installedVersion))
        {
            return null;
        }

        var map = ReadMap();
        return map.TryGetValue(installedVersion, out var date) ? date : null;
    }

    public void WriteLastCheckedDate(string installedVersion, DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(installedVersion))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var map = ReadMap();
            map[installedVersion] = date;

            var serializedDates = map.ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                StringComparer.Ordinal);
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [DatesByVersionProperty] = serializedDates
            });
            var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, payload);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch
        {
            // Startup check state is best-effort; storage errors must never crash YAT.
        }
    }

    private Dictionary<string, DateOnly> ReadMap()
    {
        var result = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(_filePath))
            {
                return result;
            }

            var json = File.ReadAllText(_filePath);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(DatesByVersionProperty, out var byVersion) ||
                byVersion.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var entry in byVersion.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String &&
                    DateOnly.TryParseExact(entry.Value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    result[entry.Name] = parsed;
                }
            }
        }
        catch
        {
            return new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        }

        return result;
    }
}
