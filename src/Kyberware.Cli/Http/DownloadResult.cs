namespace Kyberware.Cli.Http;

/// <summary>The answer to a request of <see cref="AnonymousDownloader"/>, whatever its status.</summary>
/// <param name="StatusCode">The HTTP status code. A redirect (3xx) is returned as it is, never followed.</param>
/// <param name="MediaType">The media type of the body without parameters, or <see langword="null"/>.</param>
/// <param name="Body">The body; empty when there was none.</param>
/// <param name="Problem">
/// The problem document of an answer with a status of 400 or more, or <see langword="null"/> when the
/// body holds none.
/// </param>
/// <param name="RetryAfter">The wait the <c>Retry-After</c> header asked for, or <see langword="null"/>.</param>
internal sealed record DownloadResult(int StatusCode, string? MediaType, byte[] Body, ApiProblem? Problem, TimeSpan? RetryAfter);
