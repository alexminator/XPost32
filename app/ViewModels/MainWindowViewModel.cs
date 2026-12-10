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
using Avalonia.Styling;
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

	private readonly UpdateChecker _updates;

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

	// Session summary card. The clock runs only while a session is open; the counters
	// describe what this session received, so trimming the log at MaxEntries must not
	// touch them (only ClearLog, which starts a new reading, resets the code counters).
	private static readonly TimeSpan InactiveAfter = TimeSpan.FromSeconds(5);

	private const double RateWindowSeconds = 10;

	private readonly DispatcherTimer _sessionClock;

	private readonly List<DateTime> _recentCodeTimes = new();

	private DateTime? _sessionStartedAt;

	private DateTime? _sessionEndedAt;

	private DateTime? _lastCodeAt;

	private LogEntry? _lastCodeEntry;

	// Latest error per flavor: the console can be failing in two blocks at once, so the
	// summary shows every flavor that errored instead of only the last one.
	private readonly Dictionary<CodeFlavor, LogEntry> _lastErrors = new();

	private long _linesReceived;

	// Session total of codes. The log itself stops at MaxEntries, so its Count is a
	// window, not a tally: a reading that runs past 5000 codes used to freeze the
	// header at "5000 códigos" while the console kept sending.
	private long _codeCount;

	private int _errorCount;

	// Mirrors the variant actually applied, so the sun/moon glyph follows a config that
	// said "System" as well as the two explicit values.
	private bool _isDarkTheme;

	private bool _isDebugUnlocked;

	private bool _showTimestamps;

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
				if (value && (_sessionStartedAt is null || _sessionEndedAt is not null))
				{
					BeginSession();
				}
				else if (!value && _sessionStartedAt is not null && _sessionEndedAt is null)
				{
					EndSession();
				}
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

	public string CodeCountText => $"{_codeCount} {Texts.Codes}";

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

	// ---------------------------------------------------------------------------------
	// Session summary card. Everything here is derived from the session itself, so the
	// card cannot disagree with the log: the counters come from the same lines, and the
	// clock comes from the moment the port answered.
	// ---------------------------------------------------------------------------------

	private enum SessionPhase
	{
		Off,
		Waiting,
		Receiving,
		Inactive,
		Stopped
	}

	/// <summary>
	/// The four flavors in POST order. The icons are Material glyphs (chip, power, CPU,
	/// panel) already used elsewhere in the app, so no image assets are added.
	/// </summary>
	public ObservableCollection<FlavorSummaryRow> FlavorRows { get; } =
	[
		new(CodeFlavor.Smc, "M15 9H9v6h6V9zm-2 4h-2v-2h2v2zm8-2V9h-2V7c0-1.1-.9-2-2-2h-2V3h-2v2h-2V3H9v2H7c-1.1 0-2 .9-2 2v2H3v2h2v2H3v2h2v2c0 1.1.9 2 2 2h2v2h2v-2h2v2h2v-2h2c1.1 0 2-.9 2-2v-2h2v-2h-2v-2h2z"),
		new(CodeFlavor.Sp, "M13 3h-2v10h2V3zm4.83 2.17l-1.42 1.42A6.92 6.92 0 0 1 19 12c0 3.87-3.13 7-7 7s-7-3.13-7-7c0-2.21.98-4.17 2.58-5.42L6.17 5.17A8.93 8.93 0 0 0 3 12c0 4.97 4.03 9 9 9s9-4.03 9-9c0-2.54-1.06-4.83-2.17-6.83z"),
		new(CodeFlavor.Cpu, "M22 9V7h-2V5c0-1.1-.9-2-2-2H4c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2v-2h2v-2h-2v-2h2v-2h-2V9h2zm-4 10H4V5h14v14zM6 13h5v4H6zm6-6h4v3h-4zM6 7h5v5H6zm6 4h4v6h-4z"),
		new(CodeFlavor.Os, "M21 2H3c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h7v2H8v2h8v-2h-2v-2h7c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm0 14H3V4h18v12z"),
	];

	public bool HasSession => _sessionStartedAt is not null;

	public string SessionStateText => SessionPhaseNow switch
	{
		SessionPhase.Off => Texts.SessionStateOff,
		SessionPhase.Stopped => Texts.SessionStateStopped,
		SessionPhase.Receiving => Texts.SessionStateReceiving,
		SessionPhase.Inactive => Texts.SessionStateInactive,
		_ => Texts.SessionStateWaiting,
	};

	public bool SessionIsReceiving => SessionPhaseNow == SessionPhase.Receiving;

	public bool SessionIsInactive => SessionPhaseNow == SessionPhase.Inactive;

	public bool SessionIsStopped => SessionPhaseNow == SessionPhase.Stopped;

	public string SessionStartedText => _sessionStartedAt?.ToString("HH:mm:ss") ?? Texts.NoData;

	public string SessionElapsedText => _sessionStartedAt is null
		? Texts.NoData
		: FormatDuration((_sessionEndedAt ?? DateTime.Now) - _sessionStartedAt.Value);

	public bool HasLastCode => _lastCodeEntry is not null;

	public string LastCodeFlavorText => _lastCodeEntry?.FlavorText ?? string.Empty;

	public string LastCodeHexText => _lastCodeEntry?.CodeHexText ?? string.Empty;

	public string LastCodeNameText => _lastCodeEntry?.Decoded.Name ?? string.Empty;

	public bool LastCodeHasName => !string.IsNullOrEmpty(_lastCodeEntry?.Decoded.Name);

	public string LastCodeDescription => _lastCodeEntry?.Decoded.Description ?? string.Empty;

	public bool LastCodeHasDescription => !string.IsNullOrEmpty(_lastCodeEntry?.Decoded.Description);

	public string LastCodeAgeText => FormatAge(_lastCodeAt);

	/// <summary>One card per flavor that produced an error, in POST order.</summary>
	public ObservableCollection<SessionErrorRow> ErrorRows { get; } = [];

	public bool HasSessionError => ErrorRows.Count > 0;

	/// <summary>
	/// The last code section yields to the error cards when the last code is itself an
	/// error: both would show the same code and the same diagnosis.
	/// </summary>
	public bool ShowLastCode => HasLastCode && _lastCodeEntry?.Decoded.Severity != CodeSeverity.Error;

	public string ErrorCountText => _errorCount.ToString();

	public string LinesReceivedText => _linesReceived.ToString();

	public string DroppedCodesText => _monitor.QueueDropped.ToString();

	public bool HasDroppedCodes => _monitor.QueueDropped > 0;

	public string BootCountText => _monitor.BootId > 0 ? _monitor.BootId.ToString() : Texts.NoData;

	public string CodesPerSecondText
	{
		get
		{
			// Dividing by the window that actually elapsed keeps the first seconds honest:
			// one code at +1 s is 1.0/s, not 0.1/s. The timestamps are also filtered here
			// (not only on add), so a console that goes quiet makes the rate fall.
			DateTime now = DateTime.Now;
			double window = RateWindowSeconds;
			if (_sessionStartedAt is { } start)
			{
				window = Math.Max(1, Math.Min(RateWindowSeconds, ((_sessionEndedAt ?? now) - start).TotalSeconds));
			}
			int recent = _recentCodeTimes.Count(t => now - t <= TimeSpan.FromSeconds(RateWindowSeconds));
			return (recent / window).ToString("0.0");
		}
	}

	private SessionPhase SessionPhaseNow
	{
		get
		{
			if (_sessionStartedAt is null)
			{
				return SessionPhase.Off;
			}

			if (_sessionEndedAt is not null)
			{
				return SessionPhase.Stopped;
			}

			if (_lastCodeAt is null)
			{
				return SessionPhase.Waiting;
			}

			if (DateTime.Now - _lastCodeAt.Value < InactiveAfter)
			{
				return SessionPhase.Receiving;
			}

			// The firmware says whether the monitor is seeing bus traffic; it is the only
			// evidence that reaches us while the console is quiet, refreshed by each ping.
			return _monitor.PhaseDetail == "codes" ? SessionPhase.Receiving : SessionPhase.Inactive;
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

	private bool IsBusy => _connecting || _autoConnecting;

	public event PropertyChangedEventHandler? PropertyChanged;

	public MainWindowViewModel(ConfigurationService configuration, Texts texts)
	{
		_configuration = configuration;
		_metadata = new MetadataService(_configuration);
		_updates = new UpdateChecker(_configuration);
		_decoder = new CodeDecoder(_metadata);
		Texts = texts;
		_metadataLastUpdate = Texts.Never;
		_showTimestamps = _configuration.Config.ShowTimestamps;
		_isDarkTheme = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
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

		// Only the clocks and the "hace Ns" labels need a heartbeat; the counters are
		// updated by OnLine, so a quiet console costs one tick per second.
		_sessionClock = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(1L)
		};
		_sessionClock.Tick += (object? _, EventArgs _) =>
		{
			RefreshSessionClock();
		};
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
		// The app first: that notice is one sentence with a link, while the catalogue
		// one ends in a question about changing files. Asking that question before the
		// user knows whether the app itself is current reads backwards.
		await CheckAppUpdateAsync(owner);
		await RefreshCatalogueAsync(owner);
	}

	/// <summary>
	/// Announces a release newer than the version this copy opened with, with a button to
	/// the release page. Nothing is downloaded or replaced from here.
	/// </summary>
	private async Task CheckAppUpdateAsync(Window owner)
	{
		if (!_configuration.Config.CheckForAppUpdates)
		{
			return;
		}

		AvailableRelease? update = await _updates.GetAppUpdateAsync(AppVersion);
		if (update is not null)
		{
			await MessageDialog.ShowLinkAsync(owner, Texts.Warning, $"{Texts.NewAppRelease}\n\n{Texts.InstalledVersion}: v{AppVersion}\n{Texts.LatestVersion}: v{update.Version}", Texts.Ok, Texts.OpenRelease, update.Url);
		}
	}

	/// <summary>
	/// Checks the catalogue and, only when <paramref name="owner"/> is given, asks before
	/// downloading it. Nothing is replaced without a confirmation: the app and the firmware
	/// already work that way, and the catalogue no longer behaves like a silent exception.
	/// <paramref name="force"/> is for the settings button, which must work even when the
	/// automatic check is switched off.
	/// </summary>
	public async Task<CatalogueUpdateResult> RefreshCatalogueAsync(Window? owner, bool force = false)
	{
		bool hadLocal = _metadata.TryLoadLocal();
		if (!force && !_configuration.Config.CheckForCodeUpdates)
		{
			await LoadCatalogueAsync(hadLocal, owner);
			return new CatalogueUpdateResult(CatalogueUpdateStatus.Skipped, _metadata.LastUpdate);
		}

		bool available = await _metadata.CheckForUpdatesAsync();
		if (_metadata.LastCheckFailed)
		{
			// Still load whatever is on disk: an offline start has to decode with the copy
			// it already has.
			await LoadCatalogueAsync(hadLocal, owner);
			return new CatalogueUpdateResult(CatalogueUpdateStatus.Offline, _metadata.LastUpdate);
		}

		if (!available)
		{
			await LoadCatalogueAsync(hadLocal, owner);
			return new CatalogueUpdateResult(CatalogueUpdateStatus.UpToDate, _metadata.LastUpdate);
		}

		if (owner is not null &&
			!await MessageDialog.AskAsync(owner, Texts.NewMetadataTitle, Texts.NewMetadataText, Texts.Yes, Texts.Cancel))
		{
			await LoadCatalogueAsync(hadLocal, owner);
			return new CatalogueUpdateResult(CatalogueUpdateStatus.Cancelled, _metadata.LastUpdate);
		}

		try
		{
			await _metadata.UpdateAsync(force: true);
		}
		catch (Exception ex)
		{
			if (owner is not null)
			{
				await MessageDialog.ShowAsync(owner, Texts.Error, Texts.MetadataUpdateFailed + "\n" + ex.Message, Texts.Ok);
			}
			else
			{
				ShowNotice(Texts.MetadataUpdateFailed + ": " + ex.Message, NoticeKind.Warning, NoticeActor.App);
			}

			await LoadCatalogueAsync(hadLocal, owner);
			return new CatalogueUpdateResult(CatalogueUpdateStatus.Failed, _metadata.LastUpdate, ex.Message);
		}

		await LoadCatalogueAsync(hadLocal, owner);

		// The settings dialog prints this under its button, but at start-up nobody is
		// looking at that dialog: the header is where the app says what it just did.
		ShowNotice(Texts.MetadataUpdated, NoticeKind.Info, NoticeActor.App);
		return new CatalogueUpdateResult(CatalogueUpdateStatus.Updated, _metadata.LastUpdate);
	}

	/// <summary>Loads the CSVs on disk and keeps the footer date current.</summary>
	private async Task LoadCatalogueAsync(bool hadLocal, Window? owner)
	{
		try
		{
			await _metadata.LoadDefinitionsAsync();
			_metadata.TryLoadLocal();
		}
		catch (Exception ex)
		{
			string reason = hadLocal ? Texts.MetadataLoadFailed : Texts.LocalMetadataMissing;
			if (owner is not null)
			{
				await MessageDialog.ShowAsync(owner, Texts.Warning, reason + "\n" + ex.Message, Texts.Ok);
			}
			else
			{
				ShowNotice(reason, NoticeKind.Warning, NoticeActor.App);
			}
		}

		RefreshMetadataTimestamp();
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

	/// <summary>
	/// Announces firmware newer than the one on the board. It runs when the board
	/// connects, because until then its version is the one thing the app cannot know.
	/// </summary>
	private async Task CheckFirmwareUpdateAsync()
	{
		if (_configuration.Config.CheckForFwUpdates && !string.IsNullOrWhiteSpace(_monitor.FirmwareVersion))
		{
			AvailableRelease? update = await _updates.GetFirmwareUpdateAsync(_monitor.FirmwareVersion);
			if (update is not null && _owner is { } owner)
			{
				await MessageDialog.ShowLinkAsync(owner, Texts.Warning, $"{Texts.NewFirmwareRelease}\n\n{Texts.InstalledVersion}: {_monitor.FirmwareVersion}\n{Texts.LatestVersion}: v{update.Version}", Texts.Ok, Texts.OpenRelease, update.Url);
			}
		}
	}

	public void ClearLog()
	{
		Entries.Clear();
		RawLines.Clear();
		SelectedLogEntry = null;
		ResetSessionCounters();
		_lastCodeAt = null;
		RaiseSessionProperties();
	}

	public void ApplySettings()
	{
		ShowTimestamps = _configuration.Config.ShowTimestamps;
	}

	// Header toggles. Both persist immediately: they are not part of the settings dialog,
	// so there is no Save button behind them.
	public LanguageOption CurrentLanguage =>
		Texts.Languages.FirstOrDefault(l => l.Code == _configuration.Config.Language)
		?? Texts.Languages[0];

	public bool IsSpanishLanguage => CurrentLanguage.Code == "es-ES";

	public bool IsEnglishLanguage => CurrentLanguage.Code == "en-US";

	public bool IsPortugueseLanguage => CurrentLanguage.Code == "pt-BR";

	public string LanguageButtonTip => $"{Texts.Language}: {CurrentLanguage.Name}";

	public bool IsDarkTheme => _isDarkTheme;

	public bool IsLightTheme => !_isDarkTheme;

	public string ThemeButtonTip => _isDarkTheme
		? $"{Texts.Theme}: {Texts.ThemeDark}"
		: $"{Texts.Theme}: {Texts.ThemeLight}";

	/// <summary>
	/// Persists the header toggles. A failed write used to throw out of the click handler,
	/// and an unhandled exception there closes the app; the user needs to see it instead.
	/// </summary>
	private bool TrySaveConfiguration()
	{
		try
		{
			_configuration.Save();
			return true;
		}
		catch (Exception ex)
		{
			ShowNotice($"{Texts.SaveSettingsFailed}: {ex.Message}", NoticeKind.Error, NoticeActor.App);
			return false;
		}
	}

	/// <summary>Saves a language picked in the header; false when it is already active.</summary>
	public bool SetLanguage(string code)
	{
		if (code == _configuration.Config.Language)
		{
			return false;
		}

		if (!Texts.Languages.Any(l => l.Code == code))
		{
			return false;
		}

		string previous = _configuration.Config.Language;
		_configuration.Config.Language = code;
		bool saved = TrySaveConfiguration();
		if (!saved)
		{
			// Nothing was persisted, so the next start would come back in the old
			// language: reverting now keeps the header and the restart prompt honest.
			_configuration.Config.Language = previous;
		}

		OnPropertyChanged(nameof(CurrentLanguage));
		OnPropertyChanged(nameof(IsSpanishLanguage));
		OnPropertyChanged(nameof(IsEnglishLanguage));
		OnPropertyChanged(nameof(IsPortugueseLanguage));
		OnPropertyChanged(nameof(LanguageButtonTip));
		return saved;
	}

	public void ToggleTheme()
	{
		_isDarkTheme = !_isDarkTheme;
		_configuration.Config.Theme = _isDarkTheme ? "Dark" : "Light";
		// Applied even when the write fails: the user asked to see this theme now, and
		// the notice says it will not survive a restart.
		TrySaveConfiguration();
		App.ApplyTheme(_configuration.Config.Theme);
		OnPropertyChanged(nameof(IsDarkTheme));
		OnPropertyChanged(nameof(IsLightTheme));
		OnPropertyChanged(nameof(ThemeButtonTip));
	}

	/// <summary>
	/// Re-reads the variant actually in effect. The value is cached while the view model is
	/// built, before the window exists, and "System" is resolved by the OS: on a light
	/// desktop the app therefore opened with the dark wordmark (whose "POST" barely reads)
	/// and the wrong toggle tip until the first click.
	/// </summary>
	public void SyncThemeFromApplication()
	{
		if (SetField(ref _isDarkTheme,
				Application.Current?.ActualThemeVariant != ThemeVariant.Light,
				nameof(IsDarkTheme)))
		{
			OnPropertyChanged(nameof(IsLightTheme));
			OnPropertyChanged(nameof(ThemeButtonTip));
		}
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
			((StyledElement)debugDialog).DataContext = new DebugDialogViewModel(Texts, AppendDebugCode, _decoder, ConsoleModels);
			DebugDialog debugDialog2 = debugDialog;
			((Window)debugDialog2).ShowDialog(_owner);
		}
	}

	public void Shutdown()
	{
		if (_shuttingDown)
		{
			return;
		}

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
		builder.AppendLine($"=== {Texts.Metadata} ===");
		builder.AppendLine($"{Texts.ExportConsoleType}: {SelectedConsoleModel.DisplayName}");
		builder.AppendLine($"{Texts.Firmware}: {_lastConnectedFirmware}");
		builder.AppendLine($"{Texts.Metadata}: {MetadataLastUpdate}");
		builder.AppendLine($"{Texts.AppVersion}: {AppVersion}");
		builder.AppendLine();

		// The summary travels with the log: a shared file has to explain the session
		// without the reader having watched the window.
		builder.AppendLine($"=== {Texts.SummaryTitle} ===");
		builder.AppendLine($"{Texts.SessionState}: {SessionStateText}");
		builder.AppendLine($"{Texts.SessionStarted}: {SessionStartedText}");
		builder.AppendLine($"{Texts.SessionElapsed}: {SessionElapsedText}");
		builder.AppendLine($"{Texts.SummaryLines}: {LinesReceivedText}");
		builder.AppendLine($"{Texts.SummaryRate}: {CodesPerSecondText}");
		builder.AppendLine($"{Texts.SummaryDropped}: {DroppedCodesText}");
		builder.AppendLine($"{Texts.SummaryErrors}: {ErrorCountText}");
		foreach (FlavorSummaryRow row in FlavorRows)
		{
			builder.AppendLine($"  {row.Label}: {row.Count}" + (row.HasErrors ? $" ({row.Errors} {Texts.SummaryErrors.ToLowerInvariant()})" : string.Empty));
		}
		if (HasSessionError)
		{
			foreach (SessionErrorRow row in ErrorRows)
			{
				builder.AppendLine($"  {row.FlavorText} {row.CodeHexText} [{row.NameText}] {row.AgeText}");
				if (row.HasDescription)
				{
					builder.AppendLine($"  - {row.Description}");
				}
			}
		}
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
		while (RawLines.Count > MaxRawLines)
		{
			RawLines.RemoveAt(0);
		}

		// '@' is the machine channel (hello, pong, queue...): it is not console output,
		// so it must not inflate the "lines received" figure of the summary card.
		if (!line.StartsWith('@'))
		{
			_linesReceived++;
		}

		DecodedCode decodedCode = _decoder.Decode(line, SelectedConsoleModel.Type);
		if (decodedCode == null)
		{
			RaiseSessionProperties();
			return;
		}

		AddDecodedEntry(decodedCode);
	}

	/// <summary>Debug tool: a fake row enters the log like a real one.</summary>
	public void AppendDebugCode(string rawLine, DecodedCode decoded)
	{
		RawLines.Add(rawLine);
		while (RawLines.Count > MaxRawLines)
		{
			RawLines.RemoveAt(0);
		}

		// Deliberately not counted as a received line: that figure describes the
		// serial link, and these rows never crossed it.
		AddDecodedEntry(decoded);
	}

	/// <summary>
	/// Adds one decoded code to the log and to the session counters. Everything that
	/// shows a code goes through here - the serial reader and the debug filler - so the
	/// summary, the flavour bars and the 5000-row cap cannot disagree with the log.
	/// </summary>
	private void AddDecodedEntry(DecodedCode decodedCode)
	{
		LogEntry entry = new LogEntry
		{
			Decoded = decodedCode
		};
		Entries.Add(entry);
		while (Entries.Count > MaxEntries)
		{
			Entries.RemoveAt(0);
		}

		_codeCount++;
		OnPropertyChanged(nameof(CodeCountText));

		bool isError = decodedCode.Severity == CodeSeverity.Error;
		DateTime now = entry.Timestamp;
		_lastCodeEntry = entry;
		_lastCodeAt = now;
		_recentCodeTimes.Add(now);
		_recentCodeTimes.RemoveAll(t => now - t > TimeSpan.FromSeconds(RateWindowSeconds));

		FlavorRows.FirstOrDefault(r => r.Flavor == decodedCode.Flavor)?.Add(isError);
		UpdateFlavorBars();

		if (isError)
		{
			// One entry per flavor: a later code, or a failure in another block, must not
			// hide the error this flavor reported.
			_errorCount++;
			_lastErrors[decodedCode.Flavor] = entry;
			RefreshErrorRows();
		}

		RaiseSessionProperties();
	}

	private void BeginSession()
	{
		_sessionStartedAt = DateTime.Now;
		_sessionEndedAt = null;
		ResetSessionCounters();
		_lastCodeAt = null;
		_sessionClock.Start();
		RefreshSessionClock();
	}

	private void EndSession()
	{
		_sessionEndedAt = DateTime.Now;
		_sessionClock.Stop();
		// The clock stops here, but the final duration and state still have to be painted
		// once: no further tick will come to do it.
		RefreshSessionClock();
	}

	/// <summary>
	/// Zeroes the code-side counters. The connection figures (lines, dropped, boots) and
	/// the clock are not code data, so they survive a Clear log.
	/// </summary>
	private void ResetSessionCounters()
	{
		foreach (FlavorSummaryRow row in FlavorRows)
		{
			row.Reset();
		}

		_recentCodeTimes.Clear();
		_lastCodeEntry = null;
		_lastErrors.Clear();
		ErrorRows.Clear();
		_errorCount = 0;
		_codeCount = 0;
		OnPropertyChanged(nameof(CodeCountText));
	}

	private void UpdateFlavorBars()
	{
		int total = FlavorRows.Sum(r => r.Count);
		if (total == 0)
		{
			return;
		}

		foreach (FlavorSummaryRow row in FlavorRows)
		{
			row.SetShare((double)row.Count / total);
		}
	}

	/// <summary>Recomputes every time-derived string of the card; runs once per second.</summary>
	private void RefreshSessionClock()
	{
		RaiseSessionProperties();
	}

	private void RaiseSessionProperties()
	{
		OnPropertyChanged(nameof(HasSession));
		OnPropertyChanged(nameof(SessionStateText));
		OnPropertyChanged(nameof(SessionIsReceiving));
		OnPropertyChanged(nameof(SessionIsInactive));
		OnPropertyChanged(nameof(SessionIsStopped));
		OnPropertyChanged(nameof(SessionStartedText));
		OnPropertyChanged(nameof(SessionElapsedText));
		OnPropertyChanged(nameof(HasLastCode));
		OnPropertyChanged(nameof(LastCodeFlavorText));
		OnPropertyChanged(nameof(LastCodeHexText));
		OnPropertyChanged(nameof(LastCodeNameText));
		OnPropertyChanged(nameof(LastCodeHasName));
		OnPropertyChanged(nameof(LastCodeDescription));
		OnPropertyChanged(nameof(LastCodeHasDescription));
		OnPropertyChanged(nameof(LastCodeAgeText));
		OnPropertyChanged(nameof(ShowLastCode));
		OnPropertyChanged(nameof(HasSessionError));
		RefreshErrorAges();
		OnPropertyChanged(nameof(ErrorCountText));
		OnPropertyChanged(nameof(LinesReceivedText));
		OnPropertyChanged(nameof(CodesPerSecondText));
		OnPropertyChanged(nameof(DroppedCodesText));
		OnPropertyChanged(nameof(HasDroppedCodes));
		OnPropertyChanged(nameof(BootCountText));
	}

	private string FormatAge(DateTime? at)
	{
		if (at is null)
		{
			return string.Empty;
		}

		int seconds = (int)(DateTime.Now - at.Value).TotalSeconds;
		return seconds < 1 ? Texts.SummaryNow : string.Format(Texts.SummaryAgo, seconds);
	}

	private static string FormatDuration(TimeSpan span)
	{
		if (span.TotalHours >= 1)
		{
			return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
		}

		return $"{span.Minutes:00}:{span.Seconds:00}";
	}

	/// <summary>
	/// Rebuilds the summary's error cards from the per-flavor latest errors, in POST order.
	/// At most four rows, so rebuilding on each error is cheaper than diffing them.
	/// </summary>
	private void RefreshErrorRows()
	{
		ErrorRows.Clear();
		foreach (FlavorSummaryRow flavor in FlavorRows)
		{
			if (_lastErrors.TryGetValue(flavor.Flavor, out LogEntry? entry))
			{
				ErrorRows.Add(new SessionErrorRow(entry));
			}
		}

		RefreshErrorAges();
	}

	private void RefreshErrorAges()
	{
		foreach (SessionErrorRow row in ErrorRows)
		{
			row.SetAge(FormatAge(row.Entry.Timestamp));
		}
	}

	/// <summary>Jumps from one of the summary's error cards to its row in the log.</summary>
	public void SelectError(SessionErrorRow row)
	{
		SelectedLogEntry = row.Entry;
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
		// The phase and the dropped counter arrive with the heartbeat, so the card's
		// "sin actividad" state follows the firmware instead of only the code timestamps.
		RaiseSessionProperties();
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
