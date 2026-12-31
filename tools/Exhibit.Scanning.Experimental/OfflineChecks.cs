using System.Security.Cryptography;
using System.Text.Json;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

internal static class OfflineChecks
{
    internal static async Task Run(string root, List<string> checks)
    {
        var fixture = Path.Combine(root, "file-checks-" + Guid.NewGuid().ToString("N"));
        var inputRoot = Path.Combine(fixture, "中文样本"); Directory.CreateDirectory(inputRoot);
        using var image = new Mat(300, 220, MatType.CV_8UC3, new Scalar(175,175,175));
        Cv2.Line(image, new Point(20,80), new Point(200,80), Scalar.Black, 1);
        Cv2.ImEncode(".png", image, out var bytes);
        var input = Path.Combine(inputRoot, "sample.png"); File.WriteAllBytes(input, bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var effects = ScanOptions.For(ScanPreset.Comfortable) with { Warmth = 0.5 };
        var options = new OfflineOptions(effects, Orientation: 6, ManualCorners: [[0,0],[299,0],[299,219],[0,219]]);
        var output = Path.Combine(fixture, "结果");
        await OfflineRunner.RunAsync(input, output, options, CancellationToken.None);
        var reportPath = Directory.EnumerateFiles(output, "report.json", SearchOption.AllDirectories).Single();
        using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
        var data = report.RootElement;
        if (data.GetProperty("status").GetString() != "Succeeded" || data.GetProperty("outputWidth").GetInt32() != 300 || data.GetProperty("outputHeight").GetInt32() != 220)
            throw new InvalidOperationException("Manual/orientation file processing failed.");
        var h = data.GetProperty("sourceToOutput").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var inv = data.GetProperty("outputToSource").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        for (var y=0; y<300; y+=99) for (var x=0; x<220; x+=73)
        {
            var denominator = h[6]*x + h[7]*y + h[8];
            var dx = (h[0]*x+h[1]*y+h[2])/denominator; var dy = (h[3]*x+h[4]*y+h[5])/denominator;
            var z = inv[6]*dx+inv[7]*dy+inv[8];
            if (Math.Abs((inv[0]*dx+inv[1]*dy+inv[2])/z-x)>1e-5 || Math.Abs((inv[3]*dx+inv[4]*dy+inv[5])/z-y)>1e-5)
                throw new InvalidOperationException("Source mapping round trip failed.");
        }
        checks.Add("File pipeline: Chinese paths, manual corners and orientation");
        checks.Add("Source-output matrix round trip within 1e-5px");
        var png = Directory.EnumerateFiles(output, "*.png", SearchOption.AllDirectories).Single();
        using var decoded = Cv2.ImDecode(File.ReadAllBytes(png), ImreadModes.Color);
        if (decoded.Width != 300 || decoded.Height != 220) throw new InvalidOperationException("Output PNG invalid.");
        checks.Add("PNG output decodes at reported dimensions");
        await OfflineRunner.RunAsync(input, output, options, CancellationToken.None);
        if (Directory.EnumerateFiles(output, "*.png", SearchOption.AllDirectories).Count() != 2 || Directory.EnumerateFiles(output, "*.tmp", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException("Existing outputs were overwritten or temp file remained.");
        checks.Add("Repeated runs do not overwrite previous results or leave temp files");
        File.WriteAllBytes(Path.Combine(inputRoot, "bad.jpg"), [1,2,3]);
        var mixed = Path.Combine(fixture,"mixed");
        await OfflineRunner.RunAsync(inputRoot, mixed, options, CancellationToken.None);
        if (!Directory.EnumerateFiles(mixed,"failure.json",SearchOption.AllDirectories).Any() || !Directory.EnumerateFiles(mixed,"*.png",SearchOption.AllDirectories).Any())
            throw new InvalidOperationException("One failed input blocked another.");
        checks.Add("Invalid input failure does not stop subsequent file");
        try { await OfflineRunner.RunAsync(input, output, options, new CancellationToken(true)); throw new InvalidOperationException("Cancellation ignored."); }
        catch (OperationCanceledException) { checks.Add("File pipeline honors pre-cancellation"); }
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))) != hash) throw new InvalidOperationException("Original was changed.");
        checks.Add("File pipeline preserves original SHA256");
    }
}
