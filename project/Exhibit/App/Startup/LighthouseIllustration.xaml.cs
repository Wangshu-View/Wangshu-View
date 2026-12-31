using System.Windows.Controls;

namespace Exhibit.App.Startup;

public partial class LighthouseIllustration : UserControl
{
    public LighthouseIllustration()
    {
        InitializeComponent();
        SetLight(.5);
    }

    internal void SetLight(double phase)
    {
        var direction = -Math.Cos(phase * Math.PI * 2);
        BeamSweep.ScaleX = direction;
        LighthouseBeam.Opacity = .12 + .10 * Math.Abs(direction);
    }
}
