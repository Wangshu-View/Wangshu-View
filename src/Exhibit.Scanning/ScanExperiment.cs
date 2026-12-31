using OpenCvSharp;
using System.Runtime.InteropServices;

namespace Exhibit.Scanning.Experimental;

// Offline experiment contract only: already oriented BGR8 pixels, no storage or UI.
public enum ScanPreset { OriginalColor, Comfortable, Clean, Pencil }
public sealed record Candidate(Point2f[] Corners, double Score);
public sealed record Analysis(Candidate? Recommended, Candidate[] Candidates, string? Reason, string Backend = "opencv-traditional");

public static class ScanExperiment
{
    public static Analysis Analyze(Mat original, CancellationToken ct = default, Action<string>? progress = null)
    {
        ValidateImage(original);
        ct.ThrowIfCancellationRequested();
        Analysis? model;
        try{model=DocAlignerDetector.TryAnalyze(original, ct, progress);}
        catch(Microsoft.ML.OnnxRuntime.OnnxRuntimeException error)
        {
            ct.ThrowIfCancellationRequested();progress?.Invoke("detect-traditional-fallback");
            return AnalyzeTraditional(original,ct) with {Backend="opencv-traditional-inference-fallback",Reason="Model inference unavailable: "+error.Message};
        }
        if(model?.Recommended is not null) return model;
        var traditional=AnalyzeTraditional(original,ct);
        return traditional.Recommended is not null
            ? traditional with { Backend=model is null?"opencv-traditional":"opencv-traditional-model-uncertain-fallback" }
            : model ?? traditional;
    }

