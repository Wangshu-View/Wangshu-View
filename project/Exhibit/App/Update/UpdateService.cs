using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Update;

/// <summary>
/// 从 GitHub Releases 检查最新版本并下载更新包。
/// </summary>
internal static class UpdateService
{
	internal const string Owner = "Wangshu-View";

	internal const string Repository = "Wangshu-View";

	internal const string ReleasesApi = "https://api.github.com/repos/" + Owner + "/" + Repository + "/releases?per_page=30";

	private const string UserAgent = "WangshuView-Updater";

	// 仅供内置自检指向本地模拟发布接口。
	internal static string? FeedOverride;

	public static SemanticVersion CurrentVersion
	{
		get
		{
			Assembly assembly = Assembly.GetExecutingAssembly();
			string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
			if (!string.IsNullOrWhiteSpace(informational))
			{
				int plus = informational.IndexOf('+');
				if (plus > 0)
				{
					informational = informational.Substring(0, plus);
				}
				if (SemanticVersion.TryParse(informational, out SemanticVersion parsed))
				{
					return parsed;
				}
			}
			Version? version = assembly.GetName().Version;
			if (version == null)
			{
				return new SemanticVersion(0, 0, 0, null);
			}
			return new SemanticVersion(version.Major, version.Minor, Math.Max(0, version.Build), null);
		}
	}

	public static string CurrentVersionText => CurrentVersion.ToString();

	public static string CurrentVersionDisplay => "v" + CurrentVersionText;

