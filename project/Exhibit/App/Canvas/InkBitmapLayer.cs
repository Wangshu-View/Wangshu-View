using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas;

/// <summary>
/// 墨迹位图层（L2 已提交画布）。参考 Draw3 的分层与脏矩形思路：
/// 所有已提交笔迹被烘焙进一张与视口同分辨率（设备像素）的位图；
///   - 新增笔迹：只把新笔迹按包围盒渲染成局部 patch，再 source-over 合成进位图（不清空邻域、不重建旧笔迹）；
///   - 擦除 / 撤销 / 重做：只按受影响笔迹的脏矩形清空并重绘与该矩形相交的笔迹；
///   - 缩放 / 平移：先只变换位图显示矩阵（即时、零重绘），停手后再统一重烘焙为当前视图；
///   - 正在书写的实时笔迹仍由 ZoomCanvas 的矢量实时层（L0）负责，写完立刻落入本层。
/// 渲染只在烘焙瞬间发生一次，之后每帧合成只是一张位图，不再逐帧重放全部矢量笔迹。
/// </summary>
internal sealed class InkBitmapLayer : InkLayerBase
{
	private StrokeCollection? _strokes;

	private WriteableBitmap? _bitmap;

	private int _pixelWidth;

	private int _pixelHeight;

	private double _dpiX = 1.0;

	private double _dpiY = 1.0;

	private double _width;

	private double _height;

	private Matrix _view = Matrix.Identity;

	private Matrix _bakeView = Matrix.Identity;

	private Matrix _bakeDevice = Matrix.Identity;

	private Rect _pageClip = new Rect(0.0, 0.0, 1.0, 1.0);

	private readonly List<CachedInkStroke> _pendingAdds = new List<CachedInkStroke>();

	private readonly List<Rect> _pendingDirty = new List<Rect>();

	private bool _fullDirty = true;

	public override DrawingVisual Visual { get; } = new DrawingVisual();

	private bool _warmed;

	public InkBitmapLayer()
	{
		Visual.Transform = Transform.Identity;
	}

	/// <summary>预热 RenderTargetBitmap 管线，避免第一笔提交时第一次烘焙卡住输入。</summary>
	public override void Warmup()
	{
		if (_warmed)
		{
			return;
		}
		_warmed = true;
		try
		{
			RenderTargetBitmap rtb = new RenderTargetBitmap(8, 8, 96.0, 96.0, PixelFormats.Pbgra32);
			DrawingVisual dv = new DrawingVisual();
			using (DrawingContext dc = dv.RenderOpen())
			{
				dc.DrawRectangle(Brushes.Transparent, (Pen)null, new Rect(0.0, 0.0, 4.0, 4.0));
			}
			rtb.Render(dv);
			byte[] pixels = new byte[8 * 8 * 4];
			rtb.CopyPixels(pixels, 32, 0);
		}
		catch
		{
		}
	}

	public override void Attach(StrokeCollection? strokes, Rect pageClip)
	{
		_strokes = strokes;
		_pageClip = pageClip;
		_fullDirty = true;
		_pendingAdds.Clear();
		_pendingDirty.Clear();
	}

	public override void SetPageClip(Rect pageClip)
	{
		if (_pageClip != pageClip)
		{
			_pageClip = pageClip;
			_fullDirty = true;
		}
	}

	public override void NotifyAdded(CachedInkStroke stroke)
	{
		if (_fullDirty)
		{
			return;
		}
		_pendingAdds.Add(stroke);
	}

	public override void NotifyDirty(Rect canvasBounds)
	{
		if (canvasBounds.IsEmpty || double.IsNaN(canvasBounds.Width))
		{
			return;
		}
		if (_fullDirty)
		{
			return;
		}
		_pendingDirty.Add(canvasBounds);
	}

	public override void NotifyFullDirty()
	{
		_fullDirty = true;
		_pendingAdds.Clear();
		_pendingDirty.Clear();
	}

	public override bool HasPendingWork => _fullDirty || _pendingAdds.Count > 0 || _pendingDirty.Count > 0;

	public override bool HasStrokesForView => _strokes != null && _strokes.Count > 0;

	public override bool IsViewStale => _bitmap == null || _bakeView != _view || _pixelWidth != ExpectedPixelWidth() || _pixelHeight != ExpectedPixelHeight();

	public bool NeedsFlush => HasPendingWork || IsViewStale;

	/// <summary>更新当前视图（画布 -> DIP）与窗口度量；只更新显示矩阵，不停留重烘焙。</summary>
	public override void NotifyView(Matrix view, double width, double height, double dpiX, double dpiY)
	{
		bool metricsChanged = Math.Abs(width - _width) > 0.01 || Math.Abs(height - _height) > 0.01 || Math.Abs(dpiX - _dpiX) > 1e-9 || Math.Abs(dpiY - _dpiY) > 1e-9;
		_view = view;
		_width = width;
		_height = height;
		_dpiX = dpiX;
		_dpiY = dpiY;
		if (metricsChanged)
		{
			return;
		}
		ApplyDisplayTransform();
	}

