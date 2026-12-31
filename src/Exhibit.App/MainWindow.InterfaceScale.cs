using System.Windows;
using System.Windows.Media;
using Exhibit.App.Preferences;

namespace Exhibit.App;

public partial class MainWindow
{
    // Keep the three bottom docks separated and the taller flyouts reachable.
    private const double MinimumInterfaceWidth = 820;
    private const double MinimumInterfaceHeight = 440;
    private readonly ScaleTransform _interfaceTransform = new();
    private int? _interfaceScalePreview;

    private void InitializeInterfaceScale()
    {
        InterfaceLayer.LayoutTransform = _interfaceTransform;
        PresentationSettings.Changed += ApplyInterfaceScale;
        Closed += (_, _) => PresentationSettings.Changed -= ApplyInterfaceScale;
        Loaded += (_, _) => ApplyInterfaceScale();
        HostLayout.SizeChanged += (_, e) => ApplyInterfaceScale(VisualTreeHelper.GetDpi(HostLayout), e.NewSize);
        DpiChanged += (_, e) => ApplyInterfaceScale(e.NewDpi, HostLayout.RenderSize);
        ApplyInterfaceScale();
    }

    private void ApplyInterfaceScale() => ApplyInterfaceScale(VisualTreeHelper.GetDpi(HostLayout), HostLayout.RenderSize);

    internal void PreviewInterfaceScale(int? percent)
    {
        if (_interfaceScalePreview == percent) return;
        _interfaceScalePreview = percent;
        ApplyInterfaceScale();
    }

    private void ApplyInterfaceScale(DpiScale dpi, Size available)
    {
        var percent = _interfaceScalePreview ?? PresentationSettings.Current.MainInterfacePercent;
        var factor = InterfaceLayoutFactor(percent, dpi.DpiScaleX, available);
        if (Math.Abs(_interfaceTransform.ScaleX - factor) < .0001) return;
        _interfaceTransform.ScaleX = _interfaceTransform.ScaleY = factor;
    }

    private static double InterfaceLayoutFactor(int percent, double monitorScale, Size available)
    {
        // WPF already scales its layout units by the monitor DPI before rendering.
        var factor = percent / (100 * monitorScale);
        if (available.Width > 0) factor = Math.Min(factor, available.Width / MinimumInterfaceWidth);
        if (available.Height > 0) factor = Math.Min(factor, available.Height / MinimumInterfaceHeight);
        return factor;
    }
}
