namespace Kyberware.Cli.Completion;

/// <summary>A profile saved in <c>config.json</c>, as completion offers it.</summary>
/// <param name="Name">The profile name.</param>
/// <param name="Server">The server address as stored, with one trailing <c>/</c> removed.</param>
/// <param name="Current">Whether it is the current profile (<c>current_profile</c>).</param>
internal sealed record LocalProfile(string Name, string Server, bool Current);
