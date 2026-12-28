using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;
using Exhibit.App.Audio;
using Exhibit.App.Controls;

namespace Exhibit.App.Preferences;

public partial class AppearanceSettingsView : UserControl, IComponentConnector
{
	private bool _loading;

	private readonly DispatcherTimer _save = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(250L)
	};

	private readonly DispatcherTimer _scaleSave = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(250L)
	};

	private int? _pendingScalePercent;

	private bool _draggingScale;

	private MainWindow? PreviewOwner
	{
		get
		{
			Window window = Window.GetWindow((DependencyObject)(object)this);
			return ((window != null) ? window.Owner : null) as MainWindow;
		}
	}

	internal void PrepareThemeReview(string id)
	{
		((Selector)Theme).SelectedItem = ThemeManager.Choices.First((ThemeChoice t) => t.Id == id);
	}

	public AppearanceSettingsView()
	{
		InitializeComponent();
		_loading = true;
		PresentationPreference settings = PresentationSettings.Current;
		InterfaceMotion.IsChecked = settings.InterfaceTransitions;
		((RangeBase)MainInterfaceScale).Minimum = 100.0;
		((RangeBase)MainInterfaceScale).Maximum = 150.0;
		TouchSlider mainInterfaceScale = MainInterfaceScale;
		double tickFrequency = (((RangeBase)MainInterfaceScale).SmallChange = 5.0);
		((Slider)mainInterfaceScale).TickFrequency = tickFrequency;
		((RangeBase)MainInterfaceScale).LargeChange = 10.0;
		((RangeBase)MainInterfaceScale).Value = settings.MainInterfacePercent;
		((ItemsControl)Theme).ItemsSource = ThemeManager.Choices;
		((Selector)Theme).SelectedItem = ThemeManager.Choices.FirstOrDefault((ThemeChoice t) => t.Id == settings.Theme) ?? ThemeManager.Choices[0];
		((ToggleButton)SolidIcons).IsChecked = settings.IconStyle != "layered";
		((ToggleButton)LayeredIcons).IsChecked = settings.IconStyle == "layered";
		SelectionFill.IsChecked = settings.SelectionBackground;
		ComboBox selectionEffect = SelectionEffect;
		string selectionIconEffect = settings.SelectionIconEffect;
		int selectedIndex = ((!(selectionIconEffect == "none")) ? ((!(selectionIconEffect == "theme")) ? 1 : 2) : 0);
		((Selector)selectionEffect).SelectedIndex = selectedIndex;
		((ToggleButton)Sounds).IsChecked = settings.SoundEnabled;
		((RangeBase)Volume).Value = settings.EffectiveShutterVolume;
		((RangeBase)PageVolume).Value = settings.EffectivePageVolume;
		ReloadOutputs();
		((ItemsControl)Cue).ItemsSource = new string[2] { "低沉快门", "轻柔翻页" };
		((Selector)Cue).SelectedIndex = 0;
		_loading = false;
		_save.Tick += (object? _, EventArgs _) =>
		{
			Store();
		};
		_scaleSave.Tick += (object? _, EventArgs _) =>
		{
			SaveMainInterfaceScale();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			FlushPending();
		};
	}

	private void ReloadOutputs()
	{
		string selected = (((Selector)Outputs).SelectedItem as SoundDevice)?.Id ?? PresentationSettings.Current.OutputDevice ?? "none";
		List<SoundDevice> list = new List<SoundDevice>
		{
			new SoundDevice("none", "不播放 · 请选择设备", 0u)
		};
		list.AddRange(SoundFeedback.Devices());
		if (!list.Any((SoundDevice d) => d.Id == selected))
		{
			list.Add(new SoundDevice(selected, "已选择的设备未连接", 0u));
		}
		bool loading = _loading;
		_loading = true;
		try
		{
			((ItemsControl)Outputs).ItemsSource = list;
			((Selector)Outputs).SelectedItem = list.First((SoundDevice d) => d.Id == selected);
		}
		finally
		{
			_loading = loading;
		}
	}

	private void OutputOpened(object? sender, EventArgs e)
	{
		ReloadOutputs();
	}

	private void ThemeChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			Store();
		}
	}

	private void IconStyleChanged(object sender, RoutedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			RadioButton val = (RadioButton)((sender is RadioButton) ? sender : null);
			if (val != null && (((ToggleButton)val).IsChecked ?? false))
			{
				Store();
			}
		}
	}

	private void SoundChanged(object sender, RoutedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			Store();
		}
	}

	private void OutputChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			Store();
		}
	}

	private void SelectionChanged(object sender, RoutedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			Store();
		}
	}

	private void SelectionEffectChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_loading && IsLoaded)
		{
			Store();
		}
	}

	private void MainInterfaceScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (!_loading && IsLoaded)
		{
			int value = (int)e.NewValue;
			_pendingScalePercent = value;
			PreviewOwner?.PreviewInterfaceScale(value);
			_scaleSave.Stop();
			if (!_draggingScale)
			{
				_scaleSave.Start();
			}
		}
	}

	private void MainInterfaceScaleDragStarted(object sender, DragStartedEventArgs e)
	{
		_draggingScale = true;
		_scaleSave.Stop();
	}

	private void MainInterfaceScaleDragCompleted(object sender, DragCompletedEventArgs e)
	{
		_draggingScale = false;
		SaveMainInterfaceScale();
	}

	private void SaveMainInterfaceScale()
	{
		_scaleSave.Stop();
		int? pendingScalePercent = _pendingScalePercent;
		if (!pendingScalePercent.HasValue)
		{
			return;
		}
		int valueOrDefault = pendingScalePercent.GetValueOrDefault();
		_pendingScalePercent = null;
		try
		{
			PresentationPreference current = PresentationSettings.Current;
			if (current.MainInterfacePercent != valueOrDefault)
			{
				PresentationSettings.Save(current with
				{
					MainInterfacePercent = valueOrDefault
				});
			}
		}
		catch (Exception ex)
		{
			_loading = true;
			try
			{
				((RangeBase)MainInterfaceScale).Value = PresentationSettings.Current.MainInterfacePercent;
			}
			finally
			{
				_loading = false;
			}
			MessageBox.Show(Window.GetWindow((DependencyObject)(object)this), "主界面缩放未保存：" + ex.Message, "望舒展台");
		}
		finally
		{
			PreviewOwner?.PreviewInterfaceScale(null);
		}
	}

	private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (VolumeValue != null)
		{
			VolumeValue.Text = $"{e.NewValue:P0}";
		}
		if (!_loading && IsLoaded)
		{
			_save.Stop();
			_save.Start();
		}
	}

	private void PageVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (PageVolumeValue != null)
		{
			PageVolumeValue.Text = $"{e.NewValue:P0}";
		}
		if (!_loading && IsLoaded)
		{
			_save.Stop();
			_save.Start();
		}
	}

	private void Store()
	{
		_save.Stop();
		try
		{
			string text = (((Selector)Outputs).SelectedItem as SoundDevice)?.Id;
			PresentationPreference presentationPreference = PresentationSettings.Current with
			{
				Theme = ((((Selector)Theme).SelectedItem as ThemeChoice)?.Id ?? "qinghui"),
				SoundEnabled = (((ToggleButton)Sounds).IsChecked == true),
				OutputDevice = ((text == "none") ? null : text),
				Volume = ((RangeBase)Volume).Value,
				ShutterVolume = ((RangeBase)Volume).Value,
				PageVolume = ((RangeBase)PageVolume).Value,
				IconStyle = ((((ToggleButton)LayeredIcons).IsChecked == true) ? "layered" : "solid"),
				SelectionBackground = (SelectionFill.IsChecked == true)
			};
			object selectedItem = ((Selector)SelectionEffect).SelectedItem;
			object obj = ((selectedItem is ComboBoxItem) ? selectedItem : null);
			presentationPreference = presentationPreference with
			{
				SelectionIconEffect = (((obj != null) ? ((FrameworkElement)obj).Tag : null) as string) ?? "layered",
				InterfaceTransitions = InterfaceMotion.IsChecked == true
			};
			PresentationSettings.Save(presentationPreference);
			SoundStatus.Text = ((((ToggleButton)Sounds).IsChecked == true && text == "none") ? "请选择音效输出设备。" : "设置已保存");
		}
		catch (Exception ex)
		{
			SoundStatus.Text = "设置未保存：" + ex.Message;
		}
	}

	internal void FlushPending()
	{
		if (_save.IsEnabled)
		{
			Store();
		}
		SaveMainInterfaceScale();
	}

	internal async Task CheckAsync(Action<bool, string> check)
	{
		check(InterfaceMotion.IsChecked == true && PresentationSettings.Current.InterfaceTransitions, "旧配置默认启用操作过渡动画");
		InterfaceMotion.IsChecked = false;
		check(!PresentationSettings.Current.InterfaceTransitions, "可以关闭面板和按钮过渡动画");
		InterfaceMotion.IsChecked = true;
		check(((ToggleButton)LayeredIcons).IsChecked == true && PresentationSettings.Current.IconStyle == "layered", "未指定图标时默认使用 B 叠层图标");
		SelectionFill.IsChecked = false;
		check(!PresentationSettings.Current.SelectionBackground && (int)DockAppearance.Instance.BackgroundVisibility == 2, "可关闭底栏选中底色");
		((Selector)SelectionEffect).SelectedIndex = 2;
		check(PresentationSettings.Current.SelectionIconEffect == "theme", "主题色填充即时保存");
		((Selector)SelectionEffect).SelectedIndex = 0;
		check(PresentationSettings.Current.SelectionIconEffect == "none", "可关闭图标选中效果");
		SelectionFill.IsChecked = true;
		((Selector)SelectionEffect).SelectedIndex = 1;
		check(PresentationSettings.Current.SelectionBackground && PresentationSettings.Current.SelectionIconEffect == "layered", "可恢复小叠层与浅色底板");
		((ToggleButton)SolidIcons).IsChecked = true;
		check(PresentationSettings.Current.IconStyle == "solid", "选择实心图标立即保存");
		((ToggleButton)LayeredIcons).IsChecked = true;
		check(PresentationSettings.Current.IconStyle == "layered", "选择 B 层叠图标立即保存");
		Theme.IsDropDownOpen = true;
		((Selector)Theme).SelectedItem = ThemeManager.Choices[2];
		Theme.IsDropDownOpen = false;
		check(PresentationSettings.Current.Theme == "sage" && PresentationSettings.Current.IconStyle == "layered", "切换主题即时保存并保留 B 图标风格");
		((RangeBase)Volume).Value = 0.52;
		await WaitSavedAsync(() => Math.Abs(PresentationSettings.Current.Volume - 0.52) < 0.001);
		check(Math.Abs(PresentationSettings.Current.Volume - 0.52) < 0.001, "音量滑杆延迟保存");
		((ToggleButton)Sounds).IsChecked = true;
		check(PresentationSettings.Current.SoundEnabled && PresentationSettings.Current.OutputDevice == null, "启用音效仍须明确选择输出设备");
		SoundDevice device = SoundFeedback.Devices().FirstOrDefault((SoundDevice d) => d.Id != "default");
		if ((object)device != null)
		{
			((Selector)Outputs).SelectedItem = ((IEnumerable)((ItemsControl)Outputs).Items).Cast<SoundDevice>().First((SoundDevice d) => d.Id == device.Id);
			ReloadOutputs();
			check(PresentationSettings.Current.OutputDevice == device.Id && (((Selector)Outputs).SelectedItem as SoundDevice)?.Id == device.Id, "音频设备记忆稳定标识且刷新后保持选择");
		}
		check(string.IsNullOrEmpty(SoundFeedback.LastError), "设置音效不会触发试听或播放");
		((ToggleButton)SolidIcons).IsChecked = true;
		check(PresentationSettings.Current.IconStyle == "solid", "可切回 A 实心图标");
		((RangeBase)PageVolume).Value = 0.18;
		await WaitSavedAsync(() => Math.Abs(PresentationSettings.Current.EffectivePageVolume - 0.18) < 0.001);
		check(Math.Abs(PresentationSettings.Current.EffectivePageVolume - 0.18) < 0.001 && Math.Abs(PresentationSettings.Current.EffectiveShutterVolume - 0.52) < 0.001, "两种音效分别保存音量互不影响");
		check(((CollectionView)((ItemsControl)Cue).Items).Count == 2, "试听列表仅保留快门与翻页");
		((RangeBase)Volume).Value = 0.61;
	}

	private static async Task WaitSavedAsync(Func<bool> saved)
	{
		Stopwatch elapsed = Stopwatch.StartNew();
		while (!saved())
		{
			if (elapsed.Elapsed.TotalSeconds > 3.0)
			{
				throw new TimeoutException("音量设置未及时保存");
			}
			await Task.Delay(30);
		}
	}

	private async void Audition(object sender, RoutedEventArgs e)
	{
		Store();
		string outputDevice = PresentationSettings.Current.OutputDevice;
		TextBlock soundStatus = SoundStatus;
		soundStatus.Text = (await SoundFeedback.PlayAsync((SoundCue)Math.Max(0, ((Selector)Cue).SelectedIndex), outputDevice, (((Selector)Cue).SelectedIndex == 0) ? ((RangeBase)Volume).Value : ((RangeBase)PageVolume).Value)) ?? "试听完成";
	}

}
