using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Exhibit.App.Update;

/// <summary>
/// 可比较的语义化版本号，支持 GitHub Release 常见的 tag 写法：
/// v0.1.9、0.2、v1.0.0-beta.1、V0.1.8_dev 等。
/// </summary>
internal readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? PreRelease) : IComparable<SemanticVersion>
{
	private static readonly Regex Pattern = new Regex(
		@"^\s*[vV]?\s*(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?\s*(?:[-+_ ]\s*(.*?))?\s*$",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	public static bool TryParse(string? text, out SemanticVersion version)
	{
		version = default;
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		Match match = Pattern.Match(text);
		if (!match.Success)
		{
			return false;
		}
		if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
			!int.TryParse(match.Groups[2].Success ? match.Groups[2].Value : "0", NumberStyles.None, CultureInfo.InvariantCulture, out int minor) ||
			!int.TryParse(match.Groups[3].Success ? match.Groups[3].Value : "0", NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
		{
			return false;
		}
		string? pre = match.Groups[5].Success ? match.Groups[5].Value.Trim() : null;
		if (string.IsNullOrEmpty(pre))
		{
			pre = null;
		}
		else
		{
			pre = pre.ToLowerInvariant();
		}
		version = new SemanticVersion(major, minor, patch, pre);
		return true;
	}

	public int CompareTo(SemanticVersion other)
	{
		int result = Major.CompareTo(other.Major);
		if (result != 0)
		{
			return result;
		}
		result = Minor.CompareTo(other.Minor);
		if (result != 0)
		{
			return result;
		}
		result = Patch.CompareTo(other.Patch);
		if (result != 0)
		{
			return result;
		}
		if (PreRelease == null && other.PreRelease == null)
		{
			return 0;
		}
		// 正式版高于同号的预发布版。
		if (PreRelease == null)
		{
			return 1;
		}
		if (other.PreRelease == null)
		{
			return -1;
		}
		return string.Compare(PreRelease, other.PreRelease, StringComparison.Ordinal);
	}

	public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

	public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

	public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;

	public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

	public override string ToString()
	{
		string core = $"{Major}.{Minor}.{Patch}";
		return PreRelease == null ? core : core + "-" + PreRelease;
	}
}
