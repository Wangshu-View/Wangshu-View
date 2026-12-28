using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;

namespace Exhibit.App.Startup;

internal sealed class StartupSplash : IDisposable
{
	private readonly string _themeId;

	private readonly TaskCompletionSource _minimumDisplay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	private Dispatcher? _dispatcher;

	private Window? _window;

	private int _closing;

	internal Task MinimumDisplay => _minimumDisplay.Task;

	private bool IsClosing => Volatile.Read(ref _closing) != 0;

	private StartupSplash(string themeId)
	{
		_themeId = themeId;
	}

	internal static StartupSplash Start(string themeId)
	{
		StartupSplash startupSplash = new StartupSplash(themeId);
		Thread thread = new Thread(startupSplash.ShowOnDispatcher);
		thread.IsBackground = true;
		thread.Priority = ThreadPriority.BelowNormal;
		thread.Name = "Wangshu startup card";
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		return startupSplash;
	}

	private void ShowOnDispatcher()
	{
		Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
		Volatile.Write(ref _dispatcher, dispatcher);
		try
		{
			if (IsClosing)
			{
				return;
			}
			StartupCard startupCard = new StartupCard(ThemeManager.StartupBrushes(_themeId));
			startupCard.SetFrame(0.0);
			if (IsClosing)
			{
				return;
			}
			_window = new Window
			{
				Title = "望舒展台 · 启动中",
				Content = startupCard,
				SizeToContent = (SizeToContent)3,
				WindowStartupLocation = (WindowStartupLocation)1,
				WindowStyle = (WindowStyle)0,
				ResizeMode = (ResizeMode)0,
				AllowsTransparency = true,
				Background = (Brush)(object)Brushes.Transparent,
				ShowInTaskbar = false,
				ShowActivated = false,
				IsHitTestVisible = false
			};
			_window.Closed += (object? _, EventArgs _) =>
			{
				_window = null;
				dispatcher.BeginInvokeShutdown((DispatcherPriority)10);
			};
			if (IsClosing)
			{
				return;
			}
			_window.Show();
			if (!IsClosing)
			{
				long showAt = Stopwatch.GetTimestamp();
				StartupTimingJournal.RecordDuration("启动卡片可见", null, showAt);
				startupCard.Play(keepLightTurning: true, () =>
				{
					StartupTimingJournal.Record("启动动画完整播放", showAt);
					_minimumDisplay.TrySetResult();
				});
				Dispatcher.Run();
			}
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-card", error);
		}
		finally
		{
			_minimumDisplay.TrySetResult();
			Window? window = _window;
			if (window != null)
			{
				window.Close();
			}
			if (!dispatcher.HasShutdownStarted)
			{
				dispatcher.InvokeShutdown();
			}
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _closing, 1) != 0)
		{
			return;
		}
		Dispatcher dispatcher = Volatile.Read(ref _dispatcher);
		if (dispatcher == null || dispatcher.HasShutdownStarted)
		{
			return;
		}
		dispatcher.BeginInvoke((DispatcherPriority)10, (Delegate)(Action)(() =>
		{
			Window? window = _window;
			if (window != null)
			{
				window.Close();
			}
			dispatcher.BeginInvokeShutdown((DispatcherPriority)10);
		}));
	}
}
