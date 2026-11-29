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

/// <summary>A serial port with the friendly name Windows gives it, when available.</summary>
public sealed record PortInfo(string Name, string? Description)
{
    public override string ToString() => Name;

    public string DisplayText => string.IsNullOrWhiteSpace(Description)
        ? Name
        : $"{Name} - {Description}";
}
