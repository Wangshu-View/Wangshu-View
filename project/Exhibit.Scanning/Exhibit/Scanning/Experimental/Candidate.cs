using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record Candidate(Point2f[] Corners, double Score);
