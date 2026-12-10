using System.IO.Ports;
using System.Text;
using XPost32Monitor.Models;

namespace XPost32Monitor.Services;

/// <summary>Why a serial session ended.</summary>
public enum DisconnectReason
{
    /// <summary>The user pressed Disconnect (or the handshake gave up).</summary>
    User,

    /// <summary>The board stopped answering the heartbeat while the port stayed open.</summary>
    LinkLost,

    /// <summary>The COM port disappeared: cable pulled, board lost power, driver removed it.</summary>
    DeviceGone,
}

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

    // Windows takes a moment to release a COM just closed by the previous attempt,
    // and a C3 that just rebooted re-enumerates: a fast Connect press otherwise fails
    // with "access denied" and reads as the app being stuck.
    private const int PortReleaseRetryMs = 120;

    // Protocol v2: 'hello' returns identity plus config in one block, so a new
    // firmware needs two round trips (hello, post) instead of three. A legacy
    // board answers "Unknown command" immediately, so the shorter timeout costs
    // nothing on the fallback path.
    private const int HelloTimeoutMs = 800;

    // A silent board is the normal case in POST monitoring, so liveness cannot be
    // inferred from traffic: the app asks. Three unanswered pings (~9 s) mean the
    // session is gone (unplugged, crashed or reset by the host).
    private const int HeartbeatIntervalMs = 3000;
    private const int MaxMissedPongs = 3;
    private const int ByeFlushMs = 120;

    private readonly object _sync = new();
    private readonly StringBuilder _pending = new();
    private SerialPort? _port;
    private Thread? _reader;

    // One handshake owns the port at a time. Every ConnectAsync bumps this and keeps
    // its value; an attempt that no longer matches is stale - the retry that replaced
    // it owns the COM - so it must not close, write or report on the newer session.
    private long _attempt;
    private string _portName = string.Empty;
    private volatile bool _running;
    private volatile bool _promptArrived;
    private TaskCompletionSource<bool>? _versionTcs;
    private TaskCompletionSource<bool>? _configTcs;
    private bool _configMirrorSeen;
    private bool _configTimestampsSeen;
    private TaskCompletionSource<bool>? _helloTcs;
    private Timer? _heartbeat;
    private int _missedPongs;

    // One session, one report: the reader, the heartbeat and the UI watch the same
    // port, so whichever notices a dead link first is the one that tells the window.
    private int _sessionActive;
    private int _closeSignalled;

    /// <summary>Every complete line the firmware printed, ANSI already stripped.</summary>
    public event Action<string>? LineReceived;

    /// <summary>Progress and error messages for the UI (not device output).</summary>
    public event Action<string>? StatusChanged;

    /// <summary>
    /// The port was closed. The reason lets the window tell a deliberate Disconnect
    /// from a cable pulled out mid-session, which used to look identical.
    /// </summary>
    public event Action<DisconnectReason>? Disconnected;

    public event Action? DeviceStateChanged;

    public event Action? DeviceConfigChanged;

    public string FirmwareVersion { get; private set; } = string.Empty;

    public string BuildDate { get; private set; } = string.Empty;

    public bool MirrorDisplay { get; private set; }

    public bool PortraitMode { get; private set; }

    public bool PrintTimestamps { get; private set; }

    public bool PrintColors { get; private set; }

    /// <summary>2 once the firmware answered 'hello'; 0 while unknown or legacy.</summary>
    public int ProtoVersion { get; private set; }

    /// <summary>"ESP32-C3 r0.4 1core", straight from '@chip'.</summary>
    public string ChipName { get; private set; } = string.Empty;

    public string MacAddress { get; private set; } = string.Empty;

    /// <summary>Why the board last started: poweron, usb (DTR reset), panic, ...</summary>
    public string ResetReason { get; private set; } = string.Empty;

    /// <summary>Panel and NACK count as reported by '@display'.</summary>
    public string DisplayInfo { get; private set; } = string.Empty;

    /// <summary>
    /// What the firmware is doing right now: boot, repl, monitor or command. Sent in
    /// the 'hello' block and with every '@pong', so it follows the board's state
    /// without the app polling a separate command.
    /// </summary>
    public string Phase { get; private set; } = string.Empty;

    /// <summary>
    /// Sub-state inside the phase: guide, anim, idle, wait, codes, prompt, work.
    /// Only v2 firmware that knows '@state &lt;phase&gt; &lt;detail&gt;' sends it; the
    /// property stays empty on older builds and the app falls back to the phase.
    /// </summary>
    public string PhaseDetail { get; private set; } = string.Empty;

    /// <summary>Milliseconds since the board booted, refreshed by each heartbeat.</summary>
    public uint UptimeMs { get; private set; }

    /// <summary>
    /// Codes the firmware had to drop because its receive queue was full, from
    /// '@queue dropped=N' and then from every '@pong'. The firmware never discards
    /// silently, so this is the one number that tells whether the session lost
    /// anything - and since a heartbeat carries it, a burst that overflows the
    /// queue mid-session shows up without reconnecting.
    /// </summary>
    public uint QueueDropped { get; private set; }

    /// <summary>Increments on every board boot; lets the app spot a restart.</summary>
    public uint BootId { get; private set; }

    public bool IsOpen => _port?.IsOpen == true;

    /// <summary>The COM the open session is using, empty when there is none.</summary>
    public string PortName => _portName;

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

        // A retry can start while the previous handshake is still unwinding; bumping
        // the attempt here is what tells the older one it has been replaced.
        var attempt = Interlocked.Increment(ref _attempt);

        Close(DisconnectReason.User);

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
            OpenPort(port);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"{portName}: {ex.Message}");
            port.Dispose();
            return false;
        }

        if (!Owns(attempt))
        {
            // The retry opened the COM first; this port belongs to nobody.
            port.Dispose();
            return false;
        }

        ResetDeviceState();
        _portName = portName;
        Interlocked.Exchange(ref _closeSignalled, 0);
        Interlocked.Exchange(ref _sessionActive, 1);

        lock (_sync)
        {
            _port = port;
            _pending.Clear();
        }

        _running = true;
        var reader = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "post-serial-reader",
        };
        _reader = reader;
        reader.Start(port);

        if (!await WaitForPromptAsync(cancellationToken) || !Owns(attempt))
        {
            // Disconnect first: its notice is posted before this one, so the reason
            // for the failure has to be the message that survives.
            return Fail(attempt, "nosignal");
        }

        // Protocol v2 first: '@fw/@chip/@mac/@boot/@rst/@cfg' arrive in one block
        // closed by '@end'. A legacy board falls through to the original sequence.
        var helloTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _helloTcs = helloTcs;
        WriteLine("hello");

        var helloAnswered = await WaitAsync(helloTcs.Task, HelloTimeoutMs, cancellationToken)
                            && helloTcs.Task.Result;

        if (!Owns(attempt))
        {
            return false;
        }

        if (helloAnswered && ProtoVersion >= 2)
        {
            if (new SemanticVersion(FirmwareVersion) < new SemanticVersion(MinimumFirmwareVersion))
            {
                return Fail(attempt, "oldfirmware");
            }
        }
        else
        {
            // Legacy firmware: the exact sequence the original app uses.
            ProtoVersion = 0;
            _versionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            WriteLine("version");

            var gotVersion = await WaitAsync(_versionTcs.Task, HandshakeTimeoutMs, cancellationToken);
            if (!Owns(attempt))
            {
                return false;
            }

            if (!gotVersion)
            {
                return Fail(attempt, "nosignal");
            }

            if (new SemanticVersion(FirmwareVersion) < new SemanticVersion(MinimumFirmwareVersion))
            {
                return Fail(attempt, "oldfirmware");
            }

            _configTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            WriteLine("config");

            var gotConfig = await WaitAsync(_configTcs.Task, HandshakeTimeoutMs, cancellationToken);
            if (!Owns(attempt))
            {
                return false;
            }

            if (!gotConfig)
            {
                return Fail(attempt, "noconfig");
            }
        }

        // Do NOT send "colors": in the firmware that command toggles the setting, so the
        // original app (which sent it whenever colours were already ON) silently turned
        // them off. ANSI is stripped when parsing, so colours can stay as the user set them.
        WriteLine("post");
        StatusChanged?.Invoke("monitoring");
        StartHeartbeat();
        return true;
    }

    private static void OpenPort(SerialPort port)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                port.Open();
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is UnauthorizedAccessException or IOException)
            {
                Thread.Sleep(PortReleaseRetryMs);
            }
        }
    }

    /// <summary>True while this handshake is still the newest one.</summary>
    private bool Owns(long attempt) => Interlocked.Read(ref _attempt) == attempt;

    /// <summary>
    /// Ends a failed handshake. Returns false so every caller can <c>return Fail(...)</c>.
    /// A superseded attempt returns without touching the port: the retry that replaced
    /// it already closed or reopened the COM.
    /// </summary>
    private bool Fail(long attempt, string status)
    {
        if (!Owns(attempt))
        {
            return false;
        }

        Close(DisconnectReason.User);
        StatusChanged?.Invoke(status);
        return false;
    }

    public void Disconnect(DisconnectReason reason = DisconnectReason.User) => Close(reason);

    private void Close(DisconnectReason reason, SerialPort? owner = null)
    {
        SerialPort? current;
        lock (_sync)
        {
            current = _port;

            // A reader or writer left over from the session that was replaced must not
            // close the port the new attempt is already using.
            if (owner is not null && !ReferenceEquals(current, owner))
            {
                return;
            }
        }

        // Only the first caller reports: a read failure, the heartbeat timeout and the
        // port watcher can all reach the same dead port within a second.
        if (Interlocked.Exchange(ref _closeSignalled, 1) == 1)
        {
            return;
        }

        var wasActive = Interlocked.Exchange(ref _sessionActive, 0) == 1;

        StopHeartbeat();
        _running = false;

        // The port leaves the field before anything is written to it: the 'bye' below
        // sleeps for 120 ms, and holding the shared field across that sleep let a retry
        // install its own port and then have this call null it out (leaving a live COM
        // the session no longer knew about).
        var port = current;
        lock (_sync)
        {
            _port = null;
            _pending.Clear();
        }

        // 'bye' is the only disconnect signal the C3 firmware can receive (it
        // cannot see the host close the port): it puts the panel back on the logo
        // before the DTR/RTS reset runs it again. Only a deliberate Disconnect
        // writes it; a port that just disappeared would just block or throw.
        if (reason == DisconnectReason.User && ProtoVersion >= 2 && port is not null)
        {
            try
            {
                if (port.IsOpen)
                {
                    port.Write("bye\r\n");
                    Thread.Sleep(ByeFlushMs);
                }
            }
            catch (Exception)
            {
                // The device may already be gone; nothing useful to do.
            }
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

        // Close can run on the reader thread itself (a read failure), where joining
        // would wait for the thread that is already executing this line.
        var reader = _reader;
        _reader = null;
        if (reader is not null && reader != Thread.CurrentThread)
        {
            reader.Join(500);
        }

        // Only the session this call ended may clear the device data: a retry can
        // already have opened its port and started its handshake, and wiping its state
        // here left the board card empty over a live session.
        if (Volatile.Read(ref _sessionActive) == 0)
        {
            ResetDeviceState();
        }

        if (wasActive)
        {
            Disconnected?.Invoke(reason);
        }
    }

    private void ResetDeviceState()
    {
        _promptArrived = false;
        _versionTcs = null;
        _configTcs = null;
        _helloTcs = null;
        _configMirrorSeen = _configTimestampsSeen = false;
        _missedPongs = 0;
        MirrorDisplay = PortraitMode = PrintTimestamps = PrintColors = false;
        ProtoVersion = 0;
        // Also clear the identity: the board card reads these straight from the
        // monitor, and a stale version pill after Disconnect claimed a session
        // that was already gone.
        FirmwareVersion = BuildDate = string.Empty;
        ChipName = MacAddress = ResetReason = DisplayInfo = Phase = PhaseDetail = string.Empty;
        BootId = 0;
        UptimeMs = 0;
        QueueDropped = 0;
        _portName = string.Empty;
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
        try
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
        }
        catch (OperationCanceledException)
        {
            // A retry replaced this attempt; the caller's ownership check ends the
            // handshake without touching the port the retry now owns.
            return false;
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
            // A write from an attempt that was already replaced is not session news.
            if (!IsCurrent(port))
            {
                return;
            }

            StatusChanged?.Invoke($"write: {ex.Message}");
            Close(DisconnectReason.DeviceGone, port);
        }
    }

    private bool IsCurrent(SerialPort port)
    {
        lock (_sync)
        {
            return ReferenceEquals(_port, port);
        }
    }

    private void WriteLine(string command) => Write(command + "\r\n");

    private void ReadLoop(object? state)
    {
        var port = (SerialPort)state!;
        var buffer = new char[256];

        while (_running)
        {
            // The thread belongs to the port it was started for. A retry installs a new
            // port and a new reader, and this one has to stop instead of reading both.
            lock (_sync)
            {
                if (!ReferenceEquals(_port, port))
                {
                    break;
                }
            }

            if (!port.IsOpen)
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

        // A failure here means the device went away (cable pulled, board reset); it is
        // ignored by Close when a newer attempt already owns the port.
        Close(DisconnectReason.DeviceGone, port);
    }

    private void HandleChunk(string chunk)
    {
        var lines = new List<string>();

        lock (_sync)
        {
            _pending.Append(chunk);

            // One pass over the chunk: the old loop re-serialised the whole buffer for
            // every line, so a burst of short lines (a POST stream) made the reader
            // thread quadratic and it could fall behind the driver's buffer.
            var text = _pending.ToString();
            var start = 0;
            int newline;
            while ((newline = text.IndexOf('\n', start)) >= 0)
            {
                lines.Add(text[start..newline].TrimEnd('\r'));
                start = newline + 1;
            }

            _pending.Clear();
            if (start < text.Length)
            {
                _pending.Append(text, start, text.Length - start);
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
        // '@' is the machine channel of protocol v2. Lines are additive, so the
        // raw log still receives them like everything else.
        if (line.StartsWith('@'))
        {
            HandleMachineLine(line);
            return;
        }

        // A legacy board does not know 'hello'; failing the wait here is what
        // keeps the fallback instant instead of burning the whole timeout.
        if (_helloTcs is not null && line.Contains("Unknown command", StringComparison.Ordinal))
        {
            _helloTcs.TrySetResult(false);
            return;
        }

        // The board announces the switch to the monitor, so the phase chip can
        // update immediately instead of waiting for the next heartbeat.
        if (line.Contains("Entering POST monitoring mode", StringComparison.Ordinal))
        {
            Phase = "monitor";
            DeviceStateChanged?.Invoke();
            return;
        }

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
            // Firmware from before the 128x64 layout still prints this; the panel is
            // always landscape now, so it is read for completeness and not required.
            PortraitMode = portrait;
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
            // the reply ended. The rotation flag is NOT part of the condition: current
            // firmware dropped it, and requiring it hung the legacy handshake on a
            // board that prints mirror/ts/colors only.
            if (_configMirrorSeen && _configTimestampsSeen)
            {
                DeviceConfigChanged?.Invoke();
                _configTcs?.TrySetResult(true);
            }
        }
    }

    private void HandleMachineLine(string line)
    {
        var space = line.IndexOf(' ');
        var key = space < 0 ? line[1..] : line[1..space];
        var value = space < 0 ? string.Empty : line[(space + 1)..];

        switch (key)
        {
            case "proto":
                ProtoVersion = int.TryParse(value, out var proto) ? proto : 0;
                break;

            case "fw":
            {
                // "v0.5.0+12.gc993025 20261128" - the same pair the legacy line had.
                var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1)
                {
                    FirmwareVersion = parts[0];
                }
                if (parts.Length >= 2)
                {
                    BuildDate = parts[1];
                }
                DeviceStateChanged?.Invoke();
                break;
            }

            case "build":
                BuildDate = value;
                DeviceStateChanged?.Invoke();
                break;

            case "chip":
                ChipName = value;
                DeviceStateChanged?.Invoke();
                break;

            case "mac":
                MacAddress = value;
                break;

            case "boot":
                if (uint.TryParse(value, out var boot))
                {
                    BootId = boot;
                }
                break;

            case "rst":
                ResetReason = value;
                break;

            case "state":
            {
                // "@state monitor idle": second token is the detail, absent on
                // firmware from before this field existed.
                var stateParts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Phase = stateParts.Length > 0 ? stateParts[0] : string.Empty;
                PhaseDetail = stateParts.Length > 1 ? stateParts[1] : string.Empty;
                DeviceStateChanged?.Invoke();
                break;
            }

            case "uptime":
                if (uint.TryParse(value, out var uptime))
                {
                    UptimeMs = uptime;
                }
                break;

            case "queue":
                // "@queue dropped=0": every key is its own token, like '@cfg'.
                foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (token.StartsWith("dropped=", StringComparison.Ordinal) &&
                        uint.TryParse(token["dropped=".Length..], out var dropped))
                    {
                        QueueDropped = dropped;
                    }
                }
                break;

            case "display":
                DisplayInfo = value;
                break;

            case "pong":
                HandlePong(value);
                break;

            case "cfg":
                ParseMachineConfig(value);
                break;

            case "end":
                // One sentinel closes every block, so no reply is ever ended by
                // guessing which key happens to be printed last.
                if (ProtoVersion >= 2)
                {
                    DeviceConfigChanged?.Invoke();
                }
                _helloTcs?.TrySetResult(true);
                break;

            case "ok":
            case "err":
                // Acknowledgements carry no data the app needs yet; keeping them
                // out of the parsed state is what makes them cheap to add later.
                break;
        }
    }

    private void ParseMachineConfig(string value)
    {
        foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = token.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = token[..eq];
            var on = token[(eq + 1)..] == "1";

            switch (key)
            {
                case "mirror":
                    MirrorDisplay = on;
                    break;
                case "portrait":
                    PortraitMode = on;
                    break;
                case "ts":
                    PrintTimestamps = on;
                    break;
                case "colors":
                    PrintColors = on;
                    break;
            }
        }
    }

    private void HandlePong(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 && uint.TryParse(parts[0], out var boot))
        {
            BootId = boot;
        }

        if (parts.Length >= 2 && uint.TryParse(parts[1], out var uptime))
        {
            UptimeMs = uptime;
        }

        // Third field is the phase; older v2 firmware stops after the uptime.
        if (parts.Length >= 3)
        {
            Phase = parts[2];
        }

        // Fourth field is the detail inside that phase (see PhaseDetail).
        if (parts.Length >= 4)
        {
            PhaseDetail = parts[3];
        }

        // The drop total rides along with the heartbeat (firmware from v0.6 on);
        // the '@queue' line of 'hello' only describes the moment of connecting.
        for (var i = 4; i < parts.Length; i++)
        {
            if (parts[i].StartsWith("dropped=", StringComparison.Ordinal) &&
                uint.TryParse(parts[i]["dropped=".Length..], out var dropped))
            {
                QueueDropped = dropped;
            }
        }

        // Any answer proves the link is alive, including one that arrives late.
        Interlocked.Exchange(ref _missedPongs, 0);
        DeviceStateChanged?.Invoke();
    }

    private void StartHeartbeat()
    {
        if (ProtoVersion < 2)
        {
            return;
        }

        _missedPongs = 0;
        _heartbeat?.Dispose();
        _heartbeat = new Timer(HeartbeatTick, null, HeartbeatIntervalMs, HeartbeatIntervalMs);
    }

    private void StopHeartbeat()
    {
        _heartbeat?.Dispose();
        _heartbeat = null;
        _missedPongs = 0;
    }

    private void HeartbeatTick(object? state)
    {
        if (!_running || _port is null || !_port.IsOpen)
        {
            // Returning here (the old behaviour) meant a port the driver had already
            // closed never timed out: no pings went out, no pongs were missed, and
            // the window kept showing a session that no longer existed.
            Close(DisconnectReason.DeviceGone);
            return;
        }

        if (Interlocked.Increment(ref _missedPongs) >= MaxMissedPongs)
        {
            Close(DisconnectReason.LinkLost);
            return;
        }

        WriteLine("ping");
    }

    public void Dispose() => Disconnect();
}
