using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Exhibit.App.Assistant;

internal sealed class ClassroomAssistant : IDisposable
{
	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly Channel<string> _events = Channel.CreateBounded<string>(16);

	private volatile DeckHid? _hid;

	private volatile AssistantOptions _options = AssistantConfig.Load();

	private volatile string _cache = "预加载关闭";

	private volatile string _conflict = "未启用";

	private long _opened;

	private long _reports;

	private readonly DeckButtons _buttons = new DeckButtons();

	private DateTime _started = DateTime.Now;

	private readonly HashSet<int> _handled = new HashSet<int>();

	private bool _launchDeclined;

	private long _lastLaunch = -10000L;

	private readonly int _sessionId = Process.GetCurrentProcess().SessionId;

	private bool _wasConnected;

	private DateTime _trigger;

	internal static int Run()
	{
		bool createdNew;
		using Mutex mutex = new Mutex(initiallyOwned: true, "Local\\" + AssistantConfig.Id + ".assistant", out createdNew);
		if (!createdNew)
		{
			return 0;
		}
		try
		{
			using ClassroomAssistant classroomAssistant = new ClassroomAssistant();
			classroomAssistant.RunAsync().GetAwaiter().GetResult();
			return 0;
		}
		finally
		{
			mutex.ReleaseMutex();
		}
	}

	public void Dispose()
	{
		_stop.Cancel();
		_hid?.Dispose();
		_stop.Dispose();
	}

	private async Task RunAsync()
	{
		CancellationToken stop = _stop.Token;
		Apply();
		Task server = AssistantConfig.Serve(".control", Handle, stop);
		Task input = DispatchEvents(stop);
		try
		{
			while (!stop.IsCancellationRequested)
			{
				if (_options.Listen && _options.Suppress)
				{
					CheckConflict();
				}
				await Task.Delay(1000, stop);
			}
		}
		catch (OperationCanceledException)
		{
		}
		finally
		{
			_hid?.Dispose();
			InlineArray2<Task> buffer = default;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<Task>, Task>(ref buffer, 0) = server;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<Task>, Task>(ref buffer, 1) = input;
			await Task.WhenAll(_003CPrivateImplementationDetails_003E.InlineArrayAsReadOnlySpan<InlineArray2<Task>, Task>(in buffer, 2));
		}
	}

	private void Apply()
	{
		_options = AssistantConfig.Load();
		if (_options.Listen && _hid == null)
		{
			_hid = new DeckHid((string value) =>
			{
				Interlocked.Increment(ref _reports);
				_events.Writer.TryWrite(value);
			}, _options.AutoLight);
		}
		else if (_options.Listen)
		{
			_hid?.ConfigureLight(_options.AutoLight);
		}
		if (!_options.Listen)
		{
			_hid?.Dispose();
			_hid = null;
			Interlocked.Exchange(ref _opened, 0L);
		}
		_conflict = ((_options.Suppress && _options.Listen) ? "等待开盖或设备接入" : "未启用");
		if (_options.Preload && _cache == "预加载关闭")
		{
			_cache = "正在预读启动依赖";
			Task.Run(() =>
			{
				Warm(_stop.Token);
			});
		}
		else if (!_options.Preload)
		{
			_cache = "预加载关闭";
		}
	}

	private string Handle(string request)
	{
		if (request == "stop")
		{
			_stop.CancelAfter(100);
			return "ok";
		}
		if (request == "reload")
		{
			Apply();
		}
		DeckHid hid = _hid;
		if ((request == "light-on" || request == "light-off") ? true : false)
		{
			if (hid == null || !hid.SetLight(request == "light-on"))
			{
				return "disconnected";
			}
			return "queued";
		}
		return JsonSerializer.Serialize(new AssistantStatus(_cache, ((hid != null) ? hid.Status : null) ?? "监听已关闭", (hid == null) ? "" : (hid.Light + " · " + hid.Touch + ((hid.CommandStatus.Length == 0) ? "" : (" · " + hid.CommandStatus))), ((hid != null) ? hid.Cover : null) ?? "", ((hid != null) ? hid.LastKey : null) ?? "", _conflict, hid != null && hid.Connected, Interlocked.Read(ref _reports)));
	}

