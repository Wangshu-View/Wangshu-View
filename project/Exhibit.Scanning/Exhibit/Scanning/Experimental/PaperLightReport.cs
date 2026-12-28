namespace Exhibit.Scanning.Experimental;

public sealed record PaperLightReport(bool Applied, string Status, string? Reason, double PrepareMs = 0.0, double ModelLoadMs = 0.0, double InferenceMs = 0.0, double TransferMs = 0.0, double TotalMs = 0.0)
{
	public string Method => "docres-128-paper-light-v1";
}
