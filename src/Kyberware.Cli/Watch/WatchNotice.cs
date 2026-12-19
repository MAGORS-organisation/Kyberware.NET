namespace Kyberware.Cli.Watch;

/// <summary>The one notice the panel shows above its bottom line, or a status line of the feed.</summary>
/// <param name="Warning">
/// <see langword="true"/> for a failure of the stream (mark <c>!</c>, until the next event); <see langword="false"/> for
/// a wait the API client announced (mark <c>·</c>), which never replaces a stream notice.
/// </param>
/// <param name="Text">The text, a sentence.</param>
/// <param name="ExpiresAt">When the notice goes away by itself, or <see langword="null"/> when an event ends it.</param>
internal sealed record WatchNotice(bool Warning, string Text, DateTimeOffset? ExpiresAt);
