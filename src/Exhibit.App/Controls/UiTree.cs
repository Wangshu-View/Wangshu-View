using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Exhibit.App.Controls;

internal static class UiTree
{
    internal static bool Contains(DependencyObject ancestor,DependencyObject? source)
    {
        for(var current=source;current is not null;current=Parent(current))if(ReferenceEquals(ancestor,current))return true;
        return false;
    }
    internal static DependencyObject? Parent(DependencyObject item)
    {
        var visual=item is Visual or Visual3D?VisualTreeHelper.GetParent(item):null;
        if(visual is not null)return visual;
        if(item is ContentElement content&&ContentOperations.GetParent(content) is { } parent)return parent;
        return LogicalTreeHelper.GetParent(item)??(item as FrameworkElement)?.TemplatedParent;
    }
}
