using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Faerie.Terminal.Avalonia;

/// <summary>
/// A dim overlay that shows a location still at the size of the window. Click or Escape closes it.
/// </summary>
internal sealed class ImageLightbox : Border
{
    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24)
    };

    public ImageLightbox()
    {
        Background = new SolidColorBrush(Color.FromArgb(230, 0, 0, 0));
        Child = _image;
        IsVisible = false;
        ZIndex = 100;
        Cursor = new Cursor(StandardCursorType.Arrow);
        Focusable = true;
        PointerPressed += (_, e) =>
        {
            Hide();
            e.Handled = true;
        };
    }

    public bool IsOpen => IsVisible;

    public event Action? Closed;

    public void Show(Bitmap bitmap)
    {
        _image.Source = bitmap;
        IsVisible = true;
        Focus();
    }

    public void Hide()
    {
        if (!IsVisible) return;
        IsVisible = false;
        _image.Source = null;
        Closed?.Invoke();
    }
}
