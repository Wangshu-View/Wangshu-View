using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exhibit.App.Startup;

public partial class StartupCard : UserControl, IComponentConnector
{
	internal const double AnimationMilliseconds = 820.0;

	internal const double MinimumDisplayMilliseconds = 960.0;

	private readonly Stopwatch _animation = new Stopwatch();

	private readonly Geometry _completeOutline;

	private readonly Point[] _outlinePoints;

	private readonly DispatcherTimer _lightTimer = new DispatcherTimer((DispatcherPriority)7)
	{
		Interval = TimeSpan.FromMilliseconds(33.333333333333336)
	};

	private bool _playing;

	private bool _keepLightTurning;

	private Action? _minimumShown;

	public StartupCard()
		: this(null)
	{
	}

	internal StartupCard(IReadOnlyDictionary<string, Brush>? themeBrushes)
	{
		if (themeBrushes != null)
		{
			foreach (var (text2, val2) in themeBrushes)
			{
				Resources[(object)text2] = val2;
			}
		}
		InitializeComponent();
		_completeOutline = MoonOutline.Data;
		PathGeometry val3 = PathGeometry.CreateFromGeometry(_completeOutline);
		_outlinePoints = new Point[101];
		Point val4 = default;
		for (int i = 0; i < _outlinePoints.Length; i++)
		{
			val3.GetPointAtFractionLength((double)i / 100.0, out _outlinePoints[i], out val4);
		}
		Image moonImage = MoonImage;
		Image paperImage = PaperImage;
		(BitmapSource Moon, BitmapSource Paper) tuple = SplitLogo((BitmapSource)CompleteLogo.Source);
		ImageSource item = (ImageSource)(object)tuple.Moon;
		ImageSource item2 = (ImageSource)(object)tuple.Paper;
		moonImage.Source = item;
		paperImage.Source = item2;
		_lightTimer.Tick += LightTick;
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			Stop();
		};
		SetFrame(820.0);
	}

	internal void Play(bool keepLightTurning = false, Action? minimumShown = null)
	{
		Stop();
		SetFrame(0.0);
		_animation.Reset();
		_keepLightTurning = keepLightTurning;
		_minimumShown = minimumShown;
		_playing = true;
		CompositionTarget.Rendering += RenderFrame;
	}

	private void RenderFrame(object? sender, EventArgs e)
	{
		if (!_animation.IsRunning)
		{
			_animation.Start();
		}
		double totalMilliseconds = _animation.Elapsed.TotalMilliseconds;
		SetLogoFrame(Math.Min(totalMilliseconds, 820.0));
		SetLightFrame(totalMilliseconds);
		if (!(totalMilliseconds < 820.0))
		{
			CompositionTarget.Rendering -= RenderFrame;
			_lightTimer.Start();
		}
	}

	private void LightTick(object? sender, EventArgs e)
	{
		double totalMilliseconds = _animation.Elapsed.TotalMilliseconds;
		SetLightFrame(totalMilliseconds);
		if (!(totalMilliseconds < 960.0))
		{
			Action? minimumShown = _minimumShown;
			_minimumShown = null;
			minimumShown?.Invoke();
			if (!_keepLightTurning)
			{
				Stop();
			}
		}
	}

	private void Stop()
	{
		if (_playing)
		{
			CompositionTarget.Rendering -= RenderFrame;
			_lightTimer.Stop();
			_animation.Stop();
			_playing = false;
			_minimumShown = null;
		}
	}

	internal void SetFrame(double milliseconds)
	{
		SetLogoFrame(Math.Clamp(milliseconds, 0.0, 820.0));
		SetLightFrame(Math.Max(0.0, milliseconds));
	}

	private void SetLogoFrame(double time)
	{
		double num = Progress(time, 0.0, 205.0);
		((UIElement)MoonOutline).Opacity = ((num == 0.0) ? 0.0 : (1.0 - Ease(time, 195.0, 350.0)));
		if (num > 0.0 && num < 1.0)
		{
			double num2 = (double)(_outlinePoints.Length - 1) / 2.0;
			double num3 = num2 * (1.0 - num);
			double num4 = num2 * (1.0 + num);
			StreamGeometry val = new StreamGeometry();
			StreamGeometryContext val2 = val.Open();
			try
			{
				val2.BeginFigure(OutlinePoint(num3), false, false);
				for (int i = (int)Math.Ceiling(num3); (double)i < num4; i++)
				{
					val2.LineTo(_outlinePoints[i], true, false);
				}
				val2.LineTo(OutlinePoint(num4), true, false);
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
			((Freezable)val).Freeze();
			MoonOutline.Data = (Geometry)(object)val;
		}
		else
		{
			MoonOutline.Data = _completeOutline;
		}
		((UIElement)MoonImage).Opacity = Ease(time, 185.0, 345.0);
		((UIElement)PaperImage).Opacity = Ease(time, 305.0, 420.0);
		double num5;
		if (time < 515.0)
		{
			num5 = Interpolate(0.72, 1.075, Ease(time, 305.0, 515.0));
		}
		else
		{
			num5 = ((time < 625.0) ? Interpolate(1.075, 0.985, Ease(time, 515.0, 625.0)) : Interpolate(0.985, 1.0, Ease(time, 625.0, 725.0)));
		}
		ScaleTransform paperScale = PaperScale;
		double scaleX = (PaperScale.ScaleY = num5);
		paperScale.ScaleX = scaleX;
		PaperPosition.Y = Interpolate(21.0, 0.0, Ease(time, 305.0, 515.0));
		PaperRotation.Angle = ((time < 515.0) ? Interpolate(-7.0, 2.0, Ease(time, 305.0, 515.0)) : Interpolate(2.0, 0.0, Ease(time, 515.0, 725.0)));
		((UIElement)BrandName).Opacity = Ease(time, 115.0, 420.0);
		BrandPosition.Y = 6.0 * (1.0 - Ease(time, 115.0, 420.0));
		((UIElement)Signature).Opacity = 0.7 * ((UIElement)BrandName).Opacity;
		bool flag = time >= 725.0;
		((UIElement)CompleteLogo).Visibility = (Visibility)(flag ? 0 : 2);
		Image moonImage = MoonImage;
		Image paperImage = PaperImage;
		int num7 = (flag ? 1 : 0);
		Visibility visibility = (Visibility)num7;
		((UIElement)paperImage).Visibility = (Visibility)num7;
		((UIElement)moonImage).Visibility = visibility;
	}

	private void SetLightFrame(double milliseconds)
	{
		Lighthouse.SetLight(milliseconds / 1640.0);
	}

	private static double Progress(double value, double start, double end)
	{
		return Math.Clamp((value - start) / (end - start), 0.0, 1.0);
	}

	private static double Ease(double value, double start, double end)
	{
		double num = Progress(value, start, end);
		return num * num * (3.0 - 2.0 * num);
	}

	private static double Interpolate(double from, double to, double progress)
	{
		return from + (to - from) * progress;
	}

	private Point OutlinePoint(double index)
	{
		int num = (int)index;
		int num2 = Math.Min(num + 1, _outlinePoints.Length - 1);
		return _outlinePoints[num] + (_outlinePoints[num2] - _outlinePoints[num]) * (index - (double)num);
	}

	private static (BitmapSource Moon, BitmapSource Paper) SplitLogo(BitmapSource logo)
	{
		FormatConvertedBitmap bitmap = new FormatConvertedBitmap(logo, PixelFormats.Bgra32, (BitmapPalette)null, 0.0);
		int width = ((BitmapSource)bitmap).PixelWidth;
		int height = ((BitmapSource)bitmap).PixelHeight;
		int stride = width * 4;
		byte[] pixels = new byte[stride * height];
		((BitmapSource)bitmap).CopyPixels((Array)pixels, stride, 0);
		byte[] labels = new byte[width * height];
		Queue<int> queue = new Queue<int>();
		Mark(Seed(35, 135), 1, silhouetteOnly: true);
		Mark(Seed(140, 115), 2, silhouetteOnly: true);
		Spread(silhouetteOnly: true);
		for (int i = 0; i < labels.Length; i++)
		{
			if (labels[i] != 0)
			{
				queue.Enqueue(i);
			}
		}
		Spread(silhouetteOnly: false);
		byte[] array = new byte[pixels.Length];
		byte[] array2 = new byte[pixels.Length];
		for (int j = 0; j < labels.Length; j++)
		{
			if (pixels[j * 4 + 3] != 0)
			{
				Array.Copy(pixels, j * 4, (labels[j] == 1) ? array : array2, j * 4, 4);
			}
		}
		return (Moon: Create(array), Paper: Create(array2));
		BitmapSource Create(byte[] layer)
		{
			BitmapSource val = BitmapSource.Create(width, height, ((BitmapSource)bitmap).DpiX, ((BitmapSource)bitmap).DpiY, PixelFormats.Bgra32, (BitmapPalette)null, (Array)layer, stride);
			((Freezable)val).Freeze();
			return val;
		}
		void Mark(int index, byte label, bool silhouetteOnly)
		{
			if (labels[index] == 0 && (!silhouetteOnly || pixels[index * 4 + 3] >= 8))
			{
				labels[index] = label;
				queue.Enqueue(index);
			}
		}
		int Seed(int x, int y)
		{
			return y * height / 256 * width + x * width / 256;
		}
		void Spread(bool silhouetteOnly)
		{
			int result;
			while (queue.TryDequeue(out result))
			{
				byte label = labels[result];
				int num = result % width;
				if (num > 0)
				{
					Mark(result - 1, label, silhouetteOnly);
				}
				if (num < width - 1)
				{
					Mark(result + 1, label, silhouetteOnly);
				}
				if (result >= width)
				{
					Mark(result - width, label, silhouetteOnly);
				}
				if (result < width * (height - 1))
				{
					Mark(result + width, label, silhouetteOnly);
				}
			}
		}
	}

}
