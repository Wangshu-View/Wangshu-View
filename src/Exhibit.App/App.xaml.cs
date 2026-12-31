using System.Windows;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using Exhibit.App.Diagnostics;
using Exhibit.App.Startup;
namespace Exhibit.App;
public partial class App : Application
{
    private StartupSplash? _startupSplash;

    internal void BeginStartupCard()
    {
        // The main application dispatcher owns the application's lifetime even
        // if the splash is the first window constructed.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try { _startupSplash = StartupSplash.Start(Preferences.PresentationSettings.Current.Theme); }
        catch (Exception error) { Diagnostics.CrashJournal.Write("startup-card", error); }
    }

    internal void EndStartupCard()
    {
        _startupSplash?.Dispose();
        _startupSplash = null;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Preferences.ThemeManager.Apply(Preferences.PresentationSettings.Current.Theme);
        if (e.Args.Length == 0)
        {
            StartupTimingJournal.Record("程序初始化", StartupTimingJournal.ManagedEntry, "运行环境、WPF 应用资源及主题已准备");
            await ShowMainWindowWithStartupCardAsync();
            return;
        }
        if(e.Args is ["--startup-card-review"])
        {
            StartupCardReview.Show();
            return;
        }
        if(e.Args is ["--render-startup-card",var startupDirectory])
        {
            StartupCardReview.Export(startupDirectory);
            Shutdown();
            return;
        }
        if(e.Args is ["--focus-checks",var focusDirectory])
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            try { await Capture.FocusCalibrationChecks.RunAsync(focusDirectory); }
            catch(Exception error) { Directory.CreateDirectory(focusDirectory); File.WriteAllText(Path.Combine(focusDirectory,"failure.txt"),error.ToString()); Environment.ExitCode=1; }
            finally { Shutdown(); }
            return;
        }
        if(e.Args is ["--export-shutter-preview",_] or ["--export-sound-preview",_,_])
        {
            var shutterPreview=e.Args[^1];
            var cue=e.Args.Length==3 && e.Args[1]=="page" ? Audio.SoundCue.Page : Audio.SoundCue.Shutter;
            var pcm=Audio.SoundFeedback.CreatePcm(cue);
            using(var writer=new BinaryWriter(File.Create(shutterPreview)))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+pcm.Length);writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(44100);writer.Write(88200);writer.Write((short)2);writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));writer.Write(pcm.Length);writer.Write(pcm);
            }
            Shutdown();return;
        }
        if(e.Args is ["--settings-checks",var settingsReport])
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            Preferences.PresentationSettings.UseTransientStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsReport))!,"settings-check-"+Guid.NewGuid().ToString("N")[..6]));
            var checkedSettings=new SettingsWindow();checkedSettings.Show();
            try{await checkedSettings.CheckSettingsAsync(settingsReport);}finally{Shutdown();}
            return;
        }
        if(e.Args is ["--settings-ui-review"])
        {
            new SettingsWindow().Show(); return;
        }
        if(e.Args is ["--camera-compat-probe",var compatReport])
        { await Capture.CameraDiagnostics.CheckCompatibilityAsync(compatReport);Shutdown();return; }
        if(e.Args is ["--camera-photo-health",var photoHealthReport])
        { await Capture.CameraDiagnostics.CheckCompatibilityAsync(photoHealthReport,true);Shutdown();return; }
        if(e.Args is ["--sound-output-probe",var soundReport])
        {
            var device=Audio.SoundFeedback.Devices().FirstOrDefault(d=>d.Id!="default");
            var result=device is null?"No physical output device":await Audio.SoundFeedback.PlayAsync(Audio.SoundCue.Page,device.Id,0);
            await File.WriteAllTextAsync(soundReport,System.Text.Json.JsonSerializer.Serialize(new{Device=device?.Name,Error=result,SilentPcm=true,Passed=device is not null&&result is null}));
            Shutdown();return;
        }
        if (e.Args is ["--camera-probe", var report])
        {
            await Capture.CameraDiagnostics.RunAsync(report);
            Shutdown();
            return;
        }
        if (e.Args.Length is 2 or 3 or 4 && e.Args[0] is "--render-storage-settings" or "--render-album-settings" or "--render-scan-settings" or "--render-camera-settings" or "--render-appearance-settings" or "--render-assistant-settings" or "--render-about-settings" or "--render-docres-settings")
        {
            if(e.Args.Length==3)Preferences.ThemeManager.Apply(e.Args[2]);
            var settingsPath=e.Args[1];
            var settings = new SettingsWindow();
            if(e.Args.Length==3)settings.AppearanceSection.PrepareThemeReview(e.Args[2]);
            settings.PrepareGroupReview(e.Args[0] switch { "--render-album-settings"=>1,"--render-scan-settings" or "--render-docres-settings"=>2,"--render-camera-settings"=>3,"--render-appearance-settings"=>4,"--render-assistant-settings"=>5,"--render-about-settings"=>6,_=>0 });
            if(e.Args[0]=="--render-docres-settings")settings.ScanningSection.PreparePaperLightReview();
            var settingsWidth=e.Args.Length==4?int.Parse(e.Args[2]):800;
            var settingsHeight=e.Args.Length==4?int.Parse(e.Args[3]):620;
            var content = (FrameworkElement)settings.Content;
            content.Measure(new Size(settingsWidth, settingsHeight)); content.Arrange(new Rect(0, 0, settingsWidth, settingsHeight)); content.UpdateLayout();
            var preview = new RenderTargetBitmap(settingsWidth, settingsHeight, 96, 96, PixelFormats.Pbgra32); var background=new DrawingVisual(); using(var dc=background.RenderOpen())dc.DrawRectangle((Brush)FindResource("SurfaceBackground"),null,new Rect(0,0,settingsWidth,settingsHeight));
            preview.Render(background); preview.Render(content);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(preview));
            using (var file = File.Create(settingsPath)) png.Save(file);
            Shutdown(); return;
        }
        if(e.Args.Length==3 && e.Args[0].StartsWith("--render-",StringComparison.Ordinal))Preferences.ThemeManager.Apply(e.Args[2]);
        var window = new MainWindow(e.Args.FirstOrDefault() is not ("--annotation-checks" or "--annotation-review" or "--performance-probe" or "--interaction-stress" or "--ui-checks" or "--capture-workflow-checks" or "--docres-ui-checks" or "--scan-isolation-ui-checks"));
        if (e.Args.Length is 2 or 3 or 4 && e.Args[0] is "--render-preview" or "--render-live-preview" or "--render-menu-preview" or "--render-left-album" or "--render-multi-preview" or "--render-settings-preview" or "--render-live-left-album" or "--render-live-empty-album" or "--render-left-tool-layout" or "--render-left-menu-layout" or "--render-mixed-album" or "--render-current-album" or "--render-shutter-preview" or "--render-preset-preview" or "--render-preset-layout" or "--render-timer-preview" or "--render-timer-choices" or "--render-countdown-preview" or "--render-processing-preview" or "--render-dock-balance" or "--render-dock-balance-multi")
        {
            var mode = e.Args[0];
            if(mode is "--render-preview" or "--render-left-album" or "--render-multi-preview")window.PrepareDemoForReview();
            var path = e.Args[1];
            var width = e.Args.Length == 4 ? int.Parse(e.Args[2]) : mode == "--render-menu-preview" ? 206 : 1280;
            var height = e.Args.Length == 4 ? int.Parse(e.Args[3]) : mode == "--render-menu-preview" ? 194 : 800;
            if (mode == "--render-live-preview") window.PrepareLivePreviewForReview();
            if (mode == "--render-left-album") window.PrepareAlbumForReview(true, false);
            if (mode == "--render-multi-preview") window.PrepareAlbumForReview(true, true);
            if(mode is "--render-live-left-album" or "--render-live-empty-album")
            {
                window.PrepareLivePreviewForReview();window.PrepareAlbumForReview(true,false);
                if(mode=="--render-live-empty-album")window.Pages.Clear();
            }
            if(mode is "--render-left-tool-layout" or "--render-left-menu-layout")window.PrepareDockedToolForReview(mode=="--render-left-tool-layout");
            if(mode=="--render-mixed-album")window.PrepareMixedAlbumForReview();
            if(mode=="--render-current-album")window.PrepareCurrentAlbumForReview();
            if(mode is "--render-dock-balance" or "--render-dock-balance-multi")window.PrepareBalancedDockForReview(mode=="--render-dock-balance-multi");
            if(mode=="--render-shutter-preview")window.PrepareShutterForReview();
            if(mode=="--render-preset-layout")window.PreparePresetLayoutForReview(width,height);
            if(mode is "--render-timer-preview" or "--render-timer-choices" or "--render-countdown-preview")window.PrepareTimerForReview(mode=="--render-timer-choices",mode=="--render-countdown-preview");
            if(mode=="--render-processing-preview")window.PrepareProcessingForReview();
            // Render our own visual tree for layout QA without desktop automation.
            var surface = mode switch { "--render-preset-preview"=>window.PresetPreviewContent, "--render-menu-preview" => window.MenuPreviewContent, "--render-settings-preview" => window.SettingsPreviewContent, _ => (FrameworkElement)window.Content };
            surface.Measure(new Size(width, height));
            surface.Arrange(new Rect(0, 0, width, height));
            surface.UpdateLayout();
            if(mode=="--render-current-album"){window.FitCurrentAlbumForReview();surface.UpdateLayout();}
            if(ReferenceEquals(surface,window.Content)){window.RepositionFlyouts();surface.UpdateLayout();}
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
            Shutdown();
            return;
        }
        window.Show();
        if(e.Args is ["--annotation-checks",var annotationDirectory])
        {
            try{await window.CheckAnnotationsAsync(annotationDirectory);}
            catch(Exception error){Directory.CreateDirectory(annotationDirectory);await File.WriteAllTextAsync(Path.Combine(annotationDirectory,"failure.txt"),error.ToString());Environment.ExitCode=1;}
            finally{window.Close();}return;
        }
        if(e.Args is ["--annotation-review"]){await window.PrepareAnnotationReviewAsync();return;}
        if(e.Args is ["--annotation-review",var annotationPreview])
        {
            try
            {
                await window.PrepareAnnotationReviewAsync();
                await Task.Delay(250); // Capture the settled panel after its opening animation.
                await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var visual=(FrameworkElement)window.Content;visual.UpdateLayout();
                var bitmap=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(annotationPreview);png.Save(file);
            }
            finally{window.Close();}return;
        }
        if(e.Args is ["--scan-isolation-ui-checks",var isolationReport,var syntheticPaper])
        {try{await window.CheckScanIsolationUiAsync(isolationReport,syntheticPaper);}finally{window.Close();}return;}
        if(e.Args is ["--docres-ui-checks",var docResUiReport,var englishInput,var mathInput])
        {try{await window.CheckDocResUiAsync(docResUiReport,englishInput,mathInput);}finally{window.Close();}return;}
        if(e.Args is ["--docres-camera-checks",var docResCameraReport,var paperInput])
        {try{await window.CheckDocResLiveAsync(docResCameraReport,paperInput);}finally{window.Close();}return;}
        if(e.Args is ["--timed-camera-checks",var timedReport])
        {try{await window.CheckTimedCameraAsync(timedReport);}finally{window.Close();}return;}
        if(e.Args is ["--soak-probe",var soakReport])
        {
            try{await window.RunSoakProbeAsync(soakReport);}finally{window.Close();}return;
        }
        if(e.Args is ["--interaction-stress",var stressReport])
        {
            try{await window.RunInteractionStressAsync(stressReport);}finally{window.Close();}return;
        }
        if(e.Args is ["--capture-lifecycle-checks",var lifecycleReport])
        {
            try{await window.CheckCaptureLifecycleAsync(lifecycleReport);}finally{window.Close();}return;
        }
        if(e.Args is ["--performance-probe",var performanceReport])
        {
            try{await window.RunPerformanceProbeAsync(performanceReport);}finally{window.Close();}
            return;
        }
        if(e.Args is ["--capture-workflow-checks",var captureReport,var samplePath])
        {try{await window.CheckCaptureWorkflowAsync(captureReport,samplePath);}finally{window.Close();}return;}
        if(e.Args is ["--ui-checks",var uiChecksReport])
        {
            try{await window.CheckInteractionAsync(uiChecksReport);}finally{window.Close();}
            return;
        }
        if(e.Args is ["--scan-ui-probe",var scanInput,var scanReport])
        {
            try{await window.ProbeScanningAsync(scanInput,scanReport);}finally{window.Close();}
            return;
        }
        if (e.Args is ["--camera-ui-probe", var uiReport])
        {
            try { await window.RunCameraUiProbeAsync(uiReport); }
            finally { window.Close(); }
        }
        if(e.Args is ["--camera-ui-health",var healthReport])
        { try{await window.RunCameraUiProbeAsync(healthReport,false);}finally{window.Close();} }
    }

    private async Task ShowMainWindowWithStartupCardAsync()
    {
        MainWindow? cameraWindow = null;
        try
        {
            var interfaceStart = Stopwatch.GetTimestamp();
            var window = new MainWindow(initializeCamera: false);
            window.SetFullScreen(true);
            MainWindow = window;
            window.AttachClassroomAssistant();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            // A stuck or failed splash must not strand a fully loaded application.
            var minimumDisplay = _startupSplash is { } splash
                ? Task.WhenAny(splash.MinimumDisplay, Task.Delay(TimeSpan.FromSeconds(5)))
                : Task.CompletedTask;
            var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long preparedAt = 0, showAt = 0, interfaceReadyAt = 0;
            var desktopVisible = false;
            void RecordInterfaceReady(string source)
            {
                if (interfaceReadyAt != 0 || showAt == 0 || !window.IsVisible) return;
                interfaceReadyAt = Stopwatch.GetTimestamp();
                var constructionMs = Stopwatch.GetElapsedTime(interfaceStart, preparedAt).TotalMilliseconds;
                var firstFrameMs = Stopwatch.GetElapsedTime(showAt, interfaceReadyAt).TotalMilliseconds;
                StartupTimingJournal.Record("界面首屏绘制", showAt, source, interfaceReadyAt);
                StartupTimingJournal.RecordDuration("界面加载合计", constructionMs + firstFrameMs, interfaceReadyAt,
                    "窗口构建和首屏绘制之和，不含动画等待");
                firstFrame.TrySetResult();
                if (desktopVisible) StartupTimingJournal.WindowReady();
            }
            window.ContentRendered += (_, _) => RecordInterfaceReady("首次内容渲染完成");
            window.Closed += (_, _) => firstFrame.TrySetResult();

            var cloaked = _startupSplash is not null && StartupWindowTransition.TryCloak(window);
            preparedAt = Stopwatch.GetTimestamp();
            StartupTimingJournal.Record("界面构建", interfaceStart, "主窗口和全屏配置", preparedAt);
            // If the native transition cannot be prepared, keep the main window
            // hidden until the card's first sequence has finished.
            if (!cloaked)
            {
                var waitStarted = Stopwatch.GetTimestamp();
                await minimumDisplay;
                StartupTimingJournal.Record("动画额外等待", waitStarted, "显示主窗口之前");
            }
            showAt = Stopwatch.GetTimestamp();
            window.Show();
            if (cloaked)
            {
                // Show starts the usual Loaded/initialization path behind the
                // card. Wait for the initial layout/render and the minimum
                // animation together, then unveil the existing maximized HWND.
                var layoutReady = window.Dispatcher.InvokeAsync(() =>
                {
                    window.UpdateLayout();
                    RecordInterfaceReady("首屏布局及渲染队列就绪");
                }, DispatcherPriority.ContextIdle).Task;
                await Task.WhenAll(minimumDisplay, Task.WhenAny(firstFrame.Task, layoutReady));
                if (window.IsVisible)
                {
                    var revealAt = Stopwatch.GetTimestamp();
                    if (interfaceReadyAt != 0)
                        StartupTimingJournal.Record("动画额外等待", interfaceReadyAt, "界面就绪至全屏揭开", revealAt);
                    StartupWindowTransition.Reveal(window);
                    StartupTimingJournal.RecordDuration("主界面可见", null, Stopwatch.GetTimestamp(), "已全屏切换");
                    desktopVisible = true;
                    if (interfaceReadyAt != 0) StartupTimingJournal.WindowReady();
                }
            }
            else
            {
                StartupTimingJournal.RecordDuration("主界面可见", null, Stopwatch.GetTimestamp(), "已调用全屏显示");
                desktopVisible = true;
                if (interfaceReadyAt != 0) StartupTimingJournal.WindowReady();
            }
            if (desktopVisible && window.IsVisible) cameraWindow = window;
        }
        finally { EndStartupCard(); }
        // On first use Windows may need an interactive foreground window for consent.
        if (cameraWindow is { IsVisible: true }) await cameraWindow.InitializeCameraAsync();
    }
}