	private void ApplyDisplayTransform()
	{
		if (_bitmap == null)
		{
			Visual.Transform = Transform.Identity;
			return;
		}
		Matrix matrix = _bakeView;
		if (!matrix.HasInverse)
		{
			matrix = Matrix.Identity;
		}
		else
		{
			matrix.Invert();
		}
		matrix.Append(_view);
		if (matrix.IsIdentity)
		{
			Visual.Transform = Transform.Identity;
		}
		else
		{
			Visual.Transform = new MatrixTransform(matrix);
		}
	}

	private int ExpectedPixelWidth()
	{
		return Math.Max(1, (int)Math.Ceiling(_width * _dpiX));
	}

	private int ExpectedPixelHeight()
	{
		return Math.Max(1, (int)Math.Ceiling(_height * _dpiY));
	}

	/// <summary>把所有挂起的改动与过期的视图一次性落到位图。</summary>
	public override void Flush()
	{
		int kind = -1;
		long timestamp = Stopwatch.GetTimestamp();
		if (_strokes == null)
		{
			if (_bitmap != null)
			{
				_bitmap = null;
				ClearVisual();
			}
			_fullDirty = false;
			_pendingAdds.Clear();
			_pendingDirty.Clear();
			RenderedStrokes = 0;
		}
		else if (_fullDirty || IsViewStale || _pendingDirty.Count > 8)
		{
			RebakeAll();
			kind = 0;
		}
		else if (_pendingDirty.Count > 0)
		{
			if (_pendingAdds.Count > 0)
			{
				BakeAddedStrokes(_pendingAdds);
				_pendingAdds.Clear();
			}
			if (_bitmap == null)
			{
				RebakeAll();
				kind = 0;
			}
			else
			{
				for (int i = 0; i < _pendingDirty.Count; i++)
				{
					RebakeRegion(_pendingDirty[i]);
				}
				kind = 2;
			}
			_pendingDirty.Clear();
		}
		else if (_pendingAdds.Count > 0)
		{
			if (_bitmap == null || IsViewStale)
			{
				RebakeAll();
				kind = 0;
			}
			else
			{
				BakeAddedStrokes(_pendingAdds);
				_pendingAdds.Clear();
				kind = 1;
			}
		}
		if (_strokes != null)
		{
			RenderedStrokes = _strokes.Count;
		}
		if (kind >= 0)
		{
			NoteBake(kind, Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds);
		}
	}

	private List<CachedInkStroke> CollectStrokes()
	{
		List<CachedInkStroke> list = new List<CachedInkStroke>();
		if (_strokes != null)
		{
			foreach (Stroke stroke3 in _strokes)
			{
				if (stroke3 is CachedInkStroke item)
				{
					list.Add(item);
				}
			}
		}
		return list;
	}

	private void RebakeAll()
	{
		_bakeView = _view;
		_bakeDevice = _view;
		_bakeDevice.Scale(_dpiX, _dpiY);
		_pixelWidth = ExpectedPixelWidth();
		_pixelHeight = ExpectedPixelHeight();
		_fullDirty = false;
		_pendingAdds.Clear();
		_pendingDirty.Clear();
		Visual.Transform = Transform.Identity;
		List<CachedInkStroke> strokes = CollectStrokes();
		if (strokes.Count == 0 || _pixelWidth <= 1 || _pixelHeight <= 1)
		{
			_bitmap = null;
			ClearVisual();
			return;
		}
		EnsureBitmap();
		RenderTargetBitmap rtb = RenderStrokes(strokes, new Int32Rect(0, 0, _pixelWidth, _pixelHeight));
		int stride = _pixelWidth * 4;
		byte[] pixels = new byte[stride * _pixelHeight];
		rtb.CopyPixels(pixels, stride, 0);
		_bitmap.WritePixels(new Int32Rect(0, 0, _pixelWidth, _pixelHeight), pixels, stride, 0);
		using (DrawingContext drawingContext = Visual.RenderOpen())
		{
			drawingContext.DrawImage(_bitmap, new Rect(0.0, 0.0, _pixelWidth / _dpiX, _pixelHeight / _dpiY));
		}
	}

	private void EnsureBitmap()
	{
		if (_bitmap == null || _bitmap.PixelWidth != _pixelWidth || _bitmap.PixelHeight != _pixelHeight)
		{
			_bitmap = new WriteableBitmap(_pixelWidth, _pixelHeight, 96.0, 96.0, PixelFormats.Pbgra32, (BitmapPalette)null);
		}
	}

	private void ClearVisual()
	{
		using (Visual.RenderOpen())
		{
		}
	}

