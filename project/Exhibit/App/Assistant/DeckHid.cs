using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Exhibit.App.Assistant;

internal static class DeckProtocol
{
    internal static bool Matches(string path) => path.Contains("vid_1ff7&pid_",StringComparison.OrdinalIgnoreCase)
        && path.ToLowerInvariant().Split("pid_",StringSplitOptions.None).Last() is {Length:>=4} part
        && part[..4].ToUpperInvariant() is "0F16" or "0F05" or "0F51" or "0F18" or "0F6E" or "0F59" or "0F63" or "0F56" or "0F6F" or "0F4E" or "0F64";

    // Report ID included. Use the nine bytes from ReservedValues, padded to the
    // output report size of this collection. Never send a truncated command.
    internal static byte[] Output(int length, bool? lamp)
    {
        ReadOnlySpan<byte> frame = lamp switch
        {
            true => [0xAA, 0xBB, 0xCC, 2, 2, 2, 0, 1, 50],
            false => [0xAA, 0xBB, 0xCC, 2, 2, 2, 0, 0, 0],
            null => [0xAA, 0xBB, 0xCC, 4, 0]
        };
        if (length < frame.Length || length > 4096) return [];
        var output = new byte[length];
        frame.CopyTo(output);
        return output;
    }

    // Windows HID includes the report ID. The vendor's AnalysisReportData
    // receives the remaining bytes, starting with BB CC, not the report ID.
    internal static string Decode(ReadOnlySpan<byte> report)
    {
        if(report.Length<5 || report[0] is not (0xAA or 0))return "";
        var d=report[1..];
        if(d.Length<4 || d[0]!=0xBB || d[1]!=0xCC)return "";
        return d[2] switch
        {
            1 when d[3] is >=1 and <=5 => "Key"+d[3],
            2 when d.Length>8 && d[4]==2 && d[3] is 1 or 3 && d[6] is 0 or 1 => d[6]==1?"补光灯开":"补光灯关",
            3 when d.Length>=7 && d[3]==1 => d[6] switch {0=>"触摸灯关",1=>"触摸灯开",2=>"触摸灯闪烁",_=>""},
            4 when d[3]==1 => "心跳",
            5 when d.Length>8 && d[6] is 0 or 1 => d[6]==1?"补光灯开":"补光灯关",
            12 when d.Length>8 && d[6] is 0 or 1 => d[6]==1?"开盖":"合盖",
            _ => ""
        };
    }
}

internal sealed class DeckHid : IDisposable
{
    private readonly CancellationTokenSource _stop=new();
    private readonly Action<string> _report;
    internal volatile string Status="正在查找 USB 展台";
    internal volatile string Light="补光灯未知", Touch="触摸灯未知", Cover="盖板未知";
    internal volatile string LastKey="等待按键";
    internal volatile bool Connected;
    private sealed record Port(string Path, int Size);
    private volatile Port? _port;
    private volatile bool _autoLight;
    private readonly SemaphoreSlim _writer = new(1, 1);
    internal volatile string CommandStatus = "";
    private readonly Task _loop;
    internal DeckHid(Action<string> report, bool autoLight)
    { _autoLight=autoLight; _report=report; _loop=Task.Run(()=>Watch(_stop.Token)); }
    public void Dispose() => _stop.Cancel();

    internal void ConfigureLight(bool enabled)
    {
        var previous = _autoLight;
        _autoLight = enabled;
        if (enabled && !previous) SetLight(true);
    }

    internal bool SetLight(bool enabled)
    {
        if (_port is not { } port) return false;
        CommandStatus = "正在发送灯光指令";
        _ = Task.Run(() => Send(port, enabled, _stop.Token));
        return true;
    }

