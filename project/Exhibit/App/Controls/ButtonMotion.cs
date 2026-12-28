using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

public static class ButtonMotion
{
	[CompilerGenerated]
	private static class _003C_003EO
	{
		public static RoutedEventHandler _003C0_003E__Attach;

		public static RoutedEventHandler _003C1_003E__Detach;

		public static EventHandler<TouchEventArgs> _003C2_003E__DirectDown;

		public static StylusDownEventHandler _003C3_003E__DirectDown;

		public static MouseButtonEventHandler _003C4_003E__MouseDown;

		public static KeyEventHandler _003C5_003E__KeyboardDown;

		public static EventHandler _003C6_003E__React;
	}

	private static readonly DependencyProperty DirectPressProperty = DependencyProperty.RegisterAttached("DirectPress", typeof(bool), typeof(ButtonMotion), new PropertyMetadata((object)false));

	private static readonly DependencyPropertyDescriptor Pressed = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));

	public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ButtonMotion), new PropertyMetadata((object)false, (PropertyChangedCallback)Changed));

	public static bool GetEnabled(DependencyObject element)
	{
		return (bool)element.GetValue(EnabledProperty);
	}

	public static void SetEnabled(DependencyObject element, bool value)
	{
		element.SetValue(EnabledProperty, (object)value);
	}

	private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
	{
		ButtonBase val = (ButtonBase)(object)((element is ButtonBase) ? element : null);
		if (val == null)
		{
			return;
		}
		if ((bool)args.NewValue)
		{
			RoutedEventHandler val2 = _003C_003EO._003C0_003E__Attach;
			if (val2 == null)
			{
				RoutedEventHandler val3 = Attach;
				_003C_003EO._003C0_003E__Attach = val3;
				val2 = val3;
			}
			((FrameworkElement)val).Loaded += val2;
			RoutedEventHandler val4 = _003C_003EO._003C1_003E__Detach;
			if (val4 == null)
			{
				RoutedEventHandler val5 = Detach;
				_003C_003EO._003C1_003E__Detach = val5;
				val4 = val5;
			}
			((FrameworkElement)val).Unloaded += val4;
			if (((FrameworkElement)val).IsLoaded)
			{
				Attach(val, new RoutedEventArgs());
			}
		}
		else
		{
			RoutedEventHandler val6 = _003C_003EO._003C0_003E__Attach;
			if (val6 == null)
			{
				RoutedEventHandler val7 = Attach;
				_003C_003EO._003C0_003E__Attach = val7;
				val6 = val7;
			}
			((FrameworkElement)val).Loaded -= val6;
			RoutedEventHandler val8 = _003C_003EO._003C1_003E__Detach;
			if (val8 == null)
			{
				RoutedEventHandler val9 = Detach;
				_003C_003EO._003C1_003E__Detach = val9;
				val8 = val9;
			}
			((FrameworkElement)val).Unloaded -= val8;
			Detach(val, new RoutedEventArgs());
		}
	}

	private static void Attach(object sender, RoutedEventArgs args)
	{
		ButtonBase val = (ButtonBase)sender;
		((UIElement)val).RenderTransformOrigin = new Point(0.5, 0.5);
		((UIElement)val).RenderTransform = (Transform)new ScaleTransform(1.0, 1.0);
		((UIElement)val).PreviewTouchDown += DirectDown;
		StylusDownEventHandler val2 = _003C_003EO._003C3_003E__DirectDown;
		if (val2 == null)
		{
			StylusDownEventHandler val3 = DirectDown;
			_003C_003EO._003C3_003E__DirectDown = val3;
			val2 = val3;
		}
		((UIElement)val).PreviewStylusDown += val2;
		MouseButtonEventHandler val4 = _003C_003EO._003C4_003E__MouseDown;
		if (val4 == null)
		{
			MouseButtonEventHandler val5 = MouseDown;
			_003C_003EO._003C4_003E__MouseDown = val5;
			val4 = val5;
		}
		((UIElement)val).PreviewMouseDown += val4;
		KeyEventHandler val6 = _003C_003EO._003C5_003E__KeyboardDown;
		if (val6 == null)
		{
			KeyEventHandler val7 = KeyboardDown;
			_003C_003EO._003C5_003E__KeyboardDown = val7;
			val6 = val7;
		}
		((UIElement)val).PreviewKeyDown += val6;
		((PropertyDescriptor)(object)Pressed).RemoveValueChanged((object)val, (EventHandler)React);
		((PropertyDescriptor)(object)Pressed).AddValueChanged((object)val, (EventHandler)React);
	}

	private static void Detach(object sender, RoutedEventArgs args)
	{
		ButtonBase val = (ButtonBase)sender;
		((UIElement)val).PreviewTouchDown -= DirectDown;
		StylusDownEventHandler val2 = _003C_003EO._003C3_003E__DirectDown;
		if (val2 == null)
		{
			StylusDownEventHandler val3 = DirectDown;
			_003C_003EO._003C3_003E__DirectDown = val3;
			val2 = val3;
		}
		((UIElement)val).PreviewStylusDown -= val2;
		MouseButtonEventHandler val4 = _003C_003EO._003C4_003E__MouseDown;
		if (val4 == null)
		{
			MouseButtonEventHandler val5 = MouseDown;
			_003C_003EO._003C4_003E__MouseDown = val5;
			val4 = val5;
		}
		((UIElement)val).PreviewMouseDown -= val4;
		KeyEventHandler val6 = _003C_003EO._003C5_003E__KeyboardDown;
		if (val6 == null)
		{
			KeyEventHandler val7 = KeyboardDown;
			_003C_003EO._003C5_003E__KeyboardDown = val7;
			val6 = val7;
		}
		((UIElement)val).PreviewKeyDown -= val6;
		((PropertyDescriptor)(object)Pressed).RemoveValueChanged((object)val, (EventHandler)React);
	}

	private static void DirectDown(object? sender, RoutedEventArgs e)
	{
		ButtonBase val = (ButtonBase)((sender is ButtonBase) ? sender : null);
		if (val != null)
		{
			((DependencyObject)val).SetValue(DirectPressProperty, (object)true);
			Transform renderTransform = ((UIElement)val).RenderTransform;
			ScaleTransform val2 = (ScaleTransform)(object)((renderTransform is ScaleTransform) ? renderTransform : null);
			if (val2 != null && ((Animatable)renderTransform).HasAnimatedProperties)
			{
				((Animatable)val2).BeginAnimation(ScaleTransform.ScaleXProperty, (AnimationTimeline)null);
				((Animatable)val2).BeginAnimation(ScaleTransform.ScaleYProperty, (AnimationTimeline)null);
			}
		}
	}

	private static void MouseDown(object sender, MouseButtonEventArgs e)
	{
		ButtonBase val = (ButtonBase)sender;
		if (((MouseEventArgs)e).StylusDevice != null || ((UIElement)val).AreAnyTouchesOver)
		{
			DirectDown(sender, (RoutedEventArgs)(object)e);
		}
		else
		{
			((DependencyObject)val).ClearValue(DirectPressProperty);
		}
	}

	private static void KeyboardDown(object sender, KeyEventArgs e)
	{
		((DependencyObject)(ButtonBase)sender).ClearValue(DirectPressProperty);
	}

	private static void React(object? sender, EventArgs args)
	{
		ButtonBase val = (ButtonBase)((sender is ButtonBase) ? sender : null);
		if (val == null)
		{
			return;
		}
		Transform renderTransform = ((UIElement)val).RenderTransform;
		ScaleTransform val2 = (ScaleTransform)(object)((renderTransform is ScaleTransform) ? renderTransform : null);
		if (val2 == null)
		{
			return;
		}
		if ((bool)((DependencyObject)val).GetValue(DirectPressProperty) || !SystemParameters.ClientAreaAnimation || !PresentationSettings.Current.InterfaceTransitions)
		{
			if (((Animatable)val2).HasAnimatedProperties)
			{
				((Animatable)val2).BeginAnimation(ScaleTransform.ScaleXProperty, (AnimationTimeline)null);
				((Animatable)val2).BeginAnimation(ScaleTransform.ScaleYProperty, (AnimationTimeline)null);
			}
		}
		else
		{
			DoubleAnimation val3 = new DoubleAnimation(val.IsPressed ? 0.96 : 1.0, TimeSpan.FromMilliseconds((long)(val.IsPressed ? 55 : 100)))
			{
				EasingFunction = (IEasingFunction)new QuadraticEase
				{
					EasingMode = (EasingMode)1
				},
				FillBehavior = (FillBehavior)(val.IsPressed ? 0 : 1)
			};
			((Animatable)val2).BeginAnimation(ScaleTransform.ScaleXProperty, (AnimationTimeline)(object)val3);
			((Animatable)val2).BeginAnimation(ScaleTransform.ScaleYProperty, (AnimationTimeline)(object)val3);
		}
	}

	static ButtonMotion()
	{
	}
}
