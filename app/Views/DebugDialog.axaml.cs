using Avalonia.Controls;
using Avalonia.Interactivity;
using XPost32Monitor.Utils;
using XPost32Monitor.ViewModels;

namespace XPost32Monitor.Views;

public partial class DebugDialog : Window
{
    public DebugDialog()
    {
        InitializeComponent();
        WindowSizing.FitToScreen(this);
    }

    private void OnFillClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DebugDialogViewModel viewModel)
        {
            viewModel.FillDummyData();
        }
    }

    private async void OnDecodeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DebugDialogViewModel viewModel)
        {
            return;
        }

        var result = viewModel.DecodeStandalone();
        if (result is null)
        {
            await MessageDialog.ShowAsync(
                this,
                viewModel.Texts.Error,
                string.Format(viewModel.Texts.InvalidCode, viewModel.CodeInput),
                viewModel.Texts.Ok);
            return;
        }

        viewModel.ResultText = result;
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
