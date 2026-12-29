using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Exhibit.App.Update;

public partial class UpdateProgressWindow : Window
{
	private readonly string _stagingRoot;

	private readonly string _appDir;

	private readonly string _jobDir;

	private readonly int _waitPid;

	private readonly bool _noRestart;

	private bool _started;

	private bool _restartOldOnClose;

	public UpdateProgressWindow(string[] args)
	{
		InitializeComponent();
		if (args.Length < 5 || args[0] != "--apply-update")
		{
			throw new ArgumentException("更新参数不完整。");
		}
		_stagingRoot = Path.GetFullPath(args[1]);
		_appDir = Path.GetFullPath(args[2]);
		if (!int.TryParse(args[3], out _waitPid))
		{
			_waitPid = 0;
		}
		_jobDir = args[4];
		_noRestart = Array.IndexOf(args, "--no-restart") >= 0;
		string? build = ReadBuild(_stagingRoot);
		VersionText.Text = string.IsNullOrEmpty(build) ? "正在更新到新版本" : "正在更新到版本 " + build;
		Loaded += OnLoaded;
	}

	private async void OnLoaded(object sender, RoutedEventArgs e)
	{
		if (_started)
		{
			return;
		}
		_started = true;
		UpdateLog.Write(_appDir, $"updater start staging={_stagingRoot} pid={_waitPid} noRestart={_noRestart}");
		try
		{
			StatusText.Text = "正在等待旧版本退出…";
			await UpdateApplier.StopConflictingProcessesAsync(_appDir, _waitPid, Environment.ProcessId, CancellationToken.None);
			StatusText.Text = "正在替换软件文件…";
			DetailText.Text = "正在复制新版本文件，原有设置与照片会完整保留。";
			Progress<ApplyProgress> progress = new Progress<ApplyProgress>(delegate(ApplyProgress state)
			{
				Progress.Value = state.Percent;
				PercentText.Text = $"{state.Percent:0}%";
				StatusText.Text = $"正在替换文件 · {state.Processed} / {state.Total}";
			});
			ApplyResult result = await Task.Run(() => UpdateApplier.Apply(_stagingRoot, _appDir, progress, CancellationToken.None));
			UpdateLog.Write(_appDir, $"updater done copied={result.Copied}");
			Progress.Value = 100;
			PercentText.Text = "100%";
			StatusText.Text = "更新完成";
			DetailText.Text = _noRestart ? "文件更新已完成。" : "正在重新启动望舒展台…";
			if (!_noRestart)
			{
				string executable = Path.Combine(_appDir, "Exhibit.exe");
				Process.Start(new ProcessStartInfo(executable)
				{
					WorkingDirectory = _appDir,
					UseShellExecute = true
				});
				ScheduleCleanup();
			}
			await Task.Delay(450);
			Environment.ExitCode = 0;
			Close();
		}
		catch (Exception ex)
		{
			UpdateLog.Write(_appDir, "updater failed: " + ex);
			Headline.Text = "更新未完成";
			StatusText.Text = "更新失败";
			PercentText.Text = "";
			Progress.Value = 0;
			DetailText.Text = "已恢复旧版本，未改动你的设置与照片。\n" + ex.Message;
			CloseButton.Visibility = Visibility.Visible;
			_restartOldOnClose = !_noRestart;
			Environment.ExitCode = 1;
			if (_noRestart)
			{
				await Task.Delay(500);
				Close();
			}
		}
	}

	private void CloseClicked(object sender, RoutedEventArgs e)
	{
		if (_restartOldOnClose)
		{
			try
			{
				Process.Start(new ProcessStartInfo(Path.Combine(_appDir, "Exhibit.exe"))
				{
					WorkingDirectory = _appDir,
					UseShellExecute = true
				});
			}
			catch
			{
			}
		}
		Close();
	}

	private void ScheduleCleanup()
	{
		try
		{
			if (string.IsNullOrEmpty(_jobDir) || !Directory.Exists(_jobDir))
			{
				return;
			}
			string command = "/c timeout /t 2 /nobreak >nul & rmdir /s /q \"" + _jobDir + "\"";
			Process.Start(new ProcessStartInfo("cmd.exe", command)
			{
				CreateNoWindow = true,
				UseShellExecute = false,
				WindowStyle = ProcessWindowStyle.Hidden
			});
		}
		catch
		{
		}
	}

	private static string? ReadBuild(string stagingRoot)
	{
		try
		{
			string path = Path.Combine(stagingRoot, "版本信息.json");
			if (!File.Exists(path))
			{
				return null;
			}
			using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
			if (document.RootElement.TryGetProperty("build", out JsonElement build) && build.ValueKind == JsonValueKind.String)
			{
				return build.GetString();
			}
		}
		catch
		{
		}
		return null;
	}
}