    private async Task Send(Port port, bool? lamp, CancellationToken token)
    {
        var bytes = DeckProtocol.Output(port.Size, lamp);
        if (bytes.Length == 0)
        {
            if (lamp.HasValue) CommandStatus = "控制接口没有可用的灯光输出";
            return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(700);
        try
        {
            await _writer.WaitAsync(timeout.Token);
            try
            {
                if (!ReferenceEquals(_port, port)) return;
                using var handle = OpenInterface(port.Path, write: true);
                await using var output = new FileStream(handle, FileAccess.Write, 1, true);
                await output.WriteAsync(bytes, timeout.Token);
                if (lamp.HasValue && ReferenceEquals(_port, port))
                    CommandStatus = lamp.Value ? "已发送开灯指令" : "已发送关灯指令";
            }
            finally { _writer.Release(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or OperationCanceledException or NotSupportedException)
        {
            if (lamp.HasValue && ReferenceEquals(_port, port))
                CommandStatus = e is OperationCanceledException ? "灯光指令超时" : "灯光指令失败 · " + e.Message;
        }
    }

    private async Task Watch(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            try
            {
                var paths=Paths().Where(DeckProtocol.Matches).ToArray();
                Status=paths.Length==0?"未发现支持的希沃 USB 展台":"设备已识别 · 接口被占用或无读取权限";
                foreach(var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var handle=OpenInterface(path, write: false);
                        var (length, outputLength)=ReportLengths(handle);
                        if(length is <5 or >4096)continue;
                        await using var input=new FileStream(handle,FileAccess.Read,1,true);
                        var report=new byte[length];
                        var port = new Port(path, outputLength);
                        _port=port;
                        Connected=true;
                        if (_autoLight) SetLight(true);
                        Status="已连接 · "+path.Substring(path.IndexOf("pid_",StringComparison.OrdinalIgnoreCase),8).ToUpperInvariant();
                        while(!token.IsCancellationRequested)
                        {
                            var count=await input.ReadAsync(report,token);
                            if(count==0)break;
                            var value=DeckProtocol.Decode(report.AsSpan(0,count));
                            if (value=="心跳")
                            {
                                await Send(port, null, token);
                                continue;
                            }
                            if(value.StartsWith("补光灯"))Light=value;
                            else if(value.StartsWith("触摸灯"))Touch=value;
                            else if(value is "开盖" or "合盖")
                            {
                                if(Cover==value)continue;
                                Cover=value;
                                if (value=="开盖" && _autoLight) SetLight(true);
                            }
                            else if(value.StartsWith("Key"))LastKey=value+" · "+DateTime.Now.ToString("HH:mm:ss");
                            if(value.Length!=0)_report(value);
                        }
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    { Status="接口不可用 · 请检查原厂监听占用或重新插拔"; }
                    finally { _port=null; CommandStatus=""; Connected=false; Light="补光灯未知";Touch="触摸灯未知";Cover="盖板未知";LastKey="等待按键"; }
                }
                if (Status.StartsWith("已连接")) Status="已断开 · 正在重新查找";
            }
            catch(OperationCanceledException){return;}
            catch(Exception e){Status="连接异常 · "+e.Message;}
            try{await Task.Delay(3000,token);}catch(OperationCanceledException){return;}
        }
    }
    // HID collections are non-seekable devices. Keep the input handle usable
    // even when a driver only allows the vendor application to write.
    private static SafeFileHandle OpenInterface(string path, bool write)
    {
        const uint readAccess = 0x80000000, writeAccess = 0x40000000;
        const uint shareReadWrite = 3, openExisting = 3, overlapped = 0x40000000;
        var handle = CreateFileW(path, write ? writeAccess : readAccess, shareReadWrite,
            0, openExisting, overlapped, 0);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new IOException(new System.ComponentModel.Win32Exception(error).Message);
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,
        uint disposition,uint flags,nint template);

    private static string[] Paths()
    {
        HidD_GetHidGuid(out var guid);
        if(CM_Get_Device_Interface_List_SizeW(out var size,ref guid,null,0)!=0 || size>1048576)throw new IOException("无法枚举 HID 接口");
        var data=new char[size];
        if(CM_Get_Device_Interface_ListW(ref guid,null,data,size,0)!=0)throw new IOException("HID 设备发生变化，正在重试");
        return new string(data).Split('\0',StringSplitOptions.RemoveEmptyEntries);
    }
    private static (int Input, int Output) ReportLengths(SafeFileHandle handle)
    {
        if(!HidD_GetPreparsedData(handle,out var descriptor))return default;
        try
        {
            var caps=new ushort[32];
            if(HidP_GetCaps(descriptor,caps)!=0x110000 || caps[1]<0xFF00)return default;
            return (caps[2],caps[3]);
        }
        finally{HidD_FreePreparsedData(descriptor);}
    }
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device,out nint descriptor);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(nint descriptor);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(nint descriptor,[Out] ushort[] caps);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int CM_Get_Device_Interface_List_SizeW(out uint length,ref Guid guid,string? id,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int CM_Get_Device_Interface_ListW(ref Guid guid,string? id,[Out] char[] buffer,uint count,uint flags);
}
