using System.ComponentModel;
using Avalonia.Media;

namespace XPost32Monitor.Models;

/// <summary>
/// The latest error of one flavor, as the summary card shows it. There is at most one
/// per flavor: a console can fail in several blocks at once (SMC and CPU in the same
/// boot), so a single pinned "last error" hid every flavor except the last one.
/// The description belongs here, not in the log rows: the log is the code stream.
/// </summary>
public sealed class SessionErrorRow : INotifyPropertyChanged
{
    private string _ageText = string.Empty;

    public SessionErrorRow(LogEntry entry)
    {
        Entry = entry;
    }

    /// <summary>The log row this card stands for; clicking the card selects it there.</summary>
    public LogEntry Entry { get; }

    public CodeFlavor Flavor => Entry.Decoded.Flavor;

    public string FlavorText => Entry.FlavorText;

    public string CodeHexText => Entry.CodeHexText;

    public string NameText => Entry.Decoded.Name;

    public bool HasName => !string.IsNullOrEmpty(NameText);

    public string Description => Entry.Decoded.Description;

    public bool HasDescription => !string.IsNullOrEmpty(Description);

    public string AgeText => _ageText;

    /// <summary>Refreshed by the session clock, so every card ages with the whole card.</summary>
    public void SetAge(string text)
    {
        if (_ageText == text)
        {
            return;
        }

        _ageText = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgeText)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// One flavor line of the session summary card: how many codes of that flavor arrived
/// and how many of them the catalogue marked as errors. The bar width is computed here
/// (share of the session total) because the template only knows pixels, not proportions.
///
/// Counters are session totals, not the length of the visible list: trimming the log at
/// its 5000-entry cap must keep the summary describing what the console actually sent.
/// </summary>
public sealed class FlavorSummaryRow : INotifyPropertyChanged
{
    /// <summary>Pixel width of the bar track, shared with the XAML so the bar aligns.</summary>
    public const double BarTrackWidth = 92;

    private int _count;
    private int _errors;
    private double _barWidth;

    public FlavorSummaryRow(CodeFlavor flavor, string iconPath)
    {
        Flavor = flavor;
        Icon = Geometry.Parse(iconPath);
    }

    public CodeFlavor Flavor { get; }

    public string Label => Flavor.Label();

    /// <summary>Monochrome Material glyph, one shape per flavor (chip, power, CPU, panel).</summary>
    public Geometry Icon { get; }

    public int Count => _count;

    public string CountText => _count.ToString();

    public int Errors => _errors;

    public bool HasErrors => _errors > 0;

    public string ErrorText => $"!{_errors}";

    public double BarWidth
    {
        get => _barWidth;
        private set
        {
            if (Math.Abs(_barWidth - value) < 0.01)
            {
                return;
            }

            _barWidth = value;
            OnPropertyChanged(nameof(BarWidth));
        }
    }

    // One bool per flavor so the template can pick the accent with a class instead of
    // needing a brush converter (brushes must stay DynamicResource for the two themes).
    public bool IsSmc => Flavor == CodeFlavor.Smc;

    public bool IsSp => Flavor == CodeFlavor.Sp;

    public bool IsCpu => Flavor == CodeFlavor.Cpu;

    public bool IsOs => Flavor == CodeFlavor.Os;

    public void Add(bool isError)
    {
        _count++;
        if (isError)
        {
            _errors++;
        }

        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(ErrorText));
    }

    public void Reset()
    {
        _count = 0;
        _errors = 0;
        BarWidth = 0;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(ErrorText));
    }

    /// <summary>Bar length for this row's share (0..1) of the session total.</summary>
    public void SetShare(double share)
    {
        BarWidth = Math.Clamp(share, 0, 1) * BarTrackWidth;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
