using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Update;

/// <summary>
/// 替换程序文件：跳过 data（保留全部设置与照片）与卸载器，失败时回滚已替换的文件。
/// </summary>
internal static class UpdateApplier
{
	private const string OldSuffix = ".wsold";

	private const int RetryCount = 6;

	private const int RetryDelayMs = 250;

	public static ApplyResult Apply(string sourceRoot, string appDir, IProgress<ApplyProgress>? progress, CancellationToken cancellationToken)
	{
		string sourceFull = Path.GetFullPath(sourceRoot);
		string appFull = Path.GetFullPath(appDir);
		if (!Directory.Exists(sourceFull))
		{
			throw new UpdateException("更新文件已丢失，请重新检查更新。");
		}
		if (!Directory.Exists(appFull))
		{
			throw new UpdateException("未找到安装目录：" + appFull);
		}
		string appPrefix = appFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		List<(string Source, string Relative)> files = new List<(string, string)>();
		foreach (string source in Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories))
		{
			string relative = Path.GetRelativePath(sourceFull, source);
			string first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
			// 保留旧版本设置、照片与卸载信息。
			if (first.Equals("data", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (first.StartsWith("unins000", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			files.Add((source, relative));
		}
		files.Sort((a, b) => string.CompareOrdinal(a.Relative, b.Relative));
		int total = files.Count;
		List<(string Dest, string? Old, bool Created)> journal = new List<(string, string?, bool)>();
		UpdateLog.Write(appFull, $"apply files={total} source={sourceFull}");
		try
		{
			int processed = 0;
			foreach ((string source, string relative) in files)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string dest = Path.GetFullPath(Path.Combine(appFull, relative));
				if (!dest.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase))
				{
					throw new UpdateException("更新包包含非法路径，已停止更新。");
				}
				string? directory = Path.GetDirectoryName(dest);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
				string? oldPath = null;
				if (Directory.Exists(dest))
				{
					throw new IOException("目标路径被同名文件夹占用：" + relative);
				}
				if (File.Exists(dest))
				{
					oldPath = dest + OldSuffix;
					if (File.Exists(oldPath))
					{
						Retry(() => File.Delete(oldPath));
					}
					string movedFrom = dest;
					string movedTo = oldPath;
					Retry(() => File.Move(movedFrom, movedTo));
				}
				journal.Add((dest, oldPath, oldPath == null));
				string copyFrom = source;
				string copyTo = dest;
				Retry(() => File.Copy(copyFrom, copyTo, overwrite: true));
				processed++;
				progress?.Report(new ApplyProgress(processed, total, relative));
			}
			foreach (var item in journal)
			{
				if (item.Old != null)
				{
					TryDelete(item.Old);
				}
			}
			UpdateLog.Write(appFull, $"apply complete copied={processed}");
			return new ApplyResult(processed);
		}
		catch (OperationCanceledException)
		{
			Rollback(journal, appFull);
			throw;
		}
		catch (Exception ex)
		{
			Rollback(journal, appFull);
			UpdateLog.Write(appFull, "apply rollback: " + ex.Message);
			if (ex is UpdateException)
			{
				throw;
			}
			throw new UpdateException("替换文件失败：" + Describe(ex), ex);
		}
	}

	private static void Rollback(List<(string Dest, string? Old, bool Created)> journal, string appFull)
	{
		for (int i = journal.Count - 1; i >= 0; i--)
		{
			(string dest, string? old, bool _) = journal[i];
			try
			{
				if (File.Exists(dest))
				{
					File.Delete(dest);
				}
				if (old != null && File.Exists(old))
				{
					File.Move(old, dest);
				}
			}
			catch (Exception ex)
			{
				UpdateLog.Write(appFull, $"rollback item failed: {dest}: {ex.Message}");
			}
		}
	}

	public static async Task StopConflictingProcessesAsync(string appDir, int waitPid, int currentPid, CancellationToken cancellationToken)
	{
		if (waitPid > 0 && waitPid != currentPid)
		{
			try
			{
				using Process old = Process.GetProcessById(waitPid);
				using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				timeout.CancelAfter(TimeSpan.FromSeconds(20));
				try
				{
					await old.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					try
					{
						old.Kill(entireProcessTree: true);
						old.WaitForExit(3000);
					}
					catch
					{
					}
				}
			}
			catch (ArgumentException)
			{
			}
			catch (InvalidOperationException)
			{
			}
		}
		string prefix = Path.GetFullPath(appDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		foreach (Process process in Process.GetProcessesByName("Exhibit"))
		{
			try
			{
				if (process.Id == currentPid || process.Id == waitPid)
				{
					continue;
				}
				string? fileName = process.MainModule?.FileName;
				if (string.IsNullOrEmpty(fileName))
				{
					continue;
				}
				string full = Path.GetFullPath(fileName);
				if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				try
				{
					process.Kill(entireProcessTree: true);
					process.WaitForExit(3000);
				}
				catch
				{
				}
			}
			catch
			{
			}
			finally
			{
				process.Dispose();
			}
		}
	}

	private static void Retry(Action action)
	{
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				action();
				return;
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < RetryCount)
			{
				Thread.Sleep(RetryDelayMs);
			}
		}
	}

	private static bool TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static string Describe(Exception ex)
	{
		if (ex is UnauthorizedAccessException)
		{
			return "没有权限写入安装目录，请以管理员身份运行或检查目录权限。";
		}
		return ex.Message;
	}
}

internal static class UpdateLog
{
	private static readonly object Gate = new object();

	public static void Write(string appDir, string message)
	{
		try
		{
			lock (Gate)
			{
				string directory = Path.Combine(appDir, "data", "diagnostics");
				Directory.CreateDirectory(directory);
				string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
				File.AppendAllText(Path.Combine(directory, "update.log"), line);
			}
		}
		catch
		{
		}
	}
}
