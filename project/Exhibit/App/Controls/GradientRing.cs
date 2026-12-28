using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Controls;

public sealed class GradientRing : FrameworkElement
{
	[Serializable]
	[CompilerGenerated]
	private sealed class _003C_003Ec
	{
		public static readonly _003C_003Ec _003C_003E9 = new _003C_003Ec();

		public static PropertyChangedCallback _003C_003E9__6_0;

		internal void _003CRegister_003Eb__6_0(DependencyObject d, DependencyPropertyChangedEventArgs _)
		{
			((GradientRing)(object)d)._drawing = null;
		}
	}

	public static readonly DependencyProperty FirstProperty = Register("First", typeof(Color), Colors.CornflowerBlue);

	public static readonly DependencyProperty SecondProperty = Register("Second", typeof(Color), Colors.MediumPurple);

	public static readonly DependencyProperty ThirdProperty = Register("Third", typeof(Color), Colors.LightPink);

	public static readonly DependencyProperty StrokeThicknessProperty = Register("StrokeThickness", typeof(double), 2.5);

	private DrawingGroup? _drawing;

	private Size _size;

	public Color First
	{
		get
		{
			return (Color)GetValue(FirstProperty);
		}
		set
		{
			SetValue(FirstProperty, (object)value);
		}
	}

	public Color Second
	{
		get
		{
			return (Color)GetValue(SecondProperty);
		}
		set
		{
			SetValue(SecondProperty, (object)value);
		}
	}

	public Color Third
	{
		get
		{
			return (Color)GetValue(ThirdProperty);
		}
		set
		{
			SetValue(ThirdProperty, (object)value);
		}
	}

	public double StrokeThickness
	{
		get
		{
			return (double)GetValue(StrokeThicknessProperty);
		}
		set
		{
			SetValue(StrokeThicknessProperty, (object)value);
		}
	}

	private static DependencyProperty Register(string name, Type type, object value)
	{
		Type? typeFromHandle = typeof(GradientRing);
		PropertyChangedCallback val = _003C_003Ec._003C_003E9__6_0;
		if (val == null)
		{
			PropertyChangedCallback val2 = (DependencyObject d, DependencyPropertyChangedEventArgs _) =>
			{
				((GradientRing)(object)d)._drawing = null;
			};
			_003C_003Ec._003C_003E9__6_0 = val2;
			val = val2;
		}
		return DependencyProperty.Register(name, type, typeFromHandle, (PropertyMetadata)new FrameworkPropertyMetadata(value, (FrameworkPropertyMetadataOptions)16, val));
	}

	protected override void OnRender(DrawingContext dc)
	{
		double num = Math.Min(ActualWidth, ActualHeight) / 2.0;
		if (num <= 0.0 || !double.IsFinite(StrokeThickness) || StrokeThickness <= 0.0)
		{
			return;
		}
		if (_drawing == null || _size != RenderSize)
		{
			_size = RenderSize;
			_drawing = new DrawingGroup();
			DrawingContext val = _drawing.Open();
			try
			{
				double num2 = Math.Max(0.0, num - StrokeThickness);
				for (int i = 0; i < 180; i++)
				{
					double num3 = -Math.PI / 2.0 + (double)i * (Math.PI * 2.0) / 180.0;
					double angle = num3 + Math.PI / 90.0 + 0.002;
					StreamGeometry val2 = new StreamGeometry();
					StreamGeometryContext val3 = val2.Open();
					try
					{
						val3.BeginFigure(At(num3, num), true, true);
						val3.ArcTo(At(angle, num), new Size(num, num), 0.0, false, (SweepDirection)1, true, false);
						val3.LineTo(At(angle, num2), true, false);
						val3.ArcTo(At(num3, num2), new Size(num2, num2), 0.0, false, (SweepDirection)0, true, false);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
					((Freezable)val2).Freeze();
					SolidColorBrush val4 = new SolidColorBrush(ColorAt(((double)i + 0.5) / 180.0));
					((Freezable)val4).Freeze();
					val.DrawGeometry((Brush)(object)val4, (Pen)null, (Geometry)(object)val2);
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			((Freezable)_drawing).Freeze();
		}
		dc.DrawDrawing((Drawing)(object)_drawing);
		Point At(double num4, double r)
		{
			return new Point(ActualWidth / 2.0 + Math.Cos(num4) * r, ActualHeight / 2.0 + Math.Sin(num4) * r);
		}
	}

	internal Color ColorAt(double position)
	{
		double num = (position - Math.Floor(position)) * 3.0;
		Color[] array = new Color[4] { First, Second, Third, First };
		int num2 = (int)num;
		double num3 = num - (double)num2;
		Color val = array[num2];
		Color val2 = array[num2 + 1];
		return Color.FromArgb((byte)Math.Round((double)(int)val.A + (double)(val2.A - val.A) * num3), (byte)Math.Round((double)(int)val.R + (double)(val2.R - val.R) * num3), (byte)Math.Round((double)(int)val.G + (double)(val2.G - val.G) * num3), (byte)Math.Round((double)(int)val.B + (double)(val2.B - val.B) * num3));
	}

	static GradientRing()
	{
	}
}
