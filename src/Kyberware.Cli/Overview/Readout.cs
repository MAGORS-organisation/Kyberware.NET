using Kyberware.Cli.Http;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The outcome of one read of the workspace overview: the data, or why it is missing. A read the key
/// may not make, or that the server does not offer, does not stop the overview; each item says so
/// instead.
/// </summary>
/// <typeparam name="T">The data read, for example the list of domains.</typeparam>
/// <param name="State">How the read ended.</param>
/// <param name="Value">
/// The data when <paramref name="State"/> is <see cref="ReadoutState.Read"/>; otherwise the default. A
/// read whose answer may be empty by design (the SDK key search) can hold <see langword="null"/> even
/// then.
/// </param>
/// <param name="Error">
/// The server's answer when <paramref name="State"/> is <see cref="ReadoutState.NotVisible"/> or
/// <see cref="ReadoutState.Failed"/>, usually a <see cref="KyberwareApiException"/>: it feeds the
/// <c>not_visible</c> and <c>unknown</c> texts of <c>kyberware status</c> and the
/// <c>AccessDenied</c> failure of <c>kyberware setup</c>. <see langword="null"/> after a read.
/// </param>
internal sealed record Readout<T>(ReadoutState State, T? Value, Exception? Error)
{
    /// <summary>Whether the server answered with the data.</summary>
    public bool IsRead => State == ReadoutState.Read;

    /// <summary>
    /// Whether the read is <see cref="ReadoutState.NotVisible"/> because the server answered 404: it does
    /// not offer this information (for example an older version), rather than refusing the key.
    /// </summary>
    public bool IsNotReported => State == ReadoutState.NotVisible && Error is KyberwareApiException { StatusCode: 404 };
}
