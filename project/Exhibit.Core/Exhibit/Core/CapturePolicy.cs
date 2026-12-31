namespace Exhibit.Core;
public sealed record CaptureMode(string Id, int Width, int Height, string Subtype, double Fps)
{
    public long Pixels => (long)Width * Height;
    public bool Compressed => Subtype.Equals("MJPG", StringComparison.OrdinalIgnoreCase) || Subtype.Equals("MJPEG", StringComparison.OrdinalIgnoreCase);
    public string Label => $"{Width} × {Height} · {Subtype} · {Fps:0.#} fps";
}
public static class CapturePolicy
{
    public static IEnumerable<CaptureMode> Rank(IEnumerable<CaptureMode> modes) => modes
        .Where(m => m.Width > 0 && m.Height > 0 && double.IsFinite(m.Fps) && m.Fps > 0)
        .OrderByDescending(m => m.Pixels).ThenByDescending(m => m.Compressed)
        .ThenByDescending(m => Math.Min(m.Fps, 30)).ThenBy(m => m.Fps);
}
