using System.Windows;
using System.Windows.Controls;

namespace Exhibit.App.Album;

// Measures the image and its caption from the same viewport width. Neither
// dimension depends on the size assigned to a recycled item on a prior pass.
public sealed class AlbumTileLayout : Panel
{
    private const double ThumbnailAspect = 4d / 3;
    private const double DefaultViewportWidth = 185;

    private double _width, _imageHeight, _captionHeight;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count != 2) return new Size();
        _width = double.IsFinite(availableSize.Width) ? availableSize.Width : DefaultViewportWidth;

        var caption = InternalChildren[1];
        caption.Measure(new Size(_width, double.PositiveInfinity));
        _captionHeight = caption.DesiredSize.Height;
        _imageHeight = _width / ThumbnailAspect;
        InternalChildren[0].Measure(new Size(_width, _imageHeight));
        return new Size(_width, _imageHeight + _captionHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count != 2) return finalSize;
        var left = (finalSize.Width - _width) / 2;
        InternalChildren[0].Arrange(new Rect(left, 0, _width, _imageHeight));
        InternalChildren[1].Arrange(new Rect(left, _imageHeight, _width, _captionHeight));
        return finalSize;
    }
}
