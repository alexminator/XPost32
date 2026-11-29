using System.Net.Http;
using System.Text.Json;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Checks GitHub's releases/latest for the app and the firmware, like the original did.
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

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        // GitHub's API rejects requests without a User-Agent.
        client.DefaultRequestHeaders.Add("User-Agent", "XPost32Monitor");
        return client;
    }

    public async Task<bool> IsAppUpdateAvailableAsync(string localVersion, CancellationToken cancellationToken = default) =>
        await IsUpdateAvailableAsync(AppRepository, localVersion, cancellationToken);

    public async Task<bool> IsFirmwareUpdateAvailableAsync(string localVersion, CancellationToken cancellationToken = default) =>
        await IsUpdateAvailableAsync(FirmwareRepository, localVersion, cancellationToken);

    private static async Task<bool> IsUpdateAvailableAsync(
        string repository,
        string localVersion,
        CancellationToken cancellationToken)
    {
        var release = await GetLatestReleaseAsync(repository, cancellationToken);
        if (release is null || string.IsNullOrWhiteSpace(release.tag_name))
        {
            return false;
        }

        var local = new SemanticVersion(localVersion);
        var remote = new SemanticVersion(release.tag_name);

        return remote > local;
    }

    private static async Task<ReleaseDefinition?> GetLatestReleaseAsync(
        string repository,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = $"https://api.github.com/repos/{repository}/releases/latest";
            var json = await Http.GetStringAsync(url, cancellationToken);
            return JsonSerializer.Deserialize<ReleaseDefinition>(json);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
