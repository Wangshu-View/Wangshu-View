using System.Windows;
namespace Exhibit.App.Controls;
public static class ButtonGlyph
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(ButtonGlyph), new PropertyMetadata(""));
    public static string GetIcon(DependencyObject target) => (string)target.GetValue(IconProperty);
    public static void SetIcon(DependencyObject target, string value) => target.SetValue(IconProperty, value);
}
