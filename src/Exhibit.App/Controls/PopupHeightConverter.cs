using System.Globalization;
using System.Windows.Data;
namespace Exhibit.App.Controls;
public sealed class PopupHeightConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture) =>
        value is double height && double.IsFinite(height) && height>0
            ? parameter as string=="album"?Math.Max(120,height-78):Math.Clamp(height-140,120,560) : 400d;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => throw new NotSupportedException();
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
        if(values is [double height,double dockHeight]&&double.IsFinite(height)&&height>0)
            return Math.Max(120,height-(double.IsFinite(dockHeight)&&dockHeight>0?dockHeight:56)-22);
        return 400d;
    }
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
