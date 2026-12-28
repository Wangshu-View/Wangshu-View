using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Assistant;
using Exhibit.App.Capture;
using Exhibit.App.Controls;
using Exhibit.App.Preferences;
using Microsoft.Win32;

namespace Exhibit.App;

public partial class SettingsWindow : Window, IComponentConnector
{
	private bool _restoringScope;

	private bool _restoringSharpAlbum;

	internal async Task CheckSettingsAsync(string report)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		List<string> passed = new List<string>();
		Check(((CollectionView)((ItemsControl)Groups).Items).Count == 7, "设置包含启动与硬件在内的七组");
		ImageSource source = AboutLogo.Source;
		BitmapSource val = (BitmapSource)(object)((source is BitmapSource) ? source : null);
		Check(val != null && val.PixelWidth == 256, "关于页使用256像素原图而非放大ICO首帧");
		string albumProfile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)), "album-profile-" + Guid.NewGuid().ToString("N").Substring(0, 6));
		Directory.CreateDirectory(albumProfile);
		string profileFile = Path.Combine(albumProfile, "presentation.json");
		File.WriteAllText(profileFile, "{\"Theme\":\"sky\",\"SoundEnabled\":false,\"OutputDevice\":null,\"Volume\":0.42,\"CompactAlbum\":false}");
		PresentationSettings.UseTransientStore(albumProfile);
		((Selector)Groups).SelectedIndex = 1;
		UpdateLayout();
		Check(PresentationSettings.Current.MainInterfacePercent == 110, "旧版未指定缩放的配置默认采用 110% 主界面缩放");
		Check(PresentationSettings.Current.Theme == "sky" && Math.Abs(PresentationSettings.Current.Volume - 0.42) < 0.001 && PresentationSettings.Current.IconStyle == "layered", "兼容旧相册配置，未指定图标时默认使用叠层");
		Check(((UIElement)StartupScope).IsVisible && ((UIElement)SharpAlbumToggle).IsVisible && FindName("CompactAlbumToggle") == null, "相册设置提供高清缩略图和启动恢复范围");
		SharpAlbumToggle.IsChecked = true;
		PresentationSettings.UseTransientStore(albumProfile);
		Check(PresentationSettings.Current.SharpAlbumThumbnails, "高清缩略图设置可保存与恢复");
		SharpAlbumToggle.IsChecked = false;
		PresentationPreference presentationPreference = new PresentationPreference("qinghui", SoundEnabled: false, null, 0.4);
		Check(Math.Abs(presentationPreference.EffectiveShutterVolume - 0.28) < 0.001 && Math.Abs(presentationPreference.EffectivePageVolume - 0.22) < 0.001, "旧单音量配置迁移为温和的双音量");
		PresentationPreference presentationPreference2 = presentationPreference with
		{
			ShutterVolume = 0.0,
			PageVolume = 0.8
		};
		Check(presentationPreference2.EffectiveShutterVolume == 0.0 && presentationPreference2.EffectivePageVolume == 0.8, "单独静音不影响另一个音效");
		((Selector)Groups).SelectedIndex = 2;
		UpdateLayout();
		ScanningSection.CheckPaperLightSettings(Check);
		((Selector)Groups).SelectedIndex = 3;
		UpdateLayout();
		Expander val2 = Descendants<Expander>((DependencyObject)(object)CameraDefaults).First();
		((FrameworkElement)val2).ApplyTemplate();
		((ToggleButton)((FrameworkTemplate)((Control)val2).Template).FindName("HeaderToggle", (FrameworkElement)(object)val2)).IsChecked = true;
		UpdateLayout();
		Check(val2.IsExpanded && ((UIElement)(FrameworkElement)((FrameworkElement)CameraDefaults).FindName("Parameters")).IsVisible, "自定义设备参数折叠栏仍可正常展开");
		((Selector)Groups).SelectedIndex = 4;
		Check((int)((UIElement)AppearanceSection).Visibility == 0 && (int)((UIElement)StorageSection).Visibility == 2, "分组切换只显示当前设置页");
		TouchSlider scale = AppearanceSection.MainInterfaceScale;
		UpdateLayout();
		Thumb thumb = ((Track)((FrameworkTemplate)((Control)scale).Template).FindName("PART_Track", (FrameworkElement)(object)scale)).Thumb;
		Check(((FrameworkElement)thumb).ActualHeight >= 44.0 && ((FrameworkElement)thumb).ActualWidth >= 44.0 && ((Slider)scale).IsMoveToPointEnabled, "缩放滑条的滑块适合触摸，并可轻点轨道调整");
		((UIElement)thumb).RaiseEvent((RoutedEventArgs)new DragStartedEventArgs(0.0, 0.0)
		{
			RoutedEvent = Thumb.DragStartedEvent
		});
		((RangeBase)scale).Value = 130.0;
		((RangeBase)scale).Value = 135.0;
		await Task.Delay(350);
		Check(((RangeBase)scale).Value == 135.0 && PresentationSettings.Current.MainInterfacePercent == 110, "拖动期间显示中间缩放值，尚未保存");
		((UIElement)thumb).RaiseEvent((RoutedEventArgs)new DragCompletedEventArgs(0.0, 0.0, false)
		{
			RoutedEvent = Thumb.DragCompletedEvent
		});
		Check(PresentationSettings.Current.MainInterfacePercent == 135, "松手后保存 135% 主界面缩放");
		PresentationSettings.UseTransientStore(albumProfile);
		Check(PresentationSettings.Current.MainInterfacePercent == 135, "重新读取设置后保留滑条选定的缩放");
		await CheckSliderTouchAsync(Check);
		await AppearanceSection.CheckAsync(Check);
		PresentationSettings.Save(PresentationSettings.Current with
		{
			IconStyle = "layered"
		});
		PresentationSettings.UseTransientStore(albumProfile);
		Check(PresentationSettings.Current.IconStyle == "layered" && PresentationSettings.Current.SelectionBackground && PresentationSettings.Current.SelectionIconEffect == "layered", "重新读取设置保留图标与底栏选中效果");
		PresentationSettings.Save(PresentationSettings.Current with
		{
			IconStyle = "solid"
		});
		AssistantOptions defaults;
		DeckButtons buttons;
		using (JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(profileFile)))
		{
			Check(!jsonDocument.RootElement.TryGetProperty("CompactAlbum", out var _), "保存设置时不再写入废弃的相册比例字段");
			Brush foreground = ((Control)(ListBoxItem)((ItemsControl)Groups).Items[4]).Foreground;
			SolidColorBrush val3 = (SolidColorBrush)(object)((foreground is SolidColorBrush) ? foreground : null);
			Check(val3 != null && val3.Color == ((SolidColorBrush)FindResource((object)"AccentVioletText")).Color, "主题即时更新已存在控件的动态资源");
			((Selector)Groups).SelectedIndex = 5;
			UpdateLayout();
			Check(HelperSection.Content is AssistantSettingsView && ((UIElement)HelperSection).IsVisible && !((UIElement)AboutSection).IsVisible, "启动与硬件独立分组");
			AssistantSettingsView assistantSettingsView = (AssistantSettingsView)HelperSection.Content;
			Check(assistantSettingsView.Command.Text.EndsWith(" --assistant") && ((Panel)assistantSettingsView.Keys).Children.Count == 5, "外部启动命令与五个实体键映射");
			Check(new AssistantOptions().RegisterAtLogin && !new AssistantOptions(Frozen: true).RegisterAtLogin, "普通电脑默认预读，还原模式免登记");
			Check(!new AssistantOptions(Frozen: false, Preload: false, Listen: false).NeedsHelper && new AssistantOptions(Frozen: false, Preload: false).NeedsHelper, "硬件监听可独立于预读运行");
			Check(DeckProtocol.Decode(new byte[8] { 170, 187, 204, 1, 3, 0, 0, 0 }) == "Key3" && DeckProtocol.Decode(new byte[5] { 0, 187, 204, 1, 5 }) == "Key5", "HID报告编号和按键位置");
			Check(DeckProtocol.Decode(new byte[10] { 0, 187, 204, 12, 0, 0, 0, 1, 0, 0 }) == "开盖" && DeckProtocol.Decode(new byte[10] { 0, 187, 204, 12, 0, 0, 0, 0, 0, 0 }) == "合盖", "开合报告");
			Check(DeckProtocol.Decode(new byte[10] { 0, 187, 204, 2, 1, 2, 0, 1, 50, 0 }) == "补光灯开" && DeckProtocol.Decode(new byte[8] { 0, 187, 204, 3, 1, 0, 0, 2 }) == "触摸灯闪烁", "两类灯光状态分离");
			Check(DeckProtocol.Decode(new byte[4] { 0, 187, 204, 1 }) == "" && DeckProtocol.Decode(new byte[5] { 0, 0, 0, 1, 3 }) == "" && DeckProtocol.Decode(new byte[5] { 0, 187, 204, 1, 7 }) == "", "无效报文不触发动作");
			Check(DeckProtocol.Matches("\\?\\hid#VID_1FF7&PID_0F16&mi_00") && !DeckProtocol.Matches("vid_046d&pid_0f16"), "仅识别指定厂商和机型");
			defaults = new AssistantOptions();
			Check(defaults.Listen && defaults.AutoLight && !defaults.Suppress, "默认监听、自动开补光灯，冲突处理需手动开启");
			buttons = new DeckButtons();
			Check(Press(3, 0L) == "打开望舒" && Press(1, 100L) == "快门", "实体键启动与快门连续操作互不吞键");
			Check(Press(1, 200L) == null && Press(1, 250L) == null && Press(1, 600L) == "快门", "连续重复上报只拍一次，松开后可再次拍摄");
			Check(Press(4, 610L) == "上一页" && Press(5, 620L) == "下一页" && Press(2, 650L) == null, "翻页与仅显示按键映射");
			Check(buttons.Resolve(defaults with
			{
				Listen = false
			}, "Key3", 900L) == null && buttons.Resolve(defaults with
			{
				OpenOnCover = true
			}, "开盖", 900L) == "打开望舒" && buttons.Resolve(defaults, "开盖", 950L) == null, "关闭监听与开盖唤起互不干扰");
			Check(buttons.Resolve(defaults with
			{
				Keys = new string[5] { "下一页", "仅显示", "打开望舒", "上一页", "快门" }
			}, "Key1", 1100L) == "下一页", "五键按机型重映射");
			byte[] array = DeckProtocol.Output(64, true);
			Check(array.Length == 64 && ((ReadOnlySpan<byte>)array.AsSpan(0, 9)).SequenceEqual((ReadOnlySpan<byte>)new byte[9] { 170, 187, 204, 2, 2, 2, 0, 1, 50 }) && array.Skip(9).All((byte v) => v == 0), "补光灯默认开灯帧、亮度与接口补齐");
			Check(MemoryExtensions.SequenceEqual<byte>(DeckProtocol.Output(9, false), new byte[9] { 170, 187, 204, 2, 2, 2, 0, 0, 0 }) && DeckProtocol.Output(8, true).Length == 0 && DeckProtocol.Output(4097, false).Length == 0, "手动关灯指令与输出长度保护");
			Check(DeckProtocol.Decode(new byte[5] { 170, 187, 204, 4, 1 }) == "心跳" && MemoryExtensions.SequenceEqual<byte>(DeckProtocol.Output(5, null), new byte[5] { 170, 187, 204, 4, 0 }), "设备心跳应答");
			Check(DeckProtocol.Decode(new byte[5] { 102, 187, 204, 1, 1 }) == "" && Press(6, 1200L) == null, "非展台报告编号和越界键均忽略");
			DateTime now = DateTime.Now;
			Check(ClassroomAssistant.InWindow(now.AddSeconds(5.0), now) && !ClassroomAssistant.InWindow(now.AddSeconds(7.0), now) && !ClassroomAssistant.ValidTarget(Environment.ProcessPath), "冲突处理限定时间与应用");
			((Selector)Groups).SelectedIndex = 6;
			UpdateLayout();
			Check(((UIElement)AboutSection).IsVisible && !((UIElement)HelperSection).IsVisible, "关于页与设备页独立");
			((RangeBase)scale).Value = 140.0;
			Close();
			Check(PresentationSettings.Current.MainInterfacePercent == 140, "关闭设置时保存尚未提交的滑条值");
			Check(Math.Abs(PresentationSettings.Current.Volume - 0.61) < 0.001, "关闭设置刷出待保存的音量修改");
			string directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)), "settings-profile-" + Guid.NewGuid().ToString("N").Substring(0, 6));
			PresentationPreference current = PresentationSettings.Current;
			PresentationSettings.UseTransientStore(directory);
			Check(PresentationSettings.Current.Theme == "qinghui" && PresentationSettings.Current.MainInterfacePercent == 110, "没有配置的新环境使用默认主题及 110% 缩放");
			File.WriteAllText(report, JsonSerializer.Serialize(new
			{
				Passed = passed,
				VerifiedState = current
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		void Check(bool condition, string name)
		{
			if (!condition)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		string? Press(int id, long time)
		{
			DeckButtons deckButtons = buttons;
			AssistantOptions options = defaults;
			InlineArray8<byte> buffer = default;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 0) = 170;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 1) = 187;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 2) = 204;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 3) = 1;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 4) = (byte)id;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 5) = 0;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 6) = 0;
			_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray8<byte>, byte>(ref buffer, 7) = 0;
			return deckButtons.Resolve(options, DeckProtocol.Decode(_003CPrivateImplementationDetails_003E.InlineArrayAsReadOnlySpan<InlineArray8<byte>, byte>(in buffer, 8)), time);
		}
	}

	private async Task CheckSliderTouchAsync(Action<bool, string> check)
	{
		ScrollViewer scroll = Descendants<ScrollViewer>((DependencyObject)(object)AppearanceSection).First();
		PresentationSource source = PresentationSource.FromVisual((Visual)(object)this);
		int id = 910;
		TouchSlider[] array = new TouchSlider[3] { AppearanceSection.MainInterfaceScale, AppearanceSection.Volume, AppearanceSection.PageVolume };
		foreach (TouchSlider slider in array)
		{
			((FrameworkElement)slider).BringIntoView();
			UpdateLayout();
			double verticalOffset = scroll.VerticalOffset;
			Track track = (Track)((FrameworkTemplate)((Control)slider).Template).FindName("PART_Track", (FrameworkElement)(object)slider);
			string name = AutomationProperties.GetName((DependencyObject)(object)slider);
			MainWindow.DiagnosticTouch finger = new MainWindow.DiagnosticTouch(id++, (UIElement)(object)track, source);
			double half = ((FrameworkElement)track.Thumb).ActualWidth / 2.0;
			double y = ((FrameworkElement)track).ActualHeight / 2.0;
			double range = ((FrameworkElement)track).ActualWidth - 2.0 * half;
			Point point = ((UIElement)track.Thumb).TranslatePoint(new Point(half, y), (UIElement)(object)track);
			finger.Down(point);
			try
			{
				check((object)((TouchDevice)finger).Captured == slider, name + "按下滑块后取得触摸控制权");
				finger.Move(new Point(half + range * 0.39, y + 16.0));
				UpdateLayout();
				double num = ((RangeBase)slider).Minimum + (((RangeBase)slider).Maximum - ((RangeBase)slider).Minimum) * 0.4;
				check(Math.Abs((((RangeBase)slider).Value - num) / (((RangeBase)slider).Maximum - ((RangeBase)slider).Minimum)) < 0.02 && scroll.VerticalOffset == verticalOffset, name + "斜向拖动时数值跟手，页面保持原位");
				if (slider == AppearanceSection.MainInterfaceScale)
				{
					await Task.Delay(320);
					check(PresentationSettings.Current.MainInterfacePercent == 135, "手指停留期间仅预览缩放");
				}
				finger.Move(new Point(((FrameworkElement)track).ActualWidth + 12.0, y));
				check(((RangeBase)slider).Value == ((RangeBase)slider).Maximum, name + "滑出右边界时可达最大值");
			}
			finally
			{
				finger.Up();
			}
			check(((TouchDevice)finger).Captured == null, name + "松手释放触摸");
			if (slider == AppearanceSection.MainInterfaceScale)
			{
				check(PresentationSettings.Current.MainInterfacePercent == 150, "拖动松手后立即保存缩放");
			}
			MainWindow.DiagnosticTouch diagnosticTouch = new MainWindow.DiagnosticTouch(id++, (UIElement)(object)track, source);
			diagnosticTouch.Down(new Point(half + range * 0.7, y));
			diagnosticTouch.Up();
			check(Math.Abs(((RangeBase)slider).Value - (((RangeBase)slider).Minimum + 0.7 * (((RangeBase)slider).Maximum - ((RangeBase)slider).Minimum))) < 0.01, name + "轻触轨道可定位");
		}
		check(PresentationSettings.Current.MainInterfacePercent == 135, "轻触轨道后保存新的缩放值");
		await Task.Delay(350);
		check(Math.Abs(PresentationSettings.Current.EffectiveShutterVolume - 0.7) < 0.01 && Math.Abs(PresentationSettings.Current.EffectivePageVolume - 0.7) < 0.01, "触摸调整的两路音量均可保存");
		scroll.ScrollToTop();
		UpdateLayout();
	}

	private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(root, i);
			T val = (T)(object)((child is T) ? child : null);
			if (val != null)
			{
				yield return val;
			}
			foreach (T item in Descendants<T>(child))
			{
				yield return item;
			}
		}
	}

	internal void PrepareScanReview()
	{
		((Selector)Groups).SelectedIndex = 2;
	}

	internal void PrepareGroupReview(int group)
	{
		((Selector)Groups).SelectedIndex = group;
	}

	public SettingsWindow()
	{
		InitializeComponent();
		StoragePath.Text = CaptureStore.Folder;
		((Selector)StartupScope).SelectedIndex = (int)AlbumStartupSettings.Load();
		SharpAlbumToggle.IsChecked = PresentationSettings.Current.SharpAlbumThumbnails;
		Version version = typeof(SettingsWindow).Assembly.GetName().Version;
		AboutVersion.Text = (((object)version == null) ? "Wangshu View" : $"Wangshu View · {version.Major}.{version.Minor}.{version.Build}");
		Closing += (object? _, CancelEventArgs _) =>
		{
			ScanningSection.FlushPending();
			AppearanceSection.FlushPending();
			CameraDefaults.FlushParameters();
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

	private void GroupChanged(object sender, SelectionChangedEventArgs e)
	{
		if (StorageSection == null || AlbumSection == null || ScanningSection == null || CameraSection == null || AppearanceSection == null || AboutSection == null)
		{
			return;
		}
		((UIElement)StorageSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 0) ? 2 : 0);
		((UIElement)AlbumSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 1) ? 2 : 0);
		((UIElement)ScanningSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 2) ? 2 : 0);
		((UIElement)CameraSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 3) ? 2 : 0);
		((UIElement)AppearanceSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 4) ? 2 : 0);
		if (((Selector)Groups).SelectedIndex == 5)
		{
			ContentControl helperSection = HelperSection;
			if (helperSection.Content == null)
			{
				object obj = (helperSection.Content = new AssistantSettingsView());
			}
		}
		((UIElement)HelperSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 5) ? 2 : 0);
		((UIElement)AboutSection).Visibility = (Visibility)((((Selector)Groups).SelectedIndex != 6) ? 2 : 0);
	}

	private void ScopeChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!IsLoaded || _restoringScope || ((Selector)StartupScope).SelectedIndex < 0)
		{
			return;
		}
		try
		{
			AlbumStartupSettings.Save((AlbumStartupScope)((Selector)StartupScope).SelectedIndex);
		}
		catch (Exception ex)
		{
			MessageBox.Show((Window)(object)this, "未保存相册设置：" + ex.Message);
			_restoringScope = true;
			try
			{
				((Selector)StartupScope).SelectedIndex = (int)AlbumStartupSettings.Load();
			}
			finally
			{
				_restoringScope = false;
			}
		}
	}

	private void SharpAlbumChanged(object sender, RoutedEventArgs e)
	{
		if (!IsLoaded || _restoringSharpAlbum)
		{
			return;
		}
		try
		{
			PresentationSettings.Save(PresentationSettings.Current with
			{
				SharpAlbumThumbnails = (SharpAlbumToggle.IsChecked == true)
			});
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			_restoringSharpAlbum = true;
			try
			{
				SharpAlbumToggle.IsChecked = PresentationSettings.Current.SharpAlbumThumbnails;
			}
			finally
			{
				_restoringSharpAlbum = false;
			}
			MessageBox.Show((Window)(object)this, "高清缩略图设置未保存：" + ex.Message);
		}
	}

	private void OpenDiagnostics(object sender, RoutedEventArgs e)
	{
		try
		{
			string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
			Directory.CreateDirectory(text);
			Process.Start(new ProcessStartInfo(text)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show((Window)(object)this, "无法打开诊断目录：" + ex.Message);
		}
	}

	private void Done(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void ChooseFolder(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog val = new OpenFolderDialog
		{
			Title = "选择照片保存位置"
		};
		if (((CommonDialog)val).ShowDialog((Window)(object)this) != true)
		{
			return;
		}
		try
		{
			StorageSettings.SetFolder(val.FolderName);
			StoragePath.Text = CaptureStore.Folder;
		}
		catch (Exception ex)
		{
			MessageBox.Show((Window)(object)this, "保存位置未更改：" + ex.Message, "存储");
		}
	}

	private void OpenFolder(object sender, RoutedEventArgs e)
	{
		try
		{
			Directory.CreateDirectory(CaptureStore.Folder);
			Process.Start(new ProcessStartInfo(CaptureStore.Folder)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show((Window)(object)this, "无法打开文件夹：" + ex.Message, "存储");
		}
	}

}
