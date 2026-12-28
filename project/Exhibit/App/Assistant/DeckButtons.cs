namespace Exhibit.App.Assistant;

internal sealed class DeckButtons
{
	internal static readonly string[] Choices = new string[6] { "仅显示", "打开望舒", "快门", "上一页", "下一页", "返回实况" };

	private readonly long?[] _pressed = new long?[5];

	internal static bool IsAction(string? value)
	{
		switch (value)
		{
		case "打开望舒":
		case "快门":
		case "上一页":
		case "下一页":
		case "返回实况":
			return true;
		default:
			return false;
		}
	}

	internal string? Resolve(AssistantOptions options, string report, long now)
	{
		if (!options.Listen)
		{
			return null;
		}
		if (report == "开盖")
		{
			if (!options.OpenOnCover)
			{
				return null;
			}
			return "打开望舒";
		}
		if (report != null && report.Length == 4 && report[0] == 'K' && report[1] == 'e' && report[2] == 'y')
		{
			char c = report[3];
			if (c >= '1' && c <= '5')
			{
				int num = report[3] - 49;
				long? num2 = _pressed[num];
				_pressed[num] = now;
				if (num2.HasValue && now - num2.Value < 300)
				{
					return null;
				}
				string text = options.Bindings[num];
				if (!IsAction(text))
				{
					return null;
				}
				return text;
			}
		}
		return null;
	}
}
