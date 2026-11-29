using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using XPost32Monitor.Localization;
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

        _viewModel = viewModel;
        DataContext = viewModel;

        RefreshButton.Click += (_, _) => _viewModel.RefreshPorts();
        ConnectButton.Click += OnConnectClicked;
        SettingsButton.Click += OnSettingsClicked;
        SaveLogButton.Click += async (_, _) => await _viewModel.SaveLogAsync();
        ClearLogButton.Click += (_, _) => _viewModel.ClearLog();
        AutoScrollButton.Click += OnAutoScrollClicked;
        DebugButton.Click += (_, _) => _viewModel.ShowDebugDialog();
        Closing += (_, _) => _viewModel.Shutdown();
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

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

    private async void OnSettingsClicked(object? sender, RoutedEventArgs e)
    {
        var dialog = new ConfigurationDialog
        {
            DataContext = new ConfigurationDialogViewModel(_viewModel.Configuration, _viewModel.Texts)
            {
                UpdateCatalogueAsync = () => _viewModel.RefreshCatalogueAsync(
                    interactive: true,
                    updateIfAvailable: true),
            },
        };

        await dialog.ShowDialog(this);
        _viewModel.ApplySettings();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_autoScroll.AutoScroll || _logScroller is null || _viewModel.Entries.Count == 0)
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

    private void OnAutoScrollClicked(object? sender, RoutedEventArgs e)
    {
        _autoScroll.Reset();
        AutoScrollButton.IsVisible = false;
        _logScroller?.ScrollToEnd();
    }

    private void OnAppVersionPressed(object? sender, PointerPressedEventArgs e) =>
        _viewModel.IncrementVersionClicks();

    private void OnSiteClicked(object? sender, RoutedEventArgs e) =>
        OpenUrl("https://xboxresearch.com");

    private void OnDonateClicked(object? sender, RoutedEventArgs e) =>
        OpenUrl("https://ko-fi.com/tuxuser");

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
