using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using XPost32Monitor.ViewModels;

namespace XPost32Monitor;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel = new();
    private readonly Button _connectButton;
    private readonly Button _refreshButton;
    private readonly Button _clearButton;
    private readonly Button _copyButton;
    private readonly ListBox _codeList;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _connectButton = this.FindControl<Button>("ConnectButton")!;
        _refreshButton = this.FindControl<Button>("RefreshButton")!;
        _clearButton = this.FindControl<Button>("ClearButton")!;
        _copyButton = this.FindControl<Button>("CopyButton")!;
        _codeList = this.FindControl<ListBox>("CodeList")!;

        _connectButton.Click += OnConnectClicked;
        _refreshButton.Click += (_, _) => _viewModel.RefreshPorts();
        _clearButton.Click += (_, _) => _viewModel.Clear();
        _copyButton.Click += async (_, _) => await CopyLogAsync();

        _viewModel.Entries.CollectionChanged += OnEntriesChanged;
        Closing += (_, _) => _viewModel.Shutdown();
    }

    private async void OnConnectClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // The handshake takes a couple of seconds; a second click mid-way would
        // reopen the port and restart the sequence.
        _connectButton.IsEnabled = false;
        try
        {
            await _viewModel.ToggleConnectionAsync();
        }
        finally
        {
            _connectButton.IsEnabled = true;
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel.Entries.Count == 0)
        {
            return;
        }

        _codeList.ScrollIntoView(_viewModel.Entries[^1]);
    }

    private async Task CopyLogAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        await clipboard.SetTextAsync(_viewModel.BuildPlainTextLog());
    }
}
