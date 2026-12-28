using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Exhibit.App.Controls;

internal static class UiTree
{
	internal static bool Contains(DependencyObject ancestor, DependencyObject? source)
	{
		for (DependencyObject val = source; val != null; val = Parent(val))
		{
			if (ancestor == val)
			{
				return true;
			}
		}
		return false;
	}

	internal static DependencyObject? Parent(DependencyObject item)
	{
		bool flag = ((item is Visual || item is Visual3D) ? true : false);
		DependencyObject val = (flag ? VisualTreeHelper.GetParent(item) : null);
		if (val != null)
		{
			return val;
		}
		ContentElement val2 = (ContentElement)(object)((item is ContentElement) ? item : null);
		if (val2 != null)
		{
			DependencyObject parent = ContentOperations.GetParent(val2);
			if (parent != null)
			{
				return parent;
			}
		}
		DependencyObject val3 = LogicalTreeHelper.GetParent(item);
		if (val3 == null)
		{
			DependencyObject obj = ((item is FrameworkElement) ? item : null);
			if (obj == null)
			{
				return null;
			}
			val3 = ((FrameworkElement)obj).TemplatedParent;
		}
		return val3;
	}
}