    public static Analysis AnalyzeTraditional(Mat original, CancellationToken ct = default)
    {
        ValidateImage(original);
        ct.ThrowIfCancellationRequested();
        var scale = Math.Min(1, 1280.0 / Math.Max(original.Width, original.Height));
        using var small = new Mat();
        Cv2.Resize(original, small, new Size(Math.Max(2, (int)Math.Round(original.Width * scale)), Math.Max(2, (int)Math.Round(original.Height * scale))), 0, 0, InterpolationFlags.Area);
        using var gray = new Mat();
        using var edges = new Mat();
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.GaussianBlur(gray, gray, new Size(3, 3), 0);
        Cv2.Canny(gray, edges, 40, 120);
        Cv2.FindContours(edges, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var contourPool = new List<Point[]>(contours);
        // A clip makes the paper non-convex. Segment the paper region as a second
        // path and bridge inward notches with its convex hull, rather than requiring
        // a completely visible four-edge Canny contour. Thresholds are image-wide,
        // never coordinates or a template tuned to a particular exhibit model.
        using var mask = new Mat();
        foreach (var threshold in new[] { 80, 110, 140, 170, 200 })
        {
            ct.ThrowIfCancellationRequested();
            Cv2.Threshold(gray, mask, threshold, 255, ThresholdTypes.Binary);
            Cv2.FindContours(mask, out Point[][] regions, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var region in regions)
            {
                if (Math.Abs(Cv2.ContourArea(region)) < small.Total() * 0.12) continue;
                contourPool.Add(Cv2.ConvexHull(region));
            }
        }
        var candidates = new List<Candidate>();
        foreach (var contour in contourPool)
        {
            ct.ThrowIfCancellationRequested();
            var polygon = Cv2.ApproxPolyDP(contour, 0.02 * Cv2.ArcLength(contour, true), true);
            if (polygon.Length != 4 || !Cv2.IsContourConvex(polygon)) continue;
            var area = Math.Abs(Cv2.ContourArea(polygon)) / (small.Width * (double)small.Height);
            if (area < 0.12 || polygon.Any(p => p.X <= 2 || p.Y <= 2 || p.X >= small.Width - 3 || p.Y >= small.Height - 3)) continue;
            var center = new Point2f((float)polygon.Average(p => p.X), (float)polygon.Average(p => p.Y));
            var sorted = polygon.OrderBy(p => Math.Atan2(p.Y - center.Y, p.X - center.X)).ToArray();
            var first = Array.IndexOf(sorted, sorted.MinBy(p => p.X + p.Y));
            var corners = Enumerable.Range(0, 4).Select(i => sorted[(first + i) % 4]).Select(p => new Point2f(
                (float)((p.X + 0.5) * original.Width / small.Width - 0.5),
                (float)((p.Y + 0.5) * original.Height / small.Height - 0.5))).ToArray();
            // The same paper is seen at several thresholds. Merge near-identical
            // quadrilaterals before ambiguity checks, preserving distinct pages.
            var tolerance = Math.Sqrt((double)original.Width * original.Width + (double)original.Height * original.Height) * 0.015;
            var duplicate = candidates.FindIndex(c => c.Corners.Zip(corners).All(p => Distance(p.First, p.Second) < tolerance));
            if (duplicate < 0) candidates.Add(new(corners, area));
            else if (area > candidates[duplicate].Score) candidates[duplicate] = new(corners, area);
        }
        var ranked = candidates.OrderByDescending(c => c.Score).ToArray();
        // Area is an experimental ranking score, not calibrated confidence.
        if (ranked.Length == 0) return new(null, ranked, "NoReliableBoundary");
        if (ranked.Length > 1 && ranked[1].Score > ranked[0].Score * 0.8) return new(null, ranked, "AmbiguousPages");
        return new(ranked[0], ranked, null);
    }

    // Caller owns input/output Mats; input is never changed. Pixel-center TL/TR/BR/BL.
    public static Mat Correct(Mat original, Point2f[] corners, ScanPreset preset,
        int maxEdge = 6000, long maxPixels = 24_000_000, CancellationToken ct = default)
        => Correct(original, corners, ScanOptions.For(preset), maxEdge, maxPixels, ct);

    public static Mat Correct(Mat original, Point2f[] corners, ScanOptions options,
        int maxEdge = 6000, long maxPixels = 24_000_000, CancellationToken ct = default)
    {
        ValidateImage(original);
        options.Validate();
        if (maxEdge < 2 || maxPixels < 4) throw new ArgumentOutOfRangeException(nameof(maxEdge));
        if (corners.Length != 4 || corners.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0 || p.Y < 0 || p.X > original.Width - 1 || p.Y > original.Height - 1))
            throw new ArgumentException("Four finite in-image corners required.", nameof(corners));
        for (var i = 0; i < 4; i++)
        {
            var a = corners[i]; var b = corners[(i + 1) % 4]; var c = corners[(i + 2) % 4];
            var cross = (double)(b.X - a.X) * (c.Y - b.Y) - (double)(b.Y - a.Y) * (c.X - b.X);
            if (cross <= 1 || Distance(a, b) < 2) throw new ArgumentException("Convex clockwise non-degenerate corners required.", nameof(corners));
        }
        var width = Math.Max(Distance(corners[0], corners[1]), Distance(corners[2], corners[3])) + 1;
        var height = Math.Max(Distance(corners[1], corners[2]), Distance(corners[3], corners[0])) + 1;
        var scale = Math.Min(1, Math.Min(maxEdge / Math.Max(width, height), Math.Sqrt(maxPixels / (width * height))));
        var w = (int)Math.Floor(width * scale); var h = (int)Math.Floor(height * scale);
        if (w < 2 || h < 2) throw new ArgumentException("Output budget too small.");
        ct.ThrowIfCancellationRequested();
        using var map = Cv2.GetPerspectiveTransform(corners, new[] { new Point2f(0, 0), new Point2f(w - 1, 0), new Point2f(w - 1, h - 1), new Point2f(0, h - 1) });
        var output = new Mat();
        try
        {
            Cv2.WarpPerspective(original, output, map, new Size(w, h), InterpolationFlags.Linear);
            ct.ThrowIfCancellationRequested();
            ApplyPreset(output, options, ct);
            ct.ThrowIfCancellationRequested();
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    public static void ApplyPreset(Mat image, ScanOptions options, CancellationToken ct = default, Action<PaperLightReport>? report = null, DocResPaperLight? paperLight = null)
    {
        ValidateImage(image);
        options.Validate();
        ct.ThrowIfCancellationRequested();
        if (options.Preset == ScanPreset.OriginalColor) return;
        if(options.Preset==ScanPreset.Clean&&options.DocResPaperLight)
        {
            var result=(paperLight??DocResPaperLight.Shared).TryApply(image,ct);report?.Invoke(result);
            // Light correction is a first stage; the selected tone and cleanup
            // controls must also run after a successful model invocation.
        }
        // comfortable-v1: estimate slowly varying paper illumination on a small
        // image, fill dark text by closing, then apply a bounded monotonic tone.
        // All spatial filtering is on the background estimate, never on ink pixels.
        var scale = Math.Min(1, 640.0 / Math.Max(image.Width, image.Height));
        using var small = new Mat();
        using var gray = new Mat();
        using var background = new Mat();
        using var fullBackground = new Mat();
        Cv2.Resize(image, small, new Size(Math.Max(2, (int)Math.Round(image.Width * scale)), Math.Max(2, (int)Math.Round(image.Height * scale))), 0, 0, InterpolationFlags.Area);
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        var radius = Math.Max(3, (int)(Math.Min(small.Width, small.Height) * 0.025));
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(radius * 2 + 1, radius * 2 + 1));
        Cv2.MorphologyEx(gray, background, MorphTypes.Close, kernel);
        Cv2.GaussianBlur(background, background, new Size(0, 0), radius);
        Cv2.Resize(background, fullBackground, image.Size(), 0, 0, InterpolationFlags.Linear);
        EnhancePixels(image, fullBackground, options, ct);
    }

    /// <summary>按行并行的指针直读 + 4096 档 LUT 像素增强（与逐像素公式数学等价）。</summary>
    private static unsafe void EnhancePixels(Mat image, Mat paperMap, ScanOptions options, CancellationToken ct)
    {
        int width = image.Width;
        int height = image.Height;
        long stride = image.Step();
        long paperStride = paperMap.Step();
        byte* data = (byte*)image.Data;
        byte* paper = (byte*)paperMap.Data;
        const int LutSize = 4096;
        double[] primaryLut = new double[LutSize];
        double[] cleanLut = new double[LutSize];
        double exponent = 1.0 + options.InkStrength;
        double cleanExponent = 1.0 + 2.0 * options.InkStrength;
        for (int i = 0; i < LutSize; i++)
        {
            double t = (double)i / (LutSize - 1);
            primaryLut[i] = options.PaperBrightness * Math.Pow(t * 1.06, exponent);
            cleanLut[i] = options.PaperBrightness * Math.Pow(t, cleanExponent);
        }
        bool clean = options.Preset == ScanPreset.Clean;
        double backgroundStrength = options.BackgroundStrength;
        double warmth = options.Warmth;
        double lowClamp = clean ? 0.15 : 0.65;
        double highClamp = clean ? 2.5 : 1.6;
        double scaleLut = (LutSize - 1) / 1.06;
        double scaleClean = LutSize - 1;
        Parallel.For(0, height, new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8)
        }, row =>
        {
            if ((row & 63) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }
            byte* line = data + row * stride;
            byte* bg = paper + row * paperStride;
            for (int j = 0; j < width; j++)
            {
                int idx = j * 3;
                byte b = line[idx];
                byte g = line[idx + 1];
                byte r = line[idx + 2];
                double luma = 0.114 * (double)(int)b + 0.587 * (double)(int)g + 0.299 * (double)(int)r;
                int paperValue = bg[j];
                if (paperValue < 100)
                {
                    paperValue = 100;
                }
                double raw = luma / (double)paperValue;
                double ratio = raw;
                if (ratio < 0.0)
                {
                    ratio = 0.0;
                }
                else if (ratio > 1.06)
                {
                    ratio = 1.06;
                }
                int lutIndex = (int)(ratio * scaleLut + 0.5);
                if (lutIndex < 0)
                {
                    lutIndex = 0;
                }
                else if (lutIndex >= LutSize)
                {
                    lutIndex = LutSize - 1;
                }
                double tone = primaryLut[lutIndex];
                int maxChannel = r > g ? (int)r : (int)g;
                if (b > maxChannel)
                {
                    maxChannel = b;
                }
                int minChannel = r < g ? (int)r : (int)g;
                if (b < minChannel)
                {
                    minChannel = b;
                }
                int satDiff = maxChannel - minChannel;
                if (clean)
                {
                    double t = (raw - 0.1) / 0.82;
                    if (t < 0.0)
                    {
                        t = 0.0;
                    }
                    else if (t > 1.0)
                    {
                        t = 1.0;
                    }
                    t = t * t * (3.0 - 2.0 * t);
                    int ci = (int)(t * scaleClean + 0.5);
                    if (ci < 0)
                    {
                        ci = 0;
                    }
                    else if (ci >= LutSize)
                    {
                        ci = LutSize - 1;
                    }
                    double chroma = 1.0 - (double)satDiff / 40.0;
                    if (chroma < 0.0)
                    {
                        chroma = 0.0;
                    }
                    else if (chroma > 1.0)
                    {
                        chroma = 1.0;
                    }
                    tone = chroma * cleanLut[ci] + (1.0 - chroma) * tone;
                }
                double scale;
                if (luma < 1.0)
                {
                    scale = 1.0;
                }
                else
                {
                    scale = ((1.0 - backgroundStrength) * luma + backgroundStrength * tone) / luma;
                    if (scale < lowClamp)
                    {
                        scale = lowClamp;
                    }
                    else if (scale > highClamp)
                    {
                        scale = highClamp;
                    }
                }
                if (maxChannel > 0)
                {
                    double cap = 250.0 / (double)maxChannel;
                    if (scale > cap)
                    {
                        scale = cap;
                    }
                }
                double warm = warmth * Math.Clamp(1.0 - (double)satDiff / 25.0, 0.0, 1.0) * Math.Clamp((raw - 0.7) / 0.25, 0.0, 1.0);
                int outB = (int)Math.Round((double)(int)b * scale * (1.0 - 0.045 * warm));
                if (outB < 0)
                {
                    outB = 0;
                }
                else if (outB > 255)
                {
                    outB = 255;
                }
                int outG = (int)Math.Round((double)(int)g * scale * (1.0 - 0.015 * warm));
                if (outG < 0)
                {
                    outG = 0;
                }
                else if (outG > 255)
                {
                    outG = 255;
                }
                int outR = (int)Math.Round((double)(int)r * scale);
                if (outR < 0)
                {
                    outR = 0;
                }
                else if (outR > 255)
                {
                    outR = 255;
                }
                line[idx] = (byte)outB;
                line[idx + 1] = (byte)outG;
                line[idx + 2] = (byte)outR;
            }
        });
    }

    private static double Distance(Point2f a, Point2f b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    private static void ValidateImage(Mat image)
    {
        if (image.Empty() || image.Type() != MatType.CV_8UC3 || image.Width < 2 || image.Height < 2 || image.Total() > 40_000_000)
            throw new ArgumentException("Already oriented BGR8 image of 2..40MP bounds required.");
    }
}
