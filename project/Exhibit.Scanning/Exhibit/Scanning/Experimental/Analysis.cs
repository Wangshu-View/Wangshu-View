namespace Exhibit.Scanning.Experimental;

public sealed record Analysis(Candidate? Recommended, Candidate[] Candidates, string? Reason, string Backend = "opencv-traditional");
