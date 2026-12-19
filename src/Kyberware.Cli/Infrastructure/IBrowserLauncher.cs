namespace Kyberware.Cli.Infrastructure;

/// <summary>Opens an address in the user's web browser, for the single sign-on of <c>kyberware login</c>.</summary>
internal interface IBrowserLauncher
{
    /// <summary>Opens an absolute <c>http</c> or <c>https</c> address in a browser.</summary>
    /// <param name="address">The address; it reaches the opener only as a process argument, never through a shell.</param>
    /// <returns>
    /// <see langword="true"/> only when an opener was started and did not fail within 3 seconds; otherwise
    /// <see langword="false"/>, also for an address that is not absolute <c>http</c> or <c>https</c>. Never throws
    /// for that, and blocks at most 3 seconds.
    /// </returns>
    bool TryOpen(Uri address);
}
