using System.Text.Json;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Loads and saves config.json. The original writes it next to the executable, which
/// fails when the app lives in Program Files and in the single-file build (the exe is
/// extracted under %TEMP%). Settings therefore live in %LOCALAPPDATA%/XPost32Monitor.
/// </summary>
public sealed class ConfigurationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _configPath;

    public ConfigurationService()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XPost32Monitor");
        Directory.CreateDirectory(root);

        AppDataDirectory = root;
        _configPath = Path.Combine(root, "config.json");
        Config = Load();
    }

    public string AppDataDirectory { get; }

    public string ConfigPath => _configPath;

    public AppConfiguration Config { get; private set; }

    /// <summary>True when the file was missing/corrupt/from another format version.</summary>
    public bool WasReset { get; private set; }

    private AppConfiguration Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var loaded = Deserialize(json);
                if (loaded is not null && loaded.FormatVersion == AppConfiguration.CurrentFormatVersion)
                {
                    // Older files can carry an invalid enum string; clamp instead of crashing.
                    loaded.Theme = AppConfiguration.NormalizeTheme(loaded.Theme);
                    return loaded;
                }
            }
        }
        catch (Exception)
        {
            // A broken config must not stop the app from starting.
        }

        WasReset = true;
        var defaults = new AppConfiguration();
        TrySave(defaults);
        return defaults;
    }

    private static AppConfiguration? Deserialize(string json)
    {
        // Accept both the original wrapper ({"AppConfiguration": {...}}) and a flat object.
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var element = document.RootElement.TryGetProperty("AppConfiguration", out var wrapped)
            ? wrapped
            : document.RootElement;

        return element.Deserialize<AppConfiguration>(JsonOptions);
    }

    public void Save()
    {
        var payload = JsonSerializer.Serialize(
            new Dictionary<string, AppConfiguration> { [nameof(AppConfiguration)] = Config },
            JsonOptions);

        // Written beside the real file and swapped in: a write interrupted halfway
        // (power loss, the profile being closed) used to leave a truncated
        // config.json, and the next start then fell back to the defaults and lost
        // every setting. The flush has to happen before the rename, or the rename
        // can land while the contents are still only in the file cache.
        var tempPath = _configPath + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(payload);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        File.Move(tempPath, _configPath, overwrite: true);
    }

    private void TrySave(AppConfiguration config)
    {
        try
        {
            Config = config;
            Save();
        }
        catch (Exception)
        {
            // Read-only profile: keep the in-memory defaults.
        }
    }
}
