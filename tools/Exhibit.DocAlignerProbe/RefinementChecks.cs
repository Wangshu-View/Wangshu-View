using System.Text.Json;
using OpenCvSharp;
using Exhibit.Scanning.Experimental;

namespace Exhibit.DocAlignerProbe;

/// <summary>Geometry and content-safety regression fixtures. Ground truth is used
/// only by these assertions and is never passed as an algorithm hint.</summary>
public static class RefinementChecks
{
    public static List<string> Run(string outputRoot)
    {
        var output = Path.Combine(Path.GetFullPath(outputRoot), "refinement-checks");
        Directory.CreateDirectory(output);
        var checks = new List<string>();
        void Check(bool passed, string name)
        {
            if (!passed) throw new InvalidOperationException("Refinement check failed: " + name);
            checks.Add(name);
        }

        Point2f[] paper = [new(280, 140), new(930, 180), new(900, 900), new(240, 860)];
        Point2f[] coarse = [new(245, 110), new(970, 145), new(945, 940), new(200, 895)];
        using (var source = NewFixture(1200, 1040, paper, 210))
        {
            // A support clip breaks a modest section of the upper boundary.
            Cv2.Rectangle(source, new Rect(550, 100, 72, 130), new Scalar(24, 24, 24), -1);
            using var before = source.Clone();
            var result = PaperEdgeRefiner.Refine(source, coarse);
            Check(result.Applied, "Gray paper with a clip and outward coarse quad is refined");
            Check(paper.All(p => Cv2.PointPolygonTest(result.Corners, p, true) >= -1),
                "Fitted crop contains known paper corners rather than shrinking into paper");
            Check(result.Corners.Zip(paper).All(p => Distance(p.First, p.Second) < 28),
                "Refined corners are close to paper rather than the coarse support boundary");
            var marks = EdgeMarks(paper);
            Check(marks.All(p => Cv2.PointPolygonTest(result.Corners, p, true) >= 2),
                "Marks close to the paper edges remain inside the final crop");
            Check(Cv2.Norm(before, source, NormTypes.INF) == 0,
                "Paper refinement does not modify source pixels");
            Check(!ReferenceEquals(coarse, result.Corners), "Result corners are a separate array");
            SaveFixture(source, coarse, result.Corners, Path.Combine(output, "clip-and-edge-marks.jpg"));
        }

        Point2f[] landscape = [new(180, 220), new(1010, 185), new(1040, 695), new(195, 735)];
        Point2f[] landscapeCoarse = [new(145, 185), new(1045, 145), new(1080, 735), new(160, 770)];
        using (var source = NewFixture(1240, 920, landscape, 238))
        {
            var result = PaperEdgeRefiner.Refine(source, landscapeCoarse);
            Check(result.Applied, "Landscape paper can be refined");
            Check(landscape.All(p => Cv2.PointPolygonTest(result.Corners, p, true) >= -1),
                "Landscape paper retains its physical corners");
            var width = (Distance(result.Corners[0], result.Corners[1]) + Distance(result.Corners[2], result.Corners[3])) / 2;
            var height = (Distance(result.Corners[1], result.Corners[2]) + Distance(result.Corners[3], result.Corners[0])) / 2;
            Check(width / height > 1.4, "Landscape shape is not forced to portrait or A4");
            SaveFixture(source, landscapeCoarse, result.Corners, Path.Combine(output, "landscape.jpg"));
        }

        // No visible page boundary: a confident-looking model quad alone must not
        // cause the refiner to invent a tighter crop.
        using (var uniform = new Mat(1040, 1200, MatType.CV_8UC3, new Scalar(210, 210, 210)))
        {
            var result = PaperEdgeRefiner.Refine(uniform, coarse);
            Check(!result.Applied, "Uniform image does not invent a paper edge");
            Check(result.Corners.SequenceEqual(coarse), "Uncertain edges preserve model quad exactly");
            Check(!string.IsNullOrWhiteSpace(result.Reason), "Conservative fallback includes a reason");
        }

        // A missing/low-contrast side should prevent a four-edge crop update.
        using (var uncertain = new Mat(1040, 1200, MatType.CV_8UC3, new Scalar(205, 205, 205)))
        {
            Cv2.FillConvexPoly(uncertain, paper.Select(ToPoint).ToArray(), new Scalar(215, 215, 215));
            var result = PaperEdgeRefiner.Refine(uncertain, coarse);
            Check(!result.Applied && result.Corners.SequenceEqual(coarse),
                "Low-contrast page does not trigger unsupported inward trimming");
        }

        // A partly clipped-out edge cannot receive the full outward safety margin.
        using (var nearFrame = new Mat(800, 1000, MatType.CV_8UC3, new Scalar(30, 30, 30)))
        {
            Point2f[] nearPaper = [new(0, 100), new(850, 110), new(870, 720), new(0, 710)];
            Point2f[] nearCoarse = [new(0, 70), new(885, 80), new(900, 755), new(0, 745)];
            Cv2.FillConvexPoly(nearFrame, nearPaper.Select(ToPoint).ToArray(), Scalar.White);
            var result = PaperEdgeRefiner.Refine(nearFrame, nearCoarse);
            Check(!result.Applied && result.Corners.SequenceEqual(nearCoarse),
                "Page touching frame falls back instead of silently clamping a safety margin");
        }

        using (var source = NewFixture(1200, 1040, paper, 210))
        {
            try
            {
                PaperEdgeRefiner.Refine(source, coarse, new CancellationToken(true));
                throw new InvalidOperationException("Pre-cancelled refinement unexpectedly ran");
            }
            catch (OperationCanceledException) { checks.Add("Pre-cancelled refinement respects cancellation"); }
            var badInputs = new Point2f[][]
            {
                [coarse[0], coarse[2], coarse[1], coarse[3]],
                [coarse[0], coarse[1], coarse[1], coarse[3]],
                [new(float.NaN, 100), coarse[1], coarse[2], coarse[3]],
                [new(-1, 100), coarse[1], coarse[2], coarse[3]],
                [coarse[0], coarse[1], coarse[2]]
            };
            foreach (var bad in badInputs)
            {
                try
                {
                    PaperEdgeRefiner.Refine(source, bad);
                    throw new InvalidOperationException("Invalid corners were accepted");
                }
                catch (ArgumentException) { }
            }
            checks.Add("Self-crossing, repeated, non-finite, out-of-frame and incomplete corners are rejected");
        }

        File.WriteAllText(Path.Combine(output, "result.json"),
            JsonSerializer.Serialize(new { status = "Passed", checks,
                note = "Synthetic geometry and content-safety checks; not a real-photo success rate." },
                new JsonSerializerOptions { WriteIndented = true }));
        return checks;
    }

