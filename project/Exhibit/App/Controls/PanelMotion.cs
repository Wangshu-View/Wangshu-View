using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

/// <summary>One-shot entrance on floating surfaces, never on the video/canvas.</summary>
public static class PanelMotion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(PanelMotion), new PropertyMetadata(false, Changed));
    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);
    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not FrameworkElement surface) return;
        if ((bool)args.NewValue) surface.IsVisibleChanged += Enter; else surface.IsVisibleChanged -= Enter;
    }
    private static void Enter(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!(bool)args.NewValue || !SystemParameters.ClientAreaAnimation || !PresentationSettings.Current.InterfaceTransitions) return;
        var surface = (FrameworkElement)sender;
        var shift = new TranslateTransform(); surface.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }
}
