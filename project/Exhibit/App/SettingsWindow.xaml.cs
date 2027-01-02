using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Assistant;
using Exhibit.App.Canvas.Dx;
using Exhibit.App.Capture;
using Exhibit.App.Controls;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;
using Exhibit.App.Update;
using Microsoft.Win32;

namespace Exhibit.App;

public partial class SettingsWindow : Window, IComponentConnector
{
	private bool _restoringScope;

	private bool _restoringSharpAlbum;

	private bool _restoringPalm;

	private bool _restoringSpeedEraser;

	private bool _restoringLogLevel;

	private bool _updateBusy;

	private bool _updateExitStarted;

	private bool _updateClosing;

	private bool _perfBusy;

	private CancellationTokenSource? _perfCts;

	private CancellationTokenSource? _updateCts;

	private bool _introPlayed;

	private bool _introSkipped;

	private Button[] _navChildButtons = Array.Empty<Button>();

	private static readonly string[] NavGroupKeys = new string[] { "Capture", "Photos", "Display", "System" };

	private readonly TaskCompletionSource _introCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	private static readonly Brush UpdateSuccessBrush = FrozenBrush(47, 122, 87);

	private static readonly Brush UpdateErrorBrush = FrozenBrush(179, 58, 75);

	private enum UpdateTone
	{
		Neutral,
		Accent,
		Success,
		Error
	}