    private static Mat NewFixture(int width, int height, Point2f[] paper, byte paperGray)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, new Scalar(28, 28, 28));
        Cv2.FillConvexPoly(image, paper.Select(ToPoint).ToArray(), new Scalar(paperGray, paperGray, paperGray));
        var marks = EdgeMarks(paper);
        foreach (var p in marks)
            Cv2.Circle(image, ToPoint(p), 3, new Scalar(20, 20, 190), -1);
        for (var row = 0; row < 6; row++)
        {
            var a = PaperPoint(paper, 0.18, 0.3 + row * 0.055);
            var b = PaperPoint(paper, 0.76, 0.3 + row * 0.055);
            Cv2.Line(image, ToPoint(a), ToPoint(b), new Scalar(70, 70, 70), 1);
        }
        return image;
    }

    private static Point2f[] EdgeMarks(Point2f[] paper) =>
    [
        PaperPoint(paper, 0.025, 0.2), PaperPoint(paper, 0.975, 0.7),
        PaperPoint(paper, 0.2, 0.025), PaperPoint(paper, 0.8, 0.975)
    ];

    private static Point2f PaperPoint(Point2f[] q, double u, double v) => new(
        (float)((1 - v) * ((1 - u) * q[0].X + u * q[1].X) + v * ((1 - u) * q[3].X + u * q[2].X)),
        (float)((1 - v) * ((1 - u) * q[0].Y + u * q[1].Y) + v * ((1 - u) * q[3].Y + u * q[2].Y)));

    private static Point ToPoint(Point2f p) => new((int)Math.Round(p.X), (int)Math.Round(p.Y));
    private static double Distance(Point2f a, Point2f b) =>
        Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    private static void SaveFixture(Mat source, Point2f[] coarse, Point2f[] result, string path)
    {
        using var overlay = source.Clone();
        Cv2.Polylines(overlay, new[] { coarse.Select(ToPoint).ToArray() }, true, new Scalar(0, 0, 255), 2);
        Cv2.Polylines(overlay, new[] { result.Select(ToPoint).ToArray() }, true, new Scalar(0, 200, 0), 2);
        if (!Cv2.ImEncode(".jpg", overlay, out var bytes)) throw new IOException("Fixture encoding failed");
        File.WriteAllBytes(path, bytes);
    }
}
