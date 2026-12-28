using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

public partial class FocusCalibrationWindow : Window, IComponentConnector
{
	private readonly string _deviceId;

	private readonly string _modeId;

	private readonly Func<Action<long>, CancellationToken, Task>? _refocus;

	private readonly Action<FocusCalibrationProfile> _saveProfile;

	private readonly List<FocusCalibrationSample> _samples = new List<FocusCalibrationSample>();

	private readonly DispatcherTimer _clock;

	private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();

	private FocusCalibrationTrial? _trial;

	private bool _commandRunning;

	private bool _closed;

	private bool _manual;

	private bool _unavailable;

	private CameraFocusStatus _state = new CameraFocusStatus(Connected: false, ControlSupported: false, null);

	private bool _fresh = true;

	private int _zoom = 1;

	private int _rotation;

	public bool Saved { get; private set; }

	public FocusCalibrationWindow(string deviceId, string modeId, string deviceLabel, Func<Action<long>, CancellationToken, Task>? refocus, Action<FocusCalibrationProfile>? saveProfile = null)
	{
		_deviceId = deviceId;
		_modeId = modeId;
		_refocus = refocus;
		_manual = refocus == null;
		_saveProfile = saveProfile ?? new Action<FocusCalibrationProfile>(FocusCalibrationStore.Save);
		InitializeComponent();
		DeviceLabel.Text = deviceLabel;
		Rect workArea = SystemParameters.WorkArea;
		MaxHeight = workArea.Height;
		workArea = SystemParameters.WorkArea;
		MaxWidth = workArea.Width;
		if (_manual)
		{
			ExplainManual();
		}
		_clock = new DispatcherTimer((DispatcherPriority)4)
		{
			Interval = TimeSpan.FromMilliseconds(100L)
		};
		_clock.Tick += Tick;
		Closing += (object? _, CancelEventArgs _) =>
		{
			_closed = true;
			_lifetime.Cancel();
			_clock.Stop();
			PreviewImage.Source = null;
		};
		Closed += (object? _, EventArgs _) =>
		{
			_lifetime.Dispose();
		};
		KeyDown += (object _, KeyEventArgs e) =>
		{
			if ((int)e.Key == 13)
			{
				((RoutedEventArgs)e).Handled = true;
				Close();
			}
		};
	}

	public void UpdatePreview(BitmapSource? bitmap, int rotation)
	{
		if (_closed)
		{
			return;
		}
		if ((object)PreviewImage.Source != bitmap)
		{
			PreviewImage.Source = (ImageSource)(object)bitmap;
		}
		if (_rotation != rotation)
		{
			_rotation = rotation;
			if (rotation == 0)
			{
				((FrameworkElement)PreviewImage).LayoutTransform = Transform.Identity;
			}
			else
			{
				RotateTransform val = new RotateTransform((double)rotation);
				((Freezable)val).Freeze();
				((FrameworkElement)PreviewImage).LayoutTransform = (Transform)(object)val;
			}
			ResizePreview(this, null);
		}
	}

	public void UpdateFocus(CameraFocusStatus state)
	{
		if (!_closed)
		{
			_state = state;
			NativeStatus.Text = state.Label + (_fresh ? "" : " · 画面暂未更新");
			_trial?.Observe(state, Stopwatch.GetTimestamp());
		}
	}

	public void UpdateFreshness(bool fresh)
	{
		_fresh = fresh;
		((UIElement)ConfirmButton).IsEnabled = fresh && _trial != null && !_unavailable;
		NativeStatus.Text = _state.Label + (fresh ? "" : " · 画面暂未更新，请等待新画面");
	}

	public void InvalidateConnection()
	{
		if (!_closed && !_unavailable)
		{
			_unavailable = true;
			_trial = null;
			_clock.Stop();
			_lifetime.Cancel();
			Button beginButton = BeginButton;
			bool isEnabled = (((UIElement)ConfirmButton).IsEnabled = false);
			((UIElement)beginButton).IsEnabled = isEnabled;
			RoundStatus.Text = "画面已暂停，请关闭后重新校准";
			Hint.Text = "断开、最小化或切换设备会取消本轮测量，原有校准记录保留。";
			((ContentControl)CloseButton).Content = "关闭";
		}
	}

	private void ExplainManual()
	{
		Instructions.Text = "设备未提供可控对焦。请轻移文字纸或使用展台自带对焦键触发对焦，看到开始变焦时点「开始计时」；小字清楚、停止来回变焦后点「已清晰」。每次都需重新触发，共三次。";
		((ContentControl)BeginButton).Content = "开始计时";
		Hint.Text = "人工计时包含观察和点击的反应时间。固定焦距或无法触发对焦时可取消。";
	}

