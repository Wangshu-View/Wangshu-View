namespace Exhibit.Scanning.Experimental;

public sealed record EdgeEvidence(int Edge, int Stations, int StrongSamples, int Inliers, double Coverage, double MedianContrast, string Reason, double[]? InwardLine);
