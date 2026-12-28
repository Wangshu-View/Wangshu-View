using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Capture;
using Exhibit.App.Controls;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public sealed class ScanSettingsView : UserControl
{
	private bool _loading;

	private bool _dirty;

	private ScanPreset _activePreset = ScanPreset.Comfortable;

	private static readonly ScanPreset[] VisiblePresets = new ScanPreset[2]
	{
		ScanPreset.Comfortable,
		ScanPreset.Clean
	};

	private readonly ComboBox _preset;

	private readonly CheckBox _automatic;

	private readonly CheckBox _paperLight;

	private readonly TextBlock _paperLightHint;

	private readonly Slider[] _sliders;

	private readonly TextBlock[] _values;

	private readonly TextBlock _custom;

	private readonly DispatcherTimer _saveTimer;

	public ScanSettingsView()
	{
		ComboBox val = new ComboBox();
		((ItemsControl)val).ItemsSource = new string[2] { "自然作业", "纯净作业" };
		_preset = val;
		_automatic = new CheckBox
		{
			Content = "拍照后自动处理（取消即“不处理”）",
			Margin = new Thickness(0.0, 12.0, 0.0, 0.0)
		};
		_paperLight = new CheckBox
		{
			Content = "纸面光照增强（试用）",
			Margin = new Thickness(0.0, 12.0, 0.0, 0.0)
		};
		_paperLightHint = new TextBlock
		{
			Text = "先校正纸面光照，再按下方参数增强。后台处理时间会增加。",
			TextWrapping = (TextWrapping)2,
			FontSize = 11.0,
			Margin = new Thickness(25.0, 6.0, 0.0, 0.0)
		};
		_sliders = new Slider[4];
		_values = new TextBlock[4];
		_custom = new TextBlock
		{
			Margin = new Thickness(0.0, 6.0, 0.0, 14.0)
		};
		_saveTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(250L)
		};
		Brush val2 = (Brush)FindResource((object)"TextSecondary");
		((FrameworkElement)_preset).Style = (Style)FindResource((object)"Field");
		_custom.Foreground = val2;
		StackPanel val3 = new StackPanel();
		((Panel)val3).Children.Add((UIElement)new TextBlock
		{
			Text = "扫描处理",
			FontSize = 21.0,
			FontWeight = FontWeights.SemiBold
		});
		((Panel)val3).Children.Add((UIElement)(object)_custom);
		StackPanel val4 = new StackPanel();
		((Panel)val4).Children.Add((UIElement)new TextBlock
		{
			Text = "处理预设",
			FontWeight = FontWeights.SemiBold,
			Margin = new Thickness(0.0, 0.0, 0.0, 10.0)
		});
		((Panel)val4).Children.Add((UIElement)(object)_preset);
		((Panel)val4).Children.Add((UIElement)(object)_automatic);
		((Panel)val3).Children.Add((UIElement)(object)Card((UIElement)(object)val4));
		_paperLightHint.Foreground = val2;
		((Panel)val4).Children.Add((UIElement)(object)_paperLight);
		((Panel)val4).Children.Add((UIElement)(object)_paperLightHint);
		StackPanel val5 = new StackPanel();
		string[] array = new string[4] { "纸面明亮度", "微暖纸色", "字迹增强", "背景净化" };
		double[] array2 = new double[4] { 220.0, 0.0, 0.0, 0.0 };
		double[] array3 = new double[4] { 248.0, 1.0, 0.4, 1.0 };
		for (int i = 0; i < 4; i++)
		{
			DockPanel val6 = new DockPanel
			{
				Margin = new Thickness(0.0, (double)((i != 0) ? 10 : 0), 0.0, 4.0)
			};
			_values[i] = new TextBlock
			{
				Foreground = val2,
				HorizontalAlignment = (HorizontalAlignment)2
			};
			DockPanel.SetDock((UIElement)(object)_values[i], (Dock)2);
			((Panel)val6).Children.Add((UIElement)(object)_values[i]);
			((Panel)val6).Children.Add((UIElement)new TextBlock
			{
				Text = array[i]
			});
			((Panel)val5).Children.Add((UIElement)(object)val6);
			Slider val7 = new Slider
			{
				Minimum = array2[i],
				Maximum = array3[i],
				SmallChange = (array3[i] - array2[i]) / 100.0,
				LargeChange = (array3[i] - array2[i]) / 10.0,
				Style = (Style)FindResource((object)"SettingsSlider")
			};
			_sliders[i] = val7;
			((Panel)val5).Children.Add((UIElement)(object)val7);
			((RangeBase)val7).ValueChanged += (object _, RoutedPropertyChangedEventArgs<double> _) =>
			{
				ScheduleSave();
			};
		}
		((Panel)val3).Children.Add((UIElement)(object)Card((UIElement)(object)val5));
		Button val8 = new Button
		{
			Content = "恢复当前预设默认值",
			HorizontalAlignment = (HorizontalAlignment)0,
			Style = (Style)FindResource((object)"SmallButton")
		};
		((ButtonBase)val8).Click += (object _, RoutedEventArgs _) =>
		{
			Store(new ScanTuningState(ScanOptions.For(_activePreset), ((ToggleButton)_automatic).IsChecked == true));
		};
		((Panel)val3).Children.Add((UIElement)(object)val8);
		((Panel)val3).Children.Add((UIElement)new TextBlock
		{
			Text = "每个预设分别自动保存，只影响后续任务。自然作业保留浅字和彩色；纯净作业强化纸底与字迹，浅铅笔建议使用自然作业。",
			TextWrapping = (TextWrapping)2,
			Foreground = val2,
			Margin = new Thickness(0.0, 12.0, 0.0, 12.0),
			FontSize = 12.0
		});
		ButtonGlyph.SetIcon((DependencyObject)(object)val8, "Undo");
		foreach (TextBlock item in DescendantText((DependencyObject)(object)val3))
		{
			if (item.Foreground == val2)
			{
				((FrameworkElement)item).SetResourceReference(TextBlock.ForegroundProperty, (object)"TextSecondary");
			}
		}
		Content = (object)new ScrollViewer
		{
			Content = val3,
			VerticalScrollBarVisibility = (ScrollBarVisibility)1,
			HorizontalScrollBarVisibility = (ScrollBarVisibility)0,
			PanningMode = (PanningMode)2
		};
		((Selector)_preset).SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			if (!_loading && IsLoaded && ((Selector)_preset).SelectedIndex >= 0)
			{
				ScanPreset preset = VisiblePresets[((Selector)_preset).SelectedIndex];
				Flush();
				ScanTuningState state = ScanTuning.Load();
				Store(new ScanTuningState(ScanTuning.ForPreset(state, preset), ((ToggleButton)_automatic).IsChecked == true));
			}
		};
		((ToggleButton)_automatic).Checked += (object _, RoutedEventArgs _) =>
		{
			ScheduleSave();
		};
		((ToggleButton)_automatic).Unchecked += (object _, RoutedEventArgs _) =>
		{
			ScheduleSave();
		};
		((ToggleButton)_paperLight).Checked += (object _, RoutedEventArgs _) =>
		{
			ScheduleSave();
			Flush();
		};
		((ToggleButton)_paperLight).Unchecked += (object _, RoutedEventArgs _) =>
		{
			ScheduleSave();
			Flush();
		};
		_saveTimer.Tick += (object? _, EventArgs _) =>
		{
			Flush();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			Flush();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			Display(ScanTuning.Load());
		};
		Display(ScanTuning.Load());
	}

	private static IEnumerable<TextBlock> DescendantText(DependencyObject parent)
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(parent, i);
			TextBlock val = (TextBlock)(object)((child is TextBlock) ? child : null);
			if (val != null)
			{
				yield return val;
			}
			foreach (TextBlock item in DescendantText(child))
			{
				yield return item;
			}
		}
	}

	private Border Card(UIElement content)
	{
		return new Border
		{
			Child = content,
			Style = (Style)FindResource((object)"SettingsCard")
		};
	}

	private ScanTuningState Read()
	{
		return new ScanTuningState(new ScanOptions(_activePreset, ((RangeBase)_sliders[0]).Value, ((RangeBase)_sliders[1]).Value, ((RangeBase)_sliders[2]).Value, ((RangeBase)_sliders[3]).Value, _activePreset == ScanPreset.Clean && ((ToggleButton)_paperLight).IsChecked == true), ((ToggleButton)_automatic).IsChecked == true);
	}

	private void UpdateValues()
	{
		for (int i = 0; i < 4; i++)
		{
			_values[i].Text = ((i == 0) ? $"{((RangeBase)_sliders[i]).Value:0}" : $"{((RangeBase)_sliders[i]).Value * 100.0:0}%");
		}
		Slider[] sliders = _sliders;
		for (int j = 0; j < sliders.Length; j++)
		{
			((UIElement)sliders[j]).IsEnabled = true;
		}
		CheckBox paperLight = _paperLight;
		TextBlock paperLightHint = _paperLightHint;
		int num = ((_activePreset != ScanPreset.Clean) ? 2 : 0);
		Visibility visibility = (Visibility)num;
		((UIElement)paperLightHint).Visibility = (Visibility)num;
		((UIElement)paperLight).Visibility = visibility;
		_custom.Text = ((Read().Options == ScanOptions.For(_activePreset)) ? "默认参数 · 自动保存" : "自定义参数 · 自动保存");
	}

	private void Display(ScanTuningState state)
	{
		_loading = true;
		try
		{
			_activePreset = state.Options.Preset;
			((Selector)_preset).SelectedIndex = Array.IndexOf(VisiblePresets, _activePreset);
			((ToggleButton)_automatic).IsChecked = state.AutoQueue;
			((ToggleButton)_paperLight).IsChecked = state.Options.DocResPaperLight;
			double[] array = new double[4]
			{
				state.Options.PaperBrightness,
				state.Options.Warmth,
				state.Options.InkStrength,
				state.Options.BackgroundStrength
			};
			for (int i = 0; i < 4; i++)
			{
				((RangeBase)_sliders[i]).Value = array[i];
			}
			UpdateValues();
		}
		finally
		{
			_loading = false;
		}
	}

	private void Store(ScanTuningState state)
	{
		_saveTimer.Stop();
		_dirty = false;
		try
		{
			ScanTuning.Save(state);
			ScanPreferences.Save((ScanPresetChoice)state.Options.Preset);
			Display(state);
		}
		catch (Exception ex)
		{
			MessageBox.Show("设置未保存：" + ex.Message);
			Display(ScanTuning.Load());
		}
	}

	private void ScheduleSave()
	{
		if (!_loading && IsLoaded && ((Selector)_preset).SelectedIndex >= 0)
		{
			UpdateValues();
			_dirty = true;
			_saveTimer.Stop();
			_saveTimer.Start();
		}
	}

	private void Flush()
	{
		_saveTimer.Stop();
		if (_dirty)
		{
			Store(Read());
		}
	}

	internal void FlushPending()
	{
		Flush();
	}

	internal void PreparePaperLightReview()
	{
		Display(new ScanTuningState(ScanOptions.For(ScanPreset.Clean)));
	}

	internal void CheckPaperLightSettings(Action<bool, string> check)
	{
		ScanTuningState state = ScanTuning.Load();
		try
		{
			((Selector)_preset).SelectedIndex = Array.IndexOf(VisiblePresets, ScanPreset.Clean);
			check((int)((UIElement)_paperLight).Visibility == 0 && ((ToggleButton)_paperLight).IsChecked != true, "纯净作业可见额外光照开关且默认关闭");
			((ToggleButton)_paperLight).IsChecked = true;
			FlushPending();
			check(ScanTuning.Load().Options.DocResPaperLight && ((UIElement)_sliders[0]).IsEnabled, "光照开关持久保存且常规调节仍可用");
			((RangeBase)_sliders[1]).Value = 0.17;
			((Selector)_preset).SelectedIndex = Array.IndexOf(VisiblePresets, ScanPreset.Comfortable);
			check((int)((UIElement)_paperLight).Visibility == 2 && !ScanTuning.Load().Options.DocResPaperLight, "其他预设不启用额外光照模型");
			((Selector)_preset).SelectedIndex = Array.IndexOf(VisiblePresets, ScanPreset.Clean);
			check(((ToggleButton)_paperLight).IsChecked == true && ((UIElement)_sliders[0]).IsEnabled, "重新选择预设恢复光照开关与独立参数");
			check(Math.Abs(((RangeBase)_sliders[1]).Value - 0.17) < 0.001, "快速切换预设前保存尚未到时的滑块值");
			ScanSettingsView scanSettingsView = new ScanSettingsView();
			check(((ToggleButton)scanSettingsView._paperLight).IsChecked == true && Math.Abs(((RangeBase)scanSettingsView._sliders[1]).Value - 0.17) < 0.001, "重新创建设置页恢复光照开关与参数");
		}
		finally
		{
			Store(state);
		}
	}
}
