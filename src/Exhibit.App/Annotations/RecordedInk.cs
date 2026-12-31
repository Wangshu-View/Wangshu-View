namespace Exhibit.App.Annotations;

internal sealed record RecordedInk(BrushSettings Settings, PointerSource Source, InkSample[] Samples, InkNode[] Nodes, int Algorithm = 1, int StablePrefixCount = 0, InkSample[]? RawSamples = null);
