using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;

namespace Exhibit.App.Startup;

/// <summary>An independently rendered card that can complete its first sequence while the main window loads.</summary>
internal sealed class StartupSplash : IDisposable
{
    private readonly string _themeId;
    private readonly TaskCompletionSource _minimumDisplay = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Dispatcher? _dispatcher;
    private Window? _window;
    private int _closing;

    private StartupSplash(string themeId) => _themeId = themeId;
    internal Task MinimumDisplay => _minimumDisplay.Task;

    internal static StartupSplash Start(string themeId)
    {
        var splash = new StartupSplash(themeId);
        var thread = new Thread(splash.ShowOnDispatcher)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Wangshu startup card"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return splash;
    }

    private bool IsClosing => Volatile.Read(ref _closing) != 0;

    private void ShowOnDispatcher()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        Volatile.Write(ref _dispatcher, dispatcher);
        try
        {
            if (IsClosing) return;
            var card = new StartupCard(ThemeManager.StartupBrushes(_themeId));
            card.SetFrame(0);
            if (IsClosing) return;

            _window = new Window
            {
                Title = "望舒展台 · 启动中",
                Content = card,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                IsHitTestVisible = false
            };
            _window.Closed += (_, _) =>
            {
                _window = null;
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            };
            if (IsClosing) return;
            _window.Show();
            if (IsClosing) return;
            var showAt = Stopwatch.GetTimestamp();
            StartupTimingJournal.RecordDuration("启动卡片可见", null, showAt);
            card.Play(keepLightTurning: true, minimumShown: () =>
            {
                StartupTimingJournal.Record("启动动画完整播放", showAt);
                _minimumDisplay.TrySetResult();
            });
            Dispatcher.Run();
        }
        catch (Exception error)
        {
            // A decorative window must never prevent the main UI from opening.
            CrashJournal.Write("startup-card", error);
        }
        finally
        {
            // If the decorative window fails, the application can still start.
            _minimumDisplay.TrySetResult();
            _window?.Close();
            if (!dispatcher.HasShutdownStarted) dispatcher.InvokeShutdown();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        var dispatcher = Volatile.Read(ref _dispatcher);
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            _window?.Close();
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        }));
    }
}
