using System;
using System.Globalization;
using System.Windows.Data;

namespace Exhibit.App.Controls;

public sealed class PopupHeightConverter : IValueConverter, IMultiValueConverter
{
	public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
	{
		return (!(value is double num) || !double.IsFinite(num) || !(num > 0.0)) ? 400.0 : ((parameter as string == "album") ? Math.Max(120.0, num - 78.0) : Math.Clamp(num - 140.0, 120.0, 560.0));
	}

	public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
	{
		throw new NotSupportedException();
	}

	public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
	{
		if (values != null && values.Length == 2 && values[0] is double num && values[1] is double num2 && double.IsFinite(num) && num > 0.0)
		{
			return Math.Max(120.0, num - ((double.IsFinite(num2) && num2 > 0.0) ? num2 : 56.0) - 22.0);
		}
		return 400.0;
	}

	public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
	{
		throw new NotSupportedException();
	}
}
