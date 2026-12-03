using System.ComponentModel;
using System.Runtime.CompilerServices;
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
    }

    public ConfigurationService Configuration { get; }

    public Texts Texts { get; }

    /// <summary>Set by the window so the "update catalogue" button can reach the service.</summary>
    public Func<Task>? UpdateCatalogueAsync { get; set; }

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

        Configuration.Save();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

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
