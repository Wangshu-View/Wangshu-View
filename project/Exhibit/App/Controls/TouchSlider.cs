using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Exhibit.App.Controls;

public sealed class TouchSlider : Slider
{
	private TouchDevice? _contact;

	private double _grabOffset;

	protected override void OnPreviewTouchDown(TouchEventArgs e)
	{
		base.OnPreviewTouchDown(e);
		if (((RoutedEventArgs)e).Handled)
		{
			return;
		}
		object obj = ((FrameworkTemplate)Template).FindName("PART_Track", (FrameworkElement)(object)this);
		Track val = (Track)((obj is Track) ? obj : null);
		if (val != null)
		{
			((RoutedEventArgs)e).Handled = true;
			if (_contact == null && e.TouchDevice.Capture((IInputElement)(object)this))
			{
				_contact = e.TouchDevice;
				Point position = e.GetTouchPoint((IInputElement)(object)val).Position;
				Thumb thumb = val.Thumb;
				Point val2 = ((UIElement)thumb).TranslatePoint(new Point(((FrameworkElement)thumb).ActualWidth / 2.0, ((FrameworkElement)thumb).ActualHeight / 2.0), (UIElement)(object)val);
				_grabOffset = ((Math.Abs(position.X - val2.X) <= ((FrameworkElement)thumb).ActualWidth / 2.0) ? (position.X - val2.X) : 0.0);
				((UIElement)thumb).RaiseEvent((RoutedEventArgs)new DragStartedEventArgs(_grabOffset, 0.0)
				{
					RoutedEvent = Thumb.DragStartedEvent
				});
				UpdateValue(val, position);
			}
		}
	}

	protected override void OnPreviewTouchMove(TouchEventArgs e)
	{
		base.OnPreviewTouchMove(e);
		if (e.TouchDevice == _contact)
		{
			((RoutedEventArgs)e).Handled = true;
			object obj = ((FrameworkTemplate)Template).FindName("PART_Track", (FrameworkElement)(object)this);
			Track val = (Track)((obj is Track) ? obj : null);
			if (val != null)
			{
				UpdateValue(val, e.GetTouchPoint((IInputElement)(object)val).Position);
			}
		}
	}

	private void UpdateValue(Track track, Point point)
	{
		double num = ((FrameworkElement)track).ActualWidth - ((FrameworkElement)track.Thumb).ActualWidth;
		if (!(num <= 0.0))
		{
			double num2 = Math.Clamp((point.X - _grabOffset - ((FrameworkElement)track.Thumb).ActualWidth / 2.0) / num, 0.0, 1.0);
			if (IsDirectionReversed)
			{
				num2 = 1.0 - num2;
			}
			double num3 = Minimum + num2 * (Maximum - Minimum);
			if (IsSnapToTickEnabled && TickFrequency > 0.0)
			{
				num3 = Minimum + Math.Round((num3 - Minimum) / TickFrequency) * TickFrequency;
			}
			SetCurrentValue(RangeBase.ValueProperty, (object)Math.Clamp(num3, Minimum, Maximum));
		}
	}

	protected override void OnPreviewTouchUp(TouchEventArgs e)
	{
		base.OnPreviewTouchUp(e);
		if (e.TouchDevice == _contact)
		{
			((RoutedEventArgs)e).Handled = true;
			e.TouchDevice.Capture((IInputElement)null);
		}
	}

	protected override void OnLostTouchCapture(TouchEventArgs e)
	{
		base.OnLostTouchCapture(e);
		if (e.TouchDevice == _contact)
		{
			_contact = null;
			object obj = ((FrameworkTemplate)Template).FindName("PART_Track", (FrameworkElement)(object)this);
			Track val = (Track)((obj is Track) ? obj : null);
			if (val != null)
			{
				((UIElement)val.Thumb).RaiseEvent((RoutedEventArgs)new DragCompletedEventArgs(0.0, 0.0, false)
				{
					RoutedEvent = Thumb.DragCompletedEvent
				});
			}
		}
	}
}
