using System.IO.Ports;
using System.Text;

namespace XPost32Monitor.Services;

/// <summary>
/// Owns the serial port and speaks the firmware's line protocol.
///
/// The port is opened with DTR and RTS **deasserted**. .NET asserts both by
/// default, and on ESP32 boards those lines are wired to EN/IO0, so the default
/// makes the board reboot on every connect. That reboot is exactly what made the
/// original monitor app fail: it connected, the board restarted, the app read the
/// ROM boot log and gave up.
///
/// The REPL prompt (">> ") carries no newline, so the handshake can only be
/// detected on the raw byte stream, never with ReadLine().
/// </summary>
public sealed class SerialMonitor : IDisposable
{
    public const int BaudRate = 115200;

    private const int ReadTimeoutMs = 100;
    private const int PromptTimeoutMs = 2500;
    private const int PromptAttempts = 4;
    private const int MaxPendingChars = 4096;

    private readonly object _sync = new();
    private readonly StringBuilder _pending = new();
    private SerialPort? _port;
    private Thread? _reader;
    private volatile bool _running;
    private volatile bool _promptArrived;

    /// <summary>A parsed POST code line.</summary>
    public event Action<PostCodeEntry>? CodeReceived;

    /// <summary>Every complete line the firmware printed, ANSI already stripped.</summary>
    public event Action<string>? LineReceived;

    /// <summary>Progress and error messages for the UI (not device output).</summary>
    public event Action<string>? StatusChanged;

    public bool IsOpen => _port?.IsOpen == true;

    public static IReadOnlyList<string> AvailablePorts()
    {
        try
        {
            var names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Opens the port, interrupts whatever the firmware is doing (boot screens
    /// included), waits for the REPL and leaves the board in POST monitoring.
    /// </summary>
    public async Task<bool> ConnectAsync(string? portName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            StatusChanged?.Invoke("Elige un puerto primero.");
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
            StatusChanged?.Invoke($"No se pudo abrir {portName}: {ex.Message}");
            port.Dispose();
            return false;
        }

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

        StatusChanged?.Invoke($"{portName} abierto a {BaudRate} baudios (DTR/RTS en bajo).");

        if (!await WaitForPromptAsync(cancellationToken))
        {
            StatusChanged?.Invoke("La placa no respondió al CTRL+C.");
            Disconnect();
            return false;
        }

        StatusChanged?.Invoke("REPL listo.");

        // version and config are answered by the firmware in a couple of
        // milliseconds; the small gaps only keep the replies in order.
        WriteLine("version");
        await Task.Delay(120, cancellationToken);
        WriteLine("config");
        await Task.Delay(120, cancellationToken);
        WriteLine("post");

        StatusChanged?.Invoke("Monitoreando códigos POST.");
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
            StatusChanged?.Invoke($"Error al escribir en el puerto: {ex.Message}");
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

            // The prompt is printed without a newline; consume it so the pending
            // buffer does not grow while the board idles.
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

        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var clean = PostCodeParser.StripAnsi(line);

            if (PostCodeParser.TryParseCode(clean, out var entry))
            {
                CodeReceived?.Invoke(entry);
            }

            LineReceived?.Invoke(clean);
        }
    }

    public void Dispose() => Disconnect();
}
