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

	// GitHub Release 资产加速镜像（前缀形式：镜像地址 + 原始 GitHub 文件地址）。
	// 国内直连 GitHub 的 releases 资产（objects.githubusercontent.com）常常只有几十 KB/s，
	// 启动更新时对所有候选做并行测速，挑最快的源下载，失败自动换下一个。
	internal static readonly string[] MirrorPrefixes = new string[]
	{
		"https://ghfast.top/",
		"https://gh-proxy.com/",
		"https://ghproxy.net/",
		"https://ghproxy.cc/",
		"https://github.moeyy.xyz/",
		"https://gh-proxy.org/"
	};

	// 仅供自检覆盖镜像列表。
	internal static string[]? MirrorPrefixesOverride;

	/// <summary>当前/最近一次下载使用的源名称（"GitHub 直连" 或镜像域名），用于界面提示。</summary>
	internal static string ActiveSourceName { get; private set; } = "GitHub 直连";

	private const int ProbeBytes = 65536;

	private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

	private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(25);

	// 下载开始后若长时间只收到极少数据，判定该源过慢并自动换下一个源。
	private static readonly TimeSpan SlowStartWindow = TimeSpan.FromSeconds(12);

	private const long SlowStartMinBytes = 262144;

	internal sealed record DownloadSource(Uri Uri, string Name, bool IsMirror);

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
		Uri original = new Uri(asset.DownloadUrl);
		Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
		string partPath = destinationPath + ".part";
		IReadOnlyList<DownloadSource> candidates = BuildDownloadSources(original);
		if (candidates.Count == 0)
		{
			throw new UpdateException("更新包下载地址无效。");
		}
		try
		{
			IReadOnlyList<DownloadSource> ordered = candidates;
			if (candidates.Count > 1)
			{
				ordered = await RankSourcesAsync(candidates, cancellationToken).ConfigureAwait(false);
			}
			UpdateException? lastError = null;
			foreach (DownloadSource source in ordered)
			{
				cancellationToken.ThrowIfCancellationRequested();
				ActiveSourceName = source.Name;
				try
				{
					await DownloadFromSourceAsync(source, asset, partPath, progress, cancellationToken).ConfigureAwait(false);
					File.Move(partPath, destinationPath, overwrite: true);
					progress?.Report(new DownloadProgress(new FileInfo(destinationPath).Length, asset.Size > 0 ? asset.Size : (long?)null, 1.0));
					return;
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex) when (ex is UpdateException || ex is HttpRequestException || ex is IOException || ex is OperationCanceledException || ex is TaskCanceledException)
				{
					lastError = (ex as UpdateException) ?? new UpdateException($"从 {source.Name} 下载更新失败，请检查网络后重试。", ex);
					TryDelete(partPath);
				}
			}
			throw lastError ?? new UpdateException("下载更新失败，请检查网络后重试。");
		}
		catch
		{
			TryDelete(partPath);
			throw;
		}
	}

	/// <summary>生成全部候选下载地址：各加速镜像 + GitHub 直连（仅 GitHub 资产才加镜像）。</summary>
	internal static IReadOnlyList<DownloadSource> BuildDownloadSources(Uri original)
	{
		List<DownloadSource> list = new List<DownloadSource>();
		string url = original.AbsoluteUri;
		bool github = original.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) || original.Host.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase);
		if (github || MirrorPrefixesOverride != null)
		{
			string[] prefixes = MirrorPrefixesOverride ?? MirrorPrefixes;
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string prefix in prefixes)
			{
				if (string.IsNullOrWhiteSpace(prefix))
				{
					continue;
				}
				string normalized = prefix.EndsWith("/", StringComparison.Ordinal) ? prefix : prefix + "/";
				string candidate = normalized + url;
				if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? mirrorUri) && seen.Add(mirrorUri.AbsoluteUri))
				{
					list.Add(new DownloadSource(mirrorUri, DescribeHost(mirrorUri), IsMirror: true));
				}
			}
		}
		if (list.Count == 0 || !list.Any((DownloadSource d) => string.Equals(d.Uri.AbsoluteUri, url, StringComparison.OrdinalIgnoreCase)))
		{
			list.Add(new DownloadSource(original, github ? "GitHub 直连" : original.Host, IsMirror: false));
		}
		return list;
	}

	private static string DescribeHost(Uri uri)
	{
		return uri.IsLoopback ? uri.Host : uri.Host;
	}

	/// <summary>对候选源并行取前 128KB 测速，按速度从快到慢排序；失败的源排最后留作兜底。</summary>
	private static async Task<IReadOnlyList<DownloadSource>> RankSourcesAsync(IReadOnlyList<DownloadSource> sources, CancellationToken cancellationToken)
	{
		Task<long>[] probes = new Task<long>[sources.Count];
		for (int i = 0; i < sources.Count; i++)
		{
			probes[i] = ProbeSourceAsync(sources[i], cancellationToken);
		}
		long[] speeds;
		try
		{
			speeds = await Task.WhenAll(probes).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		int[] order = new int[sources.Count];
		for (int j = 0; j < order.Length; j++)
		{
			order[j] = j;
		}
		Array.Sort(order, (int a, int b) =>
		{
			int cmp = speeds[b].CompareTo(speeds[a]);
			if (cmp != 0)
			{
				return cmp;
			}
			// 速度相同（含都失败）时镜像优先于直连。
			return sources[b].IsMirror.CompareTo(sources[a].IsMirror);
		});
		DownloadSource[] ranked = new DownloadSource[sources.Count];
		for (int k = 0; k < order.Length; k++)
		{
			ranked[k] = sources[order[k]];
		}
		return ranked;
	}

	/// <summary>测速：读取前 128KB，返回字节/秒；任何失败返回 -1（不抛出，交给下载阶段兜底）。</summary>
	private static async Task<long> ProbeSourceAsync(DownloadSource source, CancellationToken cancellationToken)
	{
		try
		{
			using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(ProbeTimeout);
			using HttpClient client = CreateClient(source.Uri);
			client.Timeout = ProbeTimeout;
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, source.Uri);
			request.Headers.UserAgent.ParseAdd(UserAgent);
			request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0L, ProbeBytes - 1);
			Stopwatch clock = Stopwatch.StartNew();
			using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
			{
				return -1L;
			}
			await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
			byte[] buffer = new byte[16384];
			int total = 0;
			while (total < ProbeBytes)
			{
				int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, ProbeBytes - total)), timeout.Token).ConfigureAwait(false);
				if (read <= 0)
				{
					break;
				}
				total += read;
			}
			clock.Stop();
			if (total < 16384 || clock.Elapsed.TotalMilliseconds <= 0.0)
			{
				return -1L;
			}
			return (long)(total / clock.Elapsed.TotalSeconds);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch
		{
			return -1L;
		}
	}

	private static async Task DownloadFromSourceAsync(DownloadSource source, ReleaseAsset asset, string partPath, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		using HttpClient client = CreateClient(source.Uri);
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, source.Uri);
		request.Headers.UserAgent.ParseAdd(UserAgent);
		HttpResponseMessage response;
		try
		{
			response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
		}
		catch (HttpRequestException ex)
		{
			throw new UpdateException($"从 {source.Name} 下载更新失败，请检查网络后重试。", ex);
		}
		using (response)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new UpdateException($"下载更新失败（{source.Name} 返回 HTTP {(int)response.StatusCode}）。");
			}
			long? total = response.Content.Headers.ContentLength;
			if ((!total.HasValue || total.Value <= 0 || (asset.Size > 0 && total.Value < asset.Size)) && asset.Size > 0)
			{
				total = asset.Size;
			}
			long received = 0;
			Stopwatch reportClock = Stopwatch.StartNew();
			Stopwatch transferClock = Stopwatch.StartNew();
			bool slowChecked = false;
			using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			await using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
			{
				await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
				byte[] buffer = new byte[81920];
				while (true)
				{
					stall.CancelAfter(StallTimeout);
					int read;
					try
					{
						read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), stall.Token).ConfigureAwait(false);
					}
					catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
					{
						throw new UpdateException($"从 {source.Name} 下载超时（长时间无数据）。");
					}
					if (read <= 0)
					{
						break;
					}
					await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
					received += read;
					if (!slowChecked && transferClock.Elapsed >= SlowStartWindow)
					{
						slowChecked = true;
						if (received < SlowStartMinBytes && (total.HasValue ? total.Value : asset.Size) > SlowStartMinBytes * 4)
						{
							throw new UpdateException($"从 {source.Name} 下载速度过慢，自动切换下载源。");
						}
					}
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
				throw new UpdateException($"下载未完成（{source.Name} 返回 {received} / {total.Value} 字节），请重试。");
			}
			if (asset.Size > 0 && received != asset.Size)
			{
				throw new UpdateException($"下载文件大小异常（{received} ≠ {asset.Size} 字节），已换源重试。");
			}
		}
	}

	private static HttpClient CreateClient(Uri uri)
	{
		SocketsHttpHandler handler = new SocketsHttpHandler
		{
			ConnectTimeout = TimeSpan.FromSeconds(10),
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
