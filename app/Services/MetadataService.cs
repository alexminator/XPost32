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

    private static readonly HttpClient Http = CreateClient();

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

    // These messages end up inside a dialog, so they follow the configured UI language
    // instead of leaking the Spanish they used to be hard-coded in.
    private Texts Strings => Texts.For(_configuration.Config.Language);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // GitHub and most CDNs reject requests without a User-Agent.
        client.DefaultRequestHeaders.Add("User-Agent", "XPost32Monitor");
        return client;
    }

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

        var remote = await FetchRemoteMetaAsync(cancellationToken);
        if (remote is null)
        {
            return false;
        }

        return local is null || remote.Updated > local.Updated;
    }

    /// <summary>
    /// Downloads meta.json and every CSV it references. Each file is written only when the
    /// download succeeded, so a partial failure keeps the previous catalogue entry.
    /// </summary>
    public async Task UpdateAsync(CancellationToken cancellationToken = default)
    {
        if (!_configuration.Config.CheckForCodeUpdates)
        {
            return;
        }

        var remote = await FetchRemoteMetaAsync(cancellationToken)
            ?? throw new InvalidOperationException(Strings.MetaDownloadFailed);

        Directory.CreateDirectory(StorageDirectory);

        await File.WriteAllTextAsync(
            MetaFilePath,
            JsonSerializer.Serialize(remote, JsonOptions),
            cancellationToken);

        _meta = remote;

        var baseUrl = new Uri(_configuration.Config.MetaJsonUrl);
        var failures = new List<string>();

        foreach (var item in remote.Items)
        {
            var fileUrl = new Uri(baseUrl, item.Path);
            try
            {
                var content = await Http.GetStringAsync(fileUrl, cancellationToken);
                var target = Path.Combine(StorageDirectory, item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? StorageDirectory);
                await File.WriteAllTextAsync(target, content, cancellationToken);
            }
            catch (Exception ex)
            {
                failures.Add($"{item.Path}: {ex.Message}");
            }
        }

        if (failures.Count > 0)
        {
            throw new IOException(string.Join("; ", failures));
        }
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

    private async Task<MetaDefinition?> FetchRemoteMetaAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await Http.GetStringAsync(_configuration.Config.MetaJsonUrl, cancellationToken);
            var meta = JsonSerializer.Deserialize<MetaDefinition>(json, JsonOptions);

            return meta is not null && meta.FormatVersion == SupportedFormatVersion ? meta : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
