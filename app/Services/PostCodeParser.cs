using System.Globalization;
using System.Text.RegularExpressions;

namespace XPost32Monitor.Services;

/// <summary>One POST code line as printed by the firmware.</summary>
public sealed record PostCodeEntry(string Flavor, ulong Code, double? DeltaMs, DateTime ReceivedAt)
{
    /// <summary>Flavor without the padding the firmware uses ("SP " -> "SP").</summary>
    public string FlavorName => Flavor.Trim();

    public string CodeHex => $"0x{Code:x}";
}

/// <summary>
/// Parses the serial contract emitted by XPost32 / PicoDurangoPOST.
///
/// The firmware prints, with colours enabled by default:
///   ESC[..m CPU ESC[..m: 0x10ff ESC[..m (+1234.567 mS)
/// so ANSI sequences have to be stripped before matching, and the flavor
/// strings are padded to three columns ("SP ", "OS ") on purpose.
/// </summary>
public static partial class PostCodeParser
{
    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    // "CPU: 0x10ff" or "SP : 0x2 ( +12.345 mS )" - the timestamp is optional
    // because 'ts' can be toggled off on the device.
    [GeneratedRegex(
        @"^\s*(?<flavor>CPU|SP|SMC|OS)\s*:\s*0x(?<code>[0-9a-fA-F]+)(?:\s*\((?<ts>[+-]?\d+(?:[.,]\d+)?)\s*mS\))?\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex CodeLine();

    [GeneratedRegex(@"^FW:\s*(?<version>\S+)\s+(?<date>\d+)\s*$")]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"^\s*I2C0 pins \(Xbox bus\):\s*SDA=(?<sda>\d+)\s+SCL=(?<scl>\d+)\s*$")]
    private static partial Regex PinsLine();

    public static string StripAnsi(string text) => AnsiEscape().Replace(text, string.Empty);

    public static bool TryParseCode(string rawLine, out PostCodeEntry entry)
    {
        entry = null!;
        var line = StripAnsi(rawLine);

        var match = CodeLine().Match(line);
        if (!match.Success)
        {
            return false;
        }

        var hex = match.Groups["code"].Value;
        if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
        {
            return false;
        }

        double? delta = null;
        if (match.Groups["ts"].Success)
        {
            var text = match.Groups["ts"].Value.Replace(',', '.');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                delta = parsed;
            }
        }

        entry = new PostCodeEntry(match.Groups["flavor"].Value, code, delta, DateTime.Now);
        return true;
    }

    /// <summary>"FW: v0.5.0+12.gc993025 20261128" -> "v0.5.0+12.gc993025".</summary>
    public static bool TryParseVersion(string rawLine, out string version, out string buildDate)
    {
        version = string.Empty;
        buildDate = string.Empty;

        var match = VersionLine().Match(StripAnsi(rawLine));
        if (!match.Success)
        {
            return false;
        }

        version = match.Groups["version"].Value;
        buildDate = match.Groups["date"].Value;
        return true;
    }

    public static bool TryParsePins(string rawLine, out int sda, out int scl)
    {
        sda = scl = -1;

        var match = PinsLine().Match(StripAnsi(rawLine));
        if (!match.Success)
        {
            return false;
        }

        sda = int.Parse(match.Groups["sda"].Value, CultureInfo.InvariantCulture);
        scl = int.Parse(match.Groups["scl"].Value, CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// True when the buffer already holds the REPL prompt. The prompt is printed
    /// without a trailing newline, so it can only be detected on the tail of the
    /// raw stream, not line by line.
    /// </summary>
    public static bool EndsWithPrompt(string buffer) => buffer.EndsWith(">> ", StringComparison.Ordinal);
}
