using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Update;

/// <summary>
/// 更新包解压与更新程序启动。
/// </summary>
internal static class UpdateInstaller
{
	public static async Task<string> StageAsync(string zipPath, string jobDir, IProgress<double>? progress, CancellationToken cancellationToken)
	{
		string staging = Path.Combine(jobDir, "staging");
		if (Directory.Exists(staging))
		{
			Directory.Delete(staging, recursive: true);
		}
		Directory.CreateDirectory(staging);
		await Task.Run(delegate
		{
			using ZipArchive archive = ZipFile.OpenRead(zipPath);
			List<ZipArchiveEntry> entries = archive.Entries.Where((ZipArchiveEntry e) => !string.IsNullOrEmpty(e.Name)).ToList();
			long total = 0;
			foreach (ZipArchiveEntry entry in entries)
			{
				total += Math.Max(entry.Length, 1);
			}
			long done = 0;
			string stagingPrefix = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			foreach (ZipArchiveEntry entry in entries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
				string destination = Path.GetFullPath(Path.Combine(staging, relative));
				if (!destination.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
				{
					throw new UpdateException("更新包包含非法路径，已停止更新。");
				}
				string? directory = Path.GetDirectoryName(destination);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
				entry.ExtractToFile(destination, overwrite: true);
				done += Math.Max(entry.Length, 1);
				progress?.Report(Math.Min(1.0, (double)done / (double)total));
			}
		}, cancellationToken).ConfigureAwait(false);

		string sourceRoot = staging;
		if (!File.Exists(Path.Combine(staging, "Exhibit.exe")))
		{
			// 兼容压缩包内多包了一层版本目录的情况。
			string[] directories = Directory.GetDirectories(staging);
			string? nested = directories.FirstOrDefault((string d) => File.Exists(Path.Combine(d, "Exhibit.exe")));
			if (nested != null && directories.Length == 1)
			{
				sourceRoot = nested;
			}
			else
			{
				throw new UpdateException("更新包内容不完整，未找到 Exhibit.exe。");
			}
		}
		if (!File.Exists(Path.Combine(sourceRoot, "Exhibit.dll")))
		{
			throw new UpdateException("更新包内容不完整，未找到 Exhibit.dll。");
		}
		return sourceRoot;
	}

	public static void LaunchStagedUpdater(string stagedRoot, string appDir, string jobDir)
	{
		string executable = Path.Combine(stagedRoot, "Exhibit.exe");
		if (!File.Exists(executable))
		{
			throw new UpdateException("更新程序缺失，无法开始更新。");
		}
		ProcessStartInfo startInfo = new ProcessStartInfo(executable)
		{
			WorkingDirectory = stagedRoot,
			UseShellExecute = false
		};
		startInfo.ArgumentList.Add("--apply-update");
		startInfo.ArgumentList.Add(stagedRoot);
		startInfo.ArgumentList.Add(Path.GetFullPath(appDir));
		startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
		startInfo.ArgumentList.Add(jobDir);
		if (Process.Start(startInfo) == null)
		{
			throw new UpdateException("无法启动更新程序。");
		}
	}
}
