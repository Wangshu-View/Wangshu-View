using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Exhibit.App.Controls;

public sealed class ToolButton : Button
{
	public static readonly DependencyProperty IconProperty = DependencyProperty.Register("Icon", typeof(string), typeof(ToolButton), new PropertyMetadata((object)""));

	public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register("IsActive", typeof(bool), typeof(ToolButton), new PropertyMetadata((object)false));

	public string Icon
	{
		get
		{
			return (string)GetValue(IconProperty);
		}
		set
		{
			SetValue(IconProperty, (object)value);
		}
	}

	public bool IsActive
	{
		get
		{
			return (bool)GetValue(IsActiveProperty);
		}
		set
		{
			SetValue(IsActiveProperty, (object)value);
		}
	}

	public ToolButton()
	{
		Stylus.SetIsPressAndHoldEnabled((DependencyObject)(object)this, false);
		Stylus.SetIsFlicksEnabled((DependencyObject)(object)this, false);
	}

	static ToolButton()
	{
	}
}
