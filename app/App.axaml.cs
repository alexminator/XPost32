using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using XPost32Monitor.Localization;
using XPost32Monitor.Services;
using XPost32Monitor.ViewModels;

namespace XPost32Monitor;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var configuration = new ConfigurationService();
        var texts = Texts.For(configuration.Config.Language);

        ApplyTheme(configuration.Config.Theme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(configuration, texts);
            desktop.MainWindow = new MainWindow(viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// "Dark"/"Light" map to a fixed variant; anything else (System) follows the OS.
    /// Applied immediately when the settings dialog saves, like the original.
    /// </summary>
    public static void ApplyTheme(string? theme)
    {
        if (Current is null)
        {
            return;
        }

        Current.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }
}
