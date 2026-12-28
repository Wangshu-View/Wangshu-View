using System;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public sealed record ScanVersion(string Output, string SourceHash, ScanOptions Options, int Orientation, double[][] Corners, DateTimeOffset Created, int OutputWidth = 0, int OutputHeight = 0, double[]? SourceToOutput = null, double[]? OutputToSource = null)
{
	public string Algorithm { get; set; } = "opencv-offline-v2-app1";

	public string? DetectionNote { get; set; }

	public PaperLightReport? PaperLight { get; set; }

	public string CornerSpace => "oriented pixel centers TL/TR/BR/BL";
}
