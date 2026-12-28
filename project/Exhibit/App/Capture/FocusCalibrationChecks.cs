using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Devices;

namespace Exhibit.App.Capture;

internal static class FocusCalibrationChecks
{
	internal static async Task RunAsync(string directory)
	{
		Directory.CreateDirectory(directory);
		List<string> passed = new List<string>();
		Check(!State(null).IsFocused && !State((MediaCaptureFocusState)0).IsFocused, "未知状态不等于已合焦");
		CameraFocusStatus cameraFocusStatus = new CameraFocusStatus(Connected: true, ControlSupported: false, null)
		{
			ManualControlSupported = true,
			AutoControlSupported = true,
			Automatic = true
		};
		Check(!cameraFocusStatus.IsFocused && cameraFocusStatus.ManualControlSupported && cameraFocusStatus.Label.Contains("可调焦距"), "基础焦距滑杆能力与高级合焦状态独立，不能误认定焦或已合焦");
		Check(!State((MediaCaptureFocusState)2).IsFocused && !State((MediaCaptureFocusState)1).IsFocused && !State((MediaCaptureFocusState)4).IsFocused, "搜索失焦失败均不算合焦");
		Check(State((MediaCaptureFocusState)3).IsFocused && !(State((MediaCaptureFocusState)3) with
		{
			Connected = false
		}).IsFocused && !(State((MediaCaptureFocusState)3) with
		{
			Error = "fixture"
		}).IsFocused, "合焦状态需连接且读取成功");
		long start = Stopwatch.GetTimestamp();
		FocusCalibrationTrial focusCalibrationTrial = new FocusCalibrationTrial(start, commandTriggered: true);
		focusCalibrationTrial.Observe(State((MediaCaptureFocusState)3), At(0.1));
		Check(!focusCalibrationTrial.Confirm(At(10.0)).HardwareSeconds.HasValue, "旧合焦状态不能冒充本次搜索完成；慢设备可测十秒");
		focusCalibrationTrial.Observe(State((MediaCaptureFocusState)2), At(0.2));
		focusCalibrationTrial.Observe(State((MediaCaptureFocusState)3), At(4.0));
		FocusCalibrationSample focusCalibrationSample = focusCalibrationTrial.Confirm(At(5.0));
		Check(focusCalibrationSample.HardwareSeconds == 4.0 && focusCalibrationSample.ObservedSeconds == 5.0 && focusCalibrationSample.CommandTriggered, "人工完成时间与设备搜索完成时间分开记录");
		string path = Path.Combine(directory, "profiles.json");
		FocusCalibrationProfile focusCalibrationProfile = Profile("device-a", "native-a", new double[3] { 2.0, 7.0, 4.0 });
		Check(focusCalibrationProfile.Valid && focusCalibrationProfile.TypicalSeconds == 4.0 && focusCalibrationProfile.MinSeconds == 2.0 && focusCalibrationProfile.MaxSeconds == 7.0, "三次测量使用中位数并保留波动范围");
		FocusCalibrationStore.Save(focusCalibrationProfile, path);
		FocusCalibrationStore.Save(Profile("device-b", "native-a", new double[3] { 1.0, 2.0, 3.0 }), path);
		FocusCalibrationStore.Save(Profile("device-a", "native-b", new double[3] { 3.0, 4.0, 5.0 }), path);
		Check(FocusCalibrationStore.Read(path).Length == 3, "不同设备或原生档位分别记忆");
		FocusCalibrationStore.Save(Profile("device-a", "native-a", new double[3] { 5.0, 6.0, 7.0 }), path);
		Check(FocusCalibrationStore.Read(path).Length == 3 && FocusCalibrationStore.Read(path).Single((FocusCalibrationProfile p) => p.DeviceId == "device-a" && p.ModeId == "native-a").TypicalSeconds == 6.0, "重新校准只替换对应记录");
		string text = File.ReadAllText(path);
		int num = 0;
		FocusCalibrationProfile[] array = new FocusCalibrationProfile[4]
		{
			Profile("device-a", "native-a", new double[2] { 1.0, 2.0 }),
			Profile("device-a", "native-a", new double[3]
			{
				double.NaN,
				1.0,
				2.0
			}),
			Profile("device-a", "native-a", new double[3] { 0.0, 1.0, 2.0 }),
			Profile("device-a", "native-a", new double[3] { 61.0, 1.0, 2.0 })
		};
		foreach (FocusCalibrationProfile profile in array)
		{
			try
			{
				FocusCalibrationStore.Save(profile, path);
			}
			catch (ArgumentException)
			{
				num++;
			}
		}
		Check(num == 4 && File.ReadAllText(path) == text, "不完整及无效计时不覆盖旧记录");
		string path2 = Path.Combine(directory, "malformed.json");
		File.WriteAllText(path2, "[{\"DeviceId\":\"a\",\"ModeId\":\"b\",\"Samples\":null}]");
		Check(FocusCalibrationStore.Read(path2).Length == 0, "损坏或空样本配置安全回退");
		TaskCompletionSource wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		int calls = 0;
		FocusCalibrationProfile result = null;
		FocusCalibrationWindow window = new FocusCalibrationWindow("device-ui", "native-ui", "合成实时画面 · 1920×1080", Request, (FocusCalibrationProfile p) =>
		{
			result = p;
			FocusCalibrationStore.Save(p, path);
		});
		try
		{
			((Window)window).Show();
			await Idle();
			DrawingVisual val = new DrawingVisual();
			DrawingContext val2 = val.RenderOpen();
			try
			{
				val2.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(0.0, 0.0, 1280.0, 720.0));
				FormattedText val3 = new FormattedText("对焦校准样张\n请观察这行小字：课堂练习 1234567890\n文字边缘清楚，画面停止来回变焦后点击「已清晰」", CultureInfo.GetCultureInfo("zh-CN"), (FlowDirection)0, new Typeface("Microsoft YaHei UI"), 28.0, (Brush)(object)Brushes.Black, 1.0);
				val2.DrawText(val3, new Point(70.0, 100.0));
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
			RenderTargetBitmap bitmap = new RenderTargetBitmap(1280, 720, 96.0, 96.0, PixelFormats.Pbgra32);
			bitmap.Render((Visual)(object)val);
			((Freezable)bitmap).Freeze();
			window.UpdatePreview((BitmapSource?)(object)bitmap, 0);
			window.UpdateFocus(State((MediaCaptureFocusState)2));
			Click(window.BeginButton);
			await Idle();
			Check(((UIElement)window.ConfirmButton).IsEnabled, "发送请求开始计时，慢对焦命令未完成时仍可人工确认");
			long allocatedBytesForCurrentThread = GC.GetAllocatedBytesForCurrentThread();
			for (int num3 = 0; num3 < 1000; num3++)
			{
				window.UpdatePreview((BitmapSource?)(object)bitmap, 0);
			}
			Check(GC.GetAllocatedBytesForCurrentThread() - allocatedBytesForCurrentThread < 100000, "校准画面复用位图，千次刷新不复制完整图像");
			window.UpdatePreview((BitmapSource?)(object)bitmap, 90);
			allocatedBytesForCurrentThread = GC.GetAllocatedBytesForCurrentThread();
			for (int num4 = 0; num4 < 1000; num4++)
			{
				window.UpdatePreview((BitmapSource?)(object)bitmap, 90);
			}
			Check(GC.GetAllocatedBytesForCurrentThread() - allocatedBytesForCurrentThread < 100000, "竖屏预览复用旋转变换，避免每帧新建对象");
			window.UpdatePreview((BitmapSource?)(object)bitmap, 0);
			window.UpdateFreshness(fresh: false);
			Click(window.ConfirmButton);
			Check(!((UIElement)window.ConfirmButton).IsEnabled && !window.Saved, "旧画面无法确认本次清晰");
			window.UpdateFreshness(fresh: true);
			Click(window.ConfirmButton);
			Click(window.BeginButton);
			Check(calls == 1 && !((UIElement)window.BeginButton).IsEnabled, "反复点按不会堆积硬件对焦命令");
			wait.SetResult();
			await Idle();
			Check(((UIElement)window.BeginButton).IsEnabled, "设备命令结束后可继续下一轮");
			for (int i = 0; i < 2; i++)
			{
				Click(window.BeginButton);
				await Idle();
				Click(window.ConfirmButton);
			}
			Check(((ContentControl)window.CloseButton).Content.Equals("保存结果") && !window.Saved, "完成三次后明确保存，未确认前不写入");
			((UIElement)window).UpdateLayout();
			SavePreview((Window)(object)window, Path.Combine(directory, "calibration.png"));
			Click(window.CloseButton);
			Check(window.Saved && (object)result != null && result.Valid && result.Samples.Length == 3 && result.MaxSeconds >= 6.0, "慢设备完整三次人工确认与保存成功");
		}
		finally
		{
			((Window)window).Close();
			wait.TrySetResult();
		}
		FocusCalibrationWindow cancelWindow = new FocusCalibrationWindow("cancel", "native", "取消样本", (Action<long> started, CancellationToken ct) =>
		{
			started(Stopwatch.GetTimestamp());
			return Task.Delay(-1, ct);
		}, (FocusCalibrationProfile _) =>
		{
			throw new Exception("不应保存");
		});
		try
		{
			((Window)cancelWindow).Show();
			Click(cancelWindow.BeginButton);
			await Idle();
			cancelWindow.InvalidateConnection();
			Click(cancelWindow.ConfirmButton);
			Click(cancelWindow.CloseButton);
			await Idle();
			Check(!cancelWindow.Saved && !FocusCalibrationStore.Read(path).Any((FocusCalibrationProfile p) => p.DeviceId == "cancel"), "断开或切换会取消测量并保留已有结果");
		}
		finally
		{
			((Window)cancelWindow).Close();
		}
		FocusCalibrationProfile manual = null;
		FocusCalibrationWindow manualWindow = new FocusCalibrationWindow("manual", "native", "人工计时样本", null, (FocusCalibrationProfile p) =>
		{
			manual = p;
		});
		try
		{
			((Window)manualWindow).Show();
			for (int i = 0; i < 3; i++)
			{
				Click(manualWindow.BeginButton);
				await Task.Delay(180);
				Click(manualWindow.ConfirmButton);
			}
			Click(manualWindow.CloseButton);
			Check((object)manual != null && manual.Valid && manual.Samples.All((FocusCalibrationSample s) => !s.CommandTriggered && !s.HardwareSeconds.HasValue), "不提供对焦控制的设备可完成人工三次计时，明确区分数据来源");
		}
		finally
		{
			((Window)manualWindow).Close();
		}
		File.WriteAllText(Path.Combine(directory, "checks.json"), JsonSerializer.Serialize(new
		{
			Passed = passed,
			Scope = "合成状态与WPF流程；未验证学校展台驱动的对焦状态可靠性"
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		long At(double seconds)
		{
			return start + (long)(seconds * (double)Stopwatch.Frequency);
		}
		void Check(bool condition, string name)
		{
			if (!condition)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		static FocusCalibrationProfile Profile(string device, string mode, params double[] seconds)
		{
			return new FocusCalibrationProfile(device, mode, seconds.Select((double s) => new FocusCalibrationSample(s, null, CommandTriggered: true)).ToArray(), DateTimeOffset.UtcNow);
		}
		Task Request(Action<long> started, CancellationToken ct)
		{
			calls++;
			started(Stopwatch.GetTimestamp() - Stopwatch.Frequency * ((calls == 1) ? 6 : 3));
			if (calls != 1)
			{
				return Task.CompletedTask;
			}
			return wait.Task.WaitAsync(ct);
		}
		static CameraFocusStatus State(MediaCaptureFocusState? state)
		{
			return new CameraFocusStatus(Connected: true, ControlSupported: true, state);
		}
	}

	private static void Click(Button button)
	{
		((UIElement)button).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
	}

	private static async Task Idle()
	{
		await Task.Delay(20);
		await ((DispatcherObject)Application.Current).Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
	}

	private static void SavePreview(Window window, string path)
	{
		FrameworkElement val = (FrameworkElement)((ContentControl)window).Content;
		((UIElement)val).UpdateLayout();
		double actualWidth = val.ActualWidth;
		Thickness margin = val.Margin;
		double num = actualWidth + margin.Left;
		margin = val.Margin;
		int num2 = (int)Math.Ceiling(num + margin.Right);
		double actualHeight = val.ActualHeight;
		margin = val.Margin;
		double num3 = actualHeight + margin.Top;
		margin = val.Margin;
		int num4 = (int)Math.Ceiling(num3 + margin.Bottom);
		RenderTargetBitmap val2 = new RenderTargetBitmap(num2, num4, 96.0, 96.0, PixelFormats.Pbgra32);
		DrawingVisual val3 = new DrawingVisual();
		DrawingContext val4 = val3.RenderOpen();
		try
		{
			val4.DrawRectangle(((Control)window).Background, (Pen)null, new Rect(0.0, 0.0, (double)num2, (double)num4));
		}
		finally
		{
			((IDisposable)val4)?.Dispose();
		}
		val2.Render((Visual)(object)val3);
		val2.Render((Visual)(object)val);
		PngBitmapEncoder val5 = new PngBitmapEncoder();
		((BitmapEncoder)val5).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val2));
		using FileStream fileStream = File.Create(path);
		((BitmapEncoder)val5).Save((Stream)fileStream);
	}
}
