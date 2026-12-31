using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

public partial class WaitingCameraView : UserControl
{
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    private Window? _window;

    public WaitingCameraView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Lighthouse.SetLight(_clock.Elapsed.TotalSeconds / 3);
        IsVisibleChanged += (_, _) => UpdateAnimation();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null) _window.StateChanged += WindowStateChanged;
            UpdateAnimation();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= WindowStateChanged;
            _window = null;
            _timer.Stop();
            _clock.Stop();
        };
    }

    private void WindowStateChanged(object? sender, EventArgs e) => UpdateAnimation();

    private void UpdateAnimation()
    {
        if (IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized && SystemParameters.ClientAreaAnimation)
        {
            _clock.Start();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _clock.Stop();
        }
    }
}
