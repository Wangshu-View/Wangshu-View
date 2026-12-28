using System.Text.Json.Serialization;

namespace Exhibit.App.Assistant;

internal sealed record AssistantOptions(bool Frozen = false, bool Preload = true, bool Listen = true, bool OpenOnCover = false, bool Suppress = false, string CameraPath = "", string[]? Keys = null, bool AutoLight = true)
{
	[JsonIgnore]
	public string[] Bindings
	{
		get
		{
			string[] keys = Keys;
			if (keys == null || keys.Length != 5)
			{
				return new string[5] { "快门", "仅显示", "打开望舒", "上一页", "下一页" };
			}
			return Keys;
		}
	}

	[JsonIgnore]
	public bool NeedsHelper
	{
		get
		{
			if (!Preload)
			{
				return Listen;
			}
			return true;
		}
	}

	internal bool RegisterAtLogin
	{
		get
		{
			if (!Frozen)
			{
				return Preload;
			}
			return false;
		}
	}
}