	public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken cancellationToken, string? releasesUri = null, SemanticVersion? currentOverride = null)
	{
		Uri uri = new Uri(releasesUri ?? FeedOverride ?? ReleasesApi);
		using HttpClient client = CreateClient(uri);
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
		request.Headers.UserAgent.ParseAdd(UserAgent);
		request.Headers.Accept.ParseAdd("application/vnd.github+json");
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(25));
		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new UpdateException("连接 GitHub 超时，请检查网络后重试。");
		}
		catch (HttpRequestException ex)
		{
			throw new UpdateException("无法连接 GitHub，请检查网络后重试。", ex);
		}
		using (response)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new UpdateException(DescribeStatus(response.StatusCode));
			}
			string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
			return EvaluateReleases(json, currentOverride ?? CurrentVersion);
		}
	}

	internal static UpdateCheckResult EvaluateReleases(string json, SemanticVersion current)
	{
		List<ReleaseInfo> releases = new List<ReleaseInfo>();
		try
		{
			using JsonDocument document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Array)
			{
				throw new UpdateException("GitHub 返回的数据格式异常，请稍后重试。");
			}
			foreach (JsonElement element in document.RootElement.EnumerateArray())
			{
				if (element.ValueKind != JsonValueKind.Object)
				{
					continue;
				}
				if (element.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
				{
					continue;
				}
				string? tag = ReadString(element, "tag_name");
				if (!SemanticVersion.TryParse(tag, out SemanticVersion version))
				{
					continue;
				}
				string name = ReadString(element, "name") ?? tag ?? version.ToString();
				string htmlUrl = ReadString(element, "html_url") ?? "";
				string? publishedAt = ReadString(element, "published_at");
				bool preRelease = element.TryGetProperty("prerelease", out JsonElement pre) && pre.ValueKind == JsonValueKind.True;
				List<ReleaseAsset> assets = new List<ReleaseAsset>();
				if (element.TryGetProperty("assets", out JsonElement assetArray) && assetArray.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement asset in assetArray.EnumerateArray())
					{
						if (asset.ValueKind != JsonValueKind.Object)
						{
							continue;
						}
						string? assetName = ReadString(asset, "name");
						string? url = ReadString(asset, "browser_download_url");
						if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(url))
						{
							continue;
						}
						long size = 0;
						if (asset.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.ValueKind == JsonValueKind.Number)
						{
							sizeElement.TryGetInt64(out size);
						}
						assets.Add(new ReleaseAsset(assetName, url, size));
					}
				}
				releases.Add(new ReleaseInfo(tag ?? version.ToString(), version, name, htmlUrl, preRelease, publishedAt, assets));
			}
		}
		catch (JsonException ex)
		{
			throw new UpdateException("GitHub 返回的数据无法解析，请稍后重试。", ex);
		}
		if (releases.Count == 0)
		{
			throw new UpdateException("未找到已发布的版本。");
		}
		releases.Sort((ReleaseInfo a, ReleaseInfo b) =>
		{
			int result = b.Version.CompareTo(a.Version);
			if (result != 0)
			{
				return result;
			}
			// 同版本时正式版优先，其次按发布时间。
			result = a.PreRelease.CompareTo(b.PreRelease);
			if (result != 0)
			{
				return result;
			}
			return string.CompareOrdinal(b.PublishedAt, a.PublishedAt);
		});
		ReleaseInfo latest = releases[0];
		if (latest.Version <= current)
		{
			return new UpdateCheckResult(UpdateCheckStatus.UpToDate, current, latest.Version, null, null);
		}
		// 优先选择提供自动更新包的较高版本；若最新版本没有可用安装包则跳过并给出明确提示。
		foreach (ReleaseInfo release in releases)
		{
			if (release.Version <= current)
			{
				break;
			}
			ReleaseAsset? asset = SelectAsset(release.Assets);
			if (asset != null)
			{
				return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, current, release.Version, release, asset);
			}
		}
		throw new UpdateException($"发现新版本 v{latest.Version}，但该版本没有提供可自动更新的压缩包。");
	}

	internal static ReleaseAsset? SelectAsset(IReadOnlyList<ReleaseAsset> assets)
	{
		ReleaseAsset? best = null;
		int bestScore = 0;
		foreach (ReleaseAsset asset in assets)
		{
			if (!asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (asset.Name.Contains("source", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
			{
				continue;
			}
			string lower = asset.Name.ToLowerInvariant();
			int score = 1;
			if (lower.Contains("x64") || lower.Contains("win64"))
			{
				score = 2;
			}
			if (lower.Contains("win-x64") || lower.Contains("win_x64") || lower.Contains("win64-x64"))
			{
				score = 3;
			}
			if (score > bestScore)
			{
				bestScore = score;
				best = asset;
			}
		}
		return best;
	}

	public static async Task DownloadAsync(ReleaseAsset asset, string destinationPath, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		Uri uri = new Uri(asset.DownloadUrl);
		using HttpClient client = CreateClient(uri);
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
		request.Headers.UserAgent.ParseAdd(UserAgent);
		Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
		string partPath = destinationPath + ".part";
		try
		{
			HttpResponseMessage response;
			try
			{
				response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
			}
			catch (HttpRequestException ex)
			{
				throw new UpdateException("下载更新失败，请检查网络后重试。", ex);
			}
			using (response)
			{
				if (!response.IsSuccessStatusCode)
				{
					throw new UpdateException($"下载更新失败（HTTP {(int)response.StatusCode}）。");
				}
				long? total = response.Content.Headers.ContentLength;
				if ((!total.HasValue || total.Value <= 0) && asset.Size > 0)
				{
					total = asset.Size;
				}
				long received = 0;
				Stopwatch reportClock = Stopwatch.StartNew();
				await using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
				{
					await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
					byte[] buffer = new byte[81920];
					int read;
					while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
					{
						await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
						received += read;
						if (progress != null && (reportClock.ElapsedMilliseconds >= 80 || (total.HasValue && received >= total.Value)))
						{
							reportClock.Restart();
							progress.Report(new DownloadProgress(received, total, total.HasValue && total.Value > 0 ? Math.Min(1.0, (double)received / (double)total.Value) : (double?)null));
						}
					}
					await output.FlushAsync(cancellationToken).ConfigureAwait(false);
				}
				if (total.HasValue && total.Value > 0 && received < total.Value)
				{
					throw new UpdateException("下载未完成，文件不完整，请重试。");
				}
				File.Move(partPath, destinationPath, overwrite: true);
				progress?.Report(new DownloadProgress(received, total, 1.0));
			}
		}
		catch
		{
			TryDelete(partPath);
			throw;
		}
	}

	private static HttpClient CreateClient(Uri uri)
	{
		SocketsHttpHandler handler = new SocketsHttpHandler
		{
			ConnectTimeout = TimeSpan.FromSeconds(15),
			AutomaticDecompression = DecompressionMethods.All,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5)
		};
		// 本地回环地址（自检用）不走系统代理，避免代理环境误拦截。
		if (uri.IsLoopback)
		{
			handler.UseProxy = false;
		}
		return new HttpClient(handler, disposeHandler: true)
		{
			Timeout = TimeSpan.FromMinutes(30)
		};
	}

	private static string DescribeStatus(HttpStatusCode status)
	{
		return status switch
		{
			HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub 访问受限（可能超出请求频率），请稍后再试。",
			HttpStatusCode.NotFound => "未找到 GitHub Releases 页面，请确认已公开发布版本。",
			_ => $"检查更新失败（HTTP {(int)status}）。"
		};
	}

	private static string? ReadString(JsonElement element, string name)
	{
		if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
		{
			return value.GetString();
		}
		return null;
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch
		{
		}
	}
}
