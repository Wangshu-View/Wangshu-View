using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

// Dependency/primitive smoke probe only. This is not the application scanning backend.
var outputDirectory = Path.GetFullPath(args.Length > 0 ? args[0] : "artifacts/scanning-dependency/smoke");
Directory.CreateDirectory(outputDirectory);
Cv2.SetNumThreads(1);
Cv2.SetUseOptimized(true);
var build = Cv2.GetBuildInformation();
File.WriteAllText(Path.Combine(outputDirectory, "opencv-build.txt"), build);
var nativePath = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "OpenCvSharpExtern.dll");
if (!File.Exists(nativePath)) nativePath = Path.Combine(AppContext.BaseDirectory, "OpenCvSharpExtern.dll");
var imports = ReadImports(nativePath);
var exports = ReadExports(nativePath);
var measurements = new List<object>();
foreach (var (width, height) in new[] { (1280, 960), (3840, 2160), (8000, 5000) })
{
    var clock = Stopwatch.StartNew();
    using var original = new Mat(height, width, MatType.CV_8UC3, new Scalar(35, 35, 35));
    var corners = new[] { new Point(width / 8, height / 10), new Point(width * 7 / 8, height / 8),
        new Point(width * 4 / 5, height * 9 / 10), new Point(width / 6, height * 7 / 8) };
    Cv2.FillConvexPoly(original, corners, new Scalar(245, 245, 245));
    Cv2.Line(original, new Point(width / 3, height / 3), new Point(width * 2 / 3, height / 3), new Scalar(0, 0, 220), 2);
    Cv2.Line(original, new Point(width / 3, height / 2), new Point(width * 2 / 3, height / 2), new Scalar(220, 0, 0), 2);
    var allocateMs = clock.Elapsed.TotalMilliseconds;
    using var analysis = new Mat();
    var ratio = Math.Min(1.0, 1280.0 / width);
    Cv2.Resize(original, analysis, new Size((int)Math.Round(width * ratio), (int)Math.Round(height * ratio)), 0, 0, InterpolationFlags.Area);
    using var gray = new Mat();
    using var edges = new Mat();
    Cv2.CvtColor(analysis, gray, ColorConversionCodes.BGR2GRAY);
    Cv2.Canny(gray, edges, 40, 120);
    Cv2.FindContours(edges, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
    var polygons = contours.Select(c => Cv2.ApproxPolyDP(c, 0.02 * Cv2.ArcLength(c, true), true)).ToArray();
    if (!polygons.Any(p => p.Length == 4 && Cv2.IsContourConvex(p) && Math.Abs(Cv2.ContourArea(p)) > gray.Total() / 4.0))
        throw new InvalidOperationException("Synthetic page contour smoke failed.");
    var analyzeMs = clock.Elapsed.TotalMilliseconds - allocateMs;
    // Use the known synthetic corners: no claim of a detector or its accuracy.
    var targetWidth = width * 3 / 4;
    var targetHeight = height * 4 / 5;
    using var map = Cv2.GetPerspectiveTransform(corners.Select(p => new Point2f(p.X, p.Y)).ToArray(),
        new[] { new Point2f(0, 0), new Point2f(targetWidth - 1, 0), new Point2f(targetWidth - 1, targetHeight - 1), new Point2f(0, targetHeight - 1) });
    using var corrected = new Mat();
    Cv2.WarpPerspective(original, corrected, map, new Size(targetWidth, targetHeight), InterpolationFlags.Linear);
    var correctMs = clock.Elapsed.TotalMilliseconds - allocateMs - analyzeMs;
    if (!Cv2.ImEncode(".png", corrected, out var encoded)) throw new InvalidOperationException("PNG encode failed.");
    using var roundTrip = Cv2.ImDecode(encoded, ImreadModes.Color);
    if (Cv2.Norm(corrected, roundTrip, NormTypes.INF) != 0) throw new InvalidOperationException("PNG pixel round trip failed.");
    File.WriteAllBytes(Path.Combine(outputDirectory, $"synthetic-{width}x{height}.png"), encoded);
    using var process = Process.GetCurrentProcess();
    process.Refresh();
    measurements.Add(new { width, height, analysisWidth = analysis.Width, analysisHeight = analysis.Height,
        outputWidth = corrected.Width, outputHeight = corrected.Height, allocateMs, analyzeMs, correctMs,
        encodeDecodeWriteMs = clock.Elapsed.TotalMilliseconds - allocateMs - analyzeMs - correctMs,
        totalMs = clock.Elapsed.TotalMilliseconds, process.PrivateMemorySize64, process.PeakWorkingSet64,
        pngBytes = encoded.Length });
}
using var currentProcess = Process.GetCurrentProcess();
var result = new { status = "Passed", kind = "Synthetic dependency/primitive smoke only", opencv = Cv2.GetVersionString(),
    managedAssembly = typeof(Cv2).Assembly.GetName().Version?.ToString(), runtime = RuntimeInformation.FrameworkDescription,
    os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    logicalProcessors = Environment.ProcessorCount, openCvThreads = Cv2.GetNumThreads(),
    nativeSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(nativePath))), imports,
    exportCounts = new { total = exports.Length, highgui = exports.Count(n => n.StartsWith("highgui_", StringComparison.Ordinal)),
        videoio = exports.Count(n => n.StartsWith("videoio_", StringComparison.Ordinal)),
        dnn = exports.Count(n => n.StartsWith("dnn_", StringComparison.Ordinal)),
        imgproc = exports.Count(n => n.StartsWith("imgproc_", StringComparison.Ordinal)),
        imgcodecs = exports.Count(n => n.StartsWith("imgcodecs_", StringComparison.Ordinal)) }, measurements };
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(Path.Combine(outputDirectory, "result.json"), json);
Console.WriteLine(json);

static string[] ReadImports(string path)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    var directory = pe.PEHeaders.PEHeader!.ImportTableDirectory;
    if (directory.RelativeVirtualAddress == 0) return [];
    var descriptors = pe.GetSectionData(directory.RelativeVirtualAddress).GetContent();
    var names = new List<string>();
    for (var offset = 0; offset + 20 <= descriptors.Length; offset += 20)
    {
        var nameRva = BitConverter.ToInt32(descriptors.AsSpan().Slice(offset + 12, 4));
        if (nameRva == 0) break;
        var name = pe.GetSectionData(nameRva).GetContent();
        var length = name.IndexOf((byte)0);
        names.Add(Encoding.ASCII.GetString(name.AsSpan().Slice(0, length)));
    }
    // Direct import table only; transitive and delay imports need separate review.
    return names.ToArray();
}

static string[] ReadExports(string path)
{
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    var directory = pe.PEHeaders.PEHeader!.ExportTableDirectory;
    if (directory.RelativeVirtualAddress == 0) return [];
    var table = pe.GetSectionData(directory.RelativeVirtualAddress).GetContent();
    var count = BitConverter.ToInt32(table.AsSpan().Slice(24, 4));
    var namesRva = BitConverter.ToInt32(table.AsSpan().Slice(32, 4));
    var pointers = pe.GetSectionData(namesRva).GetContent();
    var names = new string[count];
    for (var index = 0; index < count; index++)
    {
        var nameRva = BitConverter.ToInt32(pointers.AsSpan().Slice(index * 4, 4));
        var name = pe.GetSectionData(nameRva).GetContent();
        names[index] = Encoding.ASCII.GetString(name.AsSpan().Slice(0, name.IndexOf((byte)0)));
    }
    return names;
}
