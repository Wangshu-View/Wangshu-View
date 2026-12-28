using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record DecodedHeatmaps(Point2f[] Corners, float[] Peaks);
