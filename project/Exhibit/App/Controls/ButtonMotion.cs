using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

/// <summary>Mouse and keyboard press feedback. Direct input uses the template's immediate pressed color.</summary>
public static class ButtonMotion
{
    private static readonly DependencyProperty DirectPressProperty =
        DependencyProperty.RegisterAttached("DirectPress", typeof(bool), typeof(ButtonMotion), new PropertyMetadata(false));
    private static readonly DependencyPropertyDescriptor Pressed = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(ButtonMotion), new PropertyMetadata(false, Changed));
    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);
    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ButtonBase button) return;
        if ((bool)args.NewValue)
        {
            button.Loaded += Attach; button.Unloaded += Detach;
            if (button.IsLoaded) Attach(button, new RoutedEventArgs());
        }
        else
        {
            button.Loaded -= Attach; button.Unloaded -= Detach; Detach(button, new RoutedEventArgs());
        }
    }
    private static void Attach(object sender, RoutedEventArgs args)
    {
        var button = (ButtonBase)sender;
        button.RenderTransformOrigin = new Point(.5, .5);
        button.RenderTransform = new ScaleTransform(1, 1);
        button.PreviewTouchDown += DirectDown;
        button.PreviewStylusDown += DirectDown;
        button.PreviewMouseDown += MouseDown;
        button.PreviewKeyDown += KeyboardDown;
        Pressed.RemoveValueChanged(button, React); Pressed.AddValueChanged(button, React);
    }
    private static void Detach(object sender, RoutedEventArgs args)
    {
        var button = (ButtonBase)sender;
        button.PreviewTouchDown -= DirectDown;
        button.PreviewStylusDown -= DirectDown;
        button.PreviewMouseDown -= MouseDown;
        button.PreviewKeyDown -= KeyboardDown;
        Pressed.RemoveValueChanged(button, React);
    }
    private static void DirectDown(object? sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button) return;
        button.SetValue(DirectPressProperty, true);
        if (button.RenderTransform is not ScaleTransform { HasAnimatedProperties: true } scale) return;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }
    private static void MouseDown(object sender, MouseButtonEventArgs e)
    {
        var button = (ButtonBase)sender;
        if (e.StylusDevice is not null || button.AreAnyTouchesOver) DirectDown(sender, e);
        else button.ClearValue(DirectPressProperty);
    }
    private static void KeyboardDown(object sender, KeyEventArgs e) => ((ButtonBase)sender).ClearValue(DirectPressProperty);
    private static void React(object? sender, EventArgs args)
    {
        if (sender is not ButtonBase button || button.RenderTransform is not ScaleTransform scale) return;
        if ((bool)button.GetValue(DirectPressProperty) || !SystemParameters.ClientAreaAnimation ||
            !PresentationSettings.Current.InterfaceTransitions)
        {
            if (scale.HasAnimatedProperties)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
            return;
        }
        var animation = new DoubleAnimation(button.IsPressed ? .96 : 1, TimeSpan.FromMilliseconds(button.IsPressed ? 55 : 100))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = button.IsPressed ? FillBehavior.HoldEnd : FillBehavior.Stop
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}
