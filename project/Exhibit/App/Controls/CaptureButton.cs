using System.Windows;
using System.Windows.Controls;

namespace Exhibit.App.Controls;

public sealed class CaptureButton : Button
{
	public static readonly DependencyProperty IsRunningProperty = DependencyProperty.Register("IsRunning", typeof(bool), typeof(CaptureButton), new PropertyMetadata((object)false));

	public bool IsRunning
	{
		get
		{
			return (bool)GetValue(IsRunningProperty);
		}
		set
		{
			SetValue(IsRunningProperty, (object)value);
		}
	}

	static CaptureButton()
	{
	}
}
