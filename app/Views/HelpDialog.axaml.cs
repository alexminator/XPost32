using Avalonia.Controls;
using Avalonia.Interactivity;
using XPost32Monitor.Localization;
using XPost32Monitor.Utils;

namespace XPost32Monitor.Views;

/// <summary>
/// Wiring and usage guide. The DataContext is the Texts object, so the window
/// follows the configured language like the rest of the UI.
/// </summary>
public partial class HelpDialog : Window
{
    /// <summary>Used by the Avalonia XAML loader/designer.</summary>
    public HelpDialog()
        : this(Texts.For("es-ES"))
    {
    }

    public HelpDialog(Texts texts)
    {
        InitializeComponent();
        WindowSizing.FitToScreen(this);
        DataContext = texts;
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
