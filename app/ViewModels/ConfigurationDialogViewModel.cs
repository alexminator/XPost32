using System.ComponentModel;
using System.Runtime.CompilerServices;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;

namespace XPost32Monitor.ViewModels;

public sealed record ThemeOption(string Value, string DisplayName);

public sealed record DescriptionModeOption(string Value, string DisplayName);

/// <summary>Edits a copy of the values; nothing is persisted until the dialog saves.</summary>
public sealed class ConfigurationDialogViewModel : INotifyPropertyChanged
{
    private readonly AppConfiguration _config;

    private bool _checkForAppUpdates;
    private bool _checkForCodeUpdates;
    private bool _checkForFwUpdates;
    private bool _showTimestamps;
    private string _catalogUrl = string.Empty;
    private LanguageOption _selectedLanguage;
    private ThemeOption _selectedTheme;
    private DescriptionModeOption _selectedMode;

    public ConfigurationDialogViewModel(ConfigurationService configuration, Texts texts)
    {
        Configuration = configuration;
        Texts = texts;
        _config = configuration.Config;

        Languages = Texts.Languages;
        ThemeOptions =
        [
            new("Dark", texts.ThemeDark),
            new("Light", texts.ThemeLight),
            new("System", texts.ThemeSystem),
        ];
        DescriptionModes =
        [
            new("Inline", texts.ModeInline),
            new("NewLine", texts.ModeNewLine),
            new("BottomPanel", texts.ModeBottomPanel),
        ];

        _checkForAppUpdates = _config.CheckForAppUpdates;
        _checkForCodeUpdates = _config.CheckForCodeUpdates;
        _checkForFwUpdates = _config.CheckForFwUpdates;
        _showTimestamps = _config.ShowTimestamps;
        _catalogUrl = _config.CodesMetaBaseUrl;
        _selectedLanguage = Languages.FirstOrDefault(l => l.Code == _config.Language) ?? Languages[0];
        _selectedTheme = ThemeOptions.FirstOrDefault(t => t.Value == _config.Theme) ?? ThemeOptions[0];
        _selectedMode = DescriptionModes.FirstOrDefault(m => m.Value == _config.DescriptionDisplayMode)
                        ?? DescriptionModes[1];
    }

    public ConfigurationService Configuration { get; }

    public Texts Texts { get; }

    public LanguageOption[] Languages { get; }

    public IReadOnlyList<ThemeOption> ThemeOptions { get; }

    public IReadOnlyList<DescriptionModeOption> DescriptionModes { get; }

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

    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set => SetField(ref _selectedLanguage, value ?? Languages[0]);
    }

    public ThemeOption SelectedTheme
    {
        get => _selectedTheme;
        set => SetField(ref _selectedTheme, value ?? ThemeOptions[0]);
    }

    public DescriptionModeOption SelectedMode
    {
        get => _selectedMode;
        set => SetField(ref _selectedMode, value ?? DescriptionModes[1]);
    }

    /// <summary>Copies the dialog values into the persisted configuration.</summary>
    public bool Save()
    {
        var languageChanged = _config.Language != SelectedLanguage.Code;

        _config.CheckForAppUpdates = CheckForAppUpdates;
        _config.CheckForCodeUpdates = CheckForCodeUpdates;
        _config.CheckForFwUpdates = CheckForFwUpdates;
        _config.ShowTimestamps = ShowTimestamps;
        _config.CodesMetaBaseUrl = string.IsNullOrWhiteSpace(CatalogUrl)
            ? "https://errors.xboxresearch.com/"
            : CatalogUrl.Trim();
        _config.DescriptionDisplayMode = SelectedMode.Value;
        _config.Theme = SelectedTheme.Value;
        _config.Language = SelectedLanguage.Code;

        Configuration.Save();
        return languageChanged;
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
