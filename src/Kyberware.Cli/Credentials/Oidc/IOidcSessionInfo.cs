namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>Describes the sign-in a token source hands out, for <c>kyberware whoami</c>.</summary>
internal interface IOidcSessionInfo
{
    /// <summary>Describes the sign-in the source holds in memory; reads nothing and writes nothing.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The sign-in, or <see langword="null"/> before the source handed out a token.</returns>
    Task<OidcSessionView?> DescribeAsync(CancellationToken cancellationToken);
}
