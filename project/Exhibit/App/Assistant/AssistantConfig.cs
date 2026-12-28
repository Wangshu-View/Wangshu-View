using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Exhibit.App.Assistant;

internal static class AssistantConfig
{
	internal static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "Exhibit.exe");

	internal static readonly string Id = "Wangshu." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant() + "|" + Environment.UserName + "|" + Environment.UserDomainName))).Substring(0, 20);

	internal static readonly string Channel = Id + "." + Process.GetCurrentProcess().SessionId;

	internal static readonly string Command = "\"" + Exe + "\" --assistant";

	private static readonly string FileName = Path.Combine(AppContext.BaseDirectory, "data", "assistant", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName))).Substring(0, 16) + ".json");

	private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

	internal static AssistantOptions Load()
	{
		try
		{
			return JsonSerializer.Deserialize<AssistantOptions>(File.ReadAllText(FileName)) ?? new AssistantOptions();
		}
		catch (FileNotFoundException)
		{
			return new AssistantOptions();
		}
		catch (DirectoryNotFoundException)
		{
			return new AssistantOptions();
		}
		catch (Exception ex3) when ((ex3 is IOException || ex3 is JsonException || ex3 is UnauthorizedAccessException) ? true : false)
		{
			return new AssistantOptions(Frozen: true, Preload: false, Listen: false);
		}
	}

	internal static bool Registered()
	{
		using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
		return string.Equals(registryKey?.GetValue(Id) as string, Command, StringComparison.OrdinalIgnoreCase);
	}

	internal static void Register(AssistantOptions options)
	{
		bool registerAtLogin = options.RegisterAtLogin;
		if (Registered() == registerAtLogin)
		{
			return;
		}
		if (registerAtLogin && Command.Length > 260)
		{
			throw new IOException("启动路径过长，请移至更短的本地目录。");
		}
		using RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
		if (registerAtLogin)
		{
			registryKey.SetValue(Id, Command);
		}
		else
		{
			registryKey.DeleteValue(Id, throwOnMissingValue: false);
		}
	}

	internal static void Save(AssistantOptions options)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(FileName));
		string text = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(text, JsonSerializer.Serialize(options));
			File.Move(text, FileName, overwrite: true);
		}
		finally
		{
			File.Delete(text);
		}
	}

	internal static void Start()
	{
		Process.Start(new ProcessStartInfo(Exe, "--assistant")
		{
			UseShellExecute = true,
			WorkingDirectory = AppContext.BaseDirectory
		})?.Dispose();
	}

	internal static async Task<string?> Request(string suffix, string message, int timeout = 800)
	{
		_ = 2;
		try
		{
			using CancellationTokenSource deadline = new CancellationTokenSource(timeout);
			using NamedPipeClientStream pipe = new NamedPipeClientStream(".", Channel + suffix, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
			await pipe.ConnectAsync(deadline.Token).ConfigureAwait(continueOnCapturedContext: false);
			await Write(pipe, message, deadline.Token).ConfigureAwait(continueOnCapturedContext: false);
			return await Read(pipe, deadline.Token).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is OperationCanceledException || ex is TimeoutException) ? true : false)
		{
			return null;
		}
	}

	private static async Task Write(Stream stream, string value, CancellationToken token)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(value);
		if (bytes.Length > 8192)
		{
			throw new IOException("消息过长");
		}
		await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), token);
		await stream.WriteAsync(bytes, token);
	}

	private static async Task<string> Read(Stream stream, CancellationToken token)
	{
		byte[] length = new byte[4];
		await stream.ReadExactlyAsync(length, token);
		int num = BitConverter.ToInt32(length);
		if ((num < 1 || num > 8192) ? true : false)
		{
			throw new IOException("消息长度无效");
		}
		byte[] bytes = new byte[num];
		await stream.ReadExactlyAsync(bytes, token);
		return Encoding.UTF8.GetString(bytes);
	}

	internal static async Task Serve(string suffix, Func<string, string> handler, CancellationToken stop)
	{
		while (!stop.IsCancellationRequested)
		{
			try
			{
				await using NamedPipeServerStream server = new NamedPipeServerStream(Channel + suffix, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
				await server.WaitForConnectionAsync(stop);
				using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
				timeout.CancelAfter(1500);
				await Write(server, handler(await Read(server, timeout.Token)), timeout.Token);
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException) ? true : false)
			{
				try
				{
					await Task.Delay(300, stop);
				}
				catch (OperationCanceledException)
				{
					break;
				}
			}
		}
	}
}
