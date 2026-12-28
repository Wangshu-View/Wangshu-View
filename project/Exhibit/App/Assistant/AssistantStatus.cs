namespace Exhibit.App.Assistant;

internal sealed record AssistantStatus(string Cache, string Device, string Lights, string Cover, string Button, string Conflict, bool Connected, long Reports);
