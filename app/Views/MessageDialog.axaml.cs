using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace XPost32Monitor.Views;

/// <summary>
/// Small replacement for MessageBox.Avalonia (keeps the app dependency-free): one message,
/// an optional link and an OK or Yes/Cancel pair. Static helpers return the answer.
/// </summary>
public partial class MessageDialog : Window
{
    private bool _accepted;
    private string? _linkUrl;

    public MessageDialog() => InitializeComponent();

    public static async Task ShowAsync(Window? owner, string title, string message, string okText) =>
        await ShowCoreAsync(owner, title, message, okText, cancelText: null, linkText: null, linkUrl: null);

    /// <summary>
    /// One-button dialog whose answer means "do it". Used when the action is a restart:
    /// closing with the window chrome returns false, so the app stays open.
    /// </summary>
    public static async Task<bool> ConfirmAsync(Window? owner, string title, string message, string okText) =>
        await ShowCoreAsync(owner, title, message, okText, cancelText: null, linkText: null, linkUrl: null);

    public static async Task<bool> AskAsync(
        Window? owner,
        string title,
        string message,
        string yesText,
        string cancelText) =>
        await ShowCoreAsync(owner, title, message, yesText, cancelText, linkText: null, linkUrl: null);

    public static async Task ShowLinkAsync(
        Window? owner,
        string title,
        string message,
        string okText,
        string linkText,
        string linkUrl) =>
        await ShowCoreAsync(owner, title, message, okText, cancelText: null, linkText, linkUrl);

    private static async Task<bool> ShowCoreAsync(
        Window? owner,
        string title,
        string message,
        string okText,
        string? cancelText,
        string? linkText,
        string? linkUrl)
    {
        var dialog = new MessageDialog
        {
            Title = title,
        };

        dialog.MessageText.Text = message;
        dialog.OkButton.Content = okText;
        dialog._linkUrl = linkUrl;

        dialog.OkButton.Click += (_, _) =>
        {
            dialog._accepted = true;
            dialog.Close();
        };

        if (cancelText is not null)
        {
            dialog.CancelButton.Content = cancelText;
            dialog.CancelButton.IsVisible = true;
            dialog.CancelButton.Click += (_, _) => dialog.Close();
        }

        if (linkText is not null && linkUrl is not null)
        {
            dialog.LinkButton.Content = linkText;
            dialog.LinkButton.IsVisible = true;
            // One accent button per dialog: the download is the action worth
            // looking at, OK is just the way out. Falling back to the bare
            // Fluent button would also bring its white surface back, so take the
            // neutral weight explicitly.
            dialog.OkButton.Classes.Remove("primary");
            dialog.OkButton.Classes.Add("quiet");
            dialog.LinkButton.Click += (_, _) =>
            {
                dialog.OpenLink();
                dialog._accepted = true;
                dialog.Close();
            };
        }

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            // Show() returns as soon as the window is up, so the helper used to hand
            // back "not accepted" while the question was still on screen - and every
            // caller treated that as a No. Wait for the close instead.
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.Show();
            await closed.Task;
        }

        return dialog._accepted;
    }

    private void OpenLink()
    {
        if (_linkUrl is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = _linkUrl, UseShellExecute = true });
        }
        catch (Exception)
        {
            // A machine without a default browser: nothing else to do.
        }
    }
}