	internal async Task CheckSettingsAsync(string report)
	{
		SkipIntro();
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		List<string> passed = new List<string>();
		Check(((CollectionView)((ItemsControl)Groups).Items).Count == 10, "设置包含启动与硬件、批注、诊断、性能在内的全部十项");
		ShowWelcome();
		UpdateLayout();
		Check(((UIElement)WelcomeSection).IsVisible && (int)((UIElement)StorageSection).Visibility == 2 && (int)((UIElement)AboutSection).Visibility == 2 && ((Selector)Groups).SelectedIndex == -1, "进入设置默认显示欢迎页");
		IntroLayer.Visibility = Visibility.Visible;
		IntroLayer.Opacity = 1.0;
		SettingsBody.Opacity = 0.4;
		IntroLayer.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
		{
			RoutedEvent = UIElement.PreviewMouseDownEvent
		});
		UpdateLayout();
		Check(IntroLayer.Visibility == Visibility.Collapsed && SettingsBody.Opacity == 1.0, "点击开屏动画可打断并直接进入设置");
		Check(WelcomeVersionText.Text == "版本 " + UpdateService.CurrentVersionDisplay && AboutVersion.Text == "版本 " + UpdateService.CurrentVersionDisplay && UpdateStatus.Text == "当前版本 " + UpdateService.CurrentVersionDisplay, "欢迎页版本胶囊与关于页版本一致");
		VersionCapsule.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		UpdateLayout();
		Check(((Selector)Groups).SelectedIndex == 7 && ((UIElement)AboutSection).IsVisible && !((UIElement)WelcomeSection).IsVisible, "点击欢迎页版本胶囊进入关于页");
		HomeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		UpdateLayout();
		Check(((UIElement)WelcomeSection).IsVisible && ((Selector)Groups).SelectedIndex == -1, "点击侧栏标志返回欢迎页");
		RecommendedScaleButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		UpdateLayout();
		Check(((Selector)Groups).SelectedIndex == 4 && ((UIElement)AppearanceSection).IsVisible, "欢迎页推荐卡片跳转到外观与音效");
		HomeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		RecommendedPalmButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		UpdateLayout();
		Check(((Selector)Groups).SelectedIndex == 6 && ((UIElement)AnnotationSection).IsVisible, "欢迎页推荐卡片跳转到批注");
		HomeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		ImageSource source = AboutLogo.Source;
		BitmapSource val = (BitmapSource)(object)((source is BitmapSource) ? source : null);
		Check(val != null && val.PixelWidth == 256, "关于页使用256像素原图而非放大ICO首帧");
		((Selector)Groups).SelectedIndex = 8;
		UpdateLayout();
		Check(((UIElement)DiagnosticsSection).IsVisible && !((UIElement)AboutSection).IsVisible && LogLevelBox.Items.Count == 4 && DiagnosticsStatus != null, "诊断页显示日志等级、诊断包与日志文件夹入口");
		AppLogLevel savedLevel = AppLog.Level;
		_restoringLogLevel = false;
		LogLevelBox.SelectedIndex = 3 - (int)AppLogLevel.Debug;
		Check(AppLog.Level == AppLogLevel.Debug, "日志等级切换为调试立即生效");
		LogLevelBox.SelectedIndex = 3 - (int)savedLevel;
		Check(AppLog.Level == savedLevel, "日志等级可恢复原值");
		((Selector)Groups).SelectedIndex = 9;
		UpdateLayout();
		Check(((UIElement)PerformanceSection).IsVisible && !((UIElement)DiagnosticsSection).IsVisible
			&& PerformancePercent != null && PerformanceGrade != null && PerformanceMeasureButton != null, "性能页提供百分比、评价与检测入口");
		Check(DevicePerformance.GradeFor(92) == "流畅" && DevicePerformance.GradeFor(75) == "良好"
			&& DevicePerformance.GradeFor(55) == "一般" && DevicePerformance.GradeFor(35) == "偏慢"
			&& DevicePerformance.GradeFor(15) == "吃力", "性能评价按分级给出两字结论");
		ShowWelcome();
		UpdateLayout();
		Check(!NavCaptureChildren.IsVisible && !NavPhotosChildren.IsVisible && !NavDisplayChildren.IsVisible
			&& !NavSystemChildren.IsVisible && NavSystemArrow.Kind == "Expand", "四大分类默认闭合");
		NavGroupToggle(NavSystemHeader, RoutedEventArgs.Empty);
		UpdateLayout();
		Check(NavSystemChildren.IsVisible && NavSystemArrow.Kind == "Collapse", "设备与维护大项可展开");
		NavPerformanceButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		UpdateLayout();
		Check(((Selector)Groups).SelectedIndex == 9 && ((UIElement)PerformanceSection).IsVisible && NavSystemChildren.IsVisible, "点击分类中的性能子项可进入性能页");
		NavGroupToggle(NavSystemHeader, RoutedEventArgs.Empty);
		UpdateLayout();
		Check(!NavSystemChildren.IsVisible && NavSystemArrow.Kind == "Expand", "设备与维护大项可折叠");
		ShowWelcome();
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
		RecommendedSharpButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		Check(PresentationSettings.Current.SharpAlbumThumbnails && RecommendedSharpState.Text.Contains("已开启"), "欢迎页推荐卡片可直接开启高清缩略图");
		RecommendedSharpButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		Check(!PresentationSettings.Current.SharpAlbumThumbnails && SharpAlbumToggle.IsChecked == false, "再次点击推荐卡片恢复关闭并同步开关");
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
			Brush foreground = NavDisplayTitle.Foreground;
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
			Check((int)((UIElement)AnnotationSection).Visibility == 0 && (int)((UIElement)AboutSection).Visibility == 2, "批注设置页独立显示手掌橡皮选项");
			string palmDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)), "palm-profile-" + Guid.NewGuid().ToString("N").Substring(0, 6));
			Directory.CreateDirectory(palmDirectory);
			PalmEraserSettings.UseTransientStore(palmDirectory);
			Check(Math.Abs(PalmEraserSettings.Current.TriggerThresholdDip - 90.0) < 0.001 && Math.Abs(PalmEraserSettings.Current.DefaultSizeDip - 120.0) < 0.001, "手掌橡皮默认阈值 90 DIP、默认大小 120 DIP");
			((RangeBase)PalmThreshold).Value = 140.0;
			((RangeBase)PalmSize).Value = 180.0;
			Check(Math.Abs(PalmEraserSettings.Current.TriggerThresholdDip - 140.0) < 0.001 && Math.Abs(PalmEraserSettings.Current.DefaultSizeDip - 180.0) < 0.001, "调节手掌触发阈值与默认大小立即保存");
			PalmEraserSettings.UseTransientStore(palmDirectory);
			Check(Math.Abs(PalmEraserSettings.Current.TriggerThresholdDip - 140.0) < 0.001 && Math.Abs(PalmEraserSettings.Current.DefaultSizeDip - 180.0) < 0.001, "重新读取设置保留手掌橡皮参数");
			PalmEraserPreference palmSuggestion = PalmCalibrationWindow.Suggest(200.0);
			Check(palmSuggestion.TriggerThresholdDip < 200.0 && palmSuggestion.TriggerThresholdDip >= 90.0 && palmSuggestion.DefaultSizeDip >= 100.0 && palmSuggestion.DefaultSizeDip <= 200.0, "手掌校准按实测接触面积给出更合适的阈值与大小");
			PalmCalibrationWindow.ApplySuggestion(palmSuggestion);
			Check(Math.Abs(PalmEraserSettings.Current.TriggerThresholdDip - palmSuggestion.TriggerThresholdDip) < 0.001 && Math.Abs(PalmEraserSettings.Current.DefaultSizeDip - palmSuggestion.DefaultSizeDip) < 0.001, "应用校准结果后写入手掌橡皮设置");
			((Selector)Groups).SelectedIndex = 7;
			UpdateLayout();
			Check(((UIElement)AboutSection).IsVisible && !((UIElement)HelperSection).IsVisible && !((UIElement)AnnotationSection).IsVisible, "关于页与设备、批注页独立");
			Check(AboutVersion.Text == "版本 " + UpdateService.CurrentVersionDisplay && UpdateStatus.Text == "当前版本 " + UpdateService.CurrentVersionDisplay && CheckUpdateButton.IsEnabled && (int)UpdateProgressPanel.Visibility == 2, "关于页展示标志、版本信息与检查更新入口");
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
		SkipIntro();
		((Selector)Groups).SelectedIndex = 2;
	}

	internal void PrepareGroupReview(int group)
	{
		SkipIntro();
		((Selector)Groups).SelectedIndex = group;
	}

	internal void PrepareWelcomeReview()
	{
		SkipIntro();
		ShowWelcome();
	}

	public SettingsWindow()
	{
		InitializeComponent();
		_navChildButtons = new Button[]
		{
			NavStorageButton, NavAlbumButton, NavScanButton, NavCameraButton, NavAppearanceButton,
			NavStartupButton, NavPenButton, NavAboutButton, NavDiagnosticsButton, NavPerformanceButton
		};
		SyncNavSelection(-1);
		foreach (string key in NavGroupKeys)
		{
			if (FindName("Nav" + key + "Children") is StackPanel navChildren)
			{
				navChildren.Tag = "closed";
			}
		}
		IntroLayer.PreviewMouseDown += (object _, System.Windows.Input.MouseButtonEventArgs e) =>
		{
			e.Handled = true;
			SkipIntro();
		};
		StoragePath.Text = CaptureStore.Folder;
		((Selector)StartupScope).SelectedIndex = (int)AlbumStartupSettings.Load();
		SharpAlbumToggle.IsChecked = PresentationSettings.Current.SharpAlbumThumbnails;
		SpeedEraserToggle.IsChecked = SpeedEraserSettings.Current.Enabled;
		_restoringLogLevel = true;
		try
		{
			LogLevelBox.SelectedIndex = 3 - (int)AppLog.Level;
		}
		finally
		{
			_restoringLogLevel = false;
		}
		LogFolderText.Text = "日志目录：" + AppLog.Directory + "（按天分文件，保留 14 天；单文件超过 4MB 自动轮转）";
		_restoringPalm = true;
		try
		{
			PalmThreshold.Value = PalmEraserSettings.Current.TriggerThresholdDip;
			PalmSize.Value = PalmEraserSettings.Current.DefaultSizeDip;
		}
		finally
		{
			_restoringPalm = false;
		}
		string currentVersion = UpdateService.CurrentVersionDisplay;
		AboutVersion.Text = "版本 " + currentVersion;
		WelcomeVersionText.Text = "版本 " + currentVersion;
		UpdateStatus.Text = "当前版本 " + currentVersion;
		ShowWelcome();
		Loaded += OnSettingsLoaded;
		Closing += (object? _, CancelEventArgs _) =>
		{
			_introSkipped = true;
			_introCompletion.TrySetResult();
			_updateClosing = true;
			_updateCts?.Cancel();
			_perfCts?.Cancel();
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
		if (StorageSection == null || AlbumSection == null || ScanningSection == null || CameraSection == null || AppearanceSection == null || AboutSection == null || AnnotationSection == null || WelcomeSection == null || DiagnosticsSection == null || PerformanceSection == null)
		{
			return;
		}
		int selectedIndex = ((Selector)Groups).SelectedIndex;
		((UIElement)WelcomeSection).Visibility = (Visibility)((selectedIndex >= 0) ? 2 : 0);
		((UIElement)StorageSection).Visibility = (Visibility)((selectedIndex != 0) ? 2 : 0);
		((UIElement)AlbumSection).Visibility = (Visibility)((selectedIndex != 1) ? 2 : 0);
		((UIElement)ScanningSection).Visibility = (Visibility)((selectedIndex != 2) ? 2 : 0);
		((UIElement)CameraSection).Visibility = (Visibility)((selectedIndex != 3) ? 2 : 0);
		((UIElement)AppearanceSection).Visibility = (Visibility)((selectedIndex != 4) ? 2 : 0);
		if (selectedIndex == 5)
		{
			ContentControl helperSection = HelperSection;
			if (helperSection.Content == null)
			{
				helperSection.Content = new AssistantSettingsView();
			}
		}
		((UIElement)HelperSection).Visibility = (Visibility)((selectedIndex != 5) ? 2 : 0);
		((UIElement)AnnotationSection).Visibility = (Visibility)((selectedIndex != 6) ? 2 : 0);
		((UIElement)AboutSection).Visibility = (Visibility)((selectedIndex != 7) ? 2 : 0);
		((UIElement)DiagnosticsSection).Visibility = (Visibility)((selectedIndex != 8) ? 2 : 0);
		((UIElement)PerformanceSection).Visibility = (Visibility)((selectedIndex != 9) ? 2 : 0);
		SyncNavSelection(selectedIndex);
		if (selectedIndex >= 0)
		{
			AnimateContentEntry();
		}
		RefreshWelcomeStates();
	}

	private void NavItemClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button button && int.TryParse((string?)button.Tag, out int index))
		{
			((Selector)Groups).SelectedIndex = index;
		}
	}

	private bool AnimationsEnabled => !_introSkipped && SystemParameters.ClientAreaAnimation;

	private static DoubleAnimation EaseTo(double from, double to, double seconds)
	{
		return new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
		{
			EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
			FillBehavior = FillBehavior.HoldEnd
		};
	}

	private void SetNavGroupState(StackPanel children, Controls.LineIcon arrow, bool open)
	{
		children.BeginAnimation(FrameworkElement.HeightProperty, null);
		arrow.BeginAnimation(UIElement.OpacityProperty, null);
		children.Height = double.NaN;
		children.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
		children.Tag = open ? "open" : "closed";
		arrow.Kind = open ? "Collapse" : "Expand";
		arrow.Opacity = 1.0;
	}

	private void AnimateNavGroup(StackPanel children, Controls.LineIcon arrow, bool open)
	{
		children.BeginAnimation(FrameworkElement.HeightProperty, null);
		arrow.BeginAnimation(UIElement.OpacityProperty, null);
		children.Tag = open ? "open" : "closed";
		arrow.Kind = open ? "Collapse" : "Expand";
		arrow.BeginAnimation(UIElement.OpacityProperty, EaseTo(0.35, 1.0, 0.20));
		if (open)
		{
			children.Visibility = Visibility.Visible;
			children.Height = double.NaN;
			UpdateLayout();
			double target = Math.Max(24.0, children.ActualHeight);
			children.Height = 0.0;
			DoubleAnimation grow = EaseTo(0.0, target, 0.20);
			grow.Completed += delegate
			{
				if ((string?)children.Tag == "open")
				{
					children.BeginAnimation(FrameworkElement.HeightProperty, null);
					children.Height = double.NaN;
				}
			};
			children.BeginAnimation(FrameworkElement.HeightProperty, grow);
		}
		else
		{
			double from = Math.Max(0.0, children.ActualHeight);
			DoubleAnimation shrink = EaseTo(from, 0.0, 0.18);
			shrink.Completed += delegate
			{
				if ((string?)children.Tag == "closed")
				{
					children.BeginAnimation(FrameworkElement.HeightProperty, null);
					children.Height = double.NaN;
					children.Visibility = Visibility.Collapsed;
				}
			};
			children.BeginAnimation(FrameworkElement.HeightProperty, shrink);
		}
	}

	private void AnimateContentEntry()
	{
		if (!AnimationsEnabled || ContentArea == null || ContentSlide == null)
		{
			return;
		}
		ContentArea.BeginAnimation(UIElement.OpacityProperty, null);
		ContentSlide.BeginAnimation(TranslateTransform.XProperty, null);
		ContentArea.BeginAnimation(UIElement.OpacityProperty, EaseTo(0.55, 1.0, 0.22));
		ContentSlide.BeginAnimation(TranslateTransform.XProperty, EaseTo(14.0, 0.0, 0.22));
	}

	private void NavGroupToggle(object sender, EventArgs e)
	{
		if (sender is not Button button || button.Tag is not string key)
		{
			return;
		}
		if (FindName("Nav" + key + "Children") is not StackPanel children || FindName("Nav" + key + "Arrow") is not Controls.LineIcon arrow)
		{
			return;
		}
		bool open = (string?)children.Tag != "open";
		if (AnimationsEnabled)
		{
			AnimateNavGroup(children, arrow, open);
		}
		else
		{
			SetNavGroupState(children, arrow, open);
		}
	}

	private void CollapseAllNavGroups()
	{
		for (int i = 0; i < NavGroupKeys.Length; i++)
		{
			if (FindName("Nav" + NavGroupKeys[i] + "Children") is StackPanel children
				&& FindName("Nav" + NavGroupKeys[i] + "Arrow") is Controls.LineIcon arrow)
			{
				SetNavGroupState(children, arrow, false);
			}
		}
	}

	private void EnsureNavGroupVisible(int index)
	{
		string key = index switch
		{
			0 or 1 => "Photos",
			2 or 3 => "Capture",
			4 or 6 => "Display",
			_ => "System"
		};
		if (FindName("Nav" + key + "Children") is StackPanel children
			&& FindName("Nav" + key + "Arrow") is Controls.LineIcon arrow
			&& (string?)children.Tag != "open")
		{
			if (AnimationsEnabled)
			{
				AnimateNavGroup(children, arrow, true);
			}
			else
			{
				SetNavGroupState(children, arrow, true);
			}
		}
	}

	private void SyncNavSelection(int selectedIndex)
	{
		if (_navChildButtons.Length == 0)
		{
			return;
		}
		for (int i = 0; i < _navChildButtons.Length; i++)
		{
			Button button = _navChildButtons[i];
			bool selected = i == selectedIndex;
			if (selected)
			{
				button.SetResourceReference(Button.BackgroundProperty, "SelectionBackground");
			}
			else
			{
				button.ClearValue(Button.BackgroundProperty);
			}
			button.SetResourceReference(Button.ForegroundProperty, selected ? "AccentVioletText" : "TextPrimary");
			button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
		}
		if (selectedIndex >= 0)
		{
			EnsureNavGroupVisible(selectedIndex);
		}
	}

	private void ShowWelcome()
	{
		if (StorageSection == null || WelcomeSection == null)
		{
			return;
		}
		((Selector)Groups).SelectedIndex = -1;
		((UIElement)WelcomeSection).Visibility = Visibility.Visible;
		((UIElement)StorageSection).Visibility = Visibility.Collapsed;
		((UIElement)AlbumSection).Visibility = Visibility.Collapsed;
		((UIElement)ScanningSection).Visibility = Visibility.Collapsed;
		((UIElement)CameraSection).Visibility = Visibility.Collapsed;
		((UIElement)AppearanceSection).Visibility = Visibility.Collapsed;
		((UIElement)HelperSection).Visibility = Visibility.Collapsed;
		((UIElement)AnnotationSection).Visibility = Visibility.Collapsed;
		((UIElement)AboutSection).Visibility = Visibility.Collapsed;
		((UIElement)DiagnosticsSection).Visibility = Visibility.Collapsed;
		((UIElement)PerformanceSection).Visibility = Visibility.Collapsed;
		SyncNavSelection(-1);
		CollapseAllNavGroups();
		RefreshWelcomeStates();
	}

	private void RefreshWelcomeStates()
	{
		if (RecommendedSharpState == null)
		{
			return;
		}
		RecommendedSharpState.Text = PresentationSettings.Current.SharpAlbumThumbnails ? "已开启 · 点击关闭" : "已关闭 · 点击开启";
		RecommendedScaleState.Text = $"{PresentationSettings.Current.MainInterfacePercent}% · 推荐 110%";
		RecommendedPalmState.Text = $"阈值 {PalmEraserSettings.Current.TriggerThresholdDip:0} DIP";
	}

	private void GoHomeClick(object sender, RoutedEventArgs e)
	{
		ShowWelcome();
	}

	private void OpenAboutFromWelcome(object sender, RoutedEventArgs e)
	{
		((Selector)Groups).SelectedIndex = 7;
	}

	private void OpenAppearanceFromWelcome(object sender, RoutedEventArgs e)
	{
		((Selector)Groups).SelectedIndex = 4;
	}

	private void OpenAnnotationFromWelcome(object sender, RoutedEventArgs e)
	{
		((Selector)Groups).SelectedIndex = 6;
	}

	private void ToggleRecommendedSharp(object sender, RoutedEventArgs e)
	{
		bool next = !PresentationSettings.Current.SharpAlbumThumbnails;
		try
		{
			PresentationSettings.Save(PresentationSettings.Current with
			{
				SharpAlbumThumbnails = next
			});
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			MessageBox.Show((Window)(object)this, "高清缩略图设置未保存：" + ex.Message);
			return;
		}
		_restoringSharpAlbum = true;
		try
		{
			SharpAlbumToggle.IsChecked = next;
		}
		finally
		{
			_restoringSharpAlbum = false;
		}
		RefreshWelcomeStates();
	}

	private async void OnSettingsLoaded(object? sender, RoutedEventArgs e)
	{
		if (_introPlayed)
		{
			return;
		}
		_introPlayed = true;
		if (_introSkipped || !SystemParameters.ClientAreaAnimation)
		{
			SkipIntro();
			return;
		}
		await PlayIntroAsync();
	}

	internal void SkipIntro()
	{
		_introSkipped = true;
		_introCompletion.TrySetResult();
		if (IntroLayer == null || SettingsBody == null || WelcomeLogoHost == null)
		{
			return;
		}
		IntroOutline.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
		IntroFill.BeginAnimation(UIElement.OpacityProperty, null);
		IntroScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
		IntroScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
		IntroTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		IntroTranslate.BeginAnimation(TranslateTransform.YProperty, null);
		IntroLayer.BeginAnimation(UIElement.OpacityProperty, null);
		SettingsBody.BeginAnimation(UIElement.OpacityProperty, null);
		WelcomeLogoHost.BeginAnimation(UIElement.OpacityProperty, null);
		IntroLayer.Opacity = 1.0;
		IntroLayer.Visibility = Visibility.Collapsed;
		SettingsBody.Opacity = 1.0;
		WelcomeLogoHost.Opacity = 1.0;
	}

	private async Task PlayIntroAsync()
	{
		WelcomeLogoHost.Opacity = 0.0;
		SettingsBody.Opacity = 0.0;
		IntroFill.Opacity = 0.0;
		IntroScale.ScaleX = 1.0;
		IntroScale.ScaleY = 1.0;
		IntroTranslate.X = 0.0;
		IntroTranslate.Y = 0.0;
		IntroLayer.Opacity = 1.0;
		IntroLayer.Visibility = Visibility.Visible;
		UpdateLayout();
		double length = GeometryLength(IntroOutline.Data);
		double ratio = length / Math.Max(1.0, IntroOutline.StrokeThickness);
		IntroOutline.StrokeDashArray = new DoubleCollection { ratio, ratio };
		IntroOutline.StrokeDashOffset = ratio;
		// 阶段 1：1 秒描边。
		TaskCompletionSource drawDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		DoubleAnimation draw = new DoubleAnimation(ratio, 0.0, TimeSpan.FromSeconds(1.0))
		{
			FillBehavior = FillBehavior.HoldEnd
		};
		draw.Completed += delegate
		{
			drawDone.TrySetResult();
		};
		IntroOutline.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, draw);
		await Task.WhenAny(drawDone.Task, _introCompletion.Task);
		if (_introSkipped)
		{
			return;
		}
		// 阶段 2：填充为 logo 颜色。
		await Task.WhenAny(AnimateValue(IntroFill, UIElement.OpacityProperty, 0.0, 1.0, 0.28), _introCompletion.Task);
		if (_introSkipped)
		{
			return;
		}
		// 阶段 3：移动到欢迎页 logo 位置并缩小到目标尺寸。
		Point target = WelcomeLogoHost.TranslatePoint(new Point(WelcomeLogoHost.ActualWidth / 2.0, WelcomeLogoHost.ActualHeight / 2.0), IntroLayer);
		Point center = new Point(IntroLayer.ActualWidth / 2.0, IntroLayer.ActualHeight / 2.0);
		double scale = (WelcomeLogoHost.ActualWidth * 0.9) / IntroLogoRoot.ActualWidth;
		await Task.WhenAny(AnimateMove(target.X - center.X, target.Y - center.Y, scale, 0.42), _introCompletion.Task);
		if (_introSkipped)
		{
			return;
		}
		// 阶段 4：露出欢迎页与所有设置信息。
		WelcomeLogoHost.Opacity = 1.0;
		Task showBody = AnimateValue(SettingsBody, UIElement.OpacityProperty, 0.0, 1.0, 0.24);
		Task hideIntro = AnimateValue(IntroLayer, UIElement.OpacityProperty, 1.0, 0.0, 0.24);
		await Task.WhenAll(showBody, hideIntro);
		if (_introSkipped)
		{
			return;
		}
		IntroLayer.Visibility = Visibility.Collapsed;
		IntroLayer.Opacity = 1.0;
		SettingsBody.Opacity = 1.0;
		WelcomeLogoHost.Opacity = 1.0;
	}

	private static Task AnimateValue(UIElement target, DependencyProperty property, double from, double to, double seconds)
	{
		TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		DoubleAnimation animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
		{
			FillBehavior = FillBehavior.HoldEnd
		};
		animation.Completed += delegate
		{
			completion.TrySetResult();
		};
		target.BeginAnimation(property, animation);
		return completion.Task;
	}

	private Task AnimateMove(double dx, double dy, double scale, double seconds)
	{
		TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		Duration duration = new Duration(TimeSpan.FromSeconds(seconds));
		CubicEase ease = new CubicEase
		{
			EasingMode = EasingMode.EaseInOut
		};
		DoubleAnimation moveX = new DoubleAnimation(dx, duration)
		{
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		DoubleAnimation moveY = new DoubleAnimation(dy, duration)
		{
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		DoubleAnimation scaleX = new DoubleAnimation(scale, duration)
		{
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		DoubleAnimation scaleY = new DoubleAnimation(scale, duration)
		{
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		moveY.Completed += delegate
		{
			completion.TrySetResult();
		};
		IntroTranslate.BeginAnimation(TranslateTransform.XProperty, moveX);
		IntroTranslate.BeginAnimation(TranslateTransform.YProperty, moveY);
		IntroScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
		IntroScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
		return completion.Task;
	}

	private static double GeometryLength(Geometry geometry)
	{
		PathGeometry flattened = geometry.GetFlattenedPathGeometry();
		double total = 0.0;
		foreach (PathFigure figure in flattened.Figures)
		{
			Point previous = figure.StartPoint;
			foreach (PathSegment segment in figure.Segments)
			{
				if (segment is PolyLineSegment polyline)
				{
					foreach (Point point in polyline.Points)
					{
						total += (point - previous).Length;
						previous = point;
					}
				}
				else if (segment is LineSegment line)
				{
					total += (line.Point - previous).Length;
					previous = line.Point;
				}
			}
			if (figure.IsClosed)
			{
				total += (figure.StartPoint - previous).Length;
			}
		}
		return total;
	}

	private void PalmSettingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (!IsLoaded || _restoringPalm || PalmThreshold == null || PalmSize == null)
		{
			return;
		}
		try
		{
			PalmEraserSettings.Save(PalmEraserSettings.Current with
			{
				TriggerThresholdDip = PalmThreshold.Value,
				DefaultSizeDip = PalmSize.Value
			});
			RefreshWelcomeStates();
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			_restoringPalm = true;
			try
			{
				PalmThreshold.Value = PalmEraserSettings.Current.TriggerThresholdDip;
				PalmSize.Value = PalmEraserSettings.Current.DefaultSizeDip;
			}
			finally
			{
				_restoringPalm = false;
			}
			MessageBox.Show((Window)(object)this, "手掌橡皮设置未保存：" + ex.Message);
		}
	}

	private void SpeedEraserChanged(object sender, RoutedEventArgs e)
	{
		if (!IsLoaded || _restoringSpeedEraser || SpeedEraserToggle == null)
		{
			return;
		}
		bool enabled = SpeedEraserToggle.IsChecked == true;
		try
		{
			SpeedEraserSettings.Save(new SpeedEraserPreference(enabled));
			AppLog.Info("settings", "speed-eraser=" + enabled);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			_restoringSpeedEraser = true;
			try
			{
				SpeedEraserToggle.IsChecked = SpeedEraserSettings.Current.Enabled;
			}
			finally
			{
				_restoringSpeedEraser = false;
			}
			MessageBox.Show((Window)(object)this, "速度橡皮设置未保存：" + ex.Message);
		}
	}

	private void StartPalmCalibration(object sender, RoutedEventArgs e)
	{
		PalmCalibrationWindow palmCalibrationWindow = new PalmCalibrationWindow();
		((Window)palmCalibrationWindow).Owner = (Window)(object)this;
		bool? flag = ((Window)palmCalibrationWindow).ShowDialog();
		if (flag == true)
		{
			_restoringPalm = true;
			try
			{
				PalmThreshold.Value = PalmEraserSettings.Current.TriggerThresholdDip;
				PalmSize.Value = PalmEraserSettings.Current.DefaultSizeDip;
			}
			finally
			{
				_restoringPalm = false;
			}
		}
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
			RefreshWelcomeStates();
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

	private void LogLevelChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!IsLoaded || _restoringLogLevel || LogLevelBox == null)
		{
			return;
		}
		if (LogLevelBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<AppLogLevel>(tag, ignoreCase: true, out AppLogLevel level))
		{
			AppLog.Level = level;
		}
	}

	private void CreateDiagnostics(object sender, RoutedEventArgs e)
	{
		try
		{
			DiagnosticsStatus.Text = "正在生成诊断包…";
			string path = DiagnosticBundle.Create();
			AppLog.Info("diagnostics", "bundle created: " + path);
			DiagnosticsStatus.Text = "已生成：" + path;
			try
			{
				Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
				{
					UseShellExecute = true
				});
			}
			catch (Exception)
			{
			}
		}
		catch (Exception ex)
		{
			DiagnosticsStatus.Text = "生成失败：" + ex.Message;
			AppLog.Error("diagnostics", "bundle failed: " + ex.Message);
		}
	}

	private async void MeasurePerformance(object sender, RoutedEventArgs e)
	{
		if (_perfBusy)
		{
			return;
		}
		_perfBusy = true;
		CancellationTokenSource cts = new CancellationTokenSource();
		_perfCts = cts;
		PerformanceMeasureButton.IsEnabled = false;
		PerformanceBusy.Visibility = Visibility.Visible;
		PerformanceStatus.Text = "正在实测约 2 秒，请保持此窗口可见…";
		PerformancePercent.Text = "—%";
		PerformanceGrade.Text = "检测中";
		try
		{
			MainWindow? main = Application.Current.MainWindow as MainWindow;
			PerformanceReport report = await DevicePerformance.MeasureAsync(() =>
			{
				if (main != null)
				{
					return main.GetPerformanceCounters();
				}
				return new PerformanceCounters(0L, 0L, 0L, 0.0, false, false, null, WsDrawCanvasHost.IsHardwareAvailable);
			});
			if (cts.IsCancellationRequested)
			{
				return;
			}
			PerformancePercent.Text = report.Percent + "%";
			PerformanceGrade.Text = report.Grade;
			PerformanceStatus.Text = "已完成本设备实测。可重新检测以反映当前负载。";
			PerformanceUiText.Text = "界面：" + report.UiText;
			PerformanceDxText.Text = "绘制：" + report.DxText;
			PerformanceStreamText.Text = "实况：" + report.StreamText;
			AppLog.Info("performance", $"score={report.Percent}% grade={report.Grade} uiP95={report.UiP95Ms:F1}ms dxFps={report.DxFps:F1} delivery={report.DeliveryPercent:F0}%");
		}
		catch (Exception ex)
		{
			if (!cts.IsCancellationRequested)
			{
				PerformanceStatus.Text = "检测失败：" + ex.Message;
				PerformanceGrade.Text = "待测";
				AppLog.Error("performance", "measure failed: " + ex.Message);
			}
		}
		finally
		{
			if (ReferenceEquals(_perfCts, cts))
			{
				_perfCts = null;
			}
			cts.Dispose();
			_perfBusy = false;
			if (!_updateClosing)
			{
				PerformanceMeasureButton.IsEnabled = true;
				PerformanceBusy.Visibility = Visibility.Collapsed;
			}
		}
	}

	private void OpenLogFolder(object sender, RoutedEventArgs e)
	{
		try
		{
			string text = AppLog.Directory;
			Directory.CreateDirectory(text);
			Process.Start(new ProcessStartInfo(text)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			MessageBox.Show((Window)(object)this, "无法打开日志目录：" + ex.Message);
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

	private async void CheckUpdate(object sender, RoutedEventArgs e)
	{
		if (_updateBusy)
		{
			return;
		}
		_updateBusy = true;
		_updateExitStarted = false;
		CancellationTokenSource cts = new CancellationTokenSource();
		_updateCts = cts;
		CheckUpdateButton.IsEnabled = false;
		CheckUpdateButton.Content = "正在检查…";
		UpdateProgressPanel.Visibility = Visibility.Collapsed;
		UpdateProgressBar.Value = 0.0;
		UpdatePercent.Text = "";
		UpdatePhase.Text = "";
		SetUpdateStatus("正在检查更新…", "正在连接 GitHub Releases 获取最新版本信息。", UpdateTone.Neutral);
		try
		{
			UpdateCheckResult result = await UpdateService.CheckLatestAsync(cts.Token);
			if (result.Status != UpdateCheckStatus.UpdateAvailable || result.Release == null || result.Asset == null)
			{
				SetUpdateStatus("当前已是最新版本", $"当前版本 v{result.CurrentVersion} 已是最新，无需更新。", UpdateTone.Success);
				return;
			}
			await InstallUpdateAsync(result, result.Release, result.Asset, cts.Token);
		}
		catch (OperationCanceledException)
		{
			if (!_updateClosing)
			{
				SetUpdateStatus("已取消更新", "可随时重新点击「检查更新」。", UpdateTone.Neutral);
			}
		}
		catch (UpdateException ex)
		{
			if (!_updateClosing)
			{
				SetUpdateStatus("更新未完成", ex.Message, UpdateTone.Error);
			}
		}
		catch (Exception ex)
		{
			CrashJournal.Write("update", ex);
			if (!_updateClosing)
			{
				SetUpdateStatus("检查更新失败", FriendlyUpdateError(ex), UpdateTone.Error);
			}
		}
		finally
		{
			if (ReferenceEquals(_updateCts, cts))
			{
				_updateCts = null;
			}
			cts.Dispose();
			_updateBusy = false;
			if (!_updateExitStarted && !_updateClosing)
			{
				CheckUpdateButton.IsEnabled = true;
				CheckUpdateButton.Content = "检查更新";
			}
		}
	}

	private async Task InstallUpdateAsync(UpdateCheckResult result, ReleaseInfo release, ReleaseAsset asset, CancellationToken cancellationToken)
	{
		string versionLabel = "v" + release.Version;
		SetUpdateStatus($"发现新版本 {versionLabel}", $"当前版本 v{result.CurrentVersion}，正在准备下载 {asset.Name}。", UpdateTone.Accent);
		UpdateProgressPanel.Visibility = Visibility.Visible;
		UpdateProgressBar.Value = 0.0;
		UpdatePercent.Text = "0%";
		UpdatePhase.Text = "准备下载更新…";
		string jobDir = Path.Combine(Path.GetTempPath(), "WangshuUpdate", "job-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(jobDir);
		bool launched = false;
		try
		{
			string zipPath = Path.Combine(jobDir, SafeUpdateFileName(asset.Name));
			Progress<DownloadProgress> downloadProgress = new Progress<DownloadProgress>(delegate(DownloadProgress p)
			{
				double num = (p.Fraction ?? 0.0) * 100.0;
				UpdateProgressBar.Value = num;
				UpdatePercent.Text = $"{num:0}%";
				string active = UpdateService.ActiveSourceName;
				string via = (string.IsNullOrEmpty(active) || active == "GitHub 直连") ? "GitHub 直连" : $"加速源 {active}";
				if (p.Total.HasValue)
				{
					UpdatePhase.Text = $"正在下载更新 · {FormatBytes(p.Received)} / {FormatBytes(p.Total.Value)} · {via}";
				}
				else
				{
					UpdatePhase.Text = $"正在下载更新 · 已下载 {FormatBytes(p.Received)} · {via}";
				}
			});
			await UpdateService.DownloadAsync(asset, zipPath, downloadProgress, cancellationToken);
			UpdateProgressBar.Value = 0.0;
			UpdatePercent.Text = "0%";
			UpdatePhase.Text = "正在解压更新文件…";
			SetUpdateStatus($"正在准备更新 {versionLabel}", "下载完成，正在解压更新文件并校验完整性。", UpdateTone.Accent);
			Progress<double> extractProgress = new Progress<double>(delegate(double value)
			{
				double num = Math.Clamp(value * 100.0, 0.0, 100.0);
				UpdateProgressBar.Value = num;
				UpdatePercent.Text = $"{num:0}%";
			});
			string stagedRoot = await UpdateInstaller.StageAsync(zipPath, jobDir, extractProgress, cancellationToken);
			try
			{
				File.Delete(zipPath);
			}
			catch
			{
			}
			UpdateProgressBar.Value = 100.0;
			UpdatePercent.Text = "100%";
			UpdatePhase.Text = "更新已就绪，正在重启软件…";
			SetUpdateStatus($"正在应用更新 {versionLabel}", "软件即将退出并替换文件，完成后会自动重新启动并保留全部设置。", UpdateTone.Accent);
			UpdateInstaller.LaunchStagedUpdater(stagedRoot, AppContext.BaseDirectory, jobDir);
			launched = true;
			_updateExitStarted = true;
			Close();
			Application.Current.Shutdown();
		}
		finally
		{
			if (!launched)
			{
				TryDeleteDirectory(jobDir);
			}
		}
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch
		{
		}
	}

	private void SetUpdateStatus(string title, string detail, UpdateTone tone)
	{
		UpdateStatus.Text = title;
		UpdateStatus.Foreground = tone switch
		{
			UpdateTone.Success => UpdateSuccessBrush,
			UpdateTone.Error => UpdateErrorBrush,
			UpdateTone.Accent => (Brush)FindResource("AccentVioletText"),
			_ => (Brush)FindResource("TextPrimary")
		};
		UpdateDetail.Text = detail;
	}

	private static string FriendlyUpdateError(Exception ex)
	{
		return ex switch
		{
			HttpRequestException => "无法连接 GitHub，请检查网络后重试。",
			TaskCanceledException => "连接超时，请检查网络后重试。",
			JsonException => "GitHub 返回的数据无法解析，请稍后重试。",
			UnauthorizedAccessException => "没有权限写入更新文件，请检查安装目录权限。",
			IOException io => "读写更新文件失败：" + io.Message,
			_ => ex.Message
		};
	}

	private static string FormatBytes(long bytes)
	{
		if (bytes >= 1073741824L)
		{
			return $"{(double)bytes / 1073741824.0:0.00} GB";
		}
		if (bytes >= 1048576L)
		{
			return $"{(double)bytes / 1048576.0:0.0} MB";
		}
		if (bytes >= 1024L)
		{
			return $"{(double)bytes / 1024.0:0} KB";
		}
		return bytes + " B";
	}

	private static string SafeUpdateFileName(string name)
	{
		string text = Path.GetFileName(name);
		if (string.IsNullOrWhiteSpace(text))
		{
			text = "update.zip";
		}
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		foreach (char oldChar in invalidFileNameChars)
		{
			text = text.Replace(oldChar, '_');
		}
		if (!text.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
		{
			text += ".zip";
		}
		return text;
	}

	private static Brush FrozenBrush(byte r, byte g, byte b)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush(Color.FromRgb(r, g, b));
		solidColorBrush.Freeze();
		return solidColorBrush;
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
