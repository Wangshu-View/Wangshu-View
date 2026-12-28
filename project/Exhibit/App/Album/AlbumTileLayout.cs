using System.Windows;
using System.Windows.Controls;

namespace Exhibit.App.Album;

public sealed class AlbumTileLayout : Panel
{
	private const double ThumbnailAspect = 1.3333333333333333;

	private const double DefaultViewportWidth = 185.0;

	private double _width;

	private double _imageHeight;

	private double _captionHeight;

	protected override Size MeasureOverride(Size availableSize)
	{
		Size result;
		if (InternalChildren.Count != 2)
		{
			result = default;
			return result;
		}
		_width = (double.IsFinite(availableSize.Width) ? availableSize.Width : 185.0);
		UIElement val = InternalChildren[1];
		val.Measure(new Size(_width, double.PositiveInfinity));
		result = val.DesiredSize;
		_captionHeight = result.Height;
		_imageHeight = _width / 1.3333333333333333;
		InternalChildren[0].Measure(new Size(_width, _imageHeight));
		return new Size(_width, _imageHeight + _captionHeight);
	}

	protected override Size ArrangeOverride(Size finalSize)
	{
		if (InternalChildren.Count != 2)
		{
			return finalSize;
		}
		double num = (finalSize.Width - _width) / 2.0;
		InternalChildren[0].Arrange(new Rect(num, 0.0, _width, _imageHeight));
		InternalChildren[1].Arrange(new Rect(num, _imageHeight, _width, _captionHeight));
		return finalSize;
	}
}
