using System.Windows;

namespace Exhibit.App.Annotations;

internal static class InkEraser
{
    // Returns null when nothing changed. Tests segment/capsule intersections,
    // not isolated sample points, so a fast sweep cannot skip a long segment.
    public static CachedInkStroke[]? Cut(CachedInkStroke stroke, Point a, Point b, double radius)
    {
        var record = stroke.Record;
        if (record.Nodes.Length == 1)
            return Distance(record.Nodes[0].Position, a, b) <= radius + record.Nodes[0].Radius ? [] : null;
        if (!Intersects(record.Nodes, a, b, radius)) return null;
        var fragments = new List<CachedInkStroke>();
        var samples = new List<InkSample>();
        var nodes = new List<InkNode>();
        var changed = false;
        void Flush()
        {
            if (nodes.Count > 1)
                fragments.Add(InkBuilder.Restore(record with { Samples = samples.ToArray(), Nodes = nodes.ToArray(), RawSamples = null, StablePrefixCount = record.Algorithm >= 2 ? InkBuilder.StablePrefixForCount(nodes.Count) : 0 }));
            nodes.Clear(); samples.Clear();
        }
        void Append(int segment, double t)
        {
            var p = record.Nodes[segment]; var q = record.Nodes[segment + 1];
            var position = p.Position + (q.Position - p.Position) * t;
            if (nodes.Count > 0 && (nodes[^1].Position - position).LengthSquared < 1e-12) return;
            var s = record.Samples[segment]; var u = record.Samples[segment + 1];
            var pressure = s.DevicePressure is { } ps && u.DevicePressure is { } pu ? (float?)(ps + (pu - ps) * t) : null;
            nodes.Add(new(position, p.Radius + (q.Radius - p.Radius) * t, (float)(p.Pressure + (q.Pressure - p.Pressure) * t)));
            samples.Add(new(s.Position + (u.Position - s.Position) * t, s.ScreenPosition + (u.ScreenPosition - s.ScreenPosition) * t, s.TimeMs + (u.TimeMs - s.TimeMs) * t, pressure));
        }
        for (var i = 0; i < record.Nodes.Length - 1; i++)
        {
            var p = record.Nodes[i]; var q = record.Nodes[i + 1];
            var cuts = Boundaries(p, q, a, b, radius);
            for (var j = 0; j < cuts.Count - 1; j++)
            {
                var left = cuts[j]; var right = cuts[j + 1];
                if (right - left < 1e-9) continue;
                var t = (left + right) / 2;
                if (Distance(p.Position + (q.Position - p.Position) * t, a, b) <= radius + p.Radius + (q.Radius - p.Radius) * t)
                { changed = true; Flush(); }
                else { Append(i, left); Append(i, right); }
            }
        }
        Flush();
        return changed ? fragments.ToArray() : null;
    }

    private static List<double> Boundaries(InkNode p, InkNode q, Point a, Point b, double radius)
    {
        var motion = b - a; var direction = q.Position - p.Position;
        var lengthSquared = motion.LengthSquared;
        var projection = lengthSquared > 1e-12 ? Vector.Multiply(p.Position - a, motion) / lengthSquared : 0;
        var projectionSlope = lengthSquared > 1e-12 ? Vector.Multiply(direction, motion) / lengthSquared : 0;
        var intervals = new List<double> { 0, 1 };
        if (Math.Abs(projectionSlope) > 1e-12)
        {
            AddRoot(intervals, -projection / projectionSlope);
            AddRoot(intervals, (1 - projection) / projectionSlope);
        }
        intervals.Sort();
        var result = new List<double>(intervals);
        var startRadius = radius + p.Radius; var radiusSlope = q.Radius - p.Radius;
        for (var i = 0; i < intervals.Count - 1; i++)
        {
            var left = intervals[i]; var right = intervals[i + 1];
            var midpointProjection = projection + projectionSlope * (left + right) / 2;
            var offset = p.Position - a; var slope = direction;
            if (midpointProjection >= 1) offset -= motion;
            else if (midpointProjection > 0)
            { offset -= motion * projection; slope -= motion * projectionSlope; }
            var aa = slope.LengthSquared - radiusSlope * radiusSlope;
            var bb = 2 * (Vector.Multiply(offset, slope) - startRadius * radiusSlope);
            var cc = offset.LengthSquared - startRadius * startRadius;
            void Root(double root) { if (root > left && root < right) AddRoot(result, root); }
            if (Math.Abs(aa) < 1e-12) { if (Math.Abs(bb) > 1e-12) Root(-cc / bb); }
            else
            {
                var discriminant = bb * bb - 4 * aa * cc;
                if (discriminant >= 0)
                {
                    var sqrt = Math.Sqrt(discriminant);
                    Root((-bb - sqrt) / (2 * aa)); Root((-bb + sqrt) / (2 * aa));
                }
            }
        }
        result.Sort();
        return result;
    }

    private static bool Intersects(InkNode[] nodes, Point a, Point b, double radius)
    {
        var sweep = new Rect(a, b); sweep.Inflate(radius, radius);
        for (var i = 0; i < nodes.Length - 1; i++)
        {
            var p = nodes[i]; var q = nodes[i + 1];
            var bounds = new Rect(p.Position, q.Position); bounds.Inflate(Math.Max(p.Radius, q.Radius), Math.Max(p.Radius, q.Radius));
            if (!sweep.IntersectsWith(bounds)) continue;
            var cuts = Boundaries(p, q, a, b, radius);
            for (var j = 0; j < cuts.Count - 1; j++)
            {
                var t = (cuts[j] + cuts[j + 1]) / 2;
                if (Distance(p.Position + (q.Position - p.Position) * t, a, b) <= radius + p.Radius + (q.Radius - p.Radius) * t) return true;
            }
        }
        return false;
    }

    private static void AddRoot(List<double> roots, double value) { if (value > 0 && value < 1) roots.Add(value); }
    private static double Distance(Point p, Point a, Point b)
    {
        var motion = b - a;
        var t = motion.LengthSquared > 1e-12 ? Math.Clamp(Vector.Multiply(p - a, motion) / motion.LengthSquared, 0, 1) : 0;
        return (p - (a + motion * t)).Length;
    }
}
