using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace XPost32Monitor.Views;

/// <summary>
/// Full-window view of the console card picture. The box photos and the wiring
/// drawings are dense (the FACET pads and the SDA/SCL labels are small), and the
/// card next to the model list has no room to scale them; here the picture fills
/// the window at the largest size that fits.
/// </summary>
public partial class ImageViewerDialog : Window
{
    /// <summary>Used by the Avalonia XAML loader/designer.</summary>
    public ImageViewerDialog()
        : this(string.Empty, null)
    {
    }

    public ImageViewerDialog(string title, IImage? image)
    {
        InitializeComponent();

        Title = title;
        Picture.Source = image;

        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
