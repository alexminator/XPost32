using System.Net.Http;
using System.Text.Json;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>The newer release found in GitHub, ready to be shown to the user.</summary>
public sealed record AvailableRelease(string TagName, string Version, string Url);

/// <summary>
/// Checks GitHub's releases for the app and the firmware, like the original did.
/// A network error or an unreachable repository is not an error for the user: it just
/// means "no update to announce".
/// </summary>
public sealed class UpdateChecker
{
    // Both the app and the ESP32 firmware ship from this fork. Upstream PicoDurangoPOST
    // releases are different firmware (Pico, not ESP32), so announcing them would send the
    // user to the wrong binaries.
    public const string AppRepository = "alexminator/XPost32";
    public const string FirmwareRepository = "alexminator/XPost32";

    public const string AppReleasesUrl = "https://github.com/alexminator/XPost32/releases";
    public const string FirmwareReleasesUrl = "https://github.com/alexminator/XPost32/releases";

    // The app and the firmware are built and versioned separately, so they live in
    // different releases: "app-v0.6.0" against "v0.5.1". releases/latest would return
    // whichever was published last, which is how the app ended up comparing its own
    // version against a firmware tag.
    private const string AppTagPrefix = "app-v";
    private const string FirmwareTagPrefix = "v";

    private readonly ConfigurationService _configuration;

    /// <summary>
    /// Takes the configuration instead of a finished client: the network section of the
    /// settings dialog can change the proxy while the app runs, and the checks have to
    /// follow it without a restart.
    /// </summary>
    public UpdateChecker(ConfigurationService configuration) => _configuration = configuration;

    public async Task<AvailableRelease?> GetAppUpdateAsync(string localVersion, CancellationToken cancellationToken = default) =>
        await GetNewerReleaseAsync(AppRepository, AppTagPrefix, AppReleasesUrl, localVersion, cancellationToken);

    public async Task<AvailableRelease?> GetFirmwareUpdateAsync(string localVersion, CancellationToken cancellationToken = default) =>
        await GetNewerReleaseAsync(FirmwareRepository, FirmwareTagPrefix, FirmwareReleasesUrl, localVersion, cancellationToken);

    private async Task<AvailableRelease?> GetNewerReleaseAsync(
        string repository,
        string tagPrefix,
        string fallbackUrl,
        string localVersion,
        CancellationToken cancellationToken)
    {
        var releases = await GetReleasesAsync(repository, cancellationToken);
        if (releases is null)
        {
            return null;
        }

        var local = new SemanticVersion(localVersion);

        // GitHub lists releases newest first, so the first match is the latest one.
        foreach (var release in releases)
        {
            if (string.IsNullOrWhiteSpace(release.tag_name) ||
                !release.tag_name.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var version = release.tag_name[tagPrefix.Length..];
            if (new SemanticVersion(version) > local)
            {
                var url = string.IsNullOrWhiteSpace(release.html_url) ? fallbackUrl : release.html_url;
                return new AvailableRelease(release.tag_name, version, url);
            }
        }

        return null;
    }

    private async Task<ReleaseDefinition[]?> GetReleasesAsync(
        string repository,
        CancellationToken cancellationToken)
    {
        try
        {
            using var http = HttpClients.Create(_configuration.Config, TimeSpan.FromSeconds(20));
            var url = $"https://api.github.com/repos/{repository}/releases?per_page=30";
            var json = await http.GetStringAsync(url, cancellationToken);
            return JsonSerializer.Deserialize<ReleaseDefinition[]>(json);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
