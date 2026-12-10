using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;

namespace XPost32Monitor.ViewModels;

/// <summary>Edits a copy of the values; nothing is persisted until the dialog saves.</summary>
public sealed class ConfigurationDialogViewModel : INotifyPropertyChanged
{
    private readonly AppConfiguration _config;

    private bool _checkForAppUpdates;
    private bool _checkForCodeUpdates;
    private bool _checkForFwUpdates;
    private bool _showTimestamps;
    private string _catalogUrl = string.Empty;
    private string _catalogueStatus = string.Empty;
    private bool _useProxy;
    private string _proxyAddress = string.Empty;
    private string _proxyPort = string.Empty;
    private bool _proxyUseHttp;
    private bool _proxyUseHttps;
    private string _proxyUser = string.Empty;
    private string _proxyPassword = string.Empty;
    private string _proxyTestStatus = string.Empty;
    private bool _isTestingProxy;

    public ConfigurationDialogViewModel(ConfigurationService configuration, Texts texts)
    {
        Configuration = configuration;
        Texts = texts;
        _config = configuration.Config;

        _checkForAppUpdates = _config.CheckForAppUpdates;
        _checkForCodeUpdates = _config.CheckForCodeUpdates;
        _checkForFwUpdates = _config.CheckForFwUpdates;
        _showTimestamps = _config.ShowTimestamps;
        _catalogUrl = _config.CodesMetaBaseUrl;
        _useProxy = _config.UseProxy;
        _proxyAddress = _config.ProxyAddress;
        _proxyPort = _config.ProxyPort.ToString();
        _proxyUseHttp = _config.ProxyUseHttp;
        _proxyUseHttps = _config.ProxyUseHttps;
        _proxyUser = _config.ProxyUser;
        _proxyPassword = _config.ProxyPassword;
    }

    public ConfigurationService Configuration { get; }

    public Texts Texts { get; }

    /// <summary>
    /// Set by the main window so the catalogue button can reach the service. The dialog
    /// passes itself as the owner, because a confirmation parented to the main window
    /// would open behind this modal dialog and look as if the button did nothing.
    /// </summary>
    public Func<Window, Task<CatalogueUpdateResult>>? UpdateCatalogueAsync { get; set; }

    /// <summary>Result of the last manual check, shown under the button.</summary>
    public string CatalogueStatus
    {
        get => _catalogueStatus;
        set
        {
            if (SetField(ref _catalogueStatus, value))
            {
                OnPropertyChanged(nameof(HasCatalogueStatus));
            }
        }
    }

    public bool HasCatalogueStatus => _catalogueStatus.Length > 0;

    /// <summary>Turns the service outcome into the sentence the dialog shows.</summary>
    public string DescribeCatalogueResult(CatalogueUpdateResult result) => result.Status switch
    {
        CatalogueUpdateStatus.Updated => WithDate(Texts.MetadataUpdated, result.Date),
        CatalogueUpdateStatus.UpToDate => WithDate(Texts.MetadataUpToDate, result.Date),
        CatalogueUpdateStatus.Offline => Texts.MetadataUnreachable,
        CatalogueUpdateStatus.Failed => string.IsNullOrEmpty(result.Error)
            ? Texts.MetadataUpdateFailed
            : $"{Texts.MetadataUpdateFailed}: {result.Error}",
        _ => string.Empty,
    };

    private static string WithDate(string message, DateTimeOffset? date) =>
        date is { } value ? $"{message} ({value.ToLocalTime():yyyy-MM-dd})" : message;

    public bool CheckForAppUpdates
    {
        get => _checkForAppUpdates;
        set => SetField(ref _checkForAppUpdates, value);
    }

    public bool CheckForCodeUpdates
    {
        get => _checkForCodeUpdates;
        set
        {
            if (SetField(ref _checkForCodeUpdates, value))
            {
                OnPropertyChanged(nameof(IsCatalogUrlEnabled));
            }
        }
    }

    public bool CheckForFwUpdates
    {
        get => _checkForFwUpdates;
        set => SetField(ref _checkForFwUpdates, value);
    }

    public bool ShowTimestamps
    {
        get => _showTimestamps;
        set => SetField(ref _showTimestamps, value);
    }

    public string CatalogUrl
    {
        get => _catalogUrl;
        set => SetField(ref _catalogUrl, value);
    }

    public bool IsCatalogUrlEnabled => CheckForCodeUpdates;

    // The proxy fields below clear the test result as they change: a "connection OK"
    // left over from a previous server would say the new one works when it was never
    // tried.
    public bool UseProxy
    {
        get => _useProxy;
        set => SetProxyField(ref _useProxy, value);
    }

    public string ProxyAddress
    {
        get => _proxyAddress;
        set => SetProxyField(ref _proxyAddress, value);
    }

