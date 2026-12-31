using System.Diagnostics;
using System.Text.Json;
using Exhibit.Scanning.Experimental;
using OpenCvSharp;

if(args is ["--presets-preview",var previewSource,var previewRoot])
{
    Directory.CreateDirectory(previewRoot);
    using var previewOriginal=Cv2.ImDecode(File.ReadAllBytes(previewSource),ImreadModes.Color);
    var tiles=new List<Mat>();
    try
    {
        foreach(var (name,options) in new (string,ScanOptions?)[]{("Original",null),("Natural",ScanOptions.For(ScanPreset.Comfortable)),("Clean",ScanOptions.For(ScanPreset.Clean)),("Clean-Light",ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true})})
        {
            using var output=previewOriginal.Clone();
            PaperLightReport? lightReport=null;
            if(options is not null)ScanExperiment.ApplyPreset(output,options,report:result=>lightReport=result);
            if(options?.DocResPaperLight==true&&lightReport?.Applied!=true)throw new InvalidOperationException("Preview model not applied: "+lightReport?.Reason);
            Cv2.ImEncode(".png",output,out var encodedPreview);File.WriteAllBytes(Path.Combine(previewRoot,name+".png"),encodedPreview);
            var tile=new Mat();Cv2.Resize(output,tile,new Size(500,(int)(500.0*output.Height/output.Width)));
            Cv2.Rectangle(tile,new Rect(0,0,500,32),new Scalar(255,255,255),-1);
            Cv2.PutText(tile,name,new Point(10,23),HersheyFonts.HersheySimplex,0.65,new Scalar(0,0,0));tiles.Add(tile);
        }
        using var comparison=new Mat();Cv2.HConcat(tiles.ToArray(),comparison);Cv2.ImEncode(".jpg",comparison,out var encodedComparison);File.WriteAllBytes(Path.Combine(previewRoot,"comparison.jpg"),encodedComparison);
    }
    finally{foreach(var tile in tiles)tile.Dispose();}
    return;
}
if (args.Length >= 3 && args[0] == "--batch")
{
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    var settings = args.Length > 3 ? JsonSerializer.Deserialize<OfflineOptions>(File.ReadAllText(args[3]), OfflineRunner.Json) ?? throw new ArgumentException("Empty settings") : new OfflineOptions();
    await OfflineRunner.RunAsync(args[1], args[2], settings, cancellation.Token);
    return;
}
var root = Path.GetFullPath(args.Length > 0 ? args[0] : "artifacts/scanning-round1");
Directory.CreateDirectory(root);
Cv2.SetNumThreads(1);
if (args.Length > 1)
{
    using var real = Cv2.ImDecode(File.ReadAllBytes(Path.GetFullPath(args[1])), ImreadModes.Color);
    var detected = ScanExperiment.Analyze(real);
    var realReport = new { width = real.Width, height = real.Height, detected.Reason,
        candidates = detected.Candidates.Select(c => new { c.Score, corners = c.Corners.Select(p => new { p.X, p.Y }) }),
        note = "Experimental automatic candidates; inspect against paper and board before accepting." };
    File.WriteAllText(Path.Combine(root, "real-analysis.json"), JsonSerializer.Serialize(realReport, new JsonSerializerOptions { WriteIndented = true }));
    using var overlay = real.Clone();
    foreach (var candidate in detected.Candidates)
        Cv2.Polylines(overlay, new[] { candidate.Corners.Select(p => new Point((int)p.X, (int)p.Y)).ToArray() }, true, new Scalar(0, 0, 255), 4);
    Cv2.ImWrite(Path.Combine(root, "detected-boundaries.jpg"), overlay);
    if (detected.Recommended is not null)
    {
        using var crop = ScanExperiment.Correct(real, detected.Recommended.Corners, ScanPreset.OriginalColor);
        using var comfort = ScanExperiment.Correct(real, detected.Recommended.Corners, ScanPreset.Comfortable);
        Cv2.ImWrite(Path.Combine(root, "real-original-color.png"), crop);
        Cv2.ImWrite(Path.Combine(root, "real-comfortable.png"), comfort);
        using var left = new Mat(); using var right = new Mat(); using var comparison = new Mat();
        Cv2.Resize(crop, left, new Size(650, (int)(650.0 * crop.Height / crop.Width)), 0, 0, InterpolationFlags.Area);
        Cv2.Resize(comfort, right, left.Size(), 0, 0, InterpolationFlags.Area);
        Cv2.HConcat(new[] { left, right }, comparison);
        Cv2.ImWrite(Path.Combine(root, "comparison.jpg"), comparison);
    }
    Console.WriteLine(File.ReadAllText(Path.Combine(root, "real-analysis.json")));
    return;
}
var checks = new List<string>();
void Check(bool success, string label) { if (!success) throw new InvalidOperationException(label); checks.Add(label); }
using var sample = new Mat(900, 1200, MatType.CV_8UC3, new Scalar(32, 32, 32));
Point[] polygon = [new(180, 100), new(1040, 150), new(980, 800), new(140, 760)];
Cv2.FillConvexPoly(sample, polygon, new Scalar(232, 232, 232));
Cv2.PutText(sample, "HOMEWORK 1.25 - 7 = ?", new Point(220, 300), HersheyFonts.HersheySimplex, 1, new Scalar(100, 100, 100), 1);
Cv2.Line(sample, new Point(240, 430), new Point(850, 430), new Scalar(195, 195, 195), 1);
Cv2.PutText(sample, "RED + BLUE", new Point(250, 560), HersheyFonts.HersheySimplex, 1, new Scalar(20, 20, 210), 2);
Cv2.Line(sample, new Point(260, 650), new Point(800, 650), new Scalar(210, 30, 30), 1);
using var unchanged = sample.Clone();
var clock = Stopwatch.StartNew();
var analysis = ScanExperiment.AnalyzeTraditional(sample);
Check(analysis.Recommended is not null, "Synthetic paper detected");
var known = polygon.Select(p => new Point2f(p.X, p.Y)).ToArray();
Check(analysis.Recommended!.Corners.Zip(known).All(pair => Math.Abs(pair.First.X - pair.Second.X) < 8 && Math.Abs(pair.First.Y - pair.Second.Y) < 8), "Detected corners within 8px");
foreach (var clipRect in new[] { new Rect(490, 70, 110, 160), new Rect(100, 380, 130, 110), new Rect(490, 710, 110, 150) })
{
    using var clipped = sample.Clone();
    Cv2.Rectangle(clipped, clipRect, new Scalar(25, 25, 25), -1);
    var clippedAnalysis = ScanExperiment.AnalyzeTraditional(clipped);
    Check(clippedAnalysis.Recommended is not null && clippedAnalysis.Recommended.Corners.Zip(known).All(pair =>
        Math.Abs(pair.First.X - pair.Second.X) < 8 && Math.Abs(pair.First.Y - pair.Second.Y) < 8), $"Edge clip {clipRect.X},{clipRect.Y}: paper corners retained");
}
using var original = ScanExperiment.Correct(sample, analysis.Recommended.Corners, ScanPreset.OriginalColor);
using var comfortable = ScanExperiment.Correct(sample, analysis.Recommended.Corners, ScanPreset.Comfortable);
Check(Cv2.Norm(sample, unchanged, NormTypes.INF) == 0, "Input pixels unchanged");
Check(comfortable.Size() == original.Size() && comfortable.Type() == original.Type(), "Comfort preserves raster dimensions and channels");
using (var tones = new Mat(400, 500, MatType.CV_8UC3, new Scalar(175, 175, 175)))
{
    Cv2.Line(tones, new Point(50, 160), new Point(450, 160), new Scalar(150, 150, 150), 1);
    Cv2.Line(tones, new Point(50, 200), new Point(450, 200), new Scalar(20, 20, 20), 1);
    Cv2.Line(tones, new Point(50, 240), new Point(450, 240), new Scalar(20, 20, 170), 2);
    Point2f[] tc = [new(0, 0), new(499, 0), new(499, 399), new(0, 399)];
    using var enhanced = ScanExperiment.Correct(tones, tc, ScanPreset.Comfortable);
    var paper = enhanced.At<Vec3b>(100, 250);
    var pencil = enhanced.At<Vec3b>(160, 250);
    var ink = enhanced.At<Vec3b>(200, 250);
    var red = enhanced.At<Vec3b>(240, 250);
    Check(paper.Item0 > 220 && paper.Item0 < 250, "Gray paper lifted to comfortable non-white level");
    Check(paper.Item0 - pencil.Item0 >= 25, "One-pixel pale line contrast retained");
    Check(ink.Item0 <= 25, "Dark ink remains dark");
    Check(red.Item2 > red.Item0 * 5 && red.Item0 == red.Item1, "Red annotation keeps channel proportions");
    using var warm = ScanExperiment.Correct(tones, tc, ScanOptions.For(ScanPreset.Comfortable) with { Warmth = 1 });
    var warmPaper = warm.At<Vec3b>(100, 250);
    Check(warmPaper.Item2 > warmPaper.Item1 && warmPaper.Item1 > warmPaper.Item0 && warmPaper.Item2 - warmPaper.Item0 <= 12, "Warm paper is subtle and bounded");
    Check(warm.At<Vec3b>(240, 250).Equals(red), "Warm paper does not tint saturated annotation");
    foreach (var preset in Enum.GetValues<ScanPreset>())
    {
        using var result = ScanExperiment.Correct(tones, tc, preset);
        Check(result.Size() == tones.Size() && result.At<Vec3b>(100, 250).Item0 > result.At<Vec3b>(160, 250).Item0,
            $"{preset}: pale line remains distinct");
    }
}
using (var orientationSource = new Mat(3, 5, MatType.CV_8UC3))
{
    for (var y = 0; y < 3; y++) for (var x = 0; x < 5; x++) orientationSource.Set(y, x, new Vec3b((byte)(y * 5 + x), 0, 0));
    for (var orientation = 1; orientation <= 8; orientation++)
    {
        using var oriented = OfflineRunner.Orient(orientationSource, orientation);
        var matrix = OfflineRunner.OrientationMatrix(5, 3, orientation);
        var correct = true;
        for (var y = 0; y < 3; y++) for (var x = 0; x < 5; x++)
        {
            var dx = (int)(matrix[0]*x + matrix[1]*y + matrix[2]);
            var dy = (int)(matrix[3]*x + matrix[4]*y + matrix[5]);
            correct &= oriented.At<Vec3b>(dy, dx).Equals(orientationSource.At<Vec3b>(y, x));
        }
        Check(correct, $"Orientation {orientation}: pixels match coordinate transform");
    }
}
try { new ScanOptions(Warmth: double.NaN).Validate(); throw new InvalidOperationException("NaN accepted"); }
catch (ArgumentOutOfRangeException) { checks.Add("Invalid effect parameters rejected"); }
try { OfflineRunner.ReadDimensions([1, 2, 3]); throw new InvalidOperationException("Bad header accepted"); }
catch (NotSupportedException) { checks.Add("Unsupported header rejected before decode"); }
Point2f[] full = [new(0, 0), new(1199, 0), new(1199, 899), new(0, 899)];
using var identity = ScanExperiment.Correct(sample, full, ScanPreset.OriginalColor);
Check(identity.Size() == sample.Size() && Cv2.Norm(sample, identity, NormTypes.INF) == 0, "Identity correction has no pixel changes");
using var limited = ScanExperiment.Correct(sample, full, ScanPreset.OriginalColor, 400, 100_000);
Check(limited.Width <= 400 && limited.Height <= 400 && limited.Total() <= 100_000, "Output respects edge and pixel budgets");
using var blank = new Mat(900, 1200, MatType.CV_8UC3, Scalar.White);
Check(ScanExperiment.AnalyzeTraditional(blank).Recommended is null, "Blank frame requires manual corners");
using var two = new Mat(900, 1200, MatType.CV_8UC3, Scalar.Black);
Cv2.Rectangle(two, new Rect(60, 100, 480, 680), Scalar.White, -1);
Cv2.Rectangle(two, new Rect(660, 100, 480, 680), Scalar.White, -1);
Check(ScanExperiment.AnalyzeTraditional(two).Reason == "AmbiguousPages", "Similar pages require manual choice");
try { using var bad = ScanExperiment.Correct(sample, [full[0], full[2], full[1], full[3]], ScanPreset.OriginalColor); throw new InvalidOperationException("Invalid corners accepted"); }
catch (ArgumentException) { checks.Add("Self crossing rejected"); }
try { using var cancelled = ScanExperiment.Correct(sample, full, ScanPreset.OriginalColor, ct: new CancellationToken(true)); throw new InvalidOperationException("Cancellation ignored"); }
catch (OperationCanceledException) { checks.Add("Pre-cancelled operation rejected"); }
Cv2.ImWrite(Path.Combine(root, "synthetic-input.png"), sample);
Cv2.ImWrite(Path.Combine(root, "original-color.png"), original);
Cv2.ImWrite(Path.Combine(root, "comfortable.png"), comfortable);
await OfflineChecks.Run(root, checks);
var report = new { status = "Passed", checks, elapsedMs = clock.Elapsed.TotalMilliseconds, note = "Synthetic offline checks; no real homework quality claim." };
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(Path.Combine(root, "result.json"), json);
Console.WriteLine(json);