	private async void BeginTrial(object sender, RoutedEventArgs e)
	{
		if (_closed || _unavailable || _trial != null || _commandRunning)
		{
			return;
		}
		if (_samples.Count == 3)
		{
			_samples.Clear();
			ResultSummary.Text = "";
			((ContentControl)CloseButton).Content = "取消";
			((ContentControl)BeginButton).Content = (_manual ? "开始计时" : "开始测量");
		}
		((UIElement)BeginButton).IsEnabled = false;
		if (_manual)
		{
			StartClock(Stopwatch.GetTimestamp(), commandTriggered: false);
			return;
		}
		_commandRunning = true;
		RoundStatus.Text = "正在向设备发送对焦请求…";
		try
		{
			await _refocus((long stamp) =>
			{
				Dispatcher.BeginInvoke((Delegate)(Action)(() =>
				{
					if (!_closed && !_unavailable && !_lifetime.IsCancellationRequested)
					{
						StartClock(stamp, commandTriggered: true);
					}
				}), Array.Empty<object>());
			}, _lifetime.Token);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			if (!_closed && !_unavailable)
			{
				_trial = null;
				_clock.Stop();
				((UIElement)ConfirmButton).IsEnabled = false;
				_manual = true;
				ExplainManual();
				RoundStatus.Text = "设备未完成对焦请求，可改用人工计时";
				((FrameworkElement)Hint).ToolTip = ex2.Message;
			}
		}
		finally
		{
			_commandRunning = false;
			if (!_closed && !_unavailable)
			{
				((UIElement)BeginButton).IsEnabled = _trial == null;
			}
		}
	}

	private void StartClock(long stamp, bool commandTriggered)
	{
		_trial = new FocusCalibrationTrial(stamp, commandTriggered);
		((UIElement)ConfirmButton).IsEnabled = _fresh;
		Hint.Text = "等小字边缘清楚、停止来回变焦后点「已清晰」。设备状态仅供参考，请以看到的文字为准。";
		_clock.Start();
		Tick(null, EventArgs.Empty);
	}

	private void Tick(object? sender, EventArgs e)
	{
		if (_trial != null)
		{
			double num = _trial.Elapsed(Stopwatch.GetTimestamp());
			RoundStatus.Text = $"第 {_samples.Count + 1} / 3 次 · {num:0.0} 秒";
			if (!(num <= 60.0))
			{
				_trial = null;
				_clock.Stop();
				((UIElement)ConfirmButton).IsEnabled = false;
				((UIElement)BeginButton).IsEnabled = !_commandRunning;
				Hint.Text = "本次已超过 60 秒，不计入结果。可重新测量或取消；不会自动记为已清晰。";
			}
		}
	}

	private void ConfirmTrial(object sender, RoutedEventArgs e)
	{
		if (_trial != null && !_closed && !_unavailable && _fresh)
		{
			try
			{
				_samples.Add(_trial.Confirm(Stopwatch.GetTimestamp()));
			}
			catch (InvalidOperationException ex)
			{
				Hint.Text = ex.Message;
				return;
			}
			_trial = null;
			_clock.Stop();
			((UIElement)ConfirmButton).IsEnabled = false;
			ResultSummary.Text = string.Join("\u3000", _samples.Select((FocusCalibrationSample s, int i) => $"第 {i + 1} 次 {s.ObservedSeconds:0.0}s"));
			if (_samples.Count < 3)
			{
				RoundStatus.Text = $"准备第 {_samples.Count + 1} / 3 次";
				((ContentControl)BeginButton).Content = (_manual ? "开始计时" : "再测一次");
				((UIElement)BeginButton).IsEnabled = !_commandRunning;
				Hint.Text = (_commandRunning ? "已记录，请等待设备结束本次对焦命令。" : "保持光线与高度一致，重新触发对焦后测下一次。");
			}
			else
			{
				FocusCalibrationProfile focusCalibrationProfile = Profile();
				RoundStatus.Text = $"参考 {focusCalibrationProfile.TypicalSeconds:0.0} 秒 · 波动 {focusCalibrationProfile.MinSeconds:0.0}–{focusCalibrationProfile.MaxSeconds:0.0} 秒";
				Hint.Text = "包含观察与点击反应时间，不能保证每张到点即清楚。仅保存到当前设备及采集档位。";
				((ContentControl)BeginButton).Content = "重新测量";
				((UIElement)BeginButton).IsEnabled = !_commandRunning;
				((ContentControl)CloseButton).Content = "保存结果";
			}
		}
	}

	private FocusCalibrationProfile Profile()
	{
		return new FocusCalibrationProfile(_deviceId, _modeId, _samples.ToArray(), DateTimeOffset.UtcNow);
	}

	private void Finish(object sender, RoutedEventArgs e)
	{
		if (_samples.Count == 3 && !_unavailable)
		{
			try
			{
				_saveProfile(Profile());
				Saved = true;
			}
			catch (Exception ex)
			{
				Hint.Text = "结果未保存：" + ex.Message;
				return;
			}
		}
		Close();
	}

	private void ToggleZoom(object sender, RoutedEventArgs e)
	{
		_zoom = ((_zoom != 1) ? 1 : 2);
		((ContentControl)ZoomButton).Content = ((_zoom == 1) ? "放大文字" : "适合窗口");
		ResizePreview(sender, null);
	}

	private void ResizePreview(object sender, SizeChangedEventArgs e)
	{
		if (PreviewHost != null)
		{
			double num = Math.Max(1.0, ((FrameworkElement)PreviewHost).ActualWidth - 20.0) * (double)_zoom;
			double num2 = Math.Max(1.0, ((FrameworkElement)PreviewHost).ActualHeight - 20.0) * (double)_zoom;
			Image previewImage = PreviewImage;
			int rotation = _rotation;
			bool flag = ((rotation == 90 || rotation == 270) ? true : false);
			((FrameworkElement)previewImage).Width = (flag ? num2 : num);
			previewImage = PreviewImage;
			rotation = _rotation;
			flag = ((rotation == 90 || rotation == 270) ? true : false);
			((FrameworkElement)previewImage).Height = (flag ? num : num2);
		}
	}

}
