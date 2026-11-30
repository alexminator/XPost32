using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;
using XPost32Monitor.Views;

namespace XPost32Monitor.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
	private enum NoticeKind
	{
		Info,
		Warning,
		Error
	}

	private enum NoticeActor
	{
		App,
		Board,
		Console
	}

	private const int MaxEntries = 5000;

	private const int MaxRawLines = 20000;

	private readonly SerialMonitor _monitor = new SerialMonitor();

	private readonly ConfigurationService _configuration;

	private readonly MetadataService _metadata;

	private readonly CodeDecoder _decoder;

	private readonly UpdateChecker _updates = new UpdateChecker();

	private Window? _owner;

	private IStorageProvider? _storageProvider;

	private PortInfo? _selectedPort;

	private ConsoleModel _selectedConsole = ConsoleModel.All[0];

	// Which tab the console card shows: false = the console photo (default, it confirms
	// the chosen model), true = where the ESP32 clips into that same console.
	private bool _consoleShowsWiring;

	private LogEntry? _selectedLogEntry;

	private string _lastConnectedFirmware = string.Empty;

	private string? _connectedPortKey;

	private PortInfo? _connectedPort;

	private bool _otherBoardNoticeShown;

	private string _noticeText = string.Empty;

	private NoticeKind _noticeKind = NoticeKind.Info;

	private NoticeActor _noticeActor = NoticeActor.Board;

	private bool _noticeIsIdleHint;

	private string _metadataLastUpdate = string.Empty;

	private bool _isConnected;

	private bool _isDebugUnlocked;

	private bool _showTimestamps;

	private string _descriptionDisplayMode = "NewLine";

	private int _versionClicks;

	// Keyed by asset URI, so the photo and the wiring drawing of the same model cache apart.
	private readonly Dictionary<string, IImage> _consoleImages = new Dictionary<string, IImage>();

	private HashSet<string> _knownPortKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _autoAttempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _suppressedAutoReconnect = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _vanishedPortKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly DispatcherTimer _portWatcher;

	private bool _autoConnecting;

	private bool _shuttingDown;

	private bool _connecting;

	private CancellationTokenSource? _connectCts;

	private int _connectAttempt;

	public Texts Texts { get; }

	public ConfigurationService Configuration => _configuration;

	public string AppVersion { get; }

	public string WindowTitle => Texts.AppTitle + " " + AppVersion;

	public ObservableCollection<PortInfo> Ports { get; } = new ObservableCollection<PortInfo>();

	public IReadOnlyList<ConsoleModel> ConsoleModels => ConsoleModel.All;

	public ObservableCollection<LogEntry> Entries { get; } = new ObservableCollection<LogEntry>();

	public ObservableCollection<string> RawLines { get; } = new ObservableCollection<string>();

	public IStorageProvider? StorageProvider
	{
		get
		{
			return _storageProvider;
		}
		set
		{
			_storageProvider = value;
		}
	}

	public PortInfo? SelectedPort
	{
		get
		{
			return _selectedPort;
		}
		set
		{
			if (!object.Equals(_selectedPort, value))
			{
				if (HasBoard && (object)value != null && !IsConnectedPort(value))
				{
					ShowNotice(string.Format(Texts.StatusSwitchPortBlocked, _connectedPort?.Name ?? _monitor.PortName, value?.Name ?? Texts.NoData), NoticeKind.Warning);
					RevertSelectionToConnected();
				}
				else
				{
					_selectedPort = value;
					OnPropertyChanged("SelectedPort");
					ShowSelectionNotice(clearWarnings: false);
				}
			}
		}
	}

	public ConsoleModel SelectedConsoleModel
	{
		get
		{
			return _selectedConsole;
		}
		set
		{
			if (SetField(ref _selectedConsole, value ?? ConsoleModel.All[0], "SelectedConsoleModel"))
			{
				OnPropertyChanged("ConsoleImage");
				OnPropertyChanged("ConsoleImageTitle");
			}
		}
	}

	public bool ConsoleShowsPhoto => !_consoleShowsWiring;

	public bool ConsoleShowsWiring => _consoleShowsWiring;

	/// <summary>Photo tab: the console itself, to confirm the selected model.</summary>
	public void ShowConsolePhoto()
	{
		SetConsoleView(wiring: false);
	}

	/// <summary>Wiring tab: the ESP32 installation drawing for the selected model.</summary>
	public void ShowConsoleWiring()
	{
		SetConsoleView(wiring: true);
	}

	private void SetConsoleView(bool wiring)
	{
		if (_consoleShowsWiring == wiring)
		{
			return;
		}
		_consoleShowsWiring = wiring;
		OnPropertyChanged("ConsoleShowsPhoto");
		OnPropertyChanged("ConsoleShowsWiring");
		OnPropertyChanged("ConsoleImage");
		OnPropertyChanged("ConsoleImageTitle");
	}

	/// <summary>Caption of the enlarged view: the model and which of the two drawings it is.</summary>
	public string ConsoleImageTitle =>
		$"{SelectedConsoleModel.DisplayName} · {(_consoleShowsWiring ? Texts.ConsoleTabWiring : Texts.ConsoleTabPhoto)}";

	public IImage? ConsoleImage
	{
		get
		{
			string uri = _consoleShowsWiring ? SelectedConsoleModel.WiringUri : SelectedConsoleModel.ImageUri;
			if (_consoleImages.TryGetValue(uri, out IImage value))
			{
				return value;
			}
			try
			{
				using Stream stream = AssetLoader.Open(new Uri(uri), (Uri)null);
				Bitmap bitmap = new Bitmap(stream);
				_consoleImages[uri] = bitmap;
				return bitmap;
			}
			catch (Exception)
			{
				return null;
			}
		}
	}

	public bool IsConnected
	{
		get
		{
			return _isConnected;
		}
		private set
		{
			if (SetField(ref _isConnected, value, "IsConnected"))
			{
				OnPropertyChanged("ConnectionLabel");
				RaiseBoardProperties();
			}
		}
	}

	public string ConnectionLabel => IsConnected ? Texts.Disconnect : Texts.Connect;

	public string NoticeText => (_noticeText.Length == 0) ? string.Empty : (ActorName(_noticeActor) + ": " + _noticeText);

	public bool HasNotice => _noticeText.Length > 0;

	public bool NoticeIsWarning => HasNotice && _noticeKind == NoticeKind.Warning;

	public bool NoticeIsError => HasNotice && _noticeKind == NoticeKind.Error;

	public string NoticeIcon
	{
		get
		{
			NoticeKind noticeKind = _noticeKind;
			string icon = noticeKind switch
			{
				NoticeKind.Warning => "!", 
				NoticeKind.Error => "×", 
				_ => "i", 
			};
			return icon;
		}
	}

	public string ConsoleNoticeText => Texts.ActorConsole + ": " + Texts.ConsoleActionHint;

	public bool HasConsoleNotice => IsConnected && Entries.Count == 0 && !NoticeIsWarning && !NoticeIsError;

	public string MetadataLastUpdate
	{
		get
		{
			return _metadataLastUpdate;
		}
		private set
		{
			SetField(ref _metadataLastUpdate, value, "MetadataLastUpdate");
		}
	}

	public string CodeCountText => $"{Entries.Count} {Texts.Codes}";

	public bool HasBoard => IsConnected;

	public string BoardPortText => _connectedPort?.Name ?? string.Empty;

	public string BoardChipText => _monitor.ChipName ?? string.Empty;

	public string BoardFirmwareText
	{
		get
		{
			string firmware;
			if (string.IsNullOrEmpty(_monitor.FirmwareVersion))
			{
				firmware = string.Empty;
			}
			else
			{
				firmware = (string.IsNullOrEmpty(_monitor.BuildDate) ? _monitor.FirmwareVersion : (_monitor.FirmwareVersion + " · " + _monitor.BuildDate));
			}
			return firmware;
		}
	}

	public string BoardPortDescription => ((object)_connectedPort == null || string.IsNullOrWhiteSpace(_connectedPort.Description)) ? BoardPortText : (BoardPortText + " · " + _connectedPort.Description);

	public string BoardPortPillText => HasBoard ? BoardPortDescription : string.Empty;

	public string BoardDisplayText
	{
		get
		{
			if (string.IsNullOrEmpty(_monitor.DisplayInfo))
			{
				return string.Empty;
			}
			return _monitor.DisplayInfo.Contains("present=1", StringComparison.Ordinal) ? Texts.Yes : Texts.No;
		}
	}

	public string ConsoleSummary
	{
		get
		{
			if (Entries.Count == 0)
			{
				return string.Empty;
			}
			ObservableCollection<LogEntry> entries = Entries;
			LogEntry logEntry = entries[entries.Count - 1];
			return $"{Texts.ConsoleLastCode} {logEntry.FlavorText} {logEntry.CodeHexText}";
		}
	}

	public bool IsDebugUnlocked
	{
		get
		{
			return _isDebugUnlocked;
		}
		private set
		{
			SetField(ref _isDebugUnlocked, value, "IsDebugUnlocked");
		}
	}

	public bool ShowTimestamps
	{
		get
		{
			return _showTimestamps;
		}
		private set
		{
			SetField(ref _showTimestamps, value, "ShowTimestamps");
		}
	}

	public LogEntry? SelectedLogEntry
	{
		get
		{
			return _selectedLogEntry;
		}
		set
		{
			if (_selectedLogEntry != value)
			{
				if (_selectedLogEntry != null)
				{
					_selectedLogEntry.IsSelected = false;
				}
				_selectedLogEntry = value;
				if (_selectedLogEntry != null)
				{
					_selectedLogEntry.IsSelected = true;
				}
				OnPropertyChanged("SelectedLogEntry");
			}
		}
	}

	public string DescriptionDisplayMode
	{
		get
		{
			return _descriptionDisplayMode;
		}
		private set
		{
			if (SetField(ref _descriptionDisplayMode, value, "DescriptionDisplayMode"))
			{
				OnPropertyChanged("IsDescriptionInlineMode");
				OnPropertyChanged("IsDescriptionNewLineMode");
				OnPropertyChanged("IsDescriptionBottomPanelMode");
			}
		}
	}

	public bool IsDescriptionInlineMode => DescriptionDisplayMode == "Inline";

	public bool IsDescriptionNewLineMode => DescriptionDisplayMode == "NewLine";

	public bool IsDescriptionBottomPanelMode => DescriptionDisplayMode == "BottomPanel";

	private bool IsBusy => _connecting || _autoConnecting;

	public event PropertyChangedEventHandler? PropertyChanged;

	public MainWindowViewModel(ConfigurationService configuration, Texts texts)
	{
		_configuration = configuration;
		_metadata = new MetadataService(_configuration);
		_decoder = new CodeDecoder(_metadata);
		Texts = texts;
		_metadataLastUpdate = Texts.Never;
		_showTimestamps = _configuration.Config.ShowTimestamps;
		_descriptionDisplayMode = AppConfiguration.NormalizeDescriptionMode(_configuration.Config.DescriptionDisplayMode);
		Version version = Assembly.GetExecutingAssembly().GetName().Version;
		AppVersion = (((object)version == null) ? "0.0.0" : version.ToString(3));
		_monitor.LineReceived += (string line) =>
		{
			Dispatcher.UIThread.Post((Action)(() =>
			{
				OnLine(line);
			}), default(DispatcherPriority));
		};
		_monitor.StatusChanged += (string status) =>
		{
			Dispatcher.UIThread.Post((Action)(() =>
			{
				OnStatus(status);
			}), default(DispatcherPriority));
		};
		_monitor.Disconnected += (DisconnectReason reason) =>
		{
			Dispatcher.UIThread.Post((Action)(() =>
			{
				OnDisconnected(reason);
			}), default(DispatcherPriority));
		};
		_monitor.DeviceStateChanged += () =>
		{
			Dispatcher.UIThread.Post((Action)OnDeviceStateChanged, default(DispatcherPriority));
		};
		Entries.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs _) =>
		{
			OnPropertyChanged("CodeCountText");
			OnPropertyChanged("ConsoleSummary");
			OnPropertyChanged("HasConsoleNotice");
		};
		RefreshPorts();
		_portWatcher = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2L)
		};
		_portWatcher.Tick += (object? _, EventArgs _) =>
		{
			WatchPorts();
		};
		_portWatcher.Start();
	}

	public void RefreshPorts()
	{
		_vanishedPortKeys.Clear();
		ApplyPorts(SerialMonitor.GetPorts());
		_knownPortKeys = Ports.Select(PortKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_autoAttempted.Clear();
		_suppressedAutoReconnect.Clear();
		ShowSelectionNotice(clearWarnings: true);
	}

	private void ApplyPorts(IReadOnlyList<PortInfo> available)
	{
		string previousPath = SelectedPort?.DevicePath;
		string previousName = SelectedPort?.Name;
		List<PortInfo> visiblePorts = VisiblePorts(available);
		Ports.Clear();
		foreach (PortInfo port in visiblePorts)
		{
			Ports.Add(port);
		}
		if (HasBoard && (object)_connectedPort != null)
		{
			PortInfo connectedPort = Ports.FirstOrDefault((PortInfo p) => PortKey(p) == PortKey(_connectedPort)) ?? Ports.FirstOrDefault((PortInfo p) => string.Equals(p.Name, _connectedPort.Name, StringComparison.OrdinalIgnoreCase)) ?? _connectedPort;
			if (!object.Equals(connectedPort, _selectedPort))
			{
				_selectedPort = connectedPort;
				OnPropertyChanged("SelectedPort");
			}
		}
		else
		{
			string lastPath = _configuration.Config.LastDevicePath;
			List<PortInfo> espPorts = Ports.Where((PortInfo p) => p.IsEspFamily).ToList();
			SelectedPort = Ports.FirstOrDefault((PortInfo p) => previousPath != null && p.DevicePath == previousPath) ?? Ports.FirstOrDefault((PortInfo p) => previousName != null && string.Equals(p.Name, previousName, StringComparison.OrdinalIgnoreCase)) ?? Ports.FirstOrDefault((PortInfo p) => !string.IsNullOrEmpty(lastPath) && p.DevicePath == lastPath) ?? ((espPorts.Count == 1) ? espPorts[0] : null);
		}
		ShowSelectionNotice(clearWarnings: false);
	}

	private List<PortInfo> VisiblePorts(IReadOnlyList<PortInfo> available)
	{
		return available.Where((PortInfo port) => !_vanishedPortKeys.Contains(PortKey(port))).ToList();
	}

	private string IdleNoticeText()
	{
		PortInfo? selectedPort = SelectedPort;
		if ((object)selectedPort != null && selectedPort.IsEspFamily)
		{
			return string.Format(Texts.StatusPortReady, SelectedPort.Name);
		}
		List<string> boardNames = (from p in Ports
			where p.IsEspFamily
			select p.Name).ToList();
		return (boardNames.Count > 1) ? string.Format(Texts.StatusMultipleBoards, string.Join(", ", boardNames)) : Texts.StatusReady;
	}

	private void WatchPorts()
	{
		if (_shuttingDown)
		{
			return;
		}
		IReadOnlyList<PortInfo> ports = SerialMonitor.GetPorts();
		HashSet<string> currentKeys = ports.Select(PortKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_vanishedPortKeys.RemoveWhere((string key) => !currentKeys.Contains(key));
		if (IsConnected && _monitor.IsOpen)
		{
							PortInfo watchedPort = ports.FirstOrDefault((PortInfo p) => string.Equals(p.Name, _monitor.PortName, StringComparison.OrdinalIgnoreCase)) ?? ports.FirstOrDefault((PortInfo p) => _connectedPortKey != null && PortKey(p) == _connectedPortKey);
			if ((object)watchedPort != null)
			{
				bool renumbered = !string.Equals(_connectedPort?.Name, watchedPort.Name, StringComparison.OrdinalIgnoreCase);
				_connectedPortKey = PortKey(watchedPort);
				_connectedPort = watchedPort;
				if (renumbered)
				{
					RaiseBoardProperties();
				}
			}
		}
		if (IsConnected && _connectedPortKey != null && !ports.Any((PortInfo port) => PortKey(port) == _connectedPortKey))
		{
			_vanishedPortKeys.Add(_connectedPortKey);
			_monitor.Disconnect(DisconnectReason.DeviceGone);
		}
		ReconcileConnection(ports);
		List<PortInfo> visiblePorts = VisiblePorts(ports);
		HashSet<string> visibleKeys = visiblePorts.Select(PortKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_autoAttempted.RemoveWhere((string key) => !visibleKeys.Contains(key));
		List<PortInfo> newBoards = visiblePorts.Where((PortInfo port) => port.IsEsp32 && !_knownPortKeys.Contains(PortKey(port))).ToList();
		if (!PortListMatches(visiblePorts))
		{
			ApplyPorts(visiblePorts);
		}
		_knownPortKeys = visibleKeys;
		if (IsConnected)
		{
			UpdateOtherBoardNotice();
		}
		if (!IsConnected && !IsBusy && newBoards.Count != 0)
		{
			PortInfo autoTarget = newBoards.FirstOrDefault((PortInfo port) => !_autoAttempted.Contains(PortKey(port)) && !_suppressedAutoReconnect.Contains(PortKey(port)));
			if ((object)autoTarget != null)
			{
				AutoConnectAsync(autoTarget);
			}
		}
	}

	private async Task AutoConnectAsync(PortInfo board)
	{
		_autoConnecting = true;
		_autoAttempted.Add(PortKey(board));
		try
		{
			SelectedPort = Ports.FirstOrDefault((PortInfo port) => PortKey(port) == PortKey(board)) ?? board;
			ShowNotice(string.Format(Texts.StatusAutoConnecting, board.Name), NoticeKind.Info);
			await ToggleConnectionAsync();
		}
		finally
		{
			_autoConnecting = false;
		}
	}

	private static string PortKey(PortInfo port)
	{
		return port.DevicePath ?? port.Name;
	}

	private bool PortListMatches(IReadOnlyList<PortInfo> available)
	{
		return available.Count == Ports.Count && available.All((PortInfo port) => Ports.Any((PortInfo existing) => PortKey(existing) == PortKey(port)));
	}

	private bool IsConnectedPort(PortInfo? port)
	{
		return (object)port != null && (object)_connectedPort != null && (PortKey(port) == PortKey(_connectedPort) || string.Equals(port.Name, _connectedPort.Name, StringComparison.OrdinalIgnoreCase));
	}

	private void RevertSelectionToConnected()
	{
		Dispatcher.UIThread.Post((Action)(() =>
		{
			PortInfo target = _connectedPort;
			if ((object)target != null)
			{
				target = Ports.FirstOrDefault((PortInfo p) => PortKey(p) == PortKey(target)) ?? Ports.FirstOrDefault((PortInfo p) => string.Equals(p.Name, target.Name, StringComparison.OrdinalIgnoreCase)) ?? target;
				_selectedPort = target;
				OnPropertyChanged("SelectedPort");
			}
		}), default(DispatcherPriority));
	}

	private void ShowSelectionNotice(bool clearWarnings)
	{
		if (!IsConnected && !IsBusy && !_monitor.IsOpen)
		{
			PortInfo selectedPort = SelectedPort;
			if ((object)selectedPort != null && !selectedPort.IsEspFamily)
			{
				ShowNotice(string.Format(Texts.StatusPortNotEsp32, selectedPort.Name), NoticeKind.Warning);
			}
			else if (clearWarnings || (_noticeKind == NoticeKind.Info && (_noticeText.Length == 0 || _noticeIsIdleHint)))
			{
				ShowNotice(IdleNoticeText(), NoticeKind.Info, NoticeActor.Board, idleHint: true);
			}
		}
	}

	private void UpdateOtherBoardNotice()
	{
		if (!IsConnected || IsBusy || (object)_connectedPort == null)
		{
			return;
		}
		List<string> otherBoards = (from port in Ports
			where port.IsEspFamily && !IsConnectedPort(port)
			select port.Name).ToList();
		if (otherBoards.Count == 0)
		{
			if (_otherBoardNoticeShown)
			{
				_otherBoardNoticeShown = false;
				ShowNotice(Texts.StatusMonitoring, NoticeKind.Info);
			}
		}
		else
		{
			_otherBoardNoticeShown = true;
			ShowNotice(string.Format(Texts.StatusOtherBoard, _connectedPort.Name, string.Join(", ", otherBoards)), NoticeKind.Warning);
		}
	}

	private void RememberDevice()
	{
		string devicePath = _connectedPort?.DevicePath;
		if (string.IsNullOrEmpty(devicePath) || devicePath == _configuration.Config.LastDevicePath)
		{
			return;
		}
		_configuration.Config.LastDevicePath = devicePath;
		try
		{
			_configuration.Save();
		}
		catch (Exception)
		{
		}
	}

	public async Task OnLoadedAsync(Window owner, IStorageProvider storageProvider)
	{
		_owner = owner;
		_storageProvider = storageProvider;
		await RefreshCatalogueAsync(interactive: true, updateIfAvailable: true);
		if (_configuration.Config.CheckForAppUpdates)
		{
			AvailableRelease update = await _updates.GetAppUpdateAsync(AppVersion);
			if ((object)update != null)
			{
				await MessageDialog.ShowLinkAsync(owner, Texts.Warning, $"{Texts.NewAppRelease}\n\n{Texts.InstalledVersion}: v{AppVersion}\n{Texts.LatestVersion}: v{update.Version}", Texts.Ok, Texts.Download + " v" + update.Version, update.Url);
			}
		}
	}

	public async Task<bool> RefreshCatalogueAsync(bool interactive, bool updateIfAvailable)
	{
		bool hadLocal = _metadata.TryLoadLocal();
		bool updated = false;
		if (_configuration.Config.CheckForCodeUpdates && (await _metadata.CheckForUpdatesAsync() & updateIfAvailable))
		{
			// Unattended refreshes apply the update; an interactive one asks first.
			bool applyUpdate = !interactive;
			if (!applyUpdate)
			{
				applyUpdate = await MessageDialog.AskAsync(_owner, Texts.NewMetadataTitle, Texts.NewMetadataText, Texts.Yes, Texts.Cancel);
			}
			if (applyUpdate)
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
						await MessageDialog.ShowAsync(_owner, Texts.Error, Texts.MetadataUpdateFailed + "\n" + ex.Message, Texts.Ok);
					}
					else
					{
						ShowNotice(Texts.MetadataUpdateFailed + ": " + ex.Message, NoticeKind.Warning, NoticeActor.App);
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
			string reason = (hadLocal ? Texts.MetadataLoadFailed : Texts.LocalMetadataMissing);
			if (interactive)
			{
				await MessageDialog.ShowAsync(_owner, Texts.Warning, reason + "\n" + ex.Message, Texts.Ok);
			}
			else
			{
				ShowNotice(reason, NoticeKind.Warning, NoticeActor.App);
			}
		}
		RefreshMetadataTimestamp();
		return updated;
	}

	private void RefreshMetadataTimestamp()
	{
		MetadataLastUpdate = _metadata.LastUpdate?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? Texts.Never;
	}

	public async Task ToggleConnectionAsync()
	{
		if (IsConnected)
		{
			if ((object)SelectedPort != null)
			{
				_suppressedAutoReconnect.Add(PortKey(SelectedPort));
			}
			_monitor.Disconnect();
			return;
		}
		_suppressedAutoReconnect.Clear();
		if ((object)SelectedPort == null)
		{
			// An empty picker with boards in the list means none of them is chosen, not
			// that the board is missing: "connect the board" was the wrong advice there.
			List<string> boards = (from p in Ports
				where p.IsEspFamily
				select p.Name).ToList();
			if (boards.Count != 0)
			{
				ShowNotice(string.Format(Texts.StatusMultipleBoards, string.Join(", ", boards)), NoticeKind.Warning);
			}
			else
			{
				ShowNotice(Texts.NoPortSelected, NoticeKind.Error);
			}
			return;
		}
		PortInfo port = SelectedPort;
		_connectCts?.Cancel();
		CancellationTokenSource cts = new CancellationTokenSource();
		int attempt = ++_connectAttempt;
		_connectCts = cts;
		_connecting = true;
		ShowNotice(Texts.StatusConnecting, NoticeKind.Info);
		bool connected;
		try
		{
			connected = await _monitor.ConnectAsync(port.Name, cts.Token);
		}
		catch (OperationCanceledException)
		{
			connected = false;
		}
		finally
		{
			if (attempt == _connectAttempt)
			{
				_connectCts = null;
				_connecting = false;
			}
			cts.Dispose();
		}
		if (attempt == _connectAttempt)
		{
			bool live = connected && _monitor.IsOpen;
			if (live)
			{
				_connectedPort = port;
				_connectedPortKey = PortKey(port);
			}
			else
			{
				_connectedPort = null;
				_connectedPortKey = null;
			}
			IsConnected = live;
			if (live)
			{
				SelectedPort = port;
				RememberDevice();
				await CheckFirmwareUpdateAsync();
			}
		}
	}

	private async Task CheckFirmwareUpdateAsync()
	{
		if (_configuration.Config.CheckForFwUpdates && !string.IsNullOrWhiteSpace(_monitor.FirmwareVersion))
		{
			AvailableRelease update = await _updates.GetFirmwareUpdateAsync(_monitor.FirmwareVersion);
			if ((object)update != null)
			{
				await MessageDialog.ShowLinkAsync(_owner, Texts.Warning, $"{Texts.NewFirmwareRelease}\n\n{Texts.InstalledVersion}: {_monitor.FirmwareVersion}\n{Texts.LatestVersion}: v{update.Version}", Texts.Ok, Texts.Download + " v" + update.Version, update.Url);
			}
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
		DescriptionDisplayMode = AppConfiguration.NormalizeDescriptionMode(_configuration.Config.DescriptionDisplayMode);
	}

	public void IncrementVersionClicks()
	{
		if (!IsDebugUnlocked && ++_versionClicks >= 5)
		{
			IsDebugUnlocked = true;
		}
	}

	public void ShowDebugDialog()
	{
		if (_owner != null)
		{
			DebugDialog debugDialog = new DebugDialog();
			((StyledElement)debugDialog).DataContext = new DebugDialogViewModel(Texts, RawLines, Entries, _decoder, ConsoleModels);
			DebugDialog debugDialog2 = debugDialog;
			((Window)debugDialog2).ShowDialog(_owner);
		}
	}

	public void Shutdown()
	{
		_shuttingDown = true;
		_portWatcher.Stop();
		_monitor.Dispose();
	}

	public async Task SaveLogAsync()
	{
		if (_storageProvider == null)
		{
			return;
		}
		IStorageFile file = await _storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = Texts.SaveLogTitle,
			DefaultExtension = "log",
			SuggestedFileName = $"POST_{SelectedConsoleModel.Code}_{DateTime.Now:yyyyMMdd-HHmmss}_{AppVersion}.log",
			FileTypeChoices =
			[
				new FilePickerFileType(Texts.LogFileType)
				{
					Patterns = ["*.log"]
				}
			]
		});
		if (file == null)
		{
			return;
		}
		try
		{
			await File.WriteAllTextAsync(((IStorageItem)file).Path.LocalPath, BuildLog());
			if (!IsConnected)
			{
				ShowNotice(IdleNoticeText(), NoticeKind.Info, NoticeActor.Board, idleHint: true);
			}
		}
		catch (Exception ex)
		{
			await MessageDialog.ShowAsync(_owner, Texts.Error, Texts.SaveLogFailed + "\n" + ex.Message, Texts.Ok);
		}
	}

	public string BuildLog()
	{
		StringBuilder builder = new StringBuilder();
		builder.AppendLine("=== Metadata ===");
		builder.AppendLine($"Console Type: {SelectedConsoleModel.DisplayName}");
		builder.AppendLine($"Pico Firmware: {_lastConnectedFirmware}");
		builder.AppendLine($"Metadata Update: {MetadataLastUpdate}");
		builder.AppendLine($"App Version: {AppVersion}");
		builder.AppendLine();
		builder.AppendLine("=== Raw Log ===");
		foreach (string rawLine in RawLines)
		{
			builder.AppendLine(rawLine.Trim());
		}
		builder.AppendLine();
		builder.AppendLine("=== Decoded Log ===");
		foreach (LogEntry entry in Entries)
		{
			builder.AppendLine(entry.FormattedWithTimestamp);
		}
		return builder.ToString();
	}

	public string BuildClipboardText()
	{
		StringBuilder builder = new StringBuilder();
		foreach (LogEntry entry in Entries)
		{
			builder.AppendLine(entry.FormattedWithTimestamp);
		}
		return builder.ToString();
	}

	private void OnLine(string line)
	{
		RawLines.Add(line);
		while (RawLines.Count > 20000)
		{
			RawLines.RemoveAt(0);
		}
		DecodedCode decodedCode = _decoder.Decode(line, SelectedConsoleModel.Type);
		if (decodedCode != null)
		{
			LogEntry entry = new LogEntry
			{
				Decoded = decodedCode
			};
			Entries.Add(entry);
			while (Entries.Count > 5000)
			{
				Entries.RemoveAt(0);
			}
		}
	}

	private void OnStatus(string status)
	{
		if (status == null || status.Length != 0)
		{
			switch (status)
			{
			case "monitoring":
				ShowNotice(Texts.StatusMonitoring, NoticeKind.Info);
				break;
			case "nosignal":
				ShowNotice(Texts.StatusHandshakeFailed, NoticeKind.Warning);
				break;
			case "oldfirmware":
				ShowNotice(Texts.StatusOldFirmware, NoticeKind.Warning);
				break;
			case "noconfig":
				ShowNotice(Texts.StatusNoConfig, NoticeKind.Warning);
				break;
			case "linklost":
				ShowNotice(Texts.StatusLinkLost, NoticeKind.Warning);
				break;
			default:
				ShowNotice(status.StartsWith("write:", StringComparison.Ordinal) ? Texts.StatusWriteError : status, NoticeKind.Error);
				break;
			}
		}
		else
		{
			ClearNotice();
		}
	}

	private void OnDeviceStateChanged()
	{
		if (!string.IsNullOrEmpty(_monitor.FirmwareVersion))
		{
			_lastConnectedFirmware = _monitor.FirmwareVersion + " (" + _monitor.BuildDate + ")";
		}
		RaiseBoardProperties();
	}

	private void RaiseBoardProperties()
	{
		OnPropertyChanged("HasBoard");
		OnPropertyChanged("BoardPortText");
		OnPropertyChanged("BoardChipText");
		OnPropertyChanged("BoardFirmwareText");
		OnPropertyChanged("BoardPortDescription");
		OnPropertyChanged("BoardPortPillText");
		OnPropertyChanged("BoardDisplayText");
		OnPropertyChanged("ConsoleSummary");
		OnPropertyChanged("HasConsoleNotice");
	}

	private void ShowNotice(string message, NoticeKind kind, NoticeActor actor = NoticeActor.Board, bool idleHint = false)
	{
		_noticeIsIdleHint = idleHint && message.Length > 0;
		if (!(message == _noticeText) || kind != _noticeKind || actor != _noticeActor)
		{
			_noticeText = message;
			_noticeKind = kind;
			_noticeActor = actor;
			OnPropertyChanged("NoticeText");
			OnPropertyChanged("HasNotice");
			OnPropertyChanged("NoticeIsWarning");
			OnPropertyChanged("NoticeIsError");
			OnPropertyChanged("NoticeIcon");
			OnPropertyChanged("HasConsoleNotice");
		}
	}

	private string ActorName(NoticeActor actor)
	{
		string actorName = actor switch
		{
			NoticeActor.App => Texts.ActorApp, 
			NoticeActor.Console => Texts.ActorConsole, 
			_ => Texts.ActorBoard, 
		};
		return actorName;
	}

	private void ClearNotice()
	{
		ShowNotice(string.Empty, NoticeKind.Info);
	}

	private void OnDisconnected(DisconnectReason reason)
	{
		if (_shuttingDown || (_connecting && reason == DisconnectReason.User) || _monitor.IsOpen)
		{
			return;
		}
		string connectedPortKey = _connectedPortKey;
		_connectedPortKey = null;
		_connectedPort = null;
		_otherBoardNoticeShown = false;
		IsConnected = false;
		if (reason == DisconnectReason.DeviceGone && connectedPortKey != null)
		{
			_vanishedPortKeys.Add(connectedPortKey);
		}
		RaiseBoardProperties();
		PortInfo previous = SelectedPort;
		ApplyPorts(SerialMonitor.GetPorts());
		if ((object)previous != null)
		{
			SelectedPort = Ports.FirstOrDefault((PortInfo p) => string.Equals(p.Name, previous.Name, StringComparison.OrdinalIgnoreCase)) ?? SelectedPort;
		}
		// A deliberate Disconnect suppresses that port, so nothing reconnects on its
		// own; name the other boards instead of leaving the window looking idle.
		List<string> otherBoards = (from p in Ports
			where p.IsEspFamily && (previous == null || !string.Equals(p.Name, previous.Name, StringComparison.OrdinalIgnoreCase))
			select p.Name).ToList();
		string notice = reason switch
		{
			DisconnectReason.DeviceGone => Texts.StatusCableLost, 
			DisconnectReason.LinkLost => Texts.StatusLinkLost, 
			DisconnectReason.User when otherBoards.Count != 0 => string.Format(Texts.StatusDisconnectedOther, string.Join(", ", otherBoards)), 
			_ => Texts.StatusDisconnected, 
		};
		ShowNotice(notice, (reason != DisconnectReason.User) ? NoticeKind.Warning : NoticeKind.Info);
	}

	private void ReconcileConnection(IReadOnlyList<PortInfo> available)
	{
		if (IsBusy)
		{
			return;
		}
		if (_monitor.IsOpen)
		{
			if (!IsConnected)
			{
				PortInfo matchingPort = available.FirstOrDefault((PortInfo p) => string.Equals(p.Name, _monitor.PortName, StringComparison.OrdinalIgnoreCase)) ?? (((object)_connectedPort != null) ? available.FirstOrDefault((PortInfo p) => PortKey(p) == PortKey(_connectedPort)) : null);
				_connectedPort = matchingPort ?? (string.IsNullOrEmpty(_monitor.PortName) ? null : new PortInfo(_monitor.PortName, null));
				_connectedPortKey = _connectedPort?.DevicePath ?? _connectedPort?.Name;
				IsConnected = true;
				if ((object)matchingPort != null && !object.Equals(_selectedPort, matchingPort))
				{
					_selectedPort = matchingPort;
					OnPropertyChanged("SelectedPort");
				}
				ShowNotice(Texts.StatusMonitoring, NoticeKind.Info);
			}
		}
		else if (IsConnected)
		{
			_connectedPortKey = null;
			_connectedPort = null;
			_otherBoardNoticeShown = false;
			IsConnected = false;
			RaiseBoardProperties();
			ShowNotice(Texts.StatusCableLost, NoticeKind.Warning);
		}
	}

	private void OnPropertyChanged([CallerMemberName] string? name = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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
