namespace Kyberware.Cli.Http;

/// <summary>
/// A 2xx answer that declares a media type other than JSON, for example a web page: the address does
/// not lead to the Kyberware control API.
/// </summary>
/// <remarks>
/// <see cref="KyberwareApiClient"/> attaches it as the cause of the <see cref="CliException"/> it
/// throws, so a command can tell this case apart from a JSON body it cannot read.
/// </remarks>
internal sealed class NotJsonResponseException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NotJsonResponseException()
        : this("The answer is not JSON.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public NotJsonResponseException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public NotJsonResponseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
