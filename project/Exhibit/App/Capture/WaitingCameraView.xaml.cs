using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

public partial class WaitingCameraView : UserControl, IComponentConnector
{
	private readonly Stopwatch _clock = new Stopwatch();

	private readonly DispatcherTimer _timer = new DispatcherTimer((DispatcherPriority)4)
	{
		Interval = TimeSpan.FromMilliseconds(50L)
	};

	private Window? _window;

	public WaitingCameraView()
	{
		InitializeComponent();
		_timer.Tick += (object? _, EventArgs _) =>
		{
			Lighthouse.SetLight(_clock.Elapsed.TotalSeconds / 3.0);
		};
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			UpdateAnimation();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			_window = Window.GetWindow((DependencyObject)(object)this);
			if (_window != null)
			{
				_window.StateChanged += WindowStateChanged;
			}
			UpdateAnimation();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			if (_window != null)
			{
				_window.StateChanged -= WindowStateChanged;
			}
			_window = null;
			_timer.Stop();
			_clock.Stop();
		};
	}

	private void WindowStateChanged(object? sender, EventArgs e)
	{
		UpdateAnimation();
	}

	private void UpdateAnimation()
	{
		if (IsLoaded && IsVisible)
		{
			Window? window = _window;
			if ((window == null || (int)window.WindowState != 1) && SystemParameters.ClientAreaAnimation)
			{
				_clock.Start();
				_timer.Start();
				return;
			}
		}
		_timer.Stop();
		_clock.Stop();
	}
}
