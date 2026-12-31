using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Exhibit.App.Assistant;

internal sealed record AssistantOptions(bool Frozen = false, bool Preload = true, bool Listen = true,
    bool OpenOnCover = false, bool Suppress = false, string CameraPath = "",
    string[]? Keys = null, bool AutoLight = true)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] Bindings => Keys is {Length:5} ? Keys : ["快门","仅显示","打开望舒","上一页","下一页"];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsHelper => Preload || Listen;
    internal bool RegisterAtLogin => !Frozen && Preload;
}

internal static class AssistantConfig
{
    internal static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "Exhibit.exe");
    internal static readonly string Id = "Wangshu." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        AppContext.BaseDirectory.ToUpperInvariant() + "|" + Environment.UserName + "|" + Environment.UserDomainName)))[..20];
    internal static readonly string Channel = Id + "." + Process.GetCurrentProcess().SessionId;
    internal static readonly string Command = $"\"{Exe}\" --assistant";
    private static readonly string FileName = Path.Combine(AppContext.BaseDirectory,"data","assistant",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName)))[..16]+".json");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static AssistantOptions Load()
    {
        try { return JsonSerializer.Deserialize<AssistantOptions>(File.ReadAllText(FileName)) ?? new(); }
        catch(FileNotFoundException) { return new(); }
        catch(DirectoryNotFoundException) { return new(); }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        { return new(Frozen:true,Preload:false,Listen:false); }
    }
    internal static bool Registered()
    {
        using var key=Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(Id) as string, Command, StringComparison.OrdinalIgnoreCase);
    }
    internal static void Register(AssistantOptions options)
    {
        var wanted = options.RegisterAtLogin;
        if (Registered()==wanted) return;
        if (wanted && Command.Length > 260) throw new IOException("启动路径过长，请移至更短的本地目录。");
        using var key=Registry.CurrentUser.CreateSubKey(RunKey);
        if(wanted) key.SetValue(Id,Command);
        else key.DeleteValue(Id,false);
    }
    internal static void Save(AssistantOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,JsonSerializer.Serialize(options));
            File.Move(temp,FileName,true);
        }
        finally { File.Delete(temp); }
    }
    internal static void Start() => Process.Start(new ProcessStartInfo(Exe,"--assistant")
        {UseShellExecute=true,WorkingDirectory=AppContext.BaseDirectory})?.Dispose();

    internal static async Task<string?> Request(string suffix,string message,int timeout=800)
    {
        try
        {
            using var deadline=new CancellationTokenSource(timeout);
            using var pipe=new NamedPipeClientStream(".",Channel+suffix,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            await Write(pipe,message,deadline.Token).ConfigureAwait(false);
            return await Read(pipe,deadline.Token).ConfigureAwait(false);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException) { return null; }
    }
    private static async Task Write(Stream stream,string value,CancellationToken token)
    {
        var bytes=Encoding.UTF8.GetBytes(value);
        if(bytes.Length>8192)throw new IOException("消息过长");
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length),token);
        await stream.WriteAsync(bytes,token);
    }
    private static async Task<string> Read(Stream stream,CancellationToken token)
    {
        var length=new byte[4];await stream.ReadExactlyAsync(length,token);
        var count=BitConverter.ToInt32(length);
        if(count is <1 or >8192)throw new IOException("消息长度无效");
        var bytes=new byte[count];await stream.ReadExactlyAsync(bytes,token);
        return Encoding.UTF8.GetString(bytes);
    }
    internal static async Task Serve(string suffix,Func<string,string> handler,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                await using var server=new NamedPipeServerStream(Channel+suffix,PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(1500);
                var request=await Read(server,timeout.Token);
                await Write(server,handler(request),timeout.Token);
            }
            catch(OperationCanceledException) { }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { try { await Task.Delay(300,stop); } catch(OperationCanceledException) { return; } }
        }
    }
}
