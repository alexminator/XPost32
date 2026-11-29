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

    /// <summary>Inline | NewLine | BottomPanel.</summary>
    public string DescriptionDisplayMode { get; set; } = "NewLine";

    /// <summary>Dark | Light | System.</summary>
    public string Theme { get; set; } = "Dark";

    public string CodesMetaBaseUrl { get; set; } = "https://errors.xboxresearch.com/";

    /// <summary>es-ES | en-US | pt-BR. Applied at startup, so changing it needs a restart.</summary>
    public string Language { get; set; } = "es-ES";

    public static string NormalizeDescriptionMode(string? mode) => mode switch
    {
        "Inline" => "Inline",
        "BottomPanel" => "BottomPanel",
        _ => "NewLine",
    };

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
