using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Downloads and caches the error catalogue published at errors.xboxresearch.com:
/// meta.json (index + publication date) and the three CSVs it points at.
///
/// The original split this in MetaUpdateService (network) + MetaDefinitionService
/// (parsing); here both live together because the UI only cares about "refresh the
/// catalogue and tell me if it changed".
/// </summary>
public sealed class MetadataService
{
    private const int SupportedFormatVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        Converters =
        {
            new JsonStringEnumConverter<MetaType>(),
            new Base64UrlConverter(),
        },
    };

    private readonly ConfigurationService _configuration;

    private MetaDefinition? _meta;

    public MetadataService(ConfigurationService configuration)
    {
        _configuration = configuration;
        StorageDirectory = Path.Combine(configuration.AppDataDirectory, "meta");
    }

    public string StorageDirectory { get; }

    public string MetaFilePath => Path.Combine(StorageDirectory, "meta.json");

    public DateTimeOffset? LastUpdate => _meta?.Updated;

    public IReadOnlyList<PostCodeDefinition> PostCodes { get; private set; } = [];

    public IReadOnlyList<ErrorMaskDefinition> ErrorMasks { get; private set; } = [];

    public IReadOnlyList<OSErrorDefinition> OSErrors { get; private set; } = [];

    public bool IsLoaded => _meta is not null;

    /// <summary>Publication date of the remote index seen by the last check.</summary>
    public DateTimeOffset? RemoteUpdated { get; private set; }

    /// <summary>
    /// True when the last check could not reach the server. CheckForUpdatesAsync returns
    /// false for both "up to date" and "no network", and the settings dialog has to tell
    /// them apart to say either "already up to date" or "could not connect".
    /// </summary>
    public bool LastCheckFailed { get; private set; }

    // These messages end up inside a dialog, so they follow the configured UI language
    // instead of leaking the Spanish they used to be hard-coded in.
    private Texts Strings => Texts.For(_configuration.Config.Language);

    /// <summary>Loads the cached meta.json (no network). Returns false when unavailable.</summary>
    public bool TryLoadLocal()
    {
        try
        {
            if (!File.Exists(MetaFilePath))
            {
                return false;
            }

            var meta = JsonSerializer.Deserialize<MetaDefinition>(
                File.ReadAllText(MetaFilePath),
                JsonOptions);

            if (meta is null || meta.FormatVersion != SupportedFormatVersion)
            {
                return false;
            }

            _meta = meta;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the remote index is newer, or when there is no usable local copy.
    /// A network failure returns false (nothing to offer) but is surfaced separately.
    /// </summary>
    public async Task<bool> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var local = _meta;
        if (local is null && TryLoadLocal())
        {
            local = _meta;
        }

        using var http = HttpClients.Create(_configuration.Config, TimeSpan.FromSeconds(30));
        var remote = await FetchRemoteMetaAsync(http, cancellationToken);
        RemoteUpdated = remote?.Updated;
        LastCheckFailed = remote is null;
        if (remote is null)
        {
            return false;
        }

        // A date is not enough: a catalogued CSV that never landed (a download failed
        // after meta.json was written) leaves the local copy claiming to be current
        // while it cannot be parsed. Treating that as "newer" is what makes the next
        // check - automatic or the settings button - repair it instead of reporting
        // "up to date" forever.
        var missing = remote.Items.Any(item =>
            !File.Exists(Path.Combine(StorageDirectory, item.Path)));

        return local is null || remote.Updated > local.Updated || missing;
    }

    /// <summary>
    /// Downloads meta.json and every CSV it references. Each file is written only when the
    /// download succeeded, so a partial failure keeps the previous catalogue entry.
    /// <paramref name="force"/> lets the settings button run on demand even when the
    /// automatic check is turned off; the user did ask for it.
    /// </summary>
    public async Task UpdateAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && !_configuration.Config.CheckForCodeUpdates)
        {
            return;
        }

        // One client for meta.json and every CSV it points at: they come from the same
        // host, so the refresh reuses the connection instead of opening four.
        using var http = HttpClients.Create(_configuration.Config, TimeSpan.FromSeconds(30));

        var remote = await FetchRemoteMetaAsync(http, cancellationToken)
            ?? throw new InvalidOperationException(Strings.MetaDownloadFailed);

        var baseUrl = new Uri(_configuration.Config.MetaJsonUrl);
        var downloads = new List<(string Path, string Content)>();
        var failures = new List<string>();

        foreach (var item in remote.Items)
        {
            var fileUrl = new Uri(baseUrl, item.Path);
            try
            {
                downloads.Add((item.Path, await http.GetStringAsync(fileUrl, cancellationToken)));
            }
            catch (Exception ex)
            {
                failures.Add($"{item.Path}: {ex.Message}");
            }
        }

        // Everything is downloaded before anything is written. The old order saved
        // meta.json (and adopted it in memory) first, so one failed CSV left a new
        // index next to old files: the catalogue's date said "current" and the next
        // check never retried, even though the data did not match the index.
        if (failures.Count > 0)
        {
            throw new IOException(string.Join("; ", failures));
        }

        Directory.CreateDirectory(StorageDirectory);

        foreach (var (path, content) in downloads)
        {
            var target = Path.Combine(StorageDirectory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? StorageDirectory);
            await File.WriteAllTextAsync(target, content, cancellationToken);
        }

        // meta.json last: it is the file that marks the set as complete.
        await File.WriteAllTextAsync(
            MetaFilePath,
            JsonSerializer.Serialize(remote, JsonOptions),
            cancellationToken);

        _meta = remote;
        RemoteUpdated = remote.Updated;
        LastCheckFailed = false;
    }

    /// <summary>Parses the CSVs already on disk into the lookup lists.</summary>
    public async Task LoadDefinitionsAsync(CancellationToken cancellationToken = default)
    {
        if (_meta is null && !TryLoadLocal())
        {
            throw new InvalidOperationException(Strings.MetaNoLocal);
        }

        var postCodes = new List<PostCodeDefinition>();
        var errorMasks = new List<ErrorMaskDefinition>();
        var osErrors = new List<OSErrorDefinition>();
        var missing = new List<string>();

        foreach (var item in _meta!.Items)
        {
            var path = Path.Combine(StorageDirectory, item.Path);
            if (!File.Exists(path))
            {
                missing.Add(item.Path);
                continue;
            }

            var content = await File.ReadAllTextAsync(path, cancellationToken);

            switch (item.MetaType)
            {
                case MetaType.PostCodes:
                    postCodes.AddRange(CsvParser.ParsePostCodes(content));
                    break;
                case MetaType.ErrorMasks:
                    errorMasks.AddRange(CsvParser.ParseErrorMasks(content));
                    break;
                case MetaType.OSErrors:
                    osErrors.AddRange(CsvParser.ParseOSErrors(content));
                    break;
            }
        }

        PostCodes = postCodes;
        ErrorMasks = errorMasks;
        OSErrors = osErrors;

        if (missing.Count > 0)
        {
            throw new FileNotFoundException(string.Format(Strings.MetaMissingFiles, string.Join(", ", missing)));
        }
    }

    private async Task<MetaDefinition?> FetchRemoteMetaAsync(HttpClient http, CancellationToken cancellationToken)
    {
        try
        {
            var json = await http.GetStringAsync(_configuration.Config.MetaJsonUrl, cancellationToken);
            var meta = JsonSerializer.Deserialize<MetaDefinition>(json, JsonOptions);

            return meta is not null && meta.FormatVersion == SupportedFormatVersion ? meta : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>How a catalogue refresh ended, so each caller can word it its own way.</summary>
public enum CatalogueUpdateStatus
{
    Updated,
    UpToDate,
    Offline,
    Failed,
    Cancelled,
    Skipped,
}

/// <summary>The catalogue date is the local one after the refresh; null when unknown.</summary>
public sealed record CatalogueUpdateResult(
    CatalogueUpdateStatus Status,
    DateTimeOffset? Date,
    string? Error = null);
