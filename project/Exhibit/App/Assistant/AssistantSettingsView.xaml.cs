using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Exhibit.App.Assistant;

public partial class AssistantSettingsView : UserControl, IComponentConnector
{
	private readonly DispatcherTimer _refresh = new DispatcherTimer((DispatcherPriority)4)
	{
		Interval = TimeSpan.FromSeconds(1L)
	};

	private readonly List<ComboBox> _keys = new List<ComboBox>();

	private string _path = "";

	private bool _loading = true;

	private bool _checking;

	private bool _starting;

	public AssistantSettingsView()
	{
		InitializeComponent();
		Command.Text = AssistantConfig.Command;
		for (int i = 1; i <= 5; i++)
		{
			DockPanel val = new DockPanel
			{
				Margin = new Thickness(0.0, 3.0, 0.0, 3.0)
			};
			((Panel)val).Children.Add((UIElement)new TextBlock
			{
				Text = $"按键 {i}",
				Width = 84.0,
				VerticalAlignment = (VerticalAlignment)1
			});
			ComboBox val2 = new ComboBox
			{
				ItemsSource = DeckButtons.Choices,
				Style = (Style)FindResource((object)"Field"),
				MinHeight = 42.0
			};
			((Selector)val2).SelectionChanged += Change;
			((Panel)val).Children.Add((UIElement)(object)val2);
			((Panel)Keys).Children.Add((UIElement)(object)val);
			_keys.Add(val2);
		}
		AssistantOptions assistantOptions = AssistantConfig.Load();
		Frozen.IsChecked = assistantOptions.Frozen;
		Preload.IsChecked = assistantOptions.Preload;
		Listen.IsChecked = assistantOptions.Listen;
		AutoLight.IsChecked = assistantOptions.AutoLight;
		OpenOnCover.IsChecked = assistantOptions.OpenOnCover;
		Suppress.IsChecked = assistantOptions.Suppress;
		_path = assistantOptions.CameraPath ?? "";
		for (int j = 0; j < 5; j++)
		{
			((Selector)_keys[j]).SelectedItem = assistantOptions.Bindings[j];
			if (((Selector)_keys[j]).SelectedIndex < 0)
			{
				((Selector)_keys[j]).SelectedIndex = 0;
			}
		}
		UpdateMode();
		_loading = false;
		_refresh.Tick += async (object? _, EventArgs _) =>
		{
			await RefreshAsync();
		};
		IsVisibleChanged += async (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (IsVisible)
			{
				_refresh.Start();
				await RefreshAsync();
			}
			else
			{
				_refresh.Stop();
			}
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			_refresh.Stop();
		};
	}

	private void UpdateMode()
	{
		bool valueOrDefault = Frozen.IsChecked == true;
		((UIElement)NormalGroup).Visibility = (Visibility)(valueOrDefault ? 2 : 0);
		((UIElement)FrozenGroup).Visibility = (Visibility)((!valueOrDefault) ? 2 : 0);
		((UIElement)Hardware).Visibility = (Visibility)((Listen.IsChecked != true) ? 2 : 0);
		PathLabel.Text = ((_path.Length == 0) ? "尚未选择程序" : _path);
		((UIElement)Suppress).IsEnabled = Listen.IsChecked == true && ClassroomAssistant.ValidTarget(_path);
		if (!((UIElement)Suppress).IsEnabled)
		{
			Suppress.IsChecked = false;
		}
		try
		{
			var val = Registration;
			string text;
			if (AssistantConfig.Registered())
			{
				text = "已登记当前用户的启动项";
			}
			else
			{
				text = ((Preload.IsChecked == true) ? "等待应用启动设置" : "登录启动已关闭");
			}
			((TextBlock)val).Text = text;
		}
		catch (Exception ex)
		{
			Registration.Text = ex.Message;
		}
	}

