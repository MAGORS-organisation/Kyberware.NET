namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// A client that <c>kyberware links test --preset</c> describes in one word. The server's simulator
/// reads only the platform from a user agent, never the channel or the operating system version, so a
/// preset states all three explicitly; its user agent is informational.
/// </summary>
/// <param name="Name">The preset name, for example <c>iphone-instagram</c>.</param>
/// <param name="Platform">The platform name the server knows, for example <c>ios</c>.</param>
/// <param name="Channel">The channel name the server knows, for example <c>in_app_ig</c>.</param>
/// <param name="OsVersion">The operating system version, or <see langword="null"/> when the preset names none.</param>
/// <param name="UserAgent">A typical user agent of such a client.</param>
internal sealed record SimulationPreset(string Name, string Platform, string Channel, string? OsVersion, string UserAgent);
