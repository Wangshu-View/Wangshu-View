using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;

namespace Exhibit.App.Startup;

/// <summary>
/// 启动卡片。始终在主 UI 线程创建和关闭（不再另起 STA 线程）：
/// WPF 的 ResourceDictionary 不是线程安全的，跨线程同时解析应用级主题资源会随机破坏资源字典，
/// 这是此前首次启动概率出现 XamlParseException、主窗口无法打开的根因。
/// </summary>
internal sealed class StartupSplash : IDisposable
{
	private readonly TaskCompletionSource _minimumDisplay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	private Window? _window;

	private bool _disposed;

	internal Task MinimumDisplay => _minimumDisplay.Task;

	private StartupSplash()
	{
	}

	internal static StartupSplash Start(string themeId)
	{
		StartupSplash startupSplash = new StartupSplash();
		try
		{
			StartupCard startupCard = new StartupCard(ThemeManager.StartupBrushes(themeId));
			startupCard.SetFrame(0.0);
			Window window = new Window
			{
				Title = "望舒展台 · 启动中",
				Content = startupCard,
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
			window.Closed += (object? _, EventArgs _) =>
			{
				startupSplash._window = null;
			};
			startupSplash._window = window;
			window.Show();
			long showAt = Stopwatch.GetTimestamp();
			StartupTimingJournal.RecordDuration("启动卡片可见", null, showAt);
			startupCard.Play(keepLightTurning: true, () =>
			{
				StartupTimingJournal.Record("启动动画完整播放", showAt);
				startupSplash._minimumDisplay.TrySetResult();
			});
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-card", error);
			startupSplash._minimumDisplay.TrySetResult();
		}
		return startupSplash;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_minimumDisplay.TrySetResult();
		try
		{
			Window? window = _window;
			_window = null;
			window?.Close();
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-card-close", error);
		}
	}
}
