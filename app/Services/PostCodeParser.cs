using System.Text.RegularExpressions;

namespace XPost32Monitor.Services;

/// <summary>
/// Line-level helpers for the firmware's serial contract. The actual POST code decoding
/// lives in <see cref="CodeDecoder"/>; this class only knows how to clean and sniff lines.
///
/// The firmware prints with colours enabled by default:
///   ESC[..m CPU ESC[..m: 0x10ff ESC[..m (+1234.567 mS)
/// so ANSI sequences are stripped before anything is matched.
/// </summary>
public static partial class PostCodeParser
{
    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"^FW:\s*(?<version>\S+)\s+(?<date>\d+)\s*$")]
    private static partial Regex VersionLine();

    public static string StripAnsi(string text) => AnsiEscape().Replace(text, string.Empty);

    /// <summary>"FW: v0.5.0+12.gc993025 20261128" -> version and build date.</summary>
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

    /// <summary>
    /// Reads "&lt;label&gt;: ON|OFF" from the firmware's config listing.
    /// </summary>
    public static bool? TryParseOnOff(string rawLine, string label)
    {
        var line = StripAnsi(rawLine);
        var index = line.IndexOf(label, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var rest = line[(index + label.Length)..].Trim();
        if (rest.StartsWith(':'))
        {
            rest = rest[1..].Trim();
        }

        if (rest.StartsWith("ON", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (rest.StartsWith("OFF", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }

    /// <summary>
    /// The REPL prompt has no trailing newline, so it can only be detected on the tail of
    /// the raw stream.
    /// </summary>
    public static bool EndsWithPrompt(string buffer) => buffer.EndsWith(">> ", StringComparison.Ordinal);
}
