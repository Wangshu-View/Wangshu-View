using System.Windows;
using System.Windows.Controls;
namespace Exhibit.App.Controls;
public sealed class ToolButton : Button
{
    public ToolButton()
    { System.Windows.Input.Stylus.SetIsPressAndHoldEnabled(this,false);System.Windows.Input.Stylus.SetIsFlicksEnabled(this,false); }
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(ToolButton), new PropertyMetadata(""));
    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(ToolButton), new PropertyMetadata(false));
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
}
