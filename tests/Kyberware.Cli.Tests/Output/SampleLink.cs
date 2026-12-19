namespace Kyberware.Cli.Tests.Output;

/// <summary>A list item for the output tests; serializes as name, clicks, target_url, is_active.</summary>
internal sealed record SampleLink(string Name, int Clicks, string? TargetUrl, bool IsActive);
