namespace XPost32Monitor.Models;

/// <summary>One row of postcodes.csv.</summary>
public sealed class PostCodeDefinition
{
    public ConsoleType[] Consoles { get; set; } = [];
    public CodeFlavor Flavor { get; set; } = CodeFlavor.Unknown;
    public ulong Code { get; set; }
    /// <summary>Null means the code is exact; otherwise the bits that must be set.</summary>
    public ulong? Bitmask { get; set; }
    public bool IsError { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>One row of errormasks.csv: a generic mask for a family of errors.</summary>
public sealed class ErrorMaskDefinition
{
    public ConsoleType[] Consoles { get; set; } = [];
    public CodeFlavor Flavor { get; set; } = CodeFlavor.Unknown;
    public ulong Bitmask { get; set; }
    public ulong Code { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>One row of oserrors.csv (NTSTATUS-style OS errors).</summary>
public sealed class OSErrorDefinition
{
    public ConsoleType[] Consoles { get; set; } = [];
    public CodeFlavor Flavor { get; set; } = CodeFlavor.Unknown;
    public ulong Code { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public enum MetaType
{
    PostCodes,
    OSErrors,
    ErrorMasks,
}

public sealed class MetaEntry
{
    public MetaType MetaType { get; set; }
    public string Path { get; set; } = string.Empty;

    /// <summary>Base64url digest published by the server. Kept for compatibility; not verified.</summary>
    public byte[] Hash { get; set; } = [];
}

/// <summary>meta.json: the catalogue index plus its publication date.</summary>
public sealed class MetaDefinition
{
    public int FormatVersion { get; set; }
    public DateTimeOffset Updated { get; set; }
    public MetaEntry[] Items { get; set; } = [];
}

/// <summary>Only the field we need from GitHub's releases/latest.</summary>
public sealed class ReleaseDefinition
{
    public string tag_name { get; set; } = string.Empty;
    public string html_url { get; set; } = string.Empty;
}

/// <summary>
/// A serial port with the friendly name Windows gives it and, when the registry
/// exposes it, the USB identity behind it.
/// </summary>
public sealed record PortInfo(
    string Name,
    string? Description,
    string? Vid = null,
    string? Pid = null,
    string? DevicePath = null)
{
    // The chip's own USB endpoints. These belong to an ESP32 and nothing else, so these
    // are the only ports the app may handshake on its own.
    private static readonly HashSet<string> NativeIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "303A:1001", // ESP32-C3/S3 USB-Serial-JTAG
        "303A:0002", // ESP32-S3 native USB CDC
    };

    // USB-UART bridges the classic ESP32 dev boards ship with - and a printer, a
    // modem or an Arduino just as easily. Recognised for the picker and the notices,
    // never probed automatically: sending CTRL+C to an arbitrary port is not
    // acceptable, and a bridge ID proves nothing about the device behind it.
    private static readonly HashSet<string> BridgeIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "10C4:EA60", // CP210x
        "1A86:7523", // CH340
        "1A86:55D4", // CH9102
        "0403:6001", // FTDI
    };

    public override string ToString() => Name;

    private bool HasId(HashSet<string> ids) =>
        Vid is not null && Pid is not null && ids.Contains($"{Vid}:{Pid}");

    /// <summary>True for an ESP32's own USB port: the only kind safe to auto-handshake.</summary>
    public bool IsEsp32 => HasId(NativeIds);

    /// <summary>True for an ESP32 dev board behind a generic USB-UART bridge.</summary>
    public bool IsUsbBridge => HasId(BridgeIds);

    /// <summary>Either kind of port this app can talk to.</summary>
    public bool IsEspFamily => IsEsp32 || IsUsbBridge;

    public string DisplayText
    {
        get
        {
            var text = string.IsNullOrWhiteSpace(Description) ? Name : $"{Name} - {Description}";
            return IsEspFamily && !text.Contains("(ESP32)", StringComparison.OrdinalIgnoreCase)
                ? $"{text} (ESP32)"
                : text;
        }
    }
}
