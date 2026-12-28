namespace Exhibit.Core;

public sealed record BatchExportItem(string Name, string? SourcePath, byte[]? PngData = null);
