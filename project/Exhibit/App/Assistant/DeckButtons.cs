namespace Exhibit.App.Assistant;

internal sealed class DeckButtons
{
    internal static readonly string[] Choices = ["仅显示","打开望舒","快门","上一页","下一页","返回实况"];
    internal static bool IsAction(string? value) => value is "打开望舒" or "快门" or "上一页" or "下一页" or "返回实况";
    private readonly long?[] _pressed = new long?[5];

    internal string? Resolve(AssistantOptions options, string report, long now)
    {
        if (!options.Listen) return null;
        if (report == "开盖") return options.OpenOnCover ? "打开望舒" : null;
        if (report is not ['K','e','y', >= '1' and <= '5']) return null;

        var index = report[3] - '1';
        var previous = _pressed[index];
        _pressed[index] = now;
        if (previous.HasValue && now - previous.Value < 300) return null;

        var action = options.Bindings[index];
        return IsAction(action) ? action : null;
    }
}