	private void Warm(CancellationToken token)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		byte[] array = new byte[65536];
		long num = 0L;
		int num2 = 0;
		int num3 = 0;
		string[] array2 = new string[13]
		{
			"Exhibit.dll", "Exhibit.Core.dll", "Exhibit.Scanning.dll", "PresentationFramework.dll", "PresentationCore.dll", "WindowsBase.dll", "Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll", "System.Text.Json.dll", "System.Private.CoreLib.dll",
			"wpfgfx_cor3.dll", "WangshuInkModeler.dll", "Exhibit.exe"
		};
		foreach (string path in array2)
		{
			if (token.IsCancellationRequested || !_options.Preload)
			{
				return;
			}
			try
			{
				using FileStream fileStream = new FileStream(Path.Combine(AppContext.BaseDirectory, path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, array.Length, FileOptions.SequentialScan);
				int num4;
				for (; num < 100663296; num += num4)
				{
					if (token.IsCancellationRequested || !_options.Preload)
					{
						return;
					}
					num4 = fileStream.Read(array);
					if (num4 == 0)
					{
						break;
					}
				}
				num2++;
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
			{
				num3++;
			}
		}
		if (_options.Preload)
		{
			_cache = $"已预读 {num2} 个文件 · {(double)num / 1048576.0:0.0} MB · {stopwatch.Elapsed.TotalSeconds:0.0} 秒" + ((num3 == 0) ? "" : $" · 跳过 {num3} 个");
		}
	}

	private async Task DispatchEvents(CancellationToken token)
	{
		_ = 2;
		try
		{
			await foreach (string item in _events.Reader.ReadAllAsync(token))
			{
				AssistantOptions options = _options;
				if (!options.Listen)
				{
					continue;
				}
				long now = Environment.TickCount64;
				if (item == "开盖")
				{
					Interlocked.Exchange(ref _opened, now);
				}
				string action = _buttons.Resolve(options, item, now);
				if (action != null && await AssistantConfig.Request(".main", action, 350) == null && action == "打开望舒" && !_launchDeclined && now - _lastLaunch > 6000)
				{
					_lastLaunch = now;
					try
					{
						Process.Start(new ProcessStartInfo(AssistantConfig.Exe)
						{
							UseShellExecute = true,
							WorkingDirectory = AppContext.BaseDirectory
						})?.Dispose();
					}
					catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
					{
						_launchDeclined = true;
						_conflict = "已取消打开望舒，重启助手后恢复实体键启动。";
					}
					catch (Exception ex2)
					{
						_conflict = "打开望舒失败：" + ex2.Message;
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void CheckConflict()
	{
		AssistantOptions options = _options;
		DeckHid? hid = _hid;
		bool flag = hid != null && hid.Connected;
		if (flag && !_wasConnected)
		{
			_trigger = DateTime.Now;
		}
		_wasConnected = flag;
		if (Interlocked.Exchange(ref _opened, 0L) != 0L)
		{
			_trigger = DateTime.Now;
		}
		if (!flag || !InWindow(DateTime.Now, _trigger) || !ValidTarget(options.CameraPath))
		{
			return;
		}
		try
		{
			Process[] processesByName = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(options.CameraPath));
			foreach (Process process in processesByName)
			{
				using (process)
				{
					if (process.SessionId == _sessionId && !(process.StartTime < _started) && !(process.StartTime < _trigger.AddSeconds(-2.0)) && process.MainWindowHandle != (IntPtr)0 && !_handled.Contains(process.Id) && string.Equals(process.MainModule?.FileName, options.CameraPath, StringComparison.OrdinalIgnoreCase))
					{
						_handled.Add(process.Id);
						_conflict = (process.CloseMainWindow() ? "已请求关闭新弹出的窗口" : "窗口未接受关闭请求");
					}
				}
			}
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException) ? true : false)
		{
			_conflict = "无法核实窗口 · " + ex.Message;
		}
	}

	internal static bool InWindow(DateTime now, DateTime trigger)
	{
		if (now >= trigger)
		{
			return now - trigger <= TimeSpan.FromSeconds(6L);
		}
		return false;
	}

	internal static bool ValidTarget(string? path)
	{
		if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals("EasiCamera.exe", StringComparison.OrdinalIgnoreCase))
		{
			return File.Exists(path);
		}
		return false;
	}
}
