using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Threading;
using Exhibit.App.Controls;
using Exhibit.Core;

namespace Exhibit.App.Capture;

public partial class CameraPanel : UserControl, IComponentConnector
{
	public static readonly DependencyProperty IsQuickPanelProperty = DependencyProperty.Register("IsQuickPanel", typeof(bool), typeof(CameraPanel), new PropertyMetadata((object)false));

	private bool _loading;

	private readonly List<DispatcherTimer> _timers = new List<DispatcherTimer>();

	private readonly Dictionary<string, CameraParameter> _pending = new Dictionary<string, CameraParameter>();

	public bool IsQuickPanel
	{
		get
		{
			return (bool)GetValue(IsQuickPanelProperty);
		}
		set
		{
			SetValue(IsQuickPanelProperty, (object)value);
		}
	}

	public CameraDevice? Device => ((Selector)Devices).SelectedItem as CameraDevice;

	public CaptureMode? Mode => ((Selector)Formats).SelectedItem as CaptureMode;

	public bool HasOpenDropDown
	{
		get
		{
			if (!Devices.IsDropDownOpen && !Formats.IsDropDownOpen && !Orientation.IsDropDownOpen)
			{
				return Rotation.IsDropDownOpen;
			}
			return true;
		}
	}

	public string Direction => (new string[3] { "Portrait", "Landscape", "Native" })[Math.Clamp(((Selector)Orientation).SelectedIndex, 0, 2)];

	public int Angle => Math.Max(0, ((Selector)Rotation).SelectedIndex) * 90;

	public event Action? ConnectRequested;

	internal event Action? RetryRequested;

	public event Action? LockRequested;

	public event Action? RefocusRequested;

	public event Action? CalibrationRequested;

	public event Action? PresentationChanged;

	public event Action<string, CameraParameter>? ParameterChanged;

