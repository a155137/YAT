using System.Text.Json;
using YAT.Application.Abstractions.Settings;
using YAT.Application.FtImport;

namespace YAT.Infrastructure.Settings;

/// <summary>
/// Stores per-profile Force Lot ID regex patterns in %APPDATA%\YAT\force-lot-id-patterns.json.
/// </summary>
public sealed class JsonForceLotIdPatternStore : IForceLotIdPatternStore
{
    public const string FileName = "force-lot-id-patterns.json";
    public const int CurrentSchemaVersion = 1;

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;

    public JsonForceLotIdPatternStore()
        : this(DefaultFilePath)
    {
    }

    public JsonForceLotIdPatternStore(string filePath, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static string DefaultFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YAT", FileName);

    public string FilePath { get; }

    public string? GetPattern(Guid profileId)
    {
        if (profileId == Guid.Empty)
        {
            return null;
        }

        lock (_gate)
        {
            var (patterns, _) = LoadCore();
            return patterns.TryGetValue(profileId, out var pattern) ? pattern : null;
        }
    }

    public void SavePattern(Guid profileId, string? pattern)
    {
        if (profileId == Guid.Empty)
        {
            return;
        }

        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            normalized = pattern.Trim();
            if (!FilenameRuleMatcher.ValidateForceLotIdPattern(normalized, out _))
            {
                return;
            }
        }

        lock (_gate)
        {
            var (patterns, isNewerSchema) = LoadCore();
            if (isNewerSchema)
            {
                return;
            }

            if (normalized is null)
            {
                if (!patterns.Remove(profileId))
                {
                    return;
                }
            }
            else
            {
                if (patterns.TryGetValue(profileId, out var existing)
                    && string.Equals(existing, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                patterns[profileId] = normalized;
            }

            WriteCore(patterns);
        }
    }

    private (Dictionary<Guid, string> Patterns, bool IsNewerSchema) LoadCore()
    {
        var result = new Dictionary<Guid, string>();
        try
        {
            if (!File.Exists(FilePath) || IsReparsePoint(FilePath))
            {
                return (result, false);
            }

            var bytes = File.ReadAllBytes(FilePath);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                BackupCorruptFile();
                return (result, false);
            }

            var isNewerSchema = false;
            if (root.TryGetProperty("schemaVersion", out var verEl) && verEl.ValueKind == JsonValueKind.Number
                && verEl.TryGetInt32(out var version) && version > CurrentSchemaVersion)
            {
                isNewerSchema = true;
            }

            if (root.TryGetProperty("patterns", out var patternsEl) && patternsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in patternsEl.EnumerateObject())
                {
                    if (!Guid.TryParse(prop.Name, out var id) || id == Guid.Empty)
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var raw = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(raw)
                        && FilenameRuleMatcher.ValidateForceLotIdPattern(raw.Trim(), out _))
                    {
                        result[id] = raw.Trim();
                    }
                }
            }

            return (result, isNewerSchema);
        }
        catch (JsonException)
        {
            BackupCorruptFile();
            return (result, false);
        }
        catch (Exception ex) when (IsFileSystemFailure(ex))
        {
            return (result, false);
        }
    }

    private void WriteCore(Dictionary<Guid, string> patterns)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = Path.Combine(
            dir ?? ".",
            $"{FileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            var payload = new
            {
                schemaVersion = CurrentSchemaVersion,
                patterns = patterns
                    .OrderBy(kv => kv.Key)
                    .ToDictionary(kv => kv.Key.ToString("D"), kv => kv.Value)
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
            var backupPath = Path.Combine(dir, $"force-lot-id-patterns.corrupt-{stamp}.json");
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
