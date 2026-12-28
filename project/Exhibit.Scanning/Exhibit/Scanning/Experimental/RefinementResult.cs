using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record RefinementResult(Point2f[] Corners, bool Applied, string Reason, EdgeEvidence[] Edges, double SafetyMarginPixels);
