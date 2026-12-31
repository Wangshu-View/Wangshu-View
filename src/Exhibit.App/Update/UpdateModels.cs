using System;
using System.Collections.Generic;

namespace Exhibit.App.Update;

internal enum UpdateCheckStatus
{
	UpToDate,
	UpdateAvailable
}

internal sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

internal sealed record ReleaseInfo(
	string Tag,
	SemanticVersion Version,
	string Name,
	string HtmlUrl,
	bool PreRelease,
	string? PublishedAt,
	IReadOnlyList<ReleaseAsset> Assets);

internal sealed record UpdateCheckResult(
	UpdateCheckStatus Status,
	SemanticVersion CurrentVersion,
	SemanticVersion LatestVersion,
	ReleaseInfo? Release,
	ReleaseAsset? Asset);

internal sealed record DownloadProgress(long Received, long? Total, double? Fraction);

internal sealed record ApplyProgress(int Processed, int Total, string CurrentFile)
{
	public double Percent => Total <= 0 ? 100.0 : (double)Processed / (double)Total * 100.0;
}

internal sealed record ApplyResult(int Copied);

internal sealed class UpdateException : Exception
{
	public UpdateException(string message)
		: base(message)
	{
	}

	public UpdateException(string message, Exception? inner)
		: base(message, inner)
	{
	}
}
