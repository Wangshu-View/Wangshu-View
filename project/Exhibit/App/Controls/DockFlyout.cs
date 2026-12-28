using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Exhibit.App.Controls;

public sealed class DockFlyout : Decorator
{
	private static int _front;

	private System.Windows.Controls.Canvas? _host;

	public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register("IsOpen", typeof(bool), typeof(DockFlyout), new PropertyMetadata((object)false, (PropertyChangedCallback)OpenChanged));

	public static readonly DependencyProperty PlacementTargetProperty = DependencyProperty.Register("PlacementTarget", typeof(FrameworkElement), typeof(DockFlyout), new PropertyMetadata((object)null, (PropertyChangedCallback)((DependencyObject sender, DependencyPropertyChangedEventArgs _) =>
	{
		((DockFlyout)(object)sender).Reposition();
	})));

	[CompilerGenerated]
	private PlacementMode Placement__BackingField;

	public bool IsOpen
	{
		get
		{
			return (bool)GetValue(IsOpenProperty);
		}
		set
		{
			SetValue(IsOpenProperty, (object)value);
		}
	}

	public FrameworkElement? PlacementTarget
	{
		get
		{
			return (FrameworkElement)GetValue(PlacementTargetProperty);
		}
		set
		{
			SetValue(PlacementTargetProperty, (object)value);
		}
	}

	public PlacementMode Placement
	{
		[CompilerGenerated]
		get
		{
			return Placement__BackingField;
		}
		[CompilerGenerated]
		set
		{
			Placement__BackingField = value;
		}
	}

	public double VerticalOffset { get; set; }

	public bool CenterVertically { get; set; }

	public double BottomClearance { get; set; }

	public bool FallbackToRight { get; set; }

	public event EventHandler? Opened;

	public event EventHandler? Closed;

	public DockFlyout()
	{
		Placement = (PlacementMode)10;
		VerticalOffset = -6.0;
		Visibility = (Visibility)2;
		Loaded += (object _, RoutedEventArgs _) =>
		{
			DependencyObject parent = VisualTreeHelper.GetParent((DependencyObject)(object)this);
			_host = (System.Windows.Controls.Canvas?)(object)((parent is System.Windows.Controls.Canvas) ? parent : null);
			if (_host != null)
			{
				((FrameworkElement)_host).SizeChanged += HostResized;
			}
			Reposition();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			if (_host != null)
			{
				((FrameworkElement)_host).SizeChanged -= HostResized;
			}
			_host = null;
		};
		SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			Reposition();
		};
		PreviewMouseDown += (object _, MouseButtonEventArgs _) =>
		{
			BringForward();
		};
		PreviewTouchDown += (object? _, TouchEventArgs _) =>
		{
			BringForward();
		};
	}

	private static void OpenChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
	{
		DockFlyout dockFlyout = (DockFlyout)(object)sender;
		((UIElement)dockFlyout).Visibility = (Visibility)((!(bool)args.NewValue) ? 2 : 0);
		if ((bool)args.NewValue)
		{
			dockFlyout.BringForward();
			dockFlyout.Reposition();
			dockFlyout.Opened?.Invoke(dockFlyout, EventArgs.Empty);
		}
		else
		{
			dockFlyout.Closed?.Invoke(dockFlyout, EventArgs.Empty);
		}
	}

	public void BringForward()
	{
		Panel.SetZIndex((UIElement)(object)this, Interlocked.Increment(ref _front));
	}

	private void HostResized(object sender, SizeChangedEventArgs args)
	{
		Reposition();
	}

	public void Reposition()
	{
		DependencyObject parent = VisualTreeHelper.GetParent((DependencyObject)(object)this);
		System.Windows.Controls.Canvas val = (System.Windows.Controls.Canvas)(object)((parent is System.Windows.Controls.Canvas) ? parent : null);
		if (!IsOpen || val == null || PlacementTarget == null || ((FrameworkElement)val).ActualWidth <= 0.0 || ((FrameworkElement)val).ActualHeight <= 0.0)
		{
			return;
		}
		Point val2 = ((UIElement)PlacementTarget).TranslatePoint(default(Point), (UIElement)(object)val);
		double num;
		if (!(ActualHeight > 0.0))
		{
			Size desiredSize = DesiredSize;
			num = desiredSize.Height;
		}
		else
		{
			num = ActualHeight;
		}
		double num2 = num;
		double num3 = ((ActualWidth > 0.0) ? ActualWidth : Width);
		if (!double.IsFinite(num3) || !double.IsFinite(num2))
		{
			return;
		}
		double max = Math.Max(8.0, ((FrameworkElement)val).ActualWidth - num3 - 8.0);
		PlacementMode val3 = Placement;
		double num4 = ((FrameworkElement)val).ActualHeight - 8.0 - BottomClearance;
		if (FallbackToRight && (int)val3 == 2 && val2.Y + PlacementTarget.ActualHeight + VerticalOffset + num2 > num4)
		{
			val3 = (PlacementMode)4;
		}
		double num5 = Math.Clamp(((int)val3 == 4) ? (val2.X + PlacementTarget.ActualWidth + 8.0) : val2.X, 8.0, max);
		double value;
		if (CenterVertically)
		{
			value = (((FrameworkElement)val).ActualHeight - num2) / 2.0;
		}
		else
		{
			double num6;
			if ((int)val3 == 2)
			{
				num6 = val2.Y + PlacementTarget.ActualHeight + VerticalOffset;
			}
			else
			{
				num6 = (((int)val3 != 4) ? (val2.Y - num2 + VerticalOffset) : (val2.Y + PlacementTarget.ActualHeight - num2));
			}
			value = num6;
		}
		double num7 = Math.Clamp(value, 8.0, Math.Max(8.0, num4 - num2));
		if (System.Windows.Controls.Canvas.GetLeft((UIElement)(object)this) != num5)
		{
			System.Windows.Controls.Canvas.SetLeft((UIElement)(object)this, num5);
		}
		if (System.Windows.Controls.Canvas.GetTop((UIElement)(object)this) != num7)
		{
			System.Windows.Controls.Canvas.SetTop((UIElement)(object)this, num7);
		}
	}

	static DockFlyout()
	{
	}
}
