using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

public sealed class CaptureModeSelector : RangeBase
{
	private sealed class SelectorPeer : RangeBaseAutomationPeer
	{
		public SelectorPeer(CaptureModeSelector owner)
			: base((RangeBase)(object)owner)
		{
		}

		protected override string GetClassNameCore()
		{
			return "CaptureModeSelector";
		}

		protected override AutomationControlType GetAutomationControlTypeCore()
		{
			return (AutomationControlType)15;
		}
	}

	private TranslateTransform? _marker;

	private TouchDevice? _touch;

	private bool _dragging;

	private double _position;

	private double _grabOffset;

	static CaptureModeSelector()
	{
		RangeBase.ValueProperty.OverrideMetadata(typeof(CaptureModeSelector), (PropertyMetadata)new FrameworkPropertyMetadata((object)0.0, (PropertyChangedCallback)null, (CoerceValueCallback)((DependencyObject _, object value) => Math.Clamp(Math.Round((double)value, MidpointRounding.AwayFromZero), 0.0, 2.0))));
	}

	public CaptureModeSelector()
	{
		Minimum = 0.0;
		Maximum = 2.0;
		SmallChange = 1.0;
		LargeChange = 1.0;
		Focusable = true;
		Stylus.SetIsPressAndHoldEnabled((DependencyObject)(object)this, false);
		Stylus.SetIsFlicksEnabled((DependencyObject)(object)this, false);
		SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			MoveMarker(Value, animate: false);
		};
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs e) =>
		{
			if (!(bool)e.NewValue)
			{
				CancelDrag();
			}
		};
		IsEnabledChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (!IsEnabled)
			{
				CancelDrag();
			}
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			CancelDrag();
		};
	}

	public override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		DependencyObject templateChild = GetTemplateChild("PART_Marker");
		FrameworkElement val = (FrameworkElement)(object)((templateChild is FrameworkElement) ? templateChild : null);
		if (val != null)
		{
			_marker = new TranslateTransform();
			((UIElement)val).RenderTransform = (Transform)(object)_marker;
		}
		MoveMarker(Value, animate: false);
	}

	protected override void OnValueChanged(double oldValue, double newValue)
	{
		base.OnValueChanged(oldValue, newValue);
		if (!_dragging)
		{
			MoveMarker(newValue, animate: true);
		}
	}

	private void MoveMarker(double position, bool animate)
	{
		if (_marker != null)
		{
			double num = ActualWidth / 6.0 + Math.Clamp(position, 0.0, 2.0) * ActualWidth / 3.0 - 10.0;
			double x = _marker.X;
			((Animatable)_marker).BeginAnimation(TranslateTransform.XProperty, (AnimationTimeline)null);
			_marker.X = num;
			if (animate && SystemParameters.ClientAreaAnimation && PresentationSettings.Current.InterfaceTransitions)
			{
				((Animatable)_marker).BeginAnimation(TranslateTransform.XProperty, (AnimationTimeline)new DoubleAnimation(x, num, TimeSpan.FromMilliseconds(100L))
				{
					EasingFunction = (IEasingFunction)new QuadraticEase
					{
						EasingMode = (EasingMode)1
					},
					FillBehavior = (FillBehavior)1
				});
			}
		}
	}

	private void BeginDrag(Point point)
	{
		double num = ActualWidth / 6.0 + Value * ActualWidth / 3.0;
		_grabOffset = ((Math.Abs(point.X - num) <= 18.0) ? (point.X - num) : 0.0);
		Follow(point);
	}

	private void Follow(Point point)
	{
		_position = Math.Clamp((point.X - _grabOffset - ActualWidth / 6.0) / Math.Max(1.0, ActualWidth / 3.0), 0.0, 2.0);
		MoveMarker(WithDetent(_position), animate: false);
	}

	private static double WithDetent(double position)
	{
		double num = Math.Round(position, MidpointRounding.AwayFromZero);
		double num2 = position - num;
		double num3 = Math.Abs(num2) / 0.42;
		if (num3 >= 1.0)
		{
			return position;
		}
		double num4 = 1.0 - num3 * num3;
		return num + num2 * (1.0 - 0.7 * num4 * num4);
	}

	private void Commit()
	{
		_dragging = false;
		SetCurrentValue(RangeBase.ValueProperty, (object)Math.Round(_position, MidpointRounding.AwayFromZero));
		MoveMarker(Value, animate: true);
	}

	private void CancelDrag()
	{
		_dragging = false;
		TouchDevice touch = _touch;
		_touch = null;
		if (touch != null)
		{
			ReleaseTouchCapture(touch);
		}
		if (IsMouseCaptured)
		{
			ReleaseMouseCapture();
		}
		MoveMarker(Value, animate: false);
	}

	protected override void OnTouchDown(TouchEventArgs e)
	{
		if (_touch == null && !_dragging)
		{
			Focus();
			_dragging = CaptureTouch(e.TouchDevice);
			if (_dragging)
			{
				_touch = e.TouchDevice;
				BeginDrag(e.GetTouchPoint((IInputElement)(object)this).Position);
			}
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnTouchMove(TouchEventArgs e)
	{
		if (_dragging && e.TouchDevice == _touch)
		{
			Follow(e.GetTouchPoint((IInputElement)(object)this).Position);
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnTouchUp(TouchEventArgs e)
	{
		if (e.TouchDevice == _touch)
		{
			Follow(e.GetTouchPoint((IInputElement)(object)this).Position);
			Commit();
			_touch = null;
			ReleaseTouchCapture(e.TouchDevice);
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnLostTouchCapture(TouchEventArgs e)
	{
		if (e.TouchDevice == _touch)
		{
			CancelDrag();
		}
		base.OnLostTouchCapture(e);
	}

	protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
	{
		if (_touch == null)
		{
			Focus();
			_dragging = CaptureMouse();
			if (_dragging)
			{
				BeginDrag(((MouseEventArgs)e).GetPosition((IInputElement)(object)this));
			}
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		if (_dragging && _touch == null && (int)e.LeftButton == 1)
		{
			Follow(e.GetPosition((IInputElement)(object)this));
		}
	}

	protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
	{
		if (_dragging && _touch == null)
		{
			Follow(((MouseEventArgs)e).GetPosition((IInputElement)(object)this));
			Commit();
			ReleaseMouseCapture();
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnLostMouseCapture(MouseEventArgs e)
	{
		if (_touch == null && _dragging)
		{
			CancelDrag();
		}
		base.OnLostMouseCapture(e);
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		Key key = e.Key;
		double num = ((int)key - 21) switch
		{
			2 => Value - 1.0, 
			4 => Value + 1.0, 
			1 => 0.0, 
			0 => 2.0, 
			_ => double.NaN, 
		};
		if (double.IsNaN(num))
		{
			base.OnKeyDown(e);
			return;
		}
		SetCurrentValue(RangeBase.ValueProperty, (object)Math.Clamp(num, 0.0, 2.0));
		((RoutedEventArgs)e).Handled = true;
	}

	protected override AutomationPeer OnCreateAutomationPeer()
	{
		return (AutomationPeer)(object)new SelectorPeer(this);
	}
}
