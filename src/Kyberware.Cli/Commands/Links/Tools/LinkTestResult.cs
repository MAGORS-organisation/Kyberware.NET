using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Links.Tools;

/// <summary>
/// The document <c>kyberware links test</c> writes in the JSON and YAML formats: the link, the request
/// that was simulated and the server's answer as it came.
/// </summary>
internal sealed record LinkTestResult
{
    /// <summary>The id of the link (<c>link_id</c>).</summary>
    public required string LinkId { get; init; }

    /// <summary>The short URL of the link.</summary>
    public required string ShortUrl { get; init; }

    /// <summary>
    /// The serve status of the link (<c>active</c>, <c>scheduled</c>, <c>expired</c>, <c>archived</c> or
    /// <c>quarantined</c>); the simulation ignores it and evaluates the rules as if the link were live.
    /// </summary>
    public required string LinkStatus { get; init; }

    /// <summary>The preset given with <c>--preset</c>, or <see langword="null"/>.</summary>
    public string? Preset { get; init; }

    /// <summary>The request body that was sent.</summary>
    public required SimulateRequest Request { get; init; }

    /// <summary>The server's answer.</summary>
    public required SimulateResponse Result { get; init; }
}
