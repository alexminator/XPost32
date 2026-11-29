using System.IO.Ports;
using System.Text;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>
/// Owns the serial port and speaks the firmware's line protocol.
///
/// The port is opened with DTR and RTS **deasserted**. .NET asserts both by default, and
/// on ESP32 boards those lines drive EN/IO0, so the default makes the board reboot on
/// every connect. That reboot is exactly what made the original monitor app fail: it
/// connected, the board restarted, the app read the ROM boot log and gave up.
///
/// The REPL prompt (">> ") carries no newline, so the handshake can only be detected on
/// the raw byte stream, never with ReadLine().
/// </summary>
public sealed class SerialMonitor : IDisposable
{
    public const int BaudRate = 115200;

    /// <summary>The original app rejected anything older; the protocol has not changed since.</summary>
    public const string MinimumFirmwareVersion = "v0.4.0";

    private const int ReadTimeoutMs = 50;
    private const int PromptTimeoutMs = 2500;
    private const int PromptAttempts = 4;
    private const int HandshakeTimeoutMs = 2500;
    private const int MaxPendingChars = 4096;

    private readonly object _sync = new();
    private readonly StringBuilder _pending = new();
    private SerialPort? _port;
    private Thread? _reader;
    private volatile bool _running;
    private volatile bool _promptArrived;
    private TaskCompletionSource<bool>? _versionTcs;
    private TaskCompletionSource<bool>? _configTcs;
    private bool _configMirrorSeen;
    private bool _configPortraitSeen;
    private bool _configTimestampsSeen;

    /// <summary>Every complete line the firmware printed, ANSI already stripped.</summary>
    public event Action<string>? LineReceived;

    /// <summary>Progress and error messages for the UI (not device output).</summary>
    public event Action<string>? StatusChanged;

    /// <summary>The port was closed, either by the user or by a read failure.</summary>
    public event Action? Disconnected;

    public event Action? DeviceStateChanged;

    public event Action? DeviceConfigChanged;

    public string FirmwareVersion { get; private set; } = string.Empty;

    public string BuildDate { get; private set; } = string.Empty;

    public bool MirrorDisplay { get; private set; }

    public bool PortraitMode { get; private set; }

    public bool PrintTimestamps { get; private set; }

    public bool PrintColors { get; private set; }

    public bool IsOpen => _port?.IsOpen == true;

    public static IReadOnlyList<PortInfo> GetPorts() => PortEnumerator.GetPorts();

    /// <summary>
    /// Opens the port, interrupts whatever the firmware is doing (boot screens included),
    /// waits for the REPL and leaves the board in POST monitoring.
    /// </summary>
    public async Task<bool> ConnectAsync(string? portName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            StatusChanged?.Invoke(string.Empty);
            return false;
        }

        Disconnect();

        var port = new SerialPort(portName, BaudRate, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = ReadTimeoutMs,
            WriteTimeout = 1000,
            NewLine = "\n",
            Encoding = Encoding.UTF8,
            Handshake = Handshake.None,
            // See the class comment: asserting these resets the board.
            DtrEnable = false,
            RtsEnable = false,
        };

