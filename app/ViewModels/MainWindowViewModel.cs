using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using XPost32Monitor.Services;

namespace XPost32Monitor.ViewModels;

/// <summary>
/// Connection state and the code list. Serial events arrive on a reader thread,
/// so every change is marshalled to the UI thread before touching the collections.
/// </summary>
public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    // A POST run is a few hundred codes; the cap only stops a forgotten session
    // from growing without bound.
    private const int MaxEntries = 5000;

    private readonly SerialMonitor _monitor = new();
    private string? _selectedPort;
    private string _status = "Elige un puerto y pulsa Conectar.";
    private string _firmware = "FW: -";
    private string _devicePins = "I2C: -";
    private bool _isConnected;
    private string _lastCpu = "-";
    private string _lastSp = "-";
    private string _lastSmc = "-";
    private string _lastOs = "-";
    private int _codeCount;

    public MainWindowViewModel()
    {
        _monitor.CodeReceived += entry => Dispatcher.UIThread.Post(() => AddEntry(entry));
        _monitor.LineReceived += line => Dispatcher.UIThread.Post(() => HandleLine(line));
        _monitor.StatusChanged += text => Dispatcher.UIThread.Post(() => Status = text);

        RefreshPorts();
    }

    public ObservableCollection<PostCodeEntry> Entries { get; } = new();

    public ObservableCollection<string> Ports { get; } = new();

    public string? SelectedPort
    {
        get => _selectedPort;
        set => SetField(ref _selectedPort, value);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string Firmware
    {
        get => _firmware;
        set => SetField(ref _firmware, value);
    }

    public string DevicePins
    {
        get => _devicePins;
        set => SetField(ref _devicePins, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetField(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectLabel));
            }
        }
    }

    public string ConnectLabel => IsConnected ? "Desconectar" : "Conectar";

    public string LastCpu
    {
        get => _lastCpu;
        private set => SetField(ref _lastCpu, value);
    }

    public string LastSp
    {
        get => _lastSp;
        private set => SetField(ref _lastSp, value);
    }

    public string LastSmc
    {
        get => _lastSmc;
        private set => SetField(ref _lastSmc, value);
    }

    public string LastOs
    {
        get => _lastOs;
        private set => SetField(ref _lastOs, value);
    }

    public int CodeCount
    {
        get => _codeCount;
        private set
        {
            if (SetField(ref _codeCount, value))
            {
                OnPropertyChanged(nameof(CodeCountText));
            }
        }
    }

    public string CodeCountText => $"{CodeCount} códigos";

    public void RefreshPorts()
    {
        var current = SelectedPort;
        var available = SerialMonitor.AvailablePorts();

        Ports.Clear();
        foreach (var port in available)
        {
            Ports.Add(port);
        }

        SelectedPort = current is not null && Ports.Contains(current)
            ? current
            : Ports.FirstOrDefault();

        if (Ports.Count == 0)
        {
            Status = "No hay puertos serie. Conecta la placa y pulsa ↻.";
        }
    }

    public async Task ToggleConnectionAsync()
    {
        if (IsConnected)
        {
            _monitor.Disconnect();
            IsConnected = false;
            Status = "Desconectado. La placa sigue en marcha (no se ha reiniciado).";
            return;
        }

        IsConnected = await _monitor.ConnectAsync(SelectedPort);
    }

    public void Clear()
    {
        Entries.Clear();
        CodeCount = 0;
        LastCpu = LastSp = LastSmc = LastOs = "-";
    }

    public string BuildPlainTextLog()
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine($"{Firmware}   {DevicePins}");
        foreach (var entry in Entries)
        {
            var delta = entry.DeltaMs is null ? string.Empty : $" (+{entry.DeltaMs:0.000} mS)";
            builder.AppendLine($"{entry.ReceivedAt:HH:mm:ss.fff}  {entry.FlavorName,-3} : {entry.CodeHex}{delta}");
        }

        return builder.ToString();
    }

    private void AddEntry(PostCodeEntry entry)
    {
        Entries.Add(entry);
        CodeCount++;

        switch (entry.FlavorName)
        {
            case "CPU":
                LastCpu = entry.CodeHex;
                break;
            case "SP":
                LastSp = entry.CodeHex;
                break;
            case "SMC":
                LastSmc = entry.CodeHex;
                break;
            case "OS":
                LastOs = entry.CodeHex;
                break;
        }

        if (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(0);
        }
    }

    private void HandleLine(string line)
    {
        if (PostCodeParser.TryParseVersion(line, out var version, out var date))
        {
            Firmware = $"FW: {version} ({date})";
        }
        else if (PostCodeParser.TryParsePins(line, out var sda, out var scl))
        {
            DevicePins = $"I2C: SDA={sda} SCL={scl}";
        }
    }

    public void Shutdown() => _monitor.Dispose();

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
