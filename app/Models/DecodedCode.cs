using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace XPost32Monitor.Models;

/// <summary>
/// A POST code after the catalogue lookup. Name/Description are empty when the code is
/// not in the catalogue (the firmware still printed a valid code).
/// </summary>
public sealed class DecodedCode
{
    public CodeFlavor Flavor { get; init; }
    public ulong Code { get; init; }
    public CodeSeverity Severity { get; init; } = CodeSeverity.Info;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}

/// <summary>
/// One row of the monitor list. Pre-formatted strings keep the DataTemplate free of
/// converters; <see cref="IsSelected"/> is kept in sync by the view model so the row can
/// style itself (ListBox selection alone does not reach into the template reliably).
/// </summary>
public sealed class LogEntry : INotifyPropertyChanged
{
    private bool _isSelected;

    public DecodedCode Decoded { get; init; } = new();
    public DateTime Timestamp { get; init; } = DateTime.Now;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public string TimestampText => Timestamp.ToString("HH:mm:ss.fff");

    public string FlavorText => Decoded.Flavor.Label();

    /// <summary>The UI shows the code as printed by the firmware (4 hex digits).</summary>
    public string CodeHexText => Decoded.Code.ToString("X4");

    public string NameText => string.IsNullOrEmpty(Decoded.Name) ? string.Empty : $"[{Decoded.Name}]";

    public string? Description => string.IsNullOrEmpty(Decoded.Description) ? null : Decoded.Description;

    public bool HasDescription => Description is not null;

    public bool IsWarning => Decoded.Severity == CodeSeverity.Warning;

    public bool IsError => Decoded.Severity == CodeSeverity.Error;

    /// <summary>Truncated single-line preview used by the Inline display mode.</summary>
    public string InlinePreviewText => string.IsNullOrEmpty(Description)
        ? NameText
        : string.IsNullOrEmpty(NameText) ? Description : $"{NameText} {Description}";

    /// <summary>Original's export format: flavor padded to 4, code padded to 8 hex digits.</summary>
    public string CodeText => string.IsNullOrEmpty(Decoded.Name)
        ? $"{Decoded.Flavor.Label(),-4}: {Decoded.Code,8:X8}"
        : $"{Decoded.Flavor.Label(),-4}: {Decoded.Code,8:X8} [{Decoded.Name}]";

    public string FormattedText => Description is null ? CodeText : $"{CodeText}\n- {Description}";

    public string FormattedWithTimestamp => $"{TimestampText} {FormattedText}";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
