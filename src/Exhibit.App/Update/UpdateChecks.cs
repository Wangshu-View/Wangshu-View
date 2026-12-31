using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Exhibit.App.Update;

/// <summary>
/// 更新模块自检：版本比较、发布列表解析、下载进度、解压与文件替换回滚。
/// 可通过 Exhibit.exe --update-checks <report.json> 运行。
/// </summary>
internal static class UpdateChecks
{
	public static async Task<int> RunAsync(string reportPath)
	{
		List<string> passed = new List<string>();
		string work = Path.Combine(Path.GetTempPath(), "WangshuUpdateChecks-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(work);
		try
		{
			CheckVersionRules(passed);
			CheckReleaseParsing(passed);
			await CheckStageAndApplyAsync(passed, work);
			await CheckRollbackAsync(passed, work);
			await CheckLocalHttpFlowAsync(passed, work);
			WriteReport(reportPath, new
			{
				Passed = passed
			});
			return 0;
		}
		catch (Exception ex)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
			File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "failure.txt"), ex.ToString());
			throw;
		}
		finally
		{
			try
			{
				Directory.Delete(work, recursive: true);
			}
			catch
			{
			}
		}
	}

	/// <summary>
	/// 关于页端到端自检：用本地模拟发布接口（版本与当前一致），点击「检查更新」按钮并确认提示。
	/// </summary>
	public static async Task<int> RunUiPathAsync(string reportPath)
	{
		List<string> passed = new List<string>();
		TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		string current = UpdateService.CurrentVersionText;
		string apiJson = "[{\"tag_name\":\"v" + current + "\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"Wangshu-View-" + current + "-win-x64.zip\",\"size\":100,\"browser_download_url\":\"http://127.0.0.1:" + port + "/update.zip\"}]}]";
		using CancellationTokenSource serverCts = new CancellationTokenSource();
		Task serverTask = ServeAsync(listener, apiJson, Array.Empty<byte>(), serverCts.Token);
		SettingsWindow? window = null;
		try
		{
			UpdateService.FeedOverride = $"http://127.0.0.1:{port}/releases";
			window = new SettingsWindow();
			window.Show();
			await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
			window.PrepareGroupReview(7);
			window.UpdateLayout();
			Button? button = window.FindName("CheckUpdateButton") as Button;
			Check(button != null && button.IsEnabled, "关于页检查更新按钮可点击", passed);
			button!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			string status = "";
			Stopwatch clock = Stopwatch.StartNew();
			while (clock.Elapsed < TimeSpan.FromSeconds(15))
			{
				await Task.Delay(60);
				status = window.UpdateStatus.Text;
				if (status == "当前已是最新版本" || status.Contains("失败") || status.Contains("未完成"))
				{
					break;
				}
			}
			Check(status == "当前已是最新版本", "点击检查更新后提示当前已是最新版本", passed);
			Check(window.UpdateDetail.Text.Contains(current), "最新版本提示包含当前版本号", passed);
			Check(window.CheckUpdateButton.IsEnabled && (string)window.CheckUpdateButton.Content == "检查更新", "检查完成后按钮恢复可再次点击", passed);
			Check((int)window.UpdateProgressPanel.Visibility == 2, "已是最新版本时不显示下载进度", passed);
			WriteReport(reportPath, new
			{
				Passed = passed
			});
			return 0;
		}
		catch (Exception ex)
		{
			WriteReport(reportPath, new
			{
				Passed = passed,
				Error = ex.Message
			});
			return 1;
		}
		finally
		{
			UpdateService.FeedOverride = null;
			window?.Close();
			serverCts.Cancel();
			try
			{
				listener.Stop();
			}
			catch
			{
			}
			try
			{
				await serverTask;
			}
			catch
			{
			}
		}
	}

	/// <summary>
	/// 完整更新流程测试入口：使用指定发布源（本地模拟服务器）打开设置并点击「检查更新」，
	/// 随后由正常更新流程完成下载、解压、退出、替换与重启。
	/// </summary>
	public static async Task<int> RunFlowAsync(string feedUrl)
	{
		UpdateService.FeedOverride = feedUrl;
		SettingsWindow window = new SettingsWindow();
		window.Show();
		await window.Dispatcher.InvokeAsync(delegate { }, DispatcherPriority.ApplicationIdle);
		window.PrepareGroupReview(7);
		window.UpdateLayout();
		Button? button = window.FindName("CheckUpdateButton") as Button;
		if (button == null)
		{
			return 3;
		}
		button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		await Task.Delay(TimeSpan.FromMinutes(5));
		return 2;
	}

	public static async Task<int> RunLiveAsync(string reportPath)
	{
		try
		{
			UpdateCheckResult result = await UpdateService.CheckLatestAsync(CancellationToken.None);
			WriteReport(reportPath, new
			{
				Ok = true,
				Status = result.Status.ToString(),
				Current = result.CurrentVersion.ToString(),
				Latest = result.LatestVersion.ToString(),
				Tag = result.Release?.Tag,
				Asset = result.Asset?.Name
			});
			return 0;
		}
		catch (Exception ex)
		{
			WriteReport(reportPath, new
			{
				Ok = false,
				Error = ex.Message
			});
			return 1;
		}
	}

	private static void CheckVersionRules(List<string> passed)
	{
		Check(SemanticVersion.TryParse("v0.1.9", out SemanticVersion v190) && v190 == new SemanticVersion(0, 1, 9, null), "解析 v0.1.9", passed);
		Check(SemanticVersion.TryParse("V1.10.3-dev", out SemanticVersion vDev) && vDev.PreRelease == "dev" && vDev.Major == 1 && vDev.Minor == 10 && vDev.Patch == 3, "解析带预发布后缀的 tag", passed);
		Check(SemanticVersion.TryParse("0.2", out SemanticVersion vShort) && vShort == new SemanticVersion(0, 2, 0, null), "解析两段版本号", passed);
		Check(!SemanticVersion.TryParse("latest", out SemanticVersion _) && !SemanticVersion.TryParse("", out SemanticVersion _), "非法 tag 被忽略", passed);
		Check(new SemanticVersion(0, 2, 0, null) > new SemanticVersion(0, 1, 9, null) && new SemanticVersion(0, 1, 10, null) > new SemanticVersion(0, 1, 9, null), "版本大小比较正确", passed);
		Check(new SemanticVersion(0, 1, 8, null) > new SemanticVersion(0, 1, 8, "dev") && new SemanticVersion(0, 1, 8, "dev") < new SemanticVersion(0, 1, 8, null), "正式版高于同号预发布版", passed);
		Check(new SemanticVersion(0, 1, 8, null).CompareTo(new SemanticVersion(0, 1, 8, null)) == 0, "相同版本比较为一致", passed);
	}

	private static void CheckReleaseParsing(List<string> passed)
	{
		SemanticVersion current = UpdateService.CurrentVersion;
		SemanticVersion future = new SemanticVersion(current.Major + 1, 0, 0, null);
		string futureText = future.ToString();
		string currentText = current.ToString();
		string json = $$"""
		[
		  {"tag_name":"v{{futureText}}","draft":true,"prerelease":false,"name":"草稿","html_url":"https://example.com/draft","assets":[{"name":"Wangshu-View-{{futureText}}-win-x64.zip","size":100,"browser_download_url":"https://example.com/draft.zip"}]},
		  {"tag_name":"v{{currentText}}","draft":false,"prerelease":false,"name":"当前版本","html_url":"https://example.com/current","assets":[{"name":"Wangshu-View-{{currentText}}-win-x64.zip","size":100,"browser_download_url":"https://example.com/current.zip"}]},
		  {"tag_name":"v{{futureText}}","draft":false,"prerelease":true,"name":"新版本","html_url":"https://example.com/new","published_at":"2026-12-30T00:00:00Z","assets":[{"name":"source.zip","size":10,"browser_download_url":"https://example.com/source.zip"},{"name":"Wangshu-View-{{futureText}}-win-x64.zip","size":2000,"browser_download_url":"https://example.com/new.zip"}]}
		]
		""";
		UpdateCheckResult available = UpdateService.EvaluateReleases(json, current);
		Check(available.Status == UpdateCheckStatus.UpdateAvailable && available.LatestVersion == future, "选择高于当前版本的最新发布", passed);
		Check(available.Asset != null && available.Asset.Name == $"Wangshu-View-{futureText}-win-x64.zip" && available.Release != null && available.Release.PreRelease, "优先选择 win-x64 压缩包并忽略源码包与草稿", passed);

		string upToDateJson = $$"""
		[
		  {"tag_name":"v{{currentText}}","draft":false,"prerelease":false,"assets":[{"name":"Wangshu-View-{{currentText}}-win-x64.zip","size":100,"browser_download_url":"https://example.com/current.zip"}]},
		  {"tag_name":"v0.0.1","draft":false,"prerelease":true,"assets":[]},
		  {"tag_name":"nightly","draft":false,"prerelease":false,"assets":[]}
		]
		""";
		UpdateCheckResult currentResult = UpdateService.EvaluateReleases(upToDateJson, current);
		Check(currentResult.Status == UpdateCheckStatus.UpToDate && currentResult.LatestVersion == current && currentResult.Asset == null, "版本一致时判定当前已是最新版本", passed);

		string noAssetJson = $$"""
		[
		  {"tag_name":"v{{futureText}}","draft":false,"prerelease":false,"assets":[]}
		]
		""";
		bool noAssetRejected = false;
		try
		{
			UpdateService.EvaluateReleases(noAssetJson, current);
		}
		catch (UpdateException ex)
		{
			noAssetRejected = ex.Message.Contains("没有提供可自动更新");
		}
		Check(noAssetRejected, "新版本缺少可用压缩包时给出明确提示", passed);
	}

	private static async Task CheckStageAndApplyAsync(List<string> passed, string work)
	{
		SemanticVersion future = new SemanticVersion(UpdateService.CurrentVersion.Major + 1, 0, 0, null);
		string zipPath = Path.Combine(work, "nested.zip");
		using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
		{
			AddEntry(archive, "望舒展台-9.9.9/Exhibit.exe", "new-exe");
			AddEntry(archive, "望舒展台-9.9.9/Exhibit.dll", "new-dll");
			AddEntry(archive, "望舒展台-9.9.9/Models/model.onnx", "new-model");
			AddEntry(archive, "望舒展台-9.9.9/data/presentation.json", "{\"hacked\":true}");
			AddEntry(archive, "望舒展台-9.9.9/unins000.exe", "new-unins");
			AddEntry(archive, "望舒展台-9.9.9/版本信息.json", "{\"build\":\"" + future + "-test\"}");
		}
		CollectProgress<double> stageProgress = new CollectProgress<double>();
		string stagedRoot = await UpdateInstaller.StageAsync(zipPath, Path.Combine(work, "job1"), stageProgress, CancellationToken.None);
		Check(File.Exists(Path.Combine(stagedRoot, "Exhibit.exe")) && Path.GetFileName(stagedRoot) == "望舒展台-9.9.9", "解压更新包并自动定位内层版本目录", passed);
		Check(stageProgress.Values.Count > 0 && stageProgress.Values[^1] >= 0.999, "解压过程报告进度", passed);

		string appDir = Path.Combine(work, "appdir");
		Directory.CreateDirectory(Path.Combine(appDir, "data", "captures"));
		Directory.CreateDirectory(Path.Combine(appDir, "Models"));
		File.WriteAllText(Path.Combine(appDir, "Exhibit.exe"), "old-exe");
		File.WriteAllText(Path.Combine(appDir, "Exhibit.dll"), "old-dll");
		File.WriteAllText(Path.Combine(appDir, "Models", "model.onnx"), "old-model");
		File.WriteAllText(Path.Combine(appDir, "obsolete.dll"), "old-obsolete");
		File.WriteAllText(Path.Combine(appDir, "unins000.exe"), "old-unins");
		File.WriteAllText(Path.Combine(appDir, "data", "presentation.json"), "{\"theme\":\"qinghui\"}");
		File.WriteAllText(Path.Combine(appDir, "data", "captures", "photo.png"), "photo-bytes");

		CollectProgress<ApplyProgress> applyProgress = new CollectProgress<ApplyProgress>();
		ApplyResult result = UpdateApplier.Apply(stagedRoot, appDir, applyProgress, CancellationToken.None);
		Check(result.Copied == 4, "只复制新版本程序文件，跳过 data 与卸载器", passed);
		Check(File.ReadAllText(Path.Combine(appDir, "Exhibit.exe")) == "new-exe" && File.ReadAllText(Path.Combine(appDir, "Exhibit.dll")) == "new-dll" && File.ReadAllText(Path.Combine(appDir, "Models", "model.onnx")) == "new-model", "程序文件完整替换为新版本", passed);
		Check(File.ReadAllText(Path.Combine(appDir, "data", "presentation.json")).Contains("qinghui") && File.ReadAllText(Path.Combine(appDir, "data", "captures", "photo.png")) == "photo-bytes", "旧版本设置与照片完整保留", passed);
		Check(File.ReadAllText(Path.Combine(appDir, "unins000.exe")) == "old-unins", "卸载程序不被更新覆盖", passed);
		Check(applyProgress.Values.Count > 0 && applyProgress.Values[^1].Percent == 100.0, "替换过程报告进度", passed);
		Check(Directory.GetFiles(appDir, "*.wsold", SearchOption.AllDirectories).Length == 0, "替换完成后无备份残留", passed);
	}

	private static async Task CheckRollbackAsync(List<string> passed, string work)
	{
		string source = Path.Combine(work, "rollback-source");
		string appDir = Path.Combine(work, "rollback-app");
		Directory.CreateDirectory(source);
		Directory.CreateDirectory(Path.Combine(appDir, "zz-blocked"));
		File.WriteAllText(Path.Combine(source, "a.txt"), "new-a");
		File.WriteAllText(Path.Combine(source, "zz-blocked"), "conflict");
		File.WriteAllText(Path.Combine(appDir, "a.txt"), "old-a");
		File.WriteAllText(Path.Combine(appDir, "zz-blocked", "keep.txt"), "keep");
		string errorMessage = "";
		try
		{
			await Task.Run(() => UpdateApplier.Apply(source, appDir, null, CancellationToken.None));
		}
		catch (UpdateException ex)
		{
			errorMessage = ex.Message;
		}
		Check(errorMessage.Contains("替换文件失败"), "替换失败时返回明确错误", passed);
		Check(File.ReadAllText(Path.Combine(appDir, "a.txt")) == "old-a", "替换失败时回滚已替换的文件", passed);
		Check(Directory.GetFiles(appDir, "*.wsold", SearchOption.AllDirectories).Length == 0, "回滚后无残留备份文件", passed);
	}

	private static async Task CheckLocalHttpFlowAsync(List<string> passed, string work)
	{
		SemanticVersion current = UpdateService.CurrentVersion;
		SemanticVersion future = new SemanticVersion(current.Major + 1, 0, 0, null);
		string zipPath = Path.Combine(work, "flat.zip");
		using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
		{
			AddEntry(archive, "Exhibit.exe", "http-new-exe");
			AddEntry(archive, "Exhibit.dll", "http-new-dll");
			AddEntry(archive, "data/settings.json", "{\"overwrite\":true}");
		}
		byte[] zipBytes = File.ReadAllBytes(zipPath);
		TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		string apiJson = $$"""
		[
		  {
		    "tag_name":"v{{future}}",
		    "draft":false,
		    "prerelease":true,
		    "name":"测试版本",
		    "html_url":"https://example.com/release",
		    "assets":[
		      {"name":"Wangshu-View-{{future}}-win-x64.zip","size":{{zipBytes.Length}},"browser_download_url":"http://127.0.0.1:{{port}}/update.zip"}
		    ]
		  }
		]
		""";
		using CancellationTokenSource serverCts = new CancellationTokenSource();
		Task serverTask = ServeAsync(listener, apiJson, zipBytes, serverCts.Token);
		try
		{
			UpdateCheckResult check = await UpdateService.CheckLatestAsync(CancellationToken.None, $"http://127.0.0.1:{port}/releases", current);
			Check(check.Status == UpdateCheckStatus.UpdateAvailable && check.Release != null && check.Release.Version == future && check.Asset != null, "通过 HTTP 检查更新并识别新版本", passed);
			string downloadPath = Path.Combine(work, "downloaded.zip");
			CollectProgress<DownloadProgress> downloadProgress = new CollectProgress<DownloadProgress>();
			await UpdateService.DownloadAsync(check.Asset!, downloadPath, downloadProgress, CancellationToken.None);
			Check(File.ReadAllBytes(downloadPath).SequenceEqual(zipBytes), "下载的更新包内容完整", passed);
			Check(downloadProgress.Values.Count > 0 && downloadProgress.Values[^1].Fraction == 1.0 && downloadProgress.Values[^1].Received == zipBytes.Length, "下载过程报告进度", passed);
			IReadOnlyList<UpdateService.DownloadSource> githubSources = UpdateService.BuildDownloadSources(new Uri("https://github.com/Wangshu-View/Wangshu-View/releases/download/v9.9.9/Wangshu-View-9.9.9-win-x64.zip"));
			Check(githubSources.Count >= 4 && githubSources.Any((UpdateService.DownloadSource d) => d.IsMirror && d.Uri.Host == "ghfast.top" && d.Uri.AbsoluteUri.EndsWith("https://github.com/Wangshu-View/Wangshu-View/releases/download/v9.9.9/Wangshu-View-9.9.9-win-x64.zip", StringComparison.Ordinal)) && githubSources.Any((UpdateService.DownloadSource d) => !d.IsMirror && d.Uri.Host == "github.com"), "GitHub 资产生成多个加速镜像候选并保留直连兜底", passed);
			IReadOnlyList<UpdateService.DownloadSource> localSources = UpdateService.BuildDownloadSources(new Uri($"http://127.0.0.1:{port}/update.zip"));
			Check(localSources.Count == 1 && !localSources[0].IsMirror, "非 GitHub 地址不套用镜像", passed);
			try
			{
				// 仅坏镜像：测速失败自动回退直连
				UpdateService.MirrorPrefixesOverride = new string[1] { $"http://127.0.0.1:{port}/badmirror/" };
				string fallbackPath = Path.Combine(work, "downloaded-fallback.zip");
				await UpdateService.DownloadAsync(check.Asset!, fallbackPath, null, CancellationToken.None);
				Check(File.ReadAllBytes(fallbackPath).SequenceEqual(zipBytes) && UpdateService.ActiveSourceName == "127.0.0.1", "坏镜像自动回退直连并成功下载", passed);
				// 坏镜像 + 好镜像：自动挑选可用的加速镜像
				UpdateService.MirrorPrefixesOverride = new string[2] { $"http://127.0.0.1:{port}/badmirror/", $"http://127.0.0.1:{port}/mirror/" };
				string mirrorPath = Path.Combine(work, "downloaded-mirror.zip");
				CollectProgress<DownloadProgress> mirrorProgress = new CollectProgress<DownloadProgress>();
				await UpdateService.DownloadAsync(check.Asset!, mirrorPath, mirrorProgress, CancellationToken.None);
				Check(File.ReadAllBytes(mirrorPath).SequenceEqual(zipBytes) && UpdateService.ActiveSourceName == "127.0.0.1" && mirrorProgress.Values.Count > 0 && mirrorProgress.Values[^1].Fraction == 1.0, "可用加速镜像优先于直连且进度正常", passed);
			}
			finally
			{
				UpdateService.MirrorPrefixesOverride = null;
			}

			string stagedRoot = await UpdateInstaller.StageAsync(downloadPath, Path.Combine(work, "job2"), null, CancellationToken.None);
			string appDir = Path.Combine(work, "http-app");
			Directory.CreateDirectory(Path.Combine(appDir, "data"));
			File.WriteAllText(Path.Combine(appDir, "Exhibit.exe"), "old");
			File.WriteAllText(Path.Combine(appDir, "data", "settings.json"), "{\"theme\":\"sage\"}");
			UpdateApplier.Apply(stagedRoot, appDir, null, CancellationToken.None);
			Check(File.ReadAllText(Path.Combine(appDir, "Exhibit.exe")) == "http-new-exe" && File.ReadAllText(Path.Combine(appDir, "Exhibit.dll")) == "http-new-dll", "从下载结果解压并替换为新版本", passed);
			Check(File.ReadAllText(Path.Combine(appDir, "data", "settings.json")).Contains("sage"), "更新包中的 data 不会覆盖旧设置", passed);
		}
		finally
		{
			serverCts.Cancel();
			try
			{
				listener.Stop();
			}
			catch
			{
			}
			try
			{
				await serverTask;
			}
			catch
			{
			}
		}
	}

	private static async Task ServeAsync(TcpListener listener, string apiJson, byte[] zipBytes, CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			TcpClient client;
			try
			{
				client = await listener.AcceptTcpClientAsync(cancellationToken);
			}
			catch
			{
				break;
			}
			_ = Task.Run(async delegate
			{
				try
				{
					using (client)
					{
						NetworkStream stream = client.GetStream();
						using StreamReader reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
						string? requestLine = await reader.ReadLineAsync();
						while (true)
						{
							string? line = await reader.ReadLineAsync();
							if (string.IsNullOrEmpty(line))
							{
								break;
							}
						}
						string path = "/";
						if (!string.IsNullOrEmpty(requestLine))
						{
							string[] parts = requestLine.Split(' ');
							if (parts.Length >= 2)
							{
								path = parts[1];
							}
						}
						byte[] body;
						string contentType;
						string status = "200 OK";
						if (path.StartsWith("/releases", StringComparison.Ordinal))
						{
							body = Encoding.UTF8.GetBytes(apiJson);
							contentType = "application/json; charset=utf-8";
						}
						else if (path.StartsWith("/update.zip", StringComparison.Ordinal) || (path.StartsWith("/mirror/", StringComparison.Ordinal) && path.Contains("update.zip", StringComparison.Ordinal)))
						{
							body = zipBytes;
							contentType = "application/zip";
						}
						else
						{
							body = Encoding.ASCII.GetBytes("not found");
							contentType = "text/plain";
							status = "404 Not Found";
						}
						string header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
						byte[] headerBytes = Encoding.ASCII.GetBytes(header);
						await stream.WriteAsync(headerBytes, cancellationToken);
						await stream.WriteAsync(body, cancellationToken);
						await stream.FlushAsync(cancellationToken);
					}
				}
				catch
				{
				}
			}, cancellationToken);
		}
	}

	private static void AddEntry(ZipArchive archive, string name, string content)
	{
		ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
		using Stream stream = entry.Open();
		byte[] bytes = Encoding.UTF8.GetBytes(content);
		stream.Write(bytes, 0, bytes.Length);
	}

	private static void Check(bool condition, string name, List<string> passed)
	{
		if (!condition)
		{
			throw new InvalidOperationException(name);
		}
		passed.Add(name);
	}

	private static void WriteReport(string path, object payload)
	{
		string full = Path.GetFullPath(path);
		string? directory = Path.GetDirectoryName(full);
		if (!string.IsNullOrEmpty(directory))
		{
			Directory.CreateDirectory(directory);
		}
		File.WriteAllText(full, JsonSerializer.Serialize(payload, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	private sealed class CollectProgress<T> : IProgress<T>
	{
		private readonly object _gate = new object();

		private readonly List<T> _values = new List<T>();

		public IReadOnlyList<T> Values
		{
			get
			{
				lock (_gate)
				{
					return _values.ToArray();
				}
			}
		}

		public void Report(T value)
		{
			lock (_gate)
			{
				_values.Add(value);
			}
		}
	}
}