	private RenderTargetBitmap RenderStrokes(IList<CachedInkStroke> strokes, Int32Rect region)
	{
		RenderTargetBitmap rtb = new RenderTargetBitmap(region.Width, region.Height, 96.0, 96.0, PixelFormats.Pbgra32);
		DrawingVisual dv = new DrawingVisual();
		using (DrawingContext dc = dv.RenderOpen())
		{
			dc.PushClip(new RectangleGeometry(_pageClip));
			Matrix m = _bakeDevice;
			m.Translate(-region.X, -region.Y);
			dc.PushTransform(new MatrixTransform(m));
			for (int i = 0; i < strokes.Count; i++)
			{
				DrawingGroup drawing = strokes[i].CachedDrawing;
				if (drawing.CanFreeze && !drawing.IsFrozen)
				{
					drawing.Freeze();
				}
				dc.DrawDrawing(drawing);
			}
			dc.Pop();
			dc.Pop();
		}
		rtb.Render(dv);
		return rtb;
	}

	private void BakeAddedStrokes(List<CachedInkStroke> adds)
	{
		if (_bitmap == null || adds.Count == 0)
		{
			return;
		}
		Rect bounds = Rect.Empty;
		for (int i = 0; i < adds.Count; i++)
		{
			bounds.Union(adds[i].InkBounds);
		}
		Int32Rect region = DeviceRegionForCanvasRect(bounds, 2.0);
		if (region.Width <= 0 || region.Height <= 0)
		{
			return;
		}
		RenderTargetBitmap rtb = RenderStrokes(adds, region);
		int stride = region.Width * 4;
		int count = stride * region.Height;
		byte[] src = new byte[count];
		byte[] dst = new byte[count];
		rtb.CopyPixels(src, stride, 0);
		_bitmap.CopyPixels(region, dst, stride, 0);
		BlendOver(dst, src);
		_bitmap.WritePixels(region, dst, stride, 0);
	}

	private void RebakeRegion(Rect canvasBounds)
	{
		if (_bitmap == null || _strokes == null)
		{
			_fullDirty = true;
			return;
		}
		Int32Rect region = DeviceRegionForCanvasRect(canvasBounds, 3.0);
		if (region.Width <= 0 || region.Height <= 0)
		{
			return;
		}
		Rect canvasRegion = CanvasRectForDeviceRegion(region);
		List<CachedInkStroke> list = new List<CachedInkStroke>();
		foreach (Stroke stroke3 in _strokes)
		{
			if (stroke3 is CachedInkStroke cached && cached.InkBounds.IntersectsWith(canvasRegion))
			{
				list.Add(cached);
			}
		}
		RenderTargetBitmap rtb = RenderStrokes(list, region);
		int stride = region.Width * 4;
		byte[] pixels = new byte[stride * region.Height];
		rtb.CopyPixels(pixels, stride, 0);
		_bitmap.WritePixels(region, pixels, stride, 0);
	}

	private Int32Rect DeviceRegionForCanvasRect(Rect canvasBounds, double padDevice)
	{
		if (canvasBounds.IsEmpty || _bitmap == null)
		{
			return new Int32Rect(0, 0, 0, 0);
		}
		Point p1 = _bakeDevice.Transform(new Point(canvasBounds.Left, canvasBounds.Top));
		Point p2 = _bakeDevice.Transform(new Point(canvasBounds.Right, canvasBounds.Bottom));
		double left = Math.Floor(Math.Min(p1.X, p2.X) - padDevice);
		double top = Math.Floor(Math.Min(p1.Y, p2.Y) - padDevice);
		double right = Math.Ceiling(Math.Max(p1.X, p2.X) + padDevice);
		double bottom = Math.Ceiling(Math.Max(p1.Y, p2.Y) + padDevice);
		int x = Math.Max(0, (int)left);
		int y = Math.Max(0, (int)top);
		int r = Math.Min(_pixelWidth, (int)right);
		int b = Math.Min(_pixelHeight, (int)bottom);
		if (r <= x || b <= y)
		{
			return new Int32Rect(0, 0, 0, 0);
		}
		return new Int32Rect(x, y, r - x, b - y);
	}

	private Rect CanvasRectForDeviceRegion(Int32Rect region)
	{
		Matrix inverse = _bakeDevice;
		if (!inverse.HasInverse)
		{
			return _pageClip;
		}
		inverse.Invert();
		Point a = inverse.Transform(new Point(region.X, region.Y));
		Point b = inverse.Transform(new Point(region.X + region.Width, region.Y + region.Height));
		return new Rect(a, b);
	}

	private static void BlendOver(byte[] dst, byte[] src)
	{
		for (int i = 0; i < dst.Length; i += 4)
		{
			int sa = src[i + 3];
			if (sa == 0)
			{
				continue;
			}
			if (sa == 255 || dst[i + 3] == 0)
			{
				dst[i] = src[i];
				dst[i + 1] = src[i + 1];
				dst[i + 2] = src[i + 2];
				dst[i + 3] = (byte)sa;
				continue;
			}
			int inv = 255 - sa;
			dst[i] = (byte)(src[i] + (dst[i] * inv + 127) / 255);
			dst[i + 1] = (byte)(src[i + 1] + (dst[i + 1] * inv + 127) / 255);
			dst[i + 2] = (byte)(src[i + 2] + (dst[i + 2] * inv + 127) / 255);
			dst[i + 3] = (byte)(sa + (dst[i + 3] * inv + 127) / 255);
		}
	}
}
