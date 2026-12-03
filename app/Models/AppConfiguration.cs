namespace XPost32Monitor.Models;

/// <summary>
/// Persisted app settings. The shape (and the property names) follow the original
/// XboxPostcodeMonitor so an existing config.json can be dropped in.
/// </summary>
public sealed class AppConfiguration
{
    public const int CurrentFormatVersion = 2;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    public bool CheckForAppUpdates { get; set; } = true;

    public bool CheckForCodeUpdates { get; set; } = true;

    public bool CheckForFwUpdates { get; set; } = true;

    public bool ShowTimestamps { get; set; }

    // Network. These are additive: a config.json written before they existed keeps
    // working, because a missing key is deserialized as the default below. That is also
    // why CurrentFormatVersion does not move: bumping it would discard every user's
    // settings to gain nothing.

    /// <summary>
    /// Send the app's own requests (catalogue download and release notices) through the
    /// proxy below. Off means "whatever Windows is configured with", which is what a
    /// machine that already has the company proxy set up system-wide needs.
    /// </summary>
    public bool UseProxy { get; set; }

    /// <summary>
    /// Host or IP of the proxy, without its port (the dialog has a field of its own
    /// for that, so neither can contradict the other). Empty is the same as UseProxy
    /// off: there is nothing to point at.
    /// </summary>
    public string ProxyAddress { get; set; } = string.Empty;

    /// <summary>
    /// Port of the proxy. A port is not optional in practice (8080 is the usual one),
    /// so it has a default and the dialog rejects anything outside 1-65535.
    /// </summary>
    public int ProxyPort { get; set; } = DefaultProxyPort;

    public const int DefaultProxyPort = 8080;

    /// <summary>
    /// Which of the app's own requests go through the proxy above. Both are on by
    /// default because a company proxy normally serves both; turning one off lets the
    /// other go straight out, which is the usual split when only the intranet is
    /// proxied.
    /// </summary>
    public bool ProxyUseHttp { get; set; } = true;

    public bool ProxyUseHttps { get; set; } = true;

    /// <summary>Sent only when the proxy itself asks for it (407).</summary>
    public string ProxyUser { get; set; } = string.Empty;

    /// <summary>Plain text in config.json: the app has nowhere safer to keep it.</summary>
    public string ProxyPassword { get; set; } = string.Empty;

    /// <summary>Dark | Light | System.</summary>
    public string Theme { get; set; } = "Dark";

    public string CodesMetaBaseUrl { get; set; } = "https://errors.xboxresearch.com/";

    /// <summary>es-ES | en-US | pt-BR. Applied at startup, so changing it needs a restart.</summary>
    public string Language { get; set; } = "es-ES";

    /// <summary>
    /// USB instance path (USB\VID_303A&amp;PID_1001\...) of the last board we talked
    /// to. Windows renumbers COM ports when a device moves to another port, but the
    /// instance path stays, so this is what lets the app preselect the same board.
    /// </summary>
    public string LastDevicePath { get; set; } = string.Empty;

    public static string NormalizeTheme(string? theme) => theme switch
    {
        "Light" => "Light",
        "System" => "System",
        _ => "Dark",
    };

    public string MetaJsonUrl
    {
        get
        {
            var baseUrl = string.IsNullOrWhiteSpace(CodesMetaBaseUrl)
                ? "https://errors.xboxresearch.com/"
                : CodesMetaBaseUrl;
            return new Uri(new Uri(baseUrl), "meta.json").ToString();
        }
    }
}
