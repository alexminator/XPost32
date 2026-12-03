using Avalonia.Controls;
using Avalonia.Interactivity;
using XPost32Monitor.Services;
using XPost32Monitor.Utils;
using XPost32Monitor.ViewModels;

namespace XPost32Monitor.Views;

public partial class ConfigurationDialog : Window
{
    public ConfigurationDialog()
    {
        InitializeComponent();
        WindowSizing.FitToScreen(this);
    }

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

    private async void OnTestProxyClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ConfigurationDialogViewModel viewModel)
        {
            return;
        }

        // The button disables itself through IsTestingProxy, so awaiting here only
        // keeps the handler from swallowing an exception the dialog should show.
        await viewModel.TestProxyAsync();
    }

    private async void OnUpdateCatalogClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ConfigurationDialogViewModel { UpdateCatalogueAsync: { } update } viewModel)
        {
            return;
        }

        UpdateCatalogButton.IsEnabled = false;
        viewModel.CatalogueStatus = viewModel.Texts.CatalogueChecking;
        try
        {
            CatalogueUpdateResult result = await update(this);
            viewModel.CatalogueStatus = viewModel.DescribeCatalogueResult(result);
        }
        catch (Exception ex)
        {
            viewModel.CatalogueStatus = $"{viewModel.Texts.MetadataUpdateFailed}: {ex.Message}";
        }
        finally
        {
            UpdateCatalogButton.IsEnabled = true;
        }
    }
}
