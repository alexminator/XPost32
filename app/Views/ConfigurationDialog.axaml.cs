using Avalonia.Controls;
using Avalonia.Interactivity;
using XPost32Monitor.ViewModels;

namespace XPost32Monitor.Views;

public partial class ConfigurationDialog : Window
{
    public ConfigurationDialog() => InitializeComponent();

    private async void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ConfigurationDialogViewModel viewModel)
        {
            return;
        }

        try
        {
            viewModel.Save();
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(this, viewModel.Texts.Error, ex.Message, viewModel.Texts.Ok);
            return;
        }

        Close();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close();

    private async void OnUpdateCatalogClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ConfigurationDialogViewModel { UpdateCatalogueAsync: { } update })
        {
            return;
        }

        UpdateCatalogButton.IsEnabled = false;
        try
        {
            await update();
        }
        finally
        {
            UpdateCatalogButton.IsEnabled = true;
        }
    }
}
