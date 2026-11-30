namespace XPost32Monitor.Models;

/// <summary>
/// Console generations supported by the error catalogue. The names/order mirror the
/// original XboxPostcodeMonitor so the remote CSVs (XOP/XOS/XOX/XSS/XSX) map 1:1.
/// </summary>
public enum ConsoleType
{
    Unknown,
    All,
    XboxOnePhat,
    XboxOneS,
    XboxOneX,
    XboxSeriesS,
    XboxSeriesX,
}

/// <summary>A selectable console model: the enum plus its CSV code and UI label.</summary>
public sealed record ConsoleModel(ConsoleType Type, string Code, string DisplayName)
{
    public override string ToString() => DisplayName;

    /// <summary>
    /// Photo shown next to the model buttons, one per CSV code (Assets/consoles/xop.png...).
    /// The name follows the code so a new catalogue entry only needs the file next to it.
    /// </summary>
    public string ImageUri => $"avares://XPost32Monitor/Assets/consoles/{Code.ToLowerInvariant()}.png";

    /// <summary>
    /// Where the ESP32 clips into this console (Assets/connections/*.png). The OG and the S
    /// expose the same FACET pads on the same board outline, so they share one drawing
    /// instead of a duplicated 400 kB file.
    /// </summary>
    public string WiringUri => $"avares://XPost32Monitor/Assets/connections/{WiringFile}.png";

    private string WiringFile => Code switch
    {
        "XOP" or "XOS" => "one-og-s",
        "XOX" => "one-x",
        "XSS" => "series-s",
        _ => "series-x",
    };

    public static readonly ConsoleModel[] All =
    [
        new(ConsoleType.XboxOnePhat, "XOP", "Xbox One (Phat)"),
        new(ConsoleType.XboxOneS, "XOS", "Xbox One S"),
        new(ConsoleType.XboxOneX, "XOX", "Xbox One X"),
        new(ConsoleType.XboxSeriesS, "XSS", "Xbox Series S"),
        new(ConsoleType.XboxSeriesX, "XSX", "Xbox Series X"),
    ];
}

public enum CodeFlavor
{
    Unknown,
    Smc,
    Sp,
    Cpu,
    Os,
}

public enum CodeSeverity
{
    Info,
    Warning,
    Error,
}

public static class ConsoleTypeExtensions
{
    /// <summary>CSV "Console" cell -> enum. An unknown code degrades to Unknown.</summary>
    public static ConsoleType FromCsv(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "ALL" => ConsoleType.All,
        "XOP" => ConsoleType.XboxOnePhat,
        "XOS" => ConsoleType.XboxOneS,
        "XOX" => ConsoleType.XboxOneX,
        "XSS" => ConsoleType.XboxSeriesS,
        "XSX" => ConsoleType.XboxSeriesX,
        _ => ConsoleType.Unknown,
    };
}

public static class CodeFlavorExtensions
{
    public static CodeFlavor FromCsv(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "SMC" => CodeFlavor.Smc,
        "SP" => CodeFlavor.Sp,
        "CPU" => CodeFlavor.Cpu,
        "OS" => CodeFlavor.Os,
        _ => CodeFlavor.Unknown,
    };

    /// <summary>Three-letter label used by the firmware and by the log export.</summary>
    public static string Label(this CodeFlavor flavor) => flavor switch
    {
        CodeFlavor.Smc => "SMC",
        CodeFlavor.Sp => "SP",
        CodeFlavor.Cpu => "CPU",
        CodeFlavor.Os => "OS",
        _ => "UNK",
    };
}
