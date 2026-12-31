using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record OfflineOptions(ScanOptions? Effects = null, int Orientation = 1,
    int MaxEdge = 6000, long MaxPixels = 24_000_000, float[][]? ManualCorners = null);

public static class OfflineRunner
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }, PropertyNameCaseInsensitive = true };

    public static async Task RunAsync(string input, string outputRoot, OfflineOptions options, CancellationToken ct)
    {
        var inputs = File.Exists(input) ? new[] { Path.GetFullPath(input) } :
            Directory.EnumerateFiles(input).Where(p => new[] { ".jpg", ".jpeg", ".png" }.Contains(Path.GetExtension(p).ToLowerInvariant())).Select(Path.GetFullPath).Order().ToArray();
        Directory.CreateDirectory(outputRoot);
        var results = new List<object>();
        foreach (var path in inputs)
        {
            ct.ThrowIfCancellationRequested();
            var folder = Path.Combine(outputRoot, $"{Path.GetFileNameWithoutExtension(path)}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            try { results.Add(await Task.Run(() => Process(path, folder, options, ct), ct)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OpenCVException)
            {
                var failure = new { input = path, status = "Failed", error = e.GetType().Name, e.Message };
                File.WriteAllText(Path.Combine(folder, "failure.json"), JsonSerializer.Serialize(failure, Json));
                results.Add(failure);
            }
        }
        // New manifest each run, never overwrite previous results or input files.
        File.WriteAllText(Path.Combine(outputRoot, $"run-{Guid.NewGuid():N}.json"), JsonSerializer.Serialize(results, Json));
        Console.WriteLine($"Processed {inputs.Length} file(s). Reports: {Path.GetFullPath(outputRoot)}");
    }

    private static object Process(string input, string folder, OfflineOptions options, CancellationToken ct)
    {
        if (options.Orientation is < 1 or > 8 || options.MaxEdge is < 2 or > 12000 || options.MaxPixels is < 4 or > 40_000_000)
            throw new ArgumentException("Invalid orientation/output budget.");
        options.Effects?.Validate();
        var times = new Dictionary<string, double>();
        var clock = Stopwatch.StartNew();
        var length = new FileInfo(input).Length;
        if (length > 128_000_000) throw new NotSupportedException("Encoded input exceeds 128MB budget.");
        var bytes = File.ReadAllBytes(input);
        var dimensions = ReadDimensions(bytes); // Reject unsupported/oversize before decode.
        times["readAndHeaderMs"] = clock.Elapsed.TotalMilliseconds;
        ct.ThrowIfCancellationRequested();
        var stage = clock.Elapsed.TotalMilliseconds;
        using var source = Cv2.ImDecode(bytes, ImreadModes.Color | ImreadModes.IgnoreOrientation);
        if (source.Empty() || source.Width != dimensions.Width || source.Height != dimensions.Height) throw new NotSupportedException("Decode dimensions mismatch.");
        using var oriented = Orient(source, options.Orientation);
        times["decodeAndOrientationMs"] = clock.Elapsed.TotalMilliseconds - stage;
        stage = clock.Elapsed.TotalMilliseconds;
        var analysis = ScanExperiment.Analyze(oriented, ct);
        var corners = options.ManualCorners is null ? analysis.Recommended?.Corners :
            options.ManualCorners.Select(p => p.Length == 2 ? new Point2f(p[0], p[1]) : throw new ArgumentException("Corner must have x,y.")).ToArray();
        times["analysisMs"] = clock.Elapsed.TotalMilliseconds - stage;
        if (corners is null)
        {
            var needs = new { input, status = "NeedsManualCorners", analysis.Reason, options };
            File.WriteAllText(Path.Combine(folder, "report.json"), JsonSerializer.Serialize(needs, Json));
            return needs;
        }
        stage = clock.Elapsed.TotalMilliseconds;
        using var corrected = ScanExperiment.Correct(oriented, corners, ScanPreset.OriginalColor, options.MaxEdge, options.MaxPixels, ct);
        times["warpMs"] = clock.Elapsed.TotalMilliseconds - stage;
        using var h = Cv2.GetPerspectiveTransform(corners, new[] { new Point2f(0, 0), new Point2f(corrected.Width - 1, 0),
            new Point2f(corrected.Width - 1, corrected.Height - 1), new Point2f(0, corrected.Height - 1) });
        var forward = Multiply(Matrix(h), OrientationMatrix(source.Width, source.Height, options.Orientation));
        using var sourceMap = new Mat(3, 3, MatType.CV_64FC1);
        for (var i = 0; i < 9; i++) sourceMap.Set(i / 3, i % 3, forward[i]);
        using var inverse = sourceMap.Inv().ToMat();
        var variants = options.Effects is null ? Enum.GetValues<ScanPreset>().Select(ScanOptions.For).ToArray() : new[] { options.Effects };
        var files = new List<object>();
        var created = new List<string>();
        try
        {
            foreach (var effects in variants)
            {
                ct.ThrowIfCancellationRequested();
                using var result = corrected.Clone();
                stage = clock.Elapsed.TotalMilliseconds;
                ScanExperiment.ApplyPreset(result, effects, ct);
                var enhanceMs = clock.Elapsed.TotalMilliseconds - stage;
                stage = clock.Elapsed.TotalMilliseconds;
                if (!Cv2.ImEncode(".png", result, out var encoded)) throw new IOException("PNG encode failed.");
                var encodeMs = clock.Elapsed.TotalMilliseconds - stage;
                ct.ThrowIfCancellationRequested();
                var output = Path.Combine(folder, effects.Preset + ".png");
                var temp = output + ".tmp";
                stage = clock.Elapsed.TotalMilliseconds;
                created.Add(temp);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(encoded); stream.Flush(true); }
                ct.ThrowIfCancellationRequested();
                File.Move(temp, output); created.Add(output);
                files.Add(new { output, effects, enhanceMs, encodeMs, saveMs = clock.Elapsed.TotalMilliseconds - stage });
            }
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var report = new { input, status = "Succeeded", algorithm = "offline-v2", inputSha256 = Convert.ToHexString(SHA256.HashData(bytes)), options,
                inputWidth = source.Width, inputHeight = source.Height, outputWidth = corrected.Width, outputHeight = corrected.Height,
                cornerSpace = "oriented pixel centers TL/TR/BR/BL", corners = corners.Select(p => new[] { p.X, p.Y }),
                sourceToOutput = forward, outputToSource = Matrix(inverse), times, files,
                totalMs = clock.Elapsed.TotalMilliseconds, sampledPrivateBytes = process.PrivateMemorySize64,
                cumulativePeakWorkingSetBytes = process.PeakWorkingSet64,
                warnings = new[] { "Experimental presets: real-sample tuning pending", "No ICC color management; explicit orientation overrides EXIF", "Area score is not confidence" } };
            ct.ThrowIfCancellationRequested();
            File.WriteAllText(Path.Combine(folder, "report.json"), JsonSerializer.Serialize(report, Json));
            return report;
        }
        catch
        {
            foreach (var path in created) if (File.Exists(path)) File.Delete(path);
            throw;
        }
    }

    public static Mat Orient(Mat source, int orientation)
    {
        var result = new Mat();
        try
        {
            switch (orientation)
            {
                case 1: source.CopyTo(result); break;
                case 2: Cv2.Flip(source, result, FlipMode.Y); break;
                case 3: Cv2.Rotate(source, result, RotateFlags.Rotate180); break;
                case 4: Cv2.Flip(source, result, FlipMode.X); break;
                case 5: Cv2.Transpose(source, result); break;
                case 6: Cv2.Rotate(source, result, RotateFlags.Rotate90Clockwise); break;
                case 7: Cv2.Transpose(source, result); Cv2.Flip(result, result, FlipMode.XY); break;
                case 8: Cv2.Rotate(source, result, RotateFlags.Rotate90Counterclockwise); break;
                default: throw new ArgumentOutOfRangeException(nameof(orientation));
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public static double[] OrientationMatrix(int w, int h, int o) => o switch
    {
        1 => [1,0,0, 0,1,0, 0,0,1], 2 => [-1,0,w-1, 0,1,0, 0,0,1],
        3 => [-1,0,w-1, 0,-1,h-1, 0,0,1], 4 => [1,0,0, 0,-1,h-1, 0,0,1],
        5 => [0,1,0, 1,0,0, 0,0,1], 6 => [0,-1,h-1, 1,0,0, 0,0,1],
        7 => [0,-1,h-1, -1,0,w-1, 0,0,1], 8 => [0,1,0, -1,0,w-1, 0,0,1],
        _ => throw new ArgumentOutOfRangeException(nameof(o))
    };
    private static double[] Matrix(Mat m) => Enumerable.Range(0, 9).Select(i => m.At<double>(i / 3, i % 3)).ToArray();
    private static double[] Multiply(double[] a, double[] b) => Enumerable.Range(0, 9).Select(i => Enumerable.Range(0, 3).Sum(k => a[i / 3 * 3 + k] * b[k * 3 + i % 3])).ToArray();

    public static (int Width, int Height) ReadDimensions(byte[] bytes)
    {
        var width = 0; var height = 0;
        if (bytes.Length >= 33 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }))
        {
            if (!bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) || bytes[24] != 8 || bytes[25] is not (0 or 2))
                throw new NotSupportedException("Only opaque 8-bit grayscale/RGB PNG supported.");
            width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4)); height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4));
        }
        else if (bytes.Length > 4 && bytes[0] == 255 && bytes[1] == 216)
        {
            var p = 2;
            while (p < bytes.Length - 3)
            {
                if (bytes[p++] != 255) break;
                while (p < bytes.Length && bytes[p] == 255) p++;
                if (p >= bytes.Length) break;
                var marker = bytes[p++];
                if (marker is 217 or 218) break;
                if (marker == 1 || marker is >= 208 and <= 215) continue;
                if (p + 2 > bytes.Length) break;
                var size = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p,2));
                if (size < 2 || p + size > bytes.Length) break;
                if (marker is 192 or 193 or 194)
                {
                    if (size < 8 || bytes[p+2] != 8 || bytes[p+7] is not (1 or 3)) throw new NotSupportedException("Unsupported JPEG precision/components.");
                    height = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p+3,2)); width = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p+5,2)); break;
                }
                p += size;
            }
        }
        if (width < 2 || height < 2 || (long)width * height > 40_000_000) throw new NotSupportedException("Invalid, unsupported or over-budget input (max 40MP). JPEG/opaque RGB8 PNG only.");
        return (width, height);
    }
}
