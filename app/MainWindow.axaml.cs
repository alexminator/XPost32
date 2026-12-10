using System.Collections.Specialized;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using XPost32Monitor.Localization;
using XPost32Monitor.Models;
using XPost32Monitor.Services;
using XPost32Monitor.Utils;
using XPost32Monitor.ViewModels;
using XPost32Monitor.Views;

namespace XPost32Monitor;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly AutoScrollTracker _autoScroll = new();
    private ScrollViewer? _logScroller;
    private bool _initialized;

    /// <summary>Used by the Avalonia XAML loader/designer; the app itself passes a VM.</summary>
    public MainWindow()
        : this(new MainWindowViewModel(new ConfigurationService(), Texts.For("es-ES")))
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();

        // The 1080x800 XAML size does not fit a 1366x768 laptop or anything at 125 %
        // scaling, so the window follows the monitor instead of the other way round.
        // fillHeight because this window has no scrollable body: on a 1080p screen the
        // extra rows all go to the log, which is the part worth growing.
        WindowSizing.FitToScreen(this, fillHeight: true);

        _viewModel = viewModel;
        DataContext = viewModel;

        RefreshButton.Click += (_, _) => _viewModel.RefreshPorts();
        ConnectButton.Click += OnConnectClicked;
        SettingsButton.Click += OnSettingsClicked;
        HelpButton.Click += (_, _) => new HelpDialog(_viewModel.Texts).ShowDialog(this);
        ThemeButton.Click += (_, _) => _viewModel.ToggleTheme();
        SaveLogButton.Click += async (_, _) => await _viewModel.SaveLogAsync();
        ClearLogButton.Click += (_, _) => _viewModel.ClearLog();
        ConsolePhotoButton.Click += (_, _) => _viewModel.ShowConsolePhoto();
        ConsoleWiringButton.Click += (_, _) => _viewModel.ShowConsoleWiring();
        AutoScrollButton.Click += OnAutoScrollClicked;
        DebugButton.Click += (_, _) => _viewModel.ShowDebugDialog();
        Closing += (_, _) => _viewModel.Shutdown();
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        // With the "System" theme the OS decides, and the view model cached its guess
        // before this window existed: ask now that the variant is resolved.
        _viewModel.SyncThemeFromApplication();

        _logScroller = LogList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_logScroller is not null)
        {
            _logScroller.ScrollChanged += OnLogScrollChanged;
        }

        _viewModel.Entries.CollectionChanged += OnEntriesChanged;

        if (_initialized)
        {
            return;
        }

        _initialized = true;

        // "System" keeps following the OS while the app runs; the wordmark and the
        // theme tip have to follow with it, or the light theme keeps the dark logo.
        ActualThemeVariantChanged += (_, _) => _viewModel.SyncThemeFromApplication();

        await _viewModel.OnLoadedAsync(this, StorageProvider);
    }

    private async void OnConnectClicked(object? sender, RoutedEventArgs e)
    {
        // The handshake takes a couple of seconds; a second click mid-way would reopen the
        // port and restart the sequence.
        ConnectButton.IsEnabled = false;
        try
        {
            await _viewModel.ToggleConnectionAsync();
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// The magnifier in the thumbnail's corner is the way into the enlarged view: the
    /// wiring drawings are unreadable at card size and the model list leaves no room
    /// to grow them.
    /// </summary>
    private void OnConsoleZoomClicked(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.ConsoleImage is not IImage image)
        {
            return;
        }

        _ = new ImageViewerDialog(_viewModel.ConsoleImageTitle, image).ShowDialog(this);
    }

    /// <summary>
    /// The header flag opens the language flyout and saves on pick. The texts are built
    /// at startup, so the switch itself still needs a restart (as it did in the dialog).
    /// </summary>
    private async void OnLanguageSelected(object? sender, RoutedEventArgs e)
    {
        LanguageButton.Flyout?.Hide();

        if (sender is not Button { Tag: string code } || !_viewModel.SetLanguage(code))
        {
            return;
        }

        bool restart = await MessageDialog.ConfirmAsync(
            this,
            _viewModel.Texts.RestartRequired,
            _viewModel.Texts.LanguageChanged,
            _viewModel.Texts.Restart);

        if (restart)
        {
            RestartApplication();
        }
    }

    /// <summary>
    /// Closes and relaunches the app. The UI strings are built at startup, so the new
    /// language only takes effect in a fresh process; the port is released first so the
    /// new instance does not race the old one for the COM.
    /// </summary>
    private void RestartApplication()
    {
        try
        {
            string? path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var startInfo = new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };

            // A Debug build has no apphost on purpose (Smart App Control blocks the
            // unsigned one), so the process is the dotnet muxer and it needs the assembly
            // to relaunch; starting bare dotnet.exe would just print its usage.
            if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                startInfo.Arguments = $"\"{Assembly.GetEntryAssembly()?.Location}\"";
            }

            Process.Start(startInfo);

            // Only once the new copy is up: shutting down the view model stops the port
            // watcher and closes the serial port, and there is no coming back from that.
            _viewModel.Shutdown();
        }
        catch (Exception)
        {
            // Could not launch the new copy: stay open rather than leaving the user
            // with no window.
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private async void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        var dialog = new ConfigurationDialog
        {
            DataContext = new ConfigurationDialogViewModel(_viewModel.Configuration, _viewModel.Texts)
            {
                // Force: the button is an explicit request and must work even when the
                // automatic catalogue check is off.
                UpdateCatalogueAsync = owner => _viewModel.RefreshCatalogueAsync(owner, force: true),
            },
        };

        await dialog.ShowDialog(this);
        _viewModel.ApplySettings();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel.Entries.Count == 0)
        {
            // Clear log: the list the user had scrolled away from no longer exists,
            // so the new reading follows again instead of staying parked.
            _autoScroll.Reset();
            AutoScrollButton.IsVisible = false;
            return;
        }

        if (!_autoScroll.AutoScroll || _logScroller is null)
        {
            return;
        }

        _logScroller.ScrollToEnd();
    }

    private void OnLogScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_logScroller is null)
        {
            return;
        }

        _autoScroll.OnScrollChanged(
            _logScroller.Offset.Y,
            _logScroller.Extent.Height,
            _logScroller.Viewport.Height);

        AutoScrollButton.IsVisible = !_autoScroll.AutoScroll && _viewModel.Entries.Count > 0;
    }

    /// <summary>
    /// An error card in the summary is a shortcut back to its row: by the time it is
    /// read the log may hold thousands of lines, and the row with the full description
    /// is the one the user wants to keep.
    /// </summary>
    private void OnSummaryErrorClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as StyledElement)?.DataContext is SessionErrorRow row)
        {
            _viewModel.SelectError(row);
        }

        if (_viewModel.SelectedLogEntry is { } entry)
        {
            LogList.ScrollIntoView(entry);
        }
    }

    private void OnAutoScrollClicked(object? sender, RoutedEventArgs e)
    {
        _autoScroll.Reset();
        AutoScrollButton.IsVisible = false;
        _logScroller?.ScrollToEnd();
    }

    private void OnAppVersionPressed(object? sender, RoutedEventArgs e) =>
        _viewModel.IncrementVersionClicks();

    private void OnSiteClicked(object? sender, RoutedEventArgs e) =>
        OpenUrl("https://xboxresearch.com");

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception)
        {
            // No default browser installed: nothing else to do.
        }
    }
}