	public CameraPanel()
	{
		InitializeComponent();
		SetTransform(CameraPreferences.Load());
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			FlushParameters();
		};
	}

	internal bool OwnsDropDownInput(DependencyObject? source)
	{
		if (source == null || !HasOpenDropDown)
		{
			return false;
		}
		ComboBox[] array = new ComboBox[4] { Devices, Formats, Orientation, Rotation };
		foreach (ComboBox val in array)
		{
			if (!val.IsDropDownOpen)
			{
				continue;
			}
			object obj = ((FrameworkTemplate)((Control)val).Template).FindName("PART_Popup", (FrameworkElement)(object)val);
			Popup val2 = (Popup)((obj is Popup) ? obj : null);
			if (val2 != null)
			{
				UIElement child = val2.Child;
				if (child != null && UiTree.Contains((DependencyObject)(object)child, source))
				{
					return true;
				}
			}
		}
		return false;
	}

	internal void CloseDropDowns()
	{
		ComboBox devices = Devices;
		ComboBox formats = Formats;
		ComboBox orientation = Orientation;
		bool flag = (Rotation.IsDropDownOpen = false);
		bool flag3 = (orientation.IsDropDownOpen = flag);
		bool isDropDownOpen = (formats.IsDropDownOpen = flag3);
		devices.IsDropDownOpen = isDropDownOpen;
	}

	private void RetryCamera(object sender, RoutedEventArgs e)
	{
		RetryRequested?.Invoke();
	}

	private void OpenPrivacy(object sender, RoutedEventArgs e)
	{
		try
		{
			Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam")
			{
				UseShellExecute = true
			})?.Dispose();
		}
		catch (Exception ex)
		{
			Info.Text = "请在 Windows 设置中搜索“相机隐私设置”。";
			((FrameworkElement)Info).ToolTip = ex.Message;
		}
	}

	internal void ShowRecovery(bool denied, bool needsConsent = false)
	{
		((ContentControl)RetryButton).Content = (needsConsent ? "请求权限" : "重新连接");
		Recovery.Columns = ((!denied) ? 1 : 2);
		((UIElement)Privacy).Visibility = (Visibility)((!denied) ? 2 : 0);
		((UIElement)Recovery).Visibility = (Visibility)0;
	}

	private void CalibrateFocus(object sender, RoutedEventArgs e)
	{
		CalibrationRequested?.Invoke();
	}

	public void SetFocusStatus(CameraFocusStatus status)
	{
		FocusStatusLabel.Text = status.Label;
		((FrameworkElement)FocusStatusLabel).ToolTip = status.Error ?? "此处为设备报告的对焦状态，不等同于图像清晰度检测。";
	}

	public void SetCalibrationSummary(string? device, string? mode)
	{
		FocusCalibrationProfile focusCalibrationProfile = ((device == null || mode == null) ? null : FocusCalibrationStore.Find(device, mode));
		CalibrationSummary.Text = (((object)focusCalibrationProfile == null) ? "用文字纸测量三次，记录这台设备的对焦参考时长。请在可见实况下开始。" : $"人工参考 {focusCalibrationProfile.TypicalSeconds:0.0} 秒（{focusCalibrationProfile.MinSeconds:0.0}–{focusCalibrationProfile.MaxSeconds:0.0} 秒）。当前设备与档位已记忆，可重新测量。");
	}

	public void SetDevices(IReadOnlyList<CameraDevice> devices, string? selectedId = null)
	{
		_loading = true;
		try
		{
			string id = selectedId ?? Device?.Id ?? CameraPreferences.Load()?.DeviceId;
			((ItemsControl)Devices).ItemsSource = devices;
			((Selector)Devices).SelectedItem = devices.FirstOrDefault((CameraDevice d) => d.Matches(id)) ?? devices.FirstOrDefault();
		}
		finally
		{
			_loading = false;
		}
	}

	public void SetModes(IReadOnlyList<CaptureMode> modes, CaptureMode? selected)
	{
		_loading = true;
		try
		{
			((ItemsControl)Formats).ItemsSource = modes;
			((Selector)Formats).SelectedItem = selected;
		}
		finally
		{
			_loading = false;
		}
	}

	public void SelectDevice(CameraDevice device)
	{
		_loading = true;
		try
		{
			((Selector)Devices).SelectedItem = ((IEnumerable)((ItemsControl)Devices).Items).Cast<CameraDevice>().FirstOrDefault((CameraDevice d) => d.Id == device.Id);
		}
		finally
		{
			_loading = false;
		}
	}

	public void SelectMode(CaptureMode? mode)
	{
		_loading = true;
		try
		{
			((Selector)Formats).SelectedItem = mode;
		}
		finally
		{
			_loading = false;
		}
	}

	public void SetTransform(CameraPreference? preference)
	{
		_loading = true;
		try
		{
			ComboBox orientation = Orientation;
			string text = preference?.Orientation;
			int selectedIndex = ((text == "Landscape") ? 1 : ((text == "Native") ? 2 : 0));
			((Selector)orientation).SelectedIndex = selectedIndex;
			((Selector)Rotation).SelectedIndex = Math.Clamp((preference?.Rotation ?? 0) / 90, 0, 3);
		}
		finally
		{
			_loading = false;
		}
	}

	public void SetInfo(string message, bool focusSupported = false)
	{
		((UIElement)Recovery).Visibility = (Visibility)2;
		CameraDevice device = Device;
		bool flag = (object)device != null && message.StartsWith(device.Name + "\n", StringComparison.Ordinal);
		var val = Info;
		string text;
		if (IsQuickPanel)
		{
			text = (flag ? "设备已连接" : message.Split('\n')[0]);
		}
		else
		{
			text = message;
		}
		((TextBlock)val).Text = text;
		((FrameworkElement)Info).ToolTip = message;
		Button lockButton = LockButton;
		bool isEnabled = (((UIElement)FocusButton).IsEnabled = focusSupported);
		((UIElement)lockButton).IsEnabled = isEnabled;
	}

	public void SetAdjustments(IReadOnlyList<CameraAdjustment> adjustments)
	{
		foreach (DispatcherTimer timer2 in _timers)
		{
			timer2.Stop();
		}
		_timers.Clear();
		_pending.Clear();
		((Panel)Parameters).Children.Clear();
		if (IsQuickPanel)
		{
			return;
		}
		if (adjustments.Count == 0)
		{
			TextBlock val = new TextBlock
			{
				Text = "当前设备没有可调整的系统参数。",
				TextWrapping = (TextWrapping)2,
				FontSize = 11.0
			};
			((FrameworkElement)val).SetResourceReference(TextBlock.ForegroundProperty, (object)"TextSecondary");
			((Panel)Parameters).Children.Add((UIElement)(object)val);
		}
		foreach (CameraAdjustment adjustment in adjustments)
		{
			CameraAdjustment a = adjustment;
			DockPanel val2 = new DockPanel
			{
				Margin = new Thickness(0.0, 6.0, 0.0, 2.0)
			};
			TextBlock number = new TextBlock
			{
				Text = $"{a.Value:0.##}",
				FontSize = 11.0,
				VerticalAlignment = (VerticalAlignment)1
			};
			DockPanel.SetDock((UIElement)(object)number, (Dock)2);
			((Panel)val2).Children.Add((UIElement)(object)number);
			CheckBox auto = new CheckBox
			{
				Content = "自动",
				IsChecked = a.Automatic,
				Visibility = (Visibility)((!a.AutoSupported) ? 2 : 0),
				FontSize = 11.0,
				Margin = new Thickness(8.0, 0.0, 12.0, 0.0),
				VerticalContentAlignment = (VerticalAlignment)1
			};
			DockPanel.SetDock((UIElement)(object)auto, (Dock)2);
			((Panel)val2).Children.Add((UIElement)(object)auto);
			((Panel)val2).Children.Add((UIElement)new TextBlock
			{
				Text = a.Name,
				FontSize = 12.0,
				VerticalAlignment = (VerticalAlignment)1
			});
			Slider slider = new Slider
			{
				Minimum = a.Minimum,
				Maximum = a.Maximum,
				Value = a.Value,
				TickFrequency = Math.Max(a.Step, 0.001),
				IsSnapToTickEnabled = (a.Step > 0.0),
				IsEnabled = !a.Automatic,
				Style = (Style)FindResource((object)"SettingsSlider")
			};
			DispatcherTimer timer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(280L)
			};
			_timers.Add(timer);
			timer.Tick += (object? _, EventArgs _) =>
			{
				Submit();
			};
			((RangeBase)slider).ValueChanged += (object _, RoutedPropertyChangedEventArgs<double> _) =>
			{
				Schedule();
			};
			((ToggleButton)auto).Checked += (object _, RoutedEventArgs _) =>
			{
				Schedule();
			};
			((ToggleButton)auto).Unchecked += (object _, RoutedEventArgs _) =>
			{
				Schedule();
			};
			AutomationProperties.SetName((DependencyObject)(object)slider, a.Name);
			((Panel)Parameters).Children.Add((UIElement)(object)val2);
			((Panel)Parameters).Children.Add((UIElement)(object)slider);
			void Schedule()
			{
				number.Text = $"{((RangeBase)slider).Value:0.##}";
				((UIElement)slider).IsEnabled = ((ToggleButton)auto).IsChecked != true;
				_pending[a.Key] = new CameraParameter(((RangeBase)slider).Value, ((ToggleButton)auto).IsChecked == true);
				timer.Stop();
				timer.Start();
			}
			void Submit()
			{
				timer.Stop();
				if (_pending.Remove(a.Key, out CameraParameter value))
				{
					ParameterChanged?.Invoke(a.Key, value);
				}
			}
		}
	}

	public void FlushParameters()
	{
		foreach (DispatcherTimer timer in _timers)
		{
			timer.Stop();
		}
		KeyValuePair<string, CameraParameter>[] array = _pending.ToArray();
		_pending.Clear();
		KeyValuePair<string, CameraParameter>[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			KeyValuePair<string, CameraParameter> keyValuePair = array2[i];
			ParameterChanged?.Invoke(keyValuePair.Key, keyValuePair.Value);
		}
	}

	private void DeviceChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded && (object)Device != null)
		{
			SetModes(Array.Empty<CaptureMode>(), null);
			ConnectRequested?.Invoke();
		}
	}

	private void FormatChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded && (object)Mode != null)
		{
			ConnectRequested?.Invoke();
		}
	}

	private void TransformChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			PresentationChanged?.Invoke();
		}
	}

	private void LockFocus(object sender, RoutedEventArgs e)
	{
		LockRequested?.Invoke();
	}

	private void Refocus(object sender, RoutedEventArgs e)
	{
		RefocusRequested?.Invoke();
	}

	private void RotateLeft(object sender, RoutedEventArgs e)
	{
		((Selector)Rotation).SelectedIndex = (Math.Max(0, ((Selector)Rotation).SelectedIndex) + 3) % 4;
	}

	private void RotateRight(object sender, RoutedEventArgs e)
	{
		((Selector)Rotation).SelectedIndex = (Math.Max(0, ((Selector)Rotation).SelectedIndex) + 1) % 4;
	}

	static CameraPanel()
	{
	}
}
