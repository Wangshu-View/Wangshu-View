using System.Windows;
using System.Windows.Controls;
namespace Exhibit.App.Controls;
public sealed class CaptureButton : Button
{
    public static readonly DependencyProperty IsRunningProperty=DependencyProperty.Register(nameof(IsRunning),typeof(bool),typeof(CaptureButton),new PropertyMetadata(false));
    public bool IsRunning {get=>(bool)GetValue(IsRunningProperty);set=>SetValue(IsRunningProperty,value);}
}
