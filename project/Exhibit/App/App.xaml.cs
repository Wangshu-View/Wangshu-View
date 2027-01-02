using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Audio;
using Exhibit.App.Canvas.Dx;
using Exhibit.App.Capture;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;
using Exhibit.App.Startup;
using Exhibit.App.Update;

namespace Exhibit.App;

public partial class App : Application
{
	private StartupSplash? _startupSplash;

	internal void BeginStartupCard()
	{
		ShutdownMode = (ShutdownMode)2;
		try
		{
			_startupSplash = StartupSplash.Start(PresentationSettings.Current.Theme);
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-card", error);
		}
	}

	internal void EndStartupCard()
	{
		_startupSplash?.Dispose();
		_startupSplash = null;
	}

	protected override async void OnStartup(StartupEventArgs e)
	{
		_003C_003En__0(e);
		if (e.Args == null || e.Args.Length == 0)
		{
			_ = CameraService.PrewarmAsync();
		}
		ThemeManager.Apply(PresentationSettings.Current.Theme);
		if (e.Args.Length == 0)
		{
			BeginStartupCard();
			StartupTimingJournal.Record("程序初始化", StartupTimingJournal.ManagedEntry, "运行环境、WPF 应用资源及主题已准备");
			await ShowMainWindowWithStartupCardAsync();
			return;
		}
		string[] args = e.Args;
		if (args != null && args.Length >= 2 && args[0] == "--apply-update")
		{
			ShutdownMode = (ShutdownMode)2;
			try
			{
				UpdateProgressWindow updateWindow = new UpdateProgressWindow(args);
				updateWindow.Closed += (object? _, EventArgs _) => Shutdown();
				updateWindow.Show();
			}
			catch (Exception updateApplyError)
			{
				CrashJournal.Write("update-apply", updateApplyError);
				Environment.ExitCode = 1;
				Shutdown();
			}
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--update-checks")
		{
			ShutdownMode = (ShutdownMode)2;
			try
			{
				Environment.ExitCode = await UpdateChecks.RunAsync(args[1]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--update-live-check")
		{
			ShutdownMode = (ShutdownMode)2;
			try
			{
				Environment.ExitCode = await UpdateChecks.RunLiveAsync(args[1]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--update-flow-test")
		{
			ShutdownMode = (ShutdownMode)2;
			try
			{
				Environment.ExitCode = await UpdateChecks.RunFlowAsync(args[1]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-input")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawInputChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-live")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawLiveChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-gesture")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawGestureChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-page")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawPageChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-airspace")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawAirspaceChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-warpcheck")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawWarpChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-livemode")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawLiveModeChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-erasechecks")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawEraseChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-livecache")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawLiveCacheChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-scenewatch")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawSceneWatchChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-margin")
		{
			string wsReport = args[1];
			try { System.IO.File.WriteAllText(wsReport, "started", Encoding.UTF8); } catch (Exception we) { System.IO.File.WriteAllText(wsReport + ".err", "flush-fail:" + we.Message, Encoding.UTF8); }
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawMarginChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-movecheck")
		{
			string wsReport = args[1];
			try { System.IO.File.WriteAllText(wsReport, "started", Encoding.UTF8); } catch { }
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawMoveChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-docswap")
		{
			string wsReport = args[1];
			try { System.IO.File.WriteAllText(wsReport, "started", Encoding.UTF8); } catch { }
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawDocSwapChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-main")
		{
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawMainChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--wsdraw-check")
		{
			// 延迟到消息循环启动之后再建窗口：HwndHost 需要在正常的 Application.Run 消息泵中构建子窗口。
			string wsReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			Dispatcher.BeginInvoke((DispatcherPriority)2, (Delegate)(Action)(async () =>
			{
				try
				{
					Environment.ExitCode = await WsDrawChecks.RunAsync(wsReport);
				}
				catch (Exception wsEx)
				{
					try { System.IO.File.WriteAllText(wsReport, "ERR:" + wsEx.ToString()); } catch { }
					Environment.ExitCode = 1;
				}
				Shutdown();
			}));
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--update-ui-path")
		{
			ShutdownMode = (ShutdownMode)2;
			try
			{
				Environment.ExitCode = await UpdateChecks.RunUiPathAsync(args[1]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			Shutdown();
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--palm-calibration-smoke")
		{
			string smokeReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			try
			{
				PalmCalibrationWindow smokeWindow = new PalmCalibrationWindow();
				smokeWindow.Show();
				await Task.Delay(900);
				await Dispatcher.InvokeAsync((Action)(() =>
				{
				}), (DispatcherPriority)2);
				smokeWindow.Close();
				File.WriteAllText(smokeReport, "ok");
			}
			catch (Exception smokeError)
			{
				File.WriteAllText(smokeReport, smokeError.ToString());
				Environment.ExitCode = 1;
			}
			finally
			{
				Shutdown();
			}
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--palm-calibration-path")
		{
			// 端到端检查：打开设置 → 批注分组 → 点击「开始手掌校准…」→ 弹窗出现并关闭。
			string pathReport = args[1];
			ShutdownMode = (ShutdownMode)2;
			try
			{
				SettingsWindow settingsWindow = new SettingsWindow();
				settingsWindow.Show();
				await Dispatcher.InvokeAsync((Action)(() =>
				{
				}), DispatcherPriority.ApplicationIdle);
				settingsWindow.PrepareGroupReview(6);
				settingsWindow.UpdateLayout();
				bool opened = false;
				bool closed = false;
				int ticks = 0;
				DispatcherTimer probeTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
				{
					Interval = TimeSpan.FromMilliseconds(120L)
				};
				probeTimer.Tick += (object? _, EventArgs _) =>
				{
					ticks++;
					PalmCalibrationWindow? dialog = null;
					foreach (Window item in Windows)
					{
						if (item is PalmCalibrationWindow palmDialog)
						{
							dialog = palmDialog;
						}
					}
					if (dialog != null)
					{
						opened = true;
						if (ticks > 4)
						{
							dialog.Close();
							closed = true;
							probeTimer.Stop();
						}
					}
					else if (ticks > 40)
					{
						probeTimer.Stop();
					}
				};
				probeTimer.Start();
				settingsWindow.PalmCalibrationButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
				await Task.Delay(700);
				await Dispatcher.InvokeAsync((Action)(() =>
				{
				}), DispatcherPriority.ApplicationIdle);
				settingsWindow.Close();
				File.WriteAllText(pathReport, (opened && closed) ? "ok" : $"opened={opened} closed={closed}");
			}
			catch (Exception pathError)
			{
				File.WriteAllText(pathReport, pathError.ToString());
				Environment.ExitCode = 1;
			}
			finally
			{
				Shutdown();
			}
			return;
		}
		if (args != null && args.Length == 1 && args[0] == "--startup-card-review")
		{
			StartupCardReview.Show();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--render-startup-card")
		{
			string directory = args[1];
			StartupCardReview.Export(directory);
			Shutdown();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--focus-checks")
		{
			string focusDirectory = args[1];
			ShutdownMode = (ShutdownMode)2;
			try
			{
				await FocusCalibrationChecks.RunAsync(focusDirectory);
				return;
			}
			catch (Exception ex)
			{
				Directory.CreateDirectory(focusDirectory);
				File.WriteAllText(Path.Combine(focusDirectory, "failure.txt"), ex.ToString());
				Environment.ExitCode = 1;
				return;
			}
			finally
			{
				Shutdown();
			}
		}
		args = e.Args;
		int num;
		if (args != null)
		{
			num = args.Length;
			if (num != 2)
			{
				if (num == 3 && args[0] == "--export-sound-preview")
				{
					goto IL_02d2;
				}
			}
			else if (args[0] == "--export-shutter-preview")
			{
				goto IL_02d2;
			}
		}
		bool flag = false;
		goto IL_02da;
		IL_02d2:
		flag = true;
		goto IL_02da;
		IL_02da:
		if (flag)
		{
			string path = e.Args[^1];
			byte[] array = SoundFeedback.CreatePcm((e.Args.Length == 3 && e.Args[1] == "page") ? SoundCue.Page : SoundCue.Shutter);
			using (BinaryWriter binaryWriter = new BinaryWriter(File.Create(path)))
			{
				binaryWriter.Write(Encoding.ASCII.GetBytes("RIFF"));
				binaryWriter.Write(36 + array.Length);
				binaryWriter.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
				binaryWriter.Write(16);
				binaryWriter.Write((short)1);
				binaryWriter.Write((short)1);
				binaryWriter.Write(44100);
				binaryWriter.Write(88200);
				binaryWriter.Write((short)2);
				binaryWriter.Write((short)16);
				binaryWriter.Write(Encoding.ASCII.GetBytes("data"));
				binaryWriter.Write(array.Length);
				binaryWriter.Write(array);
			}
			Shutdown();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--settings-checks")
		{
			string text = args[1];
			ShutdownMode = (ShutdownMode)2;
			PresentationSettings.UseTransientStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(text)), "settings-check-" + Guid.NewGuid().ToString("N").Substring(0, 6)));
			SettingsWindow settingsWindow = new SettingsWindow();
			((Window)settingsWindow).Show();
			try
			{
				await settingsWindow.CheckSettingsAsync(text);
				return;
			}
			finally
			{
				Shutdown();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 1 && args[0] == "--settings-ui-review")
		{
			((Window)new SettingsWindow()).Show();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--camera-compat-probe")
		{
			string path2 = args[1];
			await CameraDiagnostics.CheckCompatibilityAsync(path2);
			Shutdown();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--camera-photo-health")
		{
			string path3 = args[1];
			await CameraDiagnostics.CheckCompatibilityAsync(path3, checkPhoto: true);
			Shutdown();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--sound-output-probe")
		{
			string soundReport = args[1];
			SoundDevice device = SoundFeedback.Devices().FirstOrDefault((SoundDevice d) => d.Id != "default");
			string text2 = (((object)device != null) ? (await SoundFeedback.PlayAsync(SoundCue.Page, device.Id, 0.0)) : "No physical output device");
			string text3 = text2;
			await File.WriteAllTextAsync(soundReport, JsonSerializer.Serialize(new
			{
				Device = device?.Name,
				Error = text3,
				SilentPcm = true,
				Passed = ((object)device != null && text3 == null)
			}));
			Shutdown();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--camera-probe")
		{
			string path4 = args[1];
			await CameraDiagnostics.RunAsync(path4);
			Shutdown();
			return;
		}
		num = e.Args.Length;
		flag = (uint)(num - 2) <= 2u;
		bool flag2 = flag;
		if (flag2)
		{
			bool flag3;
			switch (e.Args[0])
			{
			case "--render-about-settings":
			case "--render-welcome-settings":
			case "--render-album-settings":
			case "--render-camera-settings":
			case "--render-docres-settings":
			case "--render-storage-settings":
			case "--render-scan-settings":
			case "--render-appearance-settings":
			case "--render-assistant-settings":
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			flag2 = flag3;
		}
		if (flag2)
		{
			if (e.Args.Length == 3)
			{
				ThemeManager.Apply(e.Args[2]);
			}
			string path5 = e.Args[1];
			SettingsWindow settingsWindow2 = new SettingsWindow();
			if (e.Args.Length == 3)
			{
				settingsWindow2.AppearanceSection.PrepareThemeReview(e.Args[2]);
			}
			SettingsWindow settingsWindow3 = settingsWindow2;
			switch (e.Args[0])
			{
			case "--render-album-settings":
				num = 1;
				break;
			case "--render-docres-settings":
			case "--render-scan-settings":
				num = 2;
				break;
			case "--render-camera-settings":
				num = 3;
				break;
			case "--render-appearance-settings":
				num = 4;
				break;
			case "--render-assistant-settings":
				num = 6;
				break;
			case "--render-about-settings":
				num = 7;
				break;
			case "--render-welcome-settings":
				num = -1;
				break;
			default:
				num = 0;
				break;
			}
			settingsWindow3.PrepareGroupReview(num);
			if (e.Args[0] == "--render-welcome-settings")
			{
				settingsWindow2.PrepareWelcomeReview();
			}
			if (e.Args[0] == "--render-docres-settings")
			{
				settingsWindow2.ScanningSection.PreparePaperLightReview();
			}
			int num2 = ((e.Args.Length == 4) ? int.Parse(e.Args[2]) : 800);
			int num3 = ((e.Args.Length == 4) ? int.Parse(e.Args[3]) : 620);
			FrameworkElement val = (FrameworkElement)((ContentControl)settingsWindow2).Content;
			((UIElement)val).Measure(new Size((double)num2, (double)num3));
			((UIElement)val).Arrange(new Rect(0.0, 0.0, (double)num2, (double)num3));
			((UIElement)val).UpdateLayout();
			RenderTargetBitmap val2 = new RenderTargetBitmap(num2, num3, 96.0, 96.0, PixelFormats.Pbgra32);
			DrawingVisual val3 = new DrawingVisual();
			DrawingContext val4 = val3.RenderOpen();
			try
			{
				val4.DrawRectangle((Brush)FindResource((object)"SurfaceBackground"), (Pen)null, new Rect(0.0, 0.0, (double)num2, (double)num3));
			}
			finally
			{
				((IDisposable)val4)?.Dispose();
			}
			val2.Render((Visual)(object)val3);
			val2.Render((Visual)(object)val);
			PngBitmapEncoder val5 = new PngBitmapEncoder();
			((BitmapEncoder)val5).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val2));
			using (FileStream fileStream = File.Create(path5))
			{
				((BitmapEncoder)val5).Save((Stream)fileStream);
			}
			Shutdown();
			return;
		}
		if (e.Args.Length == 3 && e.Args[0].StartsWith("--render-", StringComparison.Ordinal))
		{
			ThemeManager.Apply(e.Args[2]);
		}
		switch (e.Args.FirstOrDefault())
		{
		case "--performance-probe":
		case "--annotation-checks":
		case "--annotation-review":
		case "--interaction-stress":
		case "--ui-checks":
		case "--v018-checks":
		case "--ink-bench":
		case "--capture-workflow-checks":
		case "--docres-ui-checks":
		case "--scan-isolation-ui-checks":
			flag2 = true;
			break;
		default:
			flag2 = false;
			break;
		}
		MainWindow window = new MainWindow(!flag2);
		num = e.Args.Length;
		flag2 = (uint)(num - 2) <= 2u;
		flag = flag2;
		if (flag)
		{
			bool flag3;
			switch (e.Args[0])
			{
			case "--render-dock-balance":
			case "--render-live-preview":
			case "--render-menu-preview":
			case "--render-preset-layout":
			case "--render-timer-preview":
			case "--render-timer-choices":
			case "--render-current-album":
			case "--render-multi-preview":
			case "--render-settings-preview":
			case "--render-left-tool-layout":
			case "--render-live-empty-album":
			case "--render-left-menu-layout":
			case "--render-live-left-album":
			case "--render-shutter-preview":
			case "--render-dock-balance-multi":
			case "--render-processing-preview":
			case "--render-preview":
			case "--render-left-album":
			case "--render-mixed-album":
			case "--render-preset-preview":
			case "--render-countdown-preview":
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			flag = flag3;
		}
		if (flag)
		{
			string text4 = e.Args[0];
			switch (text4)
			{
			case "--render-preview":
			case "--render-left-album":
			case "--render-multi-preview":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				window.PrepareDemoForReview();
			}
			string path6 = e.Args[1];
			int num4;
			if (e.Args.Length == 4)
			{
				num4 = int.Parse(e.Args[2]);
			}
			else
			{
				num4 = ((text4 == "--render-menu-preview") ? 206 : 1280);
			}
			int num5;
			if (e.Args.Length == 4)
			{
				num5 = int.Parse(e.Args[3]);
			}
			else
			{
				num5 = ((text4 == "--render-menu-preview") ? 194 : 800);
			}
			if (text4 == "--render-live-preview")
			{
				window.PrepareLivePreviewForReview();
			}
			if (text4 == "--render-left-album")
			{
				window.PrepareAlbumForReview(left: true, multi: false);
			}
			if (text4 == "--render-multi-preview")
			{
				window.PrepareAlbumForReview(left: true, multi: true);
			}
			if ((text4 == "--render-live-left-album" || text4 == "--render-live-empty-album") ? true : false)
			{
				window.PrepareLivePreviewForReview();
				window.PrepareAlbumForReview(left: true, multi: false);
				if (text4 == "--render-live-empty-album")
				{
					window.Pages.Clear();
				}
			}
			if ((text4 == "--render-left-tool-layout" || text4 == "--render-left-menu-layout") ? true : false)
			{
				window.PrepareDockedToolForReview(text4 == "--render-left-tool-layout");
			}
			if (text4 == "--render-mixed-album")
			{
				window.PrepareMixedAlbumForReview();
			}
			if (text4 == "--render-current-album")
			{
				window.PrepareCurrentAlbumForReview();
			}
			if ((text4 == "--render-dock-balance" || text4 == "--render-dock-balance-multi") ? true : false)
			{
				window.PrepareBalancedDockForReview(text4 == "--render-dock-balance-multi");
			}
			if (text4 == "--render-shutter-preview")
			{
				window.PrepareShutterForReview();
			}
			if (text4 == "--render-preset-layout")
			{
				window.PreparePresetLayoutForReview(num4, num5);
			}
			switch (text4)
			{
			case "--render-timer-preview":
			case "--render-timer-choices":
			case "--render-countdown-preview":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				window.PrepareTimerForReview(text4 == "--render-timer-choices", text4 == "--render-countdown-preview");
			}
			if (text4 == "--render-processing-preview")
			{
				window.PrepareProcessingForReview();
			}
			FrameworkElement val6 = text4 switch
			{
				"--render-preset-preview" => window.PresetPreviewContent, 
				"--render-menu-preview" => window.MenuPreviewContent, 
				"--render-settings-preview" => window.SettingsPreviewContent, 
				_ => (FrameworkElement)((ContentControl)window).Content, 
			};
			((UIElement)val6).Measure(new Size((double)num4, (double)num5));
			((UIElement)val6).Arrange(new Rect(0.0, 0.0, (double)num4, (double)num5));
			((UIElement)val6).UpdateLayout();
			if (text4 == "--render-current-album")
			{
				window.FitCurrentAlbumForReview();
				((UIElement)val6).UpdateLayout();
			}
			if (val6 == ((ContentControl)window).Content)
			{
				window.RepositionFlyouts();
				((UIElement)val6).UpdateLayout();
			}
			RenderTargetBitmap val7 = new RenderTargetBitmap(num4, num5, 96.0, 96.0, PixelFormats.Pbgra32);
			val7.Render((Visual)(object)val6);
			PngBitmapEncoder val8 = new PngBitmapEncoder();
			((BitmapEncoder)val8).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val7));
			using (FileStream fileStream2 = File.Create(path6))
			{
				((BitmapEncoder)val8).Save((Stream)fileStream2);
			}
			Shutdown();
			return;
		}
		((Window)window).Show();
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--annotation-checks")
		{
			string annotationDirectory = args[1];
			try
			{
				try
				{
					await window.CheckAnnotationsAsync(annotationDirectory);
				}
				catch (Exception ex2)
				{
					Directory.CreateDirectory(annotationDirectory);
					await File.WriteAllTextAsync(Path.Combine(annotationDirectory, "failure.txt"), ex2.ToString());
					Environment.ExitCode = 1;
				}
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 1 && args[0] == "--annotation-review")
		{
			await window.PrepareAnnotationReviewAsync();
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--annotation-review")
		{
			string annotationPreview = args[1];
			try
			{
				await window.PrepareAnnotationReviewAsync();
				await Task.Delay(250);
				await ((DispatcherObject)window).Dispatcher.InvokeAsync((Action)(() =>
				{
				}), (DispatcherPriority)2);
				FrameworkElement val9 = (FrameworkElement)((ContentControl)window).Content;
				((UIElement)val9).UpdateLayout();
				RenderTargetBitmap val10 = new RenderTargetBitmap((int)val9.ActualWidth, (int)val9.ActualHeight, 96.0, 96.0, PixelFormats.Pbgra32);
				val10.Render((Visual)(object)val9);
				PngBitmapEncoder val11 = new PngBitmapEncoder();
				((BitmapEncoder)val11).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val10));
				using FileStream fileStream3 = File.Create(annotationPreview);
				((BitmapEncoder)val11).Save((Stream)fileStream3);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 3 && args[0] == "--scan-isolation-ui-checks")
		{
			string reportPath = args[1];
			string source = args[2];
			try
			{
				await window.CheckScanIsolationUiAsync(reportPath, source);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 4 && args[0] == "--docres-ui-checks")
		{
			string reportPath2 = args[1];
			string english = args[2];
			string math = args[3];
			try
			{
				await window.CheckDocResUiAsync(reportPath2, english, math);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 3 && args[0] == "--docres-camera-checks")
		{
			string reportPath3 = args[1];
			string english2 = args[2];
			try
			{
				await window.CheckDocResLiveAsync(reportPath3, english2);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--timed-camera-checks")
		{
			string reportPath4 = args[1];
			try
			{
				await window.CheckTimedCameraAsync(reportPath4);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--soak-probe")
		{
			string path7 = args[1];
			try
			{
				await window.RunSoakProbeAsync(path7);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--interaction-stress")
		{
			string path8 = args[1];
			try
			{
				await window.RunInteractionStressAsync(path8);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--capture-lifecycle-checks")
		{
			string path9 = args[1];
			try
			{
				await window.CheckCaptureLifecycleAsync(path9);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--performance-probe")
		{
			string reportPath5 = args[1];
			try
			{
				await window.RunPerformanceProbeAsync(reportPath5);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 3 && args[0] == "--capture-workflow-checks")
		{
			string reportPath6 = args[1];
			string samplePath = args[2];
			try
			{
				await window.CheckCaptureWorkflowAsync(reportPath6, samplePath);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--ui-checks")
		{
			string reportPath7 = args[1];
			try
			{
				await window.CheckInteractionAsync(reportPath7);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		if (args != null && args.Length == 2 && args[0] == "--ink-bench")
		{
			try
			{
				await window.RunInkBenchAsync(args[1]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			finally
			{
				((Window)window).Close();
			}
			return;
		}
		if (args != null && args.Length == 3 && args[0] == "--v018-checks")
		{
			try
			{
				await window.CheckV018Async(args[1], args[2]);
			}
			catch
			{
				Environment.ExitCode = 1;
			}
			finally
			{
				((Window)window).Close();
			}
			return;
		}
		args = e.Args;
		if (args != null && args.Length == 3 && args[0] == "--scan-ui-probe")
		{
			string input = args[1];
			string report = args[2];
			try
			{
				await window.ProbeScanningAsync(input, report);
				return;
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args != null && args.Length == 2 && args[0] == "--camera-ui-probe")
		{
			string reportPath8 = args[1];
			try
			{
				await window.RunCameraUiProbeAsync(reportPath8);
			}
			finally
			{
				((Window)window).Close();
			}
		}
		args = e.Args;
		if (args == null || args.Length != 2 || !(args[0] == "--camera-ui-health"))
		{
			return;
		}
		string reportPath9 = args[1];
		try
		{
			await window.RunCameraUiProbeAsync(reportPath9, verifyPhoto: false);
		}
		finally
		{
			((Window)window).Close();
		}
	}

	private async Task ShowMainWindowWithStartupCardAsync()
	{
		try
		{
			await ShowMainWindowWithStartupCardCoreAsync();
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-window", error);
			// 兜底：任何启动卡片/云母/全屏切换异常都不能让进程停在无窗口状态。
			try
			{
				MainWindow cameraWindow = MainWindow as MainWindow;
				if (cameraWindow == null)
				{
					cameraWindow = new MainWindow(initializeCamera: false);
					MainWindow = (Window)(object)cameraWindow;
				}
				StartupWindowTransition.Reveal((Window)(object)cameraWindow);
				if (!((UIElement)cameraWindow).IsVisible)
				{
					cameraWindow.Show();
				}
				await cameraWindow.InitializeCameraAsync();
			}
			catch (Exception error2)
			{
				CrashJournal.Write("startup-fallback", error2);
			}
		}
	}

	private async Task ShowMainWindowWithStartupCardCoreAsync()
	{
		// 先让启动卡片完成首帧绘制，再同步构建主窗口（约数百毫秒），动画按真实耗时追赶。
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
		MainWindow cameraWindow = null;
		try
		{
			long interfaceStart = Stopwatch.GetTimestamp();
			MainWindow window = new MainWindow(initializeCamera: false);
			window.SetFullScreen(fullScreen: true);
			MainWindow = (Window)(object)window;
			window.AttachClassroomAssistant();
			ShutdownMode = (ShutdownMode)1;
			StartupSplash startupSplash = _startupSplash;
			Task minimumDisplay = ((startupSplash != null) ? Task.WhenAny(startupSplash.MinimumDisplay, Task.Delay(TimeSpan.FromSeconds(5L))) : Task.CompletedTask);
			TaskCompletionSource firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			long preparedAt = 0L;
			long showAt = 0L;
			long interfaceReadyAt = 0L;
			bool desktopVisible = false;
			((Window)window).ContentRendered += (object? _, EventArgs _) =>
			{
				RecordInterfaceReady("首次内容渲染完成");
			};
			((Window)window).Closed += (object? _, EventArgs _) =>
			{
				firstFrame.TrySetResult();
			};
			bool cloaked = _startupSplash != null && StartupWindowTransition.TryCloak((Window)(object)window);
			preparedAt = Stopwatch.GetTimestamp();
			StartupTimingJournal.Record("界面构建", interfaceStart, "主窗口和全屏配置", preparedAt);
			if (!cloaked)
			{
				long waitStarted = Stopwatch.GetTimestamp();
				await minimumDisplay;
				StartupTimingJournal.Record("动画额外等待", waitStarted, "显示主窗口之前");
			}
			showAt = Stopwatch.GetTimestamp();
			((Window)window).Show();
			if (cloaked)
			{
				Task task = ((DispatcherObject)window).Dispatcher.InvokeAsync((Action)(() =>
				{
					((UIElement)window).UpdateLayout();
					RecordInterfaceReady("首屏布局及渲染队列就绪");
				}), (DispatcherPriority)3).Task;
				InlineArray2<Task> buffer = default;
				_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<Task>, Task>(ref buffer, 0) = minimumDisplay;
				_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<Task>, Task>(ref buffer, 1) = Task.WhenAny(firstFrame.Task, task);
				await Task.WhenAll(_003CPrivateImplementationDetails_003E.InlineArrayAsReadOnlySpan<InlineArray2<Task>, Task>(in buffer, 2));
				if (((UIElement)window).IsVisible)
				{
					long timestamp = Stopwatch.GetTimestamp();
					if (interfaceReadyAt != 0L)
					{
						StartupTimingJournal.Record("动画额外等待", interfaceReadyAt, "界面就绪至全屏揭开", timestamp);
					}
					StartupWindowTransition.Reveal((Window)(object)window);
					StartupTimingJournal.RecordDuration("主界面可见", null, Stopwatch.GetTimestamp(), "已全屏切换");
					desktopVisible = true;
					if (interfaceReadyAt != 0L)
					{
						StartupTimingJournal.WindowReady();
					}
				}
			}
			else
			{
				StartupTimingJournal.RecordDuration("主界面可见", null, Stopwatch.GetTimestamp(), "已调用全屏显示");
				desktopVisible = true;
				if (interfaceReadyAt != 0L)
				{
					StartupTimingJournal.WindowReady();
				}
			}
			if (desktopVisible && ((UIElement)window).IsVisible)
			{
				cameraWindow = window;
			}
			void RecordInterfaceReady(string source)
			{
				if (interfaceReadyAt == 0L && showAt != 0L && ((UIElement)window).IsVisible)
				{
					interfaceReadyAt = Stopwatch.GetTimestamp();
					double totalMilliseconds = Stopwatch.GetElapsedTime(interfaceStart, preparedAt).TotalMilliseconds;
					double totalMilliseconds2 = Stopwatch.GetElapsedTime(showAt, interfaceReadyAt).TotalMilliseconds;
					StartupTimingJournal.Record("界面首屏绘制", showAt, source, interfaceReadyAt);
					StartupTimingJournal.RecordDuration("界面加载合计", totalMilliseconds + totalMilliseconds2, interfaceReadyAt, "窗口构建和首屏绘制之和，不含动画等待");
					firstFrame.TrySetResult();
					if (desktopVisible)
					{
						StartupTimingJournal.WindowReady();
					}
				}
			}
		}
		finally
		{
			EndStartupCard();
		}
		if (cameraWindow != null && ((UIElement)cameraWindow).IsVisible)
		{
			await cameraWindow.InitializeCameraAsync();
		}
	}

	[CompilerGenerated]
	[DebuggerHidden]
	private void _003C_003En__0(StartupEventArgs e)
	{
		base.OnStartup(e);
	}
}
