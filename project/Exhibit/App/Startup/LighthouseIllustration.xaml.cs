using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Exhibit.App.Startup;

public partial class LighthouseIllustration : UserControl, IComponentConnector
{
	public LighthouseIllustration()
	{
		InitializeComponent();
		SetLight(0.5);
	}

	internal void SetLight(double phase)
	{
		double num = 0.0 - Math.Cos(phase * Math.PI * 2.0);
		BeamSweep.ScaleX = num;
		((UIElement)LighthouseBeam).Opacity = 0.12 + 0.1 * Math.Abs(num);
	}
}
