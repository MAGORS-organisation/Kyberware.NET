namespace Kyberware.Cli.Tests.Http;

/// <summary>A request as <see cref="FakeHttpMessageHandler"/> saw it on the wire.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Uri">The absolute request URI.</param>
/// <param name="Headers">Request headers, name (case-insensitive) to the values joined by ", ".</param>
/// <param name="ContentType">The <c>Content-Type</c> of the body, or <see langword="null"/>.</param>
/// <param name="Body">The body as text, or <see langword="null"/> when there was none.</param>
internal sealed record CapturedRequest(
    HttpMethod Method,
    Uri Uri,
    Dictionary<string, string> Headers,
    string? ContentType,
    string? Body);
