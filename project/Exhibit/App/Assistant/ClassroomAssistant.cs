using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;

namespace Exhibit.App.Assistant;

internal sealed record AssistantStatus(string Cache, string Device, string Lights, string Cover, string Button,
    string Conflict, bool Connected, long Reports);

internal sealed class ClassroomAssistant : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<string> _events = Channel.CreateBounded<string>(16);
    private volatile DeckHid? _hid;
    private volatile AssistantOptions _options = AssistantConfig.Load();
    private volatile string _cache = "预加载关闭", _conflict = "未启用";
    private long _opened, _reports;
    private readonly DeckButtons _buttons = new();
    private DateTime _started = DateTime.Now;
    private readonly HashSet<int> _handled = new();

    internal static int Run()
    {
        // Local mutex ownership remains on the same OS thread through shutdown.
        using var mutex=new Mutex(true,@"Local\"+AssistantConfig.Id+".assistant",out var first);
        if(!first)return 0;
        try
        {
            using var helper=new ClassroomAssistant();
            helper.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        finally { mutex.ReleaseMutex(); }
    }
    public void Dispose() { _stop.Cancel(); _hid?.Dispose(); _stop.Dispose(); }

    private async Task RunAsync()
    {
        var stop=_stop.Token;
        Apply();
        var server=AssistantConfig.Serve(".control",Handle,stop);
        var input=DispatchEvents(stop);
        try
        {
            while(!stop.IsCancellationRequested)
            {
                if(_options.Listen && _options.Suppress) CheckConflict();
                await Task.Delay(1000,stop);
            }
        }
        catch(OperationCanceledException) { }
        finally { _hid?.Dispose(); await Task.WhenAll(server,input); }
    }

    private void Apply()
    {
        _options=AssistantConfig.Load();
        if(_options.Listen && _hid is null)
            _hid=new DeckHid(value=>{Interlocked.Increment(ref _reports);_events.Writer.TryWrite(value);}, _options.AutoLight);
        else if (_options.Listen) _hid?.ConfigureLight(_options.AutoLight);
        if(!_options.Listen)
        {
            _hid?.Dispose();_hid=null;
            Interlocked.Exchange(ref _opened,0);
        }
        _conflict=_options.Suppress && _options.Listen?"等待开盖或设备接入":"未启用";
        if(_options.Preload && _cache=="预加载关闭")
        {
            _cache="正在预读启动依赖";
            _=Task.Run(()=>Warm(_stop.Token));
        }
        else if(!_options.Preload)_cache="预加载关闭";
    }
    private string Handle(string request)
    {
        if(request=="stop") { _stop.CancelAfter(100);return "ok"; }
        if(request=="reload")Apply();
        var hid=_hid;
        if (request is "light-on" or "light-off")
            return hid?.SetLight(request=="light-on")==true ? "queued" : "disconnected";
        return JsonSerializer.Serialize(new AssistantStatus(_cache,hid?.Status??"监听已关闭",
            hid is null?"":hid.Light+" · "+hid.Touch+(hid.CommandStatus.Length==0?"":" · "+hid.CommandStatus),hid?.Cover??"",hid?.LastKey??"",
            _conflict,hid?.Connected==true,Interlocked.Read(ref _reports)));
    }

    private void Warm(CancellationToken token)
    {
        var watch=Stopwatch.StartNew();
        var buffer=new byte[65536];
        long total=0; int count=0, failed=0;
        foreach(var name in new[]{"Exhibit.dll","Exhibit.Core.dll","Exhibit.Scanning.dll","PresentationFramework.dll",
            "PresentationCore.dll","WindowsBase.dll","Microsoft.Windows.SDK.NET.dll","WinRT.Runtime.dll",
            "System.Text.Json.dll","System.Private.CoreLib.dll","wpfgfx_cor3.dll","WangshuInkModeler.dll","Exhibit.exe"})
        {
            if(token.IsCancellationRequested || !_options.Preload)return;
            try
            {
                using var file=new FileStream(Path.Combine(AppContext.BaseDirectory,name),FileMode.Open,FileAccess.Read,
                    FileShare.ReadWrite|FileShare.Delete,buffer.Length,FileOptions.SequentialScan);
                while(total<96L*1024*1024)
                {
                    if(token.IsCancellationRequested || !_options.Preload)return;
                    int read=file.Read(buffer); if(read==0)break;
                    total+=read;
                }
                count++;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){failed++;}
        }
        if(_options.Preload)_cache=$"已预读 {count} 个文件 · {total/1048576d:0.0} MB · {watch.Elapsed.TotalSeconds:0.0} 秒"
            +(failed==0?"":$" · 跳过 {failed} 个");
    }

    private async Task DispatchEvents(CancellationToken token)
    {
        try
        {
            await foreach(var value in _events.Reader.ReadAllAsync(token))
            {
                var options=_options;
                if(!options.Listen)continue;
                var now=Environment.TickCount64;
                if(value=="开盖") Interlocked.Exchange(ref _opened,now);
                var action = _buttons.Resolve(options, value, now);
                if (action is null) continue;
                var response=await AssistantConfig.Request(".main",action,350);
                if(response is null && action=="打开望舒" && !_launchDeclined && now-_lastLaunch>6000)
                {
                    _lastLaunch=now;
                    try { Process.Start(new ProcessStartInfo(AssistantConfig.Exe){UseShellExecute=true,WorkingDirectory=AppContext.BaseDirectory})?.Dispose(); }
                    catch(System.ComponentModel.Win32Exception error) when(error.NativeErrorCode==1223)
                    {
                        _launchDeclined=true;
                        _conflict="已取消打开望舒，重启助手后恢复实体键启动。";
                    }
                    catch(Exception error){_conflict="打开望舒失败："+error.Message;}
                }
            }
        }
        catch(OperationCanceledException) { }
    }
    private bool _launchDeclined;
    private long _lastLaunch = -10000;
    private readonly int _sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
    private bool _wasConnected;
    private DateTime _trigger;
    private void CheckConflict()
    {
        var options=_options;
        var connected=_hid?.Connected==true;
        if(connected && !_wasConnected)_trigger=DateTime.Now;
        _wasConnected=connected;
        var opened=Interlocked.Exchange(ref _opened,0);
        if(opened!=0)_trigger=DateTime.Now;
        if(!connected || !InWindow(DateTime.Now,_trigger) || !ValidTarget(options.CameraPath))return;
        try
        {
            foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(options.CameraPath)))
            using(process)
            {
                if(process.SessionId!=_sessionId || process.StartTime<_started ||
                    process.StartTime<_trigger.AddSeconds(-2) || process.MainWindowHandle==0 || _handled.Contains(process.Id))continue;
                if(!string.Equals(process.MainModule?.FileName,options.CameraPath,StringComparison.OrdinalIgnoreCase))continue;
                _handled.Add(process.Id);
                _conflict=process.CloseMainWindow()?"已请求关闭新弹出的窗口":"窗口未接受关闭请求";
            }
        }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { _conflict="无法核实窗口 · "+e.Message; }
    }
    internal static bool InWindow(DateTime now,DateTime trigger) => now>=trigger && now-trigger<=TimeSpan.FromSeconds(6);
    internal static bool ValidTarget(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && Path.GetFileName(path).Equals("EasiCamera.exe",StringComparison.OrdinalIgnoreCase) && File.Exists(path);
}