    /// <summary>
    /// Kept as text while editing so a half-typed port is not thrown away; it is
    /// parsed on Save and when testing, and anything outside 1-65535 falls back to
    /// the default port instead of becoming an address that fails to parse.
    /// </summary>
    public string ProxyPort
    {
        get => _proxyPort;
        set => SetProxyField(ref _proxyPort, value);
    }

    public bool ProxyUseHttp
    {
        get => _proxyUseHttp;
        set => SetProxyField(ref _proxyUseHttp, value);
    }

    public bool ProxyUseHttps
    {
        get => _proxyUseHttps;
        set => SetProxyField(ref _proxyUseHttps, value);
    }

    public string ProxyUser
    {
        get => _proxyUser;
        set => SetProxyField(ref _proxyUser, value);
    }

    public string ProxyPassword
    {
        get => _proxyPassword;
        set => SetProxyField(ref _proxyPassword, value);
    }

    /// <summary>Outcome of the test button, shown under it.</summary>
    public string ProxyTestStatus
    {
        get => _proxyTestStatus;
        set
        {
            if (SetField(ref _proxyTestStatus, value))
            {
                OnPropertyChanged(nameof(HasProxyTestStatus));
            }
        }
    }

    public bool HasProxyTestStatus => _proxyTestStatus.Length > 0;

    /// <summary>Disables the test button while its request is in flight.</summary>
    public bool IsTestingProxy
    {
        get => _isTestingProxy;
        set => SetField(ref _isTestingProxy, value);
    }

    private int ProxyPortValue =>
        int.TryParse(ProxyPort.Trim(), out var port) && port is > 0 and <= 65535
            ? port
            : AppConfiguration.DefaultProxyPort;

    /// <summary>
    /// Sends one request through the proxy exactly as typed (the values are not saved
    /// first), to the same destination the app really uses. A passing test therefore
    /// means the catalogue is reachable, and a failing one is not about some
    /// unrelated host that the app never talks to.
    /// </summary>
    public async Task TestProxyAsync()
    {
        // The switch on with no host is not a proxy configuration: HttpClients would
        // fall back to the system proxy (or direct), and a green "connection OK" would
        // describe a route the typed values had nothing to do with.
        if (UseProxy && HttpClients.ProxyAddress(UseProxy, ProxyAddress, ProxyPortValue) is null)
        {
            ProxyTestStatus = Texts.ProxyTestNoAddress;
            return;
        }

        IsTestingProxy = true;
        ProxyTestStatus = Texts.ProxyTesting;
        try
        {
            using var http = HttpClients.Create(
                UseProxy,
                ProxyAddress,
                ProxyPortValue,
                ProxyUseHttp,
                ProxyUseHttps,
                ProxyUser,
                ProxyPassword,
                TimeSpan.FromSeconds(10));

            var baseUrl = string.IsNullOrWhiteSpace(CatalogUrl)
                ? "https://errors.xboxresearch.com/"
                : CatalogUrl.Trim();
            var url = new Uri(new Uri(baseUrl), "meta.json");

            // Headers only: the test asks whether the connection works, and pulling
            // the whole catalogue would take longer than the answer needs.
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            ProxyTestStatus = string.Format(Texts.ProxyTestOk, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            ProxyTestStatus = $"{Texts.ProxyTestFailed}: {ex.Message}";
        }
        finally
        {
            IsTestingProxy = false;
        }
    }

    /// <summary>
    /// Copies the dialog values into the persisted configuration. Language and theme are
    /// not here: the header buttons apply and save them on the spot.
    /// </summary>
    public void Save()
    {
        _config.CheckForAppUpdates = CheckForAppUpdates;
        _config.CheckForCodeUpdates = CheckForCodeUpdates;
        _config.CheckForFwUpdates = CheckForFwUpdates;
        _config.ShowTimestamps = ShowTimestamps;
        _config.CodesMetaBaseUrl = string.IsNullOrWhiteSpace(CatalogUrl)
            ? "https://errors.xboxresearch.com/"
            : CatalogUrl.Trim();

        _config.UseProxy = UseProxy;
        // Trimmed here so a stray space does not become an address that fails to parse;
        // HttpClients drops the proxy when what is left is empty.
        _config.ProxyAddress = ProxyAddress.Trim();
        _config.ProxyPort = ProxyPortValue;
        _config.ProxyUseHttp = ProxyUseHttp;
        _config.ProxyUseHttps = ProxyUseHttps;
        _config.ProxyUser = ProxyUser.Trim();
        _config.ProxyPassword = ProxyPassword;

        Configuration.Save();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void SetProxyField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        // The name is passed on: CallerMemberName here would be this helper, and the
        // dialog would never learn the property that changed.
        if (SetField(ref field, value, name))
        {
            ProxyTestStatus = string.Empty;
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
