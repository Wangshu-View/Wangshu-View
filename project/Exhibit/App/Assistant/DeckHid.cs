using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Exhibit.App.Assistant;

internal sealed class DeckHid : IDisposable
{
	private sealed record Port(string Path, int Size);

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly Action<string> _report;

	internal volatile string Status = "正在查找 USB 展台";

	internal volatile string Light = "补光灯未知";

	internal volatile string Touch = "触摸灯未知";

	internal volatile string Cover = "盖板未知";

	internal volatile string LastKey = "等待按键";

	internal volatile bool Connected;

	private volatile Port? _port;

	private volatile bool _autoLight;

	private readonly SemaphoreSlim _writer = new SemaphoreSlim(1, 1);

	internal volatile string CommandStatus = "";

	private readonly Task _loop;

	internal DeckHid(Action<string> report, bool autoLight)
	{
		_autoLight = autoLight;
		_report = report;
		_loop = Task.Run(() => Watch(_stop.Token));
	}

	public void Dispose()
	{
		_stop.Cancel();
	}

	internal void ConfigureLight(bool enabled)
	{
		bool autoLight = _autoLight;
		_autoLight = enabled;
		if (enabled && !autoLight)
		{
			SetLight(enabled: true);
		}
	}

	internal bool SetLight(bool enabled)
	{
		Port port = _port;
		if ((object)port == null)
		{
			return false;
		}
		CommandStatus = "正在发送灯光指令";
		Task.Run(() => Send(port, enabled, _stop.Token));
		return true;
	}

	private async Task Send(Port port, bool? lamp, CancellationToken token)
	{
		byte[] bytes = DeckProtocol.Output(port.Size, lamp);
		if (bytes.Length == 0)
		{
			if (lamp.HasValue)
			{
				CommandStatus = "控制接口没有可用的灯光输出";
			}
			return;
		}
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(700);
		try
		{
			await _writer.WaitAsync(timeout.Token);
			try
			{
				if ((object)_port != port)
				{
					return;
				}
				using SafeFileHandle handle = OpenInterface(port.Path, write: true);
				await using FileStream output = new FileStream(handle, FileAccess.Write, 1, isAsync: true);
				await output.WriteAsync(bytes, timeout.Token);
				if (lamp.HasValue && (object)_port == port)
				{
					CommandStatus = (lamp.Value ? "已发送开灯指令" : "已发送关灯指令");
				}
			}
			finally
			{
				_writer.Release();
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OperationCanceledException || ex is NotSupportedException) ? true : false)
		{
			if (lamp.HasValue && (object)_port == port)
			{
				CommandStatus = ((ex is OperationCanceledException) ? "灯光指令超时" : ("灯光指令失败 · " + ex.Message));
			}
		}
	}

	private async Task Watch(CancellationToken token)
	{
		while (!token.IsCancellationRequested)
		{
			try
			{
				string[] array = Paths().Where(DeckProtocol.Matches).ToArray();
				Status = ((array.Length == 0) ? "未发现支持的希沃 USB 展台" : "设备已识别 · 接口被占用或无读取权限");
				string[] array2 = array;
				foreach (string text in array2)
				{
					token.ThrowIfCancellationRequested();
					try
					{
						using SafeFileHandle handle = OpenInterface(text, write: false);
						var (num, size) = ReportLengths(handle);
						if ((num < 5 || num > 4096) ? true : false)
						{
							continue;
						}
						await using FileStream input = new FileStream(handle, FileAccess.Read, 1, isAsync: true);
						byte[] report = new byte[num];
						Port port = (_port = new Port(text, size));
						Connected = true;
						if (_autoLight)
						{
							SetLight(enabled: true);
						}
						Status = "已连接 · " + text.Substring(text.IndexOf("pid_", StringComparison.OrdinalIgnoreCase), 8).ToUpperInvariant();
						while (!token.IsCancellationRequested)
						{
							int num2 = await input.ReadAsync(report, token);
							if (num2 == 0)
							{
								break;
							}
							string text2 = DeckProtocol.Decode(report.AsSpan(0, num2));
							if (text2 == "心跳")
							{
								await Send(port, null, token);
								continue;
							}
							if (text2.StartsWith("补光灯"))
							{
								Light = text2;
							}
							else if (text2.StartsWith("触摸灯"))
							{
								Touch = text2;
							}
							else if ((text2 == "开盖" || text2 == "合盖") ? true : false)
							{
								if (Cover == text2)
								{
									continue;
								}
								Cover = text2;
								if (text2 == "开盖" && _autoLight)
								{
									SetLight(enabled: true);
								}
							}
							else if (text2.StartsWith("Key"))
							{
								LastKey = text2 + " · " + DateTime.Now.ToString("HH:mm:ss");
							}
							if (text2.Length != 0)
							{
								_report(text2);
							}
						}
					}
					catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) ? true : false)
					{
						Status = "接口不可用 · 请检查原厂监听占用或重新插拔";
					}
					finally
					{
						_port = null;
						CommandStatus = "";
						Connected = false;
						Light = "补光灯未知";
						Touch = "触摸灯未知";
						Cover = "盖板未知";
						LastKey = "等待按键";
					}
				}
				if (Status.StartsWith("已连接"))
				{
					Status = "已断开 · 正在重新查找";
				}
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (Exception ex3)
			{
				Status = "连接异常 · " + ex3.Message;
			}
			try
			{
				await Task.Delay(3000, token);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}
	}

	private static SafeFileHandle OpenInterface(string path, bool write)
	{
		SafeFileHandle safeFileHandle = CreateFileW(path, write ? 1073741824u : 2147483648u, 3u, (IntPtr)0, 3u, 1073741824u, (IntPtr)0);
		if (!safeFileHandle.IsInvalid)
		{
			return safeFileHandle;
		}
		int lastWin32Error = Marshal.GetLastWin32Error();
		safeFileHandle.Dispose();
		throw new IOException(new Win32Exception(lastWin32Error).Message);
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

	private static string[] Paths()
	{
		HidD_GetHidGuid(out var guid);
		if (CM_Get_Device_Interface_List_SizeW(out var length, ref guid, null, 0u) != 0 || length > 1048576)
		{
			throw new IOException("无法枚举 HID 接口");
		}
		char[] array = new char[length];
		if (CM_Get_Device_Interface_ListW(ref guid, null, array, length, 0u) != 0)
		{
			throw new IOException("HID 设备发生变化，正在重试");
		}
		return new string(array).Split('\0', StringSplitOptions.RemoveEmptyEntries);
	}

	private static (int Input, int Output) ReportLengths(SafeFileHandle handle)
	{
		if (!HidD_GetPreparsedData(handle, out var descriptor))
		{
			return default;
		}
		try
		{
			ushort[] array = new ushort[32];
			if (HidP_GetCaps(descriptor, array) != 1114112 || array[1] < 65280)
			{
				return default;
			}
			return (Input: array[2], Output: array[3]);
		}
		finally
		{
			HidD_FreePreparsedData(descriptor);
		}
	}

	[DllImport("hid.dll")]
	private static extern void HidD_GetHidGuid(out Guid guid);

	[DllImport("hid.dll")]
	private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr descriptor);

	[DllImport("hid.dll")]
	private static extern bool HidD_FreePreparsedData(IntPtr descriptor);

	[DllImport("hid.dll")]
	private static extern int HidP_GetCaps(IntPtr descriptor, [Out] ushort[] caps);

	[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string? id, uint flags);

	[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? id, [Out] char[] buffer, uint count, uint flags);
}