	private async void Change(object sender, RoutedEventArgs e)
	{
		if (_loading || !IsLoaded)
		{
			return;
		}
		UpdateMode();
		bool frozen = Frozen.IsChecked == true;
		AssistantOptions options = new AssistantOptions(frozen, frozen || Preload.IsChecked == true, Listen.IsChecked == true, OpenOnCover.IsChecked == true, Suppress.IsChecked == true, _path, _keys.Select((ComboBox k) => ((string)((Selector)k).SelectedItem) ?? "仅显示").ToArray(), AutoLight.IsChecked == true);
		try
		{
			AssistantConfig.Save(options);
			if (frozen || sender == ApplyLogin || (sender == Preload && Preload.IsChecked == false))
			{
				AssistantConfig.Register(options);
			}
			UpdateMode();
			string text = await AssistantConfig.Request(".control", options.NeedsHelper ? "reload" : "stop", 350);
			Feedback.Text = "已保存";
			if (text == null && options.NeedsHelper && !frozen && sender == ApplyLogin)
			{
				StartHelper(sender, e);
			}
			else if (text == null && options.NeedsHelper)
			{
				Feedback.Text = "已保存，点击「启动助手」后生效。";
			}
		}
		catch (Exception ex)
		{
			Feedback.Text = "应用设置失败：" + ex.Message;
		}
	}

	private async Task RefreshAsync()
	{
		if (_checking)
		{
			return;
		}
		_checking = true;
		try
		{
			string text = await AssistantConfig.Request(".control", "status", 600);
			AssistantStatus assistantStatus = ((text == null) ? null : JsonSerializer.Deserialize<AssistantStatus>(text));
			Running.Text = (((object)assistantStatus == null) ? "助手未运行" : "后台助手已运行");
			Cache.Text = assistantStatus?.Cache ?? "可点击下方按钮手动启动。";
			Device.Text = assistantStatus?.Device ?? "等待助手连接";
			((UIElement)LampControls).IsEnabled = assistantStatus?.Connected ?? false;
			if (!((UIElement)LampControls).IsEnabled)
			{
				LampResult.Text = "";
			}
			Signals.Text = (((object)assistantStatus == null) ? "" : $"{assistantStatus.Lights} · {assistantStatus.Cover}\n{assistantStatus.Button} · 已收到 {assistantStatus.Reports} 条事件");
			Conflict.Text = assistantStatus?.Conflict ?? "";
		}
		catch (Exception ex)
		{
			Running.Text = "状态读取失败：" + ex.Message;
		}
		finally
		{
			_checking = false;
		}
	}

	private async void SetLamp(object sender, RoutedEventArgs e)
	{
		Button val = (Button)((sender is Button) ? sender : null);
		if (val != null && ((FrameworkElement)val).Tag is string message)
		{
			TextBlock lampResult = LampResult;
			lampResult.Text = ((await AssistantConfig.Request(".control", message) == "queued") ? "已提交，请以上方设备回报为准。" : "未能发送，请检查助手和展台连接。");
		}
	}

	private async void StartHelper(object sender, RoutedEventArgs e)
	{
		if (_starting)
		{
			return;
		}
		if (Listen.IsChecked != true && Preload.IsChecked != true && Frozen.IsChecked != true)
		{
			Feedback.Text = "请先开启预加载或硬件监听。";
			return;
		}
		_starting = true;
		try
		{
			if (await AssistantConfig.Request(".control", "status", 400) != null)
			{
				Feedback.Text = "助手已运行";
				return;
			}
			AssistantConfig.Start();
			Feedback.Text = "已请求启动，请查看上方状态。";
		}
		catch (Exception ex)
		{
			Feedback.Text = ex.Message;
		}
		finally
		{
			_starting = false;
		}
	}

	private async void StopHelper(object sender, RoutedEventArgs e)
	{
		try
		{
			TextBlock feedback = Feedback;
			feedback.Text = ((await AssistantConfig.Request(".control", "stop") == "ok") ? "本次助手已停止" : "助手未响应或已退出");
		}
		catch (Exception ex)
		{
			Feedback.Text = ex.Message;
		}
	}

	private void ChooseCamera(object sender, RoutedEventArgs e)
	{
		OpenFileDialog val = new OpenFileDialog
		{
			Filter = "希沃视频展台|EasiCamera.exe",
			Title = "选择希沃视频展台的主程序"
		};
		if (((CommonDialog)val).ShowDialog(Window.GetWindow((DependencyObject)(object)this)) == true)
		{
			if (!ClassroomAssistant.ValidTarget(((FileDialog)val).FileName))
			{
				Feedback.Text = "请选择 EasiCamera.exe";
				return;
			}
			_path = ((FileDialog)val).FileName;
			Change(sender, e);
		}
	}

	private void CopyCommand(object sender, RoutedEventArgs e)
	{
		try
		{
			Clipboard.SetText(Command.Text);
			Feedback.Text = "已复制启动命令";
		}
		catch (Exception ex)
		{
			Feedback.Text = ex.Message;
		}
	}
}
