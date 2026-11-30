using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace XPost32Monitor.Views;

/// <summary>
/// Full-window view of the console card picture. The box photos and the wiring
/// drawings are dense (the FACET pads and the SDA/SCL labels are small), and the
/// card next to the model list has no room to scale them; here the drawing fills
/// the window and the wheel zooms in, with scroll bars to reach the corners.
/// </summary>
public partial class ImageViewerDialog : Window
{
    private const double MinZoom = 1.0;
    private const double MaxZoom = 6.0;
    private const double DoubleClickZoom = 2.5;

    private Size _fit;
    private double _zoom = MinZoom;

    /// <summary>Used by the Avalonia XAML loader/designer.</summary>
    public ImageViewerDialog()
        : this(string.Empty, null, string.Empty)
    {
    }

    public ImageViewerDialog(string title, IImage? image, string hint)
    {
        InitializeComponent();

        Title = title;
        Picture.Source = image;
        ZoomHint.Text = hint;

        Scroller.SizeChanged += (_, _) => FitTo(Scroller.Bounds.Size);
        PointerWheelChanged += OnPointerWheelChanged;
        DoubleTapped += OnDoubleTapped;
        KeyDown += OnKeyDown;
    }

    /// <summary>Fits the picture to the window once, then the zoom factor scales from that.</summary>
    private void FitTo(Size size)
    {
        if (size.Width < 1 || size.Height < 1)
        {
            return;
        }

        // One pixel off on each axis so the fit itself never spawns scroll bars.
        _fit = new Size(size.Width - 1, size.Height - 1);
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        if (_fit.Width <= 0 || _fit.Height <= 0)
        {
            return;
        }

        Picture.Width = _fit.Width * _zoom;
        Picture.Height = _fit.Height * _zoom;
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        SetZoom(_zoom * Math.Pow(1.2, e.Delta.Y));
        e.Handled = true;
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        SetZoom(_zoom > MinZoom ? MinZoom : DoubleClickZoom);
        e.Handled = true;
    }

    private void SetZoom(double value)
    {
        _zoom = Math.Clamp(value, MinZoom, MaxZoom);
        ApplyZoom();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
