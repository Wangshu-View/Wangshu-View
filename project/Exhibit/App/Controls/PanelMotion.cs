using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

public static class PanelMotion
{
	[CompilerGenerated]
	private static class _003C_003EO
	{
		public static DependencyPropertyChangedEventHandler _003C0_003E__Enter;
	}

	public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(PanelMotion), new PropertyMetadata((object)false, (PropertyChangedCallback)Changed));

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
		FrameworkElement val = (FrameworkElement)(object)((element is FrameworkElement) ? element : null);
		if (val == null)
		{
			return;
		}
		if ((bool)args.NewValue)
		{
			DependencyPropertyChangedEventHandler val2 = _003C_003EO._003C0_003E__Enter;
			if (val2 == null)
			{
				DependencyPropertyChangedEventHandler val3 = Enter;
				_003C_003EO._003C0_003E__Enter = val3;
				val2 = val3;
			}
			((UIElement)val).IsVisibleChanged += val2;
		}
		else
		{
			DependencyPropertyChangedEventHandler val4 = _003C_003EO._003C0_003E__Enter;
			if (val4 == null)
			{
				DependencyPropertyChangedEventHandler val5 = Enter;
				_003C_003EO._003C0_003E__Enter = val5;
				val4 = val5;
			}
			((UIElement)val).IsVisibleChanged -= val4;
		}
	}

	private static void Enter(object sender, DependencyPropertyChangedEventArgs args)
	{
		if ((bool)args.NewValue && SystemParameters.ClientAreaAnimation && PresentationSettings.Current.InterfaceTransitions)
		{
			TranslateTransform val = (TranslateTransform)(object)(((UIElement)(FrameworkElement)sender).RenderTransform = (Transform)new TranslateTransform());
			((Animatable)val).BeginAnimation(TranslateTransform.YProperty, (AnimationTimeline)new DoubleAnimation(5.0, 0.0, TimeSpan.FromMilliseconds(130L))
			{
				EasingFunction = (IEasingFunction)new CubicEase
				{
					EasingMode = (EasingMode)1
				},
				FillBehavior = (FillBehavior)1
			});
		}
	}

	static PanelMotion()
	{
	}
}
