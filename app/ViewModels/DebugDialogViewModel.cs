using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;

namespace XPost32Monitor.ViewModels;

/// <summary>
/// Hidden tools (five clicks on the app version): fill the log with fake rows to exercise
/// the layout, and decode a standalone code against every flavor.
/// </summary>
public sealed class DebugDialogViewModel : INotifyPropertyChanged
{
    // The fake rows go through the window's own add path: adding to the collections from
    // here skipped the 5000-row cap, the flavour counters and the session clock, so a
    // filled log and the summary card described different sessions.
    private readonly Action<string, DecodedCode> _appendCode;

    private readonly CodeDecoder _decoder;

    private decimal _entryCount = 20;
    private string _codeInput = string.Empty;
    private string _resultText = string.Empty;

    public DebugDialogViewModel(
        Texts texts,
        Action<string, DecodedCode> appendCode,
        CodeDecoder decoder,
        IReadOnlyList<ConsoleModel> consoleModels)
    {
        Texts = texts;
        _appendCode = appendCode;
        _decoder = decoder;
        ConsoleModels = consoleModels;
        SelectedConsoleModel = consoleModels[0];
    }

    public Texts Texts { get; }

    public IReadOnlyList<ConsoleModel> ConsoleModels { get; }

    public ConsoleModel SelectedConsoleModel { get; set; }

    public decimal EntryCount
    {
        get => _entryCount;
        set => SetField(ref _entryCount, value);
    }

    public string CodeInput
    {
        get => _codeInput;
        set => SetField(ref _codeInput, value);
    }

    public string ResultText
    {
        get => _resultText;
        set => SetField(ref _resultText, value);
    }

    public void FillDummyData()
    {
        var count = (int)Math.Clamp(EntryCount, 1, 10000);
        CodeFlavor[] flavors = [CodeFlavor.Smc, CodeFlavor.Sp, CodeFlavor.Cpu, CodeFlavor.Os];

        for (var i = 0; i < count; i++)
        {
            var code = (ulong)(i * 0x11);
            var flavor = flavors[i % flavors.Length];

            _appendCode(
                $"{flavor.Label()} ({i % 4}) 0x{code:X4}",
                new DecodedCode
                {
                    Flavor = flavor,
                    Code = code,
                    Severity = (CodeSeverity)(i % 3),
                    Name = $"DEBUG_CODE_{i}",
                    Description = i % 4 == 0
                        ? $"Descripción larga de prueba para la entrada {i}: sirve para comprobar que el log "
                          + "ajusta el texto al ancho disponible y no se corta en una columna fija."
                        : $"Entrada de prueba {i}",
                });
        }
    }

    /// <summary>Returns the per-flavor report, or null when the text is not hex.</summary>
    public string? DecodeStandalone()
    {
        var hex = CodeInput.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        if (!ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
        {
            return null;
        }

        var report = new System.Text.StringBuilder();

        foreach (var flavor in new[] { CodeFlavor.Smc, CodeFlavor.Sp, CodeFlavor.Cpu, CodeFlavor.Os })
        {
            var line = $"{flavor.Label()} (0): 0x{code:X4}";
            var decoded = _decoder.Decode(line, SelectedConsoleModel.Type);

            report.AppendLine(decoded is null
                ? $"Decoding '{line}' failed"
                : new LogEntry { Decoded = decoded }.FormattedText);
        }

        return report.ToString();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