        try
        {
            port.Open();
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"{portName}: {ex.Message}");
            port.Dispose();
            return false;
        }

        ResetDeviceState();

        lock (_sync)
        {
            _port = port;
            _pending.Clear();
        }

        _running = true;
        _reader = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "post-serial-reader",
        };
        _reader.Start();

        if (!await WaitForPromptAsync(cancellationToken))
        {
            StatusChanged?.Invoke("nosignal");
            Disconnect();
            return false;
        }

        // version -> firmware/build date, exactly like the original handshake.
        _versionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        WriteLine("version");

        var gotVersion = await WaitAsync(_versionTcs.Task, HandshakeTimeoutMs, cancellationToken);
        if (!gotVersion)
        {
            StatusChanged?.Invoke("nosignal");
            Disconnect();
            return false;
        }

        if (new SemanticVersion(FirmwareVersion) < new SemanticVersion(MinimumFirmwareVersion))
        {
            Disconnect();
            StatusChanged?.Invoke("oldfirmware");
            return false;
        }

        _configTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        WriteLine("config");

        var gotConfig = await WaitAsync(_configTcs.Task, HandshakeTimeoutMs, cancellationToken);
        if (!gotConfig)
        {
            Disconnect();
            StatusChanged?.Invoke("noconfig");
            return false;
        }

        // Do NOT send "colors": in the firmware that command toggles the setting, so the
        // original app (which sent it whenever colours were already ON) silently turned
        // them off. ANSI is stripped when parsing, so colours can stay as the user set them.
        WriteLine("post");
        StatusChanged?.Invoke("monitoring");
        return true;
    }

    public void Disconnect()
    {
        _running = false;

        SerialPort? port;
        lock (_sync)
        {
            port = _port;
            _port = null;
            _pending.Clear();
        }

        if (port is not null)
        {
            try
            {
                port.Close();
            }
            catch (Exception)
            {
                // The device may already be gone; nothing useful to do.
            }

            port.Dispose();
        }

        _reader?.Join(500);
        _reader = null;

        ResetDeviceState();
        Disconnected?.Invoke();
    }

    private void ResetDeviceState()
    {
        _promptArrived = false;
        _versionTcs = null;
        _configTcs = null;
        _configMirrorSeen = _configPortraitSeen = _configTimestampsSeen = false;
        MirrorDisplay = PortraitMode = PrintTimestamps = PrintColors = false;
    }

    private static async Task<bool> WaitAsync(
        Task task,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var completed = await Task.WhenAny(task, Task.Delay(timeoutMs, cancellationToken));
        return completed == task && task.IsCompletedSuccessfully;
    }

    private async Task<bool> WaitForPromptAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= PromptAttempts; attempt++)
        {
            _promptArrived = false;
            Write("\u0003"); // CTRL+C: leaves the monitor / pre-empts the boot screens

            var deadline = DateTime.UtcNow.AddMilliseconds(PromptTimeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (_promptArrived)
                {
                    return true;
                }

                await Task.Delay(10, cancellationToken);
            }
        }

        return false;
    }

    private void Write(string text)
    {
        SerialPort? port;
        lock (_sync)
        {
            port = _port;
        }

        if (port is null)
        {
            return;
        }

        try
        {
            port.Write(text);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"write: {ex.Message}");
        }
    }

    private void WriteLine(string command) => Write(command + "\r\n");

    private void ReadLoop()
    {
        var buffer = new char[256];

        while (_running)
        {
            SerialPort? port;
            lock (_sync)
            {
                port = _port;
            }

            if (port is null || !port.IsOpen)
            {
                break;
            }

            int read;
            try
            {
                read = port.Read(buffer, 0, buffer.Length);
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (Exception)
            {
                break;
            }

            if (read <= 0)
            {
                continue;
            }

            HandleChunk(new string(buffer, 0, read));
        }

        if (_running && IsOpen)
        {
            // Read failed under us (cable pulled, board reset): let the UI know once.
            _running = false;
            Disconnected?.Invoke();
        }
    }

    private void HandleChunk(string chunk)
    {
        var lines = new List<string>();

        lock (_sync)
        {
            _pending.Append(chunk);

            while (true)
            {
                var text = _pending.ToString();
                var newline = text.IndexOf('\n');
                if (newline < 0)
                {
                    break;
                }

                lines.Add(text[..newline].TrimEnd('\r'));
                _pending.Remove(0, newline + 1);
            }

            // The prompt is printed without a newline; consume it so the pending buffer
            // does not grow while the board idles.
            var rest = _pending.ToString();
            if (rest.EndsWith(">> ", StringComparison.Ordinal))
            {
                _promptArrived = true;
                _pending.Clear();
            }
            else if (_pending.Length > MaxPendingChars)
            {
                _pending.Remove(0, _pending.Length - 64);
            }
        }

        foreach (var rawLine in lines)
        {
            var line = PostCodeParser.StripAnsi(rawLine);
            HandleLine(line);

            if (line.Length > 0)
            {
                LineReceived?.Invoke(line);
            }
        }
    }

    private void HandleLine(string line)
    {
        if (PostCodeParser.TryParseVersion(line, out var version, out var date))
        {
            FirmwareVersion = version;
            BuildDate = date;
            DeviceStateChanged?.Invoke();
            _versionTcs?.TrySetResult(true);
            return;
        }

        // The config listing arrives as four lines; the last one is "Print colors".
        if (PostCodeParser.TryParseOnOff(line, "Display mirrored") is bool mirror)
        {
            MirrorDisplay = mirror;
            _configMirrorSeen = true;
        }
        else if (PostCodeParser.TryParseOnOff(line, "Disp rotation portrait") is bool portrait)
        {
            PortraitMode = portrait;
            _configPortraitSeen = true;
        }
        else if (PostCodeParser.TryParseOnOff(line, "Print timestamps") is bool timestamps)
        {
            PrintTimestamps = timestamps;
            _configTimestampsSeen = true;
        }
        else if (PostCodeParser.TryParseOnOff(line, "Print colors") is bool colors)
        {
            PrintColors = colors;

            // Completing on the last key of the listing avoids a fixed sleep guessing when
            // the reply ended.
            if (_configMirrorSeen && _configPortraitSeen && _configTimestampsSeen)
            {
                DeviceConfigChanged?.Invoke();
                _configTcs?.TrySetResult(true);
            }
        }
    }

    public void Dispose() => Disconnect();
}
