using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;
using XPost32Monitor.Views;

namespace XPost32Monitor.ViewModels;

/// <summary>
/// Connection state, the decoded log and the catalogue lifecycle. Serial events arrive on
/// a reader thread, so every change is marshalled to the UI thread before touching the
/// observable collections.
/// </summary>
public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    // A POST run is a few hundred codes; the caps only stop a forgotten session from
    // growing without bound.
    private const int MaxEntries = 5000;
    private const int MaxRawLines = 20000;

    private readonly SerialMonitor _monitor = new();
    private readonly ConfigurationService _configuration;
    private readonly MetadataService _metadata;
    private readonly CodeDecoder _decoder;
    private readonly UpdateChecker _updates = new();

    private Window? _owner;
    private IStorageProvider? _storageProvider;
    private PortInfo? _selectedPort;
    private ConsoleModel _selectedConsole = ConsoleModel.All[0];
    private LogEntry? _selectedLogEntry;
    private string _status = string.Empty;
    private string _firmwareVersion = string.Empty;
    private string _buildDate = string.Empty;
    private string _lastConnectedFirmware = string.Empty;
    private string _metadataLastUpdate = string.Empty;
    private bool _isConnected;
    private bool _isDebugUnlocked;
    private bool _showTimestamps;
    private string _descriptionDisplayMode = "NewLine";
    private int _versionClicks;

    public MainWindowViewModel(ConfigurationService configuration, Texts texts)
    {
        _configuration = configuration;
        _metadata = new MetadataService(_configuration);
        _decoder = new CodeDecoder(_metadata);

        Texts = texts;

        _status = Texts.StatusReady;
        _firmwareVersion = Texts.NotConnected;
        _metadataLastUpdate = Texts.Never;
        _showTimestamps = _configuration.Config.ShowTimestamps;
        _descriptionDisplayMode = AppConfiguration.NormalizeDescriptionMode(
            _configuration.Config.DescriptionDisplayMode);

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        AppVersion = version is null ? "0.0.0" : version.ToString(3);

        _monitor.LineReceived += line => Dispatcher.UIThread.Post(() => OnLine(line));
        _monitor.StatusChanged += text => Dispatcher.UIThread.Post(() => OnStatus(text));
        _monitor.Disconnected += () => Dispatcher.UIThread.Post(OnDisconnected);
        _monitor.DeviceStateChanged += () => Dispatcher.UIThread.Post(OnDeviceStateChanged);

        Entries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CodeCountText));

        RefreshPorts();
    }

    public Texts Texts { get; }

    public ConfigurationService Configuration => _configuration;

    public string AppVersion { get; }

    // The footer is easy to miss and the window title is where Windows users look first.
    public string WindowTitle => $"{Texts.AppTitle} {AppVersion}";

    public ObservableCollection<PortInfo> Ports { get; } = [];

    public IReadOnlyList<ConsoleModel> ConsoleModels => ConsoleModel.All;

    public ObservableCollection<LogEntry> Entries { get; } = [];

    /// <summary>Everything the firmware printed, for the raw section of the saved log.</summary>
    public ObservableCollection<string> RawLines { get; } = [];

    public IStorageProvider? StorageProvider
    {
        get => _storageProvider;
        set => _storageProvider = value;
    }

    public PortInfo? SelectedPort
    {
        get => _selectedPort;
        set
        {
            if (SetField(ref _selectedPort, value))
            {
                OnPropertyChanged(nameof(CanToggleConnection));
            }
        }
    }

    public ConsoleModel SelectedConsoleModel
    {
        get => _selectedConsole;
        set => SetField(ref _selectedConsole, value ?? ConsoleModel.All[0]);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetField(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionLabel));
                OnPropertyChanged(nameof(CanToggleConnection));
            }
        }
    }

    public bool CanToggleConnection => IsConnected || SelectedPort is not null;

    public string ConnectionLabel => IsConnected ? Texts.Disconnect : Texts.Connect;

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public string FirmwareVersion
    {
        get => _firmwareVersion;
        private set => SetField(ref _firmwareVersion, value);
    }

    public string BuildDate
    {
        get => _buildDate;
        private set => SetField(ref _buildDate, value);
    }

    public string MetadataLastUpdate
    {
        get => _metadataLastUpdate;
        private set => SetField(ref _metadataLastUpdate, value);
    }

    public string CodeCountText => $"{Entries.Count} {Texts.Codes}";

    public bool IsDebugUnlocked
    {
        get => _isDebugUnlocked;
        private set => SetField(ref _isDebugUnlocked, value);
    }

    public bool ShowTimestamps
    {
        get => _showTimestamps;
        private set => SetField(ref _showTimestamps, value);
    }

    public LogEntry? SelectedLogEntry
    {
        get => _selectedLogEntry;
        set
        {
            if (ReferenceEquals(_selectedLogEntry, value))
            {
                return;
            }

            if (_selectedLogEntry is not null)
            {
                _selectedLogEntry.IsSelected = false;
            }

            _selectedLogEntry = value;

            if (_selectedLogEntry is not null)
            {
                _selectedLogEntry.IsSelected = true;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Inline | NewLine | BottomPanel.</summary>
    public string DescriptionDisplayMode
    {
        get => _descriptionDisplayMode;
        private set
        {
            if (SetField(ref _descriptionDisplayMode, value))
            {
                OnPropertyChanged(nameof(IsDescriptionInlineMode));
                OnPropertyChanged(nameof(IsDescriptionNewLineMode));
                OnPropertyChanged(nameof(IsDescriptionBottomPanelMode));
            }
        }
    }

    public bool IsDescriptionInlineMode => DescriptionDisplayMode == "Inline";

    public bool IsDescriptionNewLineMode => DescriptionDisplayMode == "NewLine";

    public bool IsDescriptionBottomPanelMode => DescriptionDisplayMode == "BottomPanel";

    public void RefreshPorts()
    {
        var previous = SelectedPort?.Name;
        var available = SerialMonitor.GetPorts();

        Ports.Clear();
        foreach (var port in available)
        {
            Ports.Add(port);
        }

        SelectedPort = Ports.FirstOrDefault(p =>
                           string.Equals(p.Name, previous, StringComparison.OrdinalIgnoreCase))
                       ?? Ports.FirstOrDefault();

        if (Ports.Count == 0)
        {
            Status = Texts.StatusNoPorts;
        }
        else if (!IsConnected && Status == Texts.StatusNoPorts)
        {
            Status = Texts.StatusReady;
        }

        OnPropertyChanged(nameof(CanToggleConnection));
    }

    /// <summary>Called by the window once its StorageProvider exists.</summary>
    public async Task OnLoadedAsync(Window owner, IStorageProvider storageProvider)
    {
        _owner = owner;
        _storageProvider = storageProvider;

        await RefreshCatalogueAsync(interactive: true, updateIfAvailable: true);

        if (_configuration.Config.CheckForAppUpdates)
        {
            var update = await _updates.GetAppUpdateAsync(AppVersion);
            if (update is not null)
            {
                await MessageDialog.ShowLinkAsync(
                    owner,
                    Texts.Warning,
                    $"{Texts.NewAppRelease}\n\n{Texts.InstalledVersion}: v{AppVersion}\n{Texts.LatestVersion}: v{update.Version}",
                    Texts.Ok,
                    $"{Texts.Download} v{update.Version}",
                    update.Url);
            }
        }
    }

    /// <summary>
    /// Loads the catalogue from disk, offers the download when the remote index is newer,
    /// then parses the CSVs. Failures are reported in the status bar and as a dialog only
    /// when the user asked for the update.
    /// </summary>
    public async Task<bool> RefreshCatalogueAsync(bool interactive, bool updateIfAvailable)
    {
        var hadLocal = _metadata.TryLoadLocal();
        var updated = false;

        if (_configuration.Config.CheckForCodeUpdates)
        {
            var available = await _metadata.CheckForUpdatesAsync();

            if (available && updateIfAvailable)
            {
                var download = !interactive ||
                               await MessageDialog.AskAsync(
                                   _owner, Texts.NewMetadataTitle, Texts.NewMetadataText, Texts.Yes, Texts.Cancel);

                if (download)
                {
                    try
                    {
                        await _metadata.UpdateAsync();
                        updated = true;
                    }
                    catch (Exception ex)
                    {
                        if (interactive)
                        {
                            await MessageDialog.ShowAsync(
                                _owner, Texts.Error, $"{Texts.MetadataUpdateFailed}\n{ex.Message}", Texts.Ok);
                        }
                        else
                        {
                            Status = $"{Texts.MetadataUpdateFailed}: {ex.Message}";
                        }
                    }
                }
            }
        }

        try
        {
            await _metadata.LoadDefinitionsAsync();
            _metadata.TryLoadLocal();
        }
        catch (Exception ex)
        {
            var reason = hadLocal ? Texts.MetadataLoadFailed : Texts.LocalMetadataMissing;

            if (interactive)
            {
                await MessageDialog.ShowAsync(_owner, Texts.Warning, $"{reason}\n{ex.Message}", Texts.Ok);
            }
            else
            {
                Status = reason;
            }
        }

        RefreshMetadataTimestamp();
        return updated;
    }

    private void RefreshMetadataTimestamp() =>
        MetadataLastUpdate = _metadata.LastUpdate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                             ?? Texts.Never;

    public async Task ToggleConnectionAsync()
    {
        if (IsConnected)
        {
            _monitor.Disconnect();
            IsConnected = false;
            Status = Texts.StatusDisconnected;
            return;
        }

        if (SelectedPort is null)
        {
            Status = Texts.NoPortSelected;
            return;
        }

        Status = Texts.StatusConnecting;
        IsConnected = await _monitor.ConnectAsync(SelectedPort.Name);

        if (IsConnected)
        {
            Status = Texts.StatusMonitoring;
            await CheckFirmwareUpdateAsync();
        }
        else if (Status == Texts.StatusConnecting)
        {
            Status = Texts.ConnectionFailed;
        }
    }

    private async Task CheckFirmwareUpdateAsync()
    {
        if (!_configuration.Config.CheckForFwUpdates ||
            string.IsNullOrWhiteSpace(_monitor.FirmwareVersion))
        {
            return;
        }

        var update = await _updates.GetFirmwareUpdateAsync(_monitor.FirmwareVersion);
        if (update is not null)
        {
            await MessageDialog.ShowLinkAsync(
                _owner,
                Texts.Warning,
                $"{Texts.NewFirmwareRelease}\n\n{Texts.InstalledVersion}: {_monitor.FirmwareVersion}\n{Texts.LatestVersion}: v{update.Version}",
                Texts.Ok,
                $"{Texts.Download} v{update.Version}",
                update.Url);
        }
    }

    public void ClearLog()
    {
        Entries.Clear();
        RawLines.Clear();
        SelectedLogEntry = null;
    }

    public void ApplySettings()
    {
        ShowTimestamps = _configuration.Config.ShowTimestamps;
        DescriptionDisplayMode = AppConfiguration.NormalizeDescriptionMode(
            _configuration.Config.DescriptionDisplayMode);
    }

    public void IncrementVersionClicks()
    {
        if (IsDebugUnlocked)
        {
            return;
        }

        if (++_versionClicks >= 5)
        {
            IsDebugUnlocked = true;
        }
    }

    public void ShowDebugDialog()
    {
        if (_owner is null)
        {
            return;
        }

        var dialog = new DebugDialog
        {
            DataContext = new DebugDialogViewModel(Texts, RawLines, Entries, _decoder, ConsoleModels),
        };
        dialog.ShowDialog(_owner);
    }

    public void Shutdown() => _monitor.Dispose();

    public async Task SaveLogAsync()
    {
        if (_storageProvider is null)
        {
            return;
        }

        var file = await _storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Texts.SaveLogTitle,
            DefaultExtension = "log",
            SuggestedFileName =
                $"POST_{SelectedConsoleModel.Code}_{DateTime.Now:yyyyMMdd-HHmmss}_{AppVersion}.log",
            FileTypeChoices =
            [
                new FilePickerFileType(Texts.LogFileType) { Patterns = ["*.log"] },
            ],
        });

        if (file is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(file.Path.LocalPath, BuildLog());
            Status = Texts.StatusReady;
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(
                _owner, Texts.Error, $"{Texts.SaveLogFailed}\n{ex.Message}", Texts.Ok);
        }
    }

    /// <summary>Same three-section layout the original writes (raw + decoded + metadata).</summary>
    public string BuildLog()
    {
        var builder = new StringBuilder();

        builder.AppendLine("=== Metadata ===");
        builder.AppendLine($"Console Type: {SelectedConsoleModel.DisplayName}");
        builder.AppendLine($"Pico Firmware: {_lastConnectedFirmware}");
        builder.AppendLine($"Metadata Update: {MetadataLastUpdate}");
        builder.AppendLine($"App Version: {AppVersion}");
        builder.AppendLine();

        builder.AppendLine("=== Raw Log ===");
        foreach (var line in RawLines)
        {
            builder.AppendLine(line.Trim());
        }

        builder.AppendLine();

        builder.AppendLine("=== Decoded Log ===");
        foreach (var entry in Entries)
        {
            builder.AppendLine(entry.FormattedWithTimestamp);
        }

        return builder.ToString();
    }

    public string BuildClipboardText()
    {
        var builder = new StringBuilder();
        foreach (var entry in Entries)
        {
            builder.AppendLine(entry.FormattedWithTimestamp);
        }

        return builder.ToString();
    }

    /// <summary>Shows chrome-less host settings that belong to the device, not the app.</summary>
    public string DeviceStateText
    {
        get
        {
            if (!IsConnected)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (_monitor.MirrorDisplay)
            {
                parts.Add("espejo");
            }

            if (_monitor.PortraitMode)
            {
                parts.Add("vertical");
            }

            return parts.Count == 0 ? string.Empty : string.Join(" / ", parts);
        }
    }

    private void OnLine(string line)
    {
        RawLines.Add(line);
        while (RawLines.Count > MaxRawLines)
        {
            RawLines.RemoveAt(0);
        }

        var decoded = _decoder.Decode(line, SelectedConsoleModel.Type);
        if (decoded is null)
        {
            return;
        }

        var entry = new LogEntry { Decoded = decoded };
        Entries.Add(entry);

        while (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(0);
        }
    }

    private void OnStatus(string text)
    {
        Status = text switch
        {
            "nosignal" => Texts.StatusHandshakeFailed,
            "oldfirmware" => Texts.StatusOldFirmware,
            "noconfig" => Texts.StatusNoConfig,
            "monitoring" => Texts.StatusMonitoring,
            _ when text.StartsWith("write:", StringComparison.Ordinal) => Texts.StatusWriteError,
            _ => text,
        };
    }

    private void OnDeviceStateChanged()
    {
        FirmwareVersion = string.IsNullOrEmpty(_monitor.FirmwareVersion)
            ? Texts.NotConnected
            : _monitor.FirmwareVersion;
        BuildDate = _monitor.BuildDate;

        if (!string.IsNullOrEmpty(_monitor.FirmwareVersion))
        {
            // Keep it for the saved log even after disconnecting.
            _lastConnectedFirmware = $"{_monitor.FirmwareVersion} ({_monitor.BuildDate})";
        }

        OnPropertyChanged(nameof(DeviceStateText));
    }

    private void OnDisconnected()
    {
        IsConnected = false;
        FirmwareVersion = Texts.NotConnected;
        BuildDate = string.Empty;
        OnPropertyChanged(nameof(DeviceStateText));

        var previous = SelectedPort;
        RefreshPorts();

        if (previous is not null)
        {
            SelectedPort = Ports.FirstOrDefault(p =>
                string.Equals(p.Name, previous.Name, StringComparison.OrdinalIgnoreCase)) ?? SelectedPort;
        }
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
