using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>Checks that run before a link is written.</summary>
internal static class LinkGuards
{
    /// <summary>
    /// Stops a write to a quarantined link, which the server answers with 409 <c>link-quarantined</c> for
    /// <c>PATCH</c>, archive and <c>DELETE</c>.
    /// </summary>
    /// <param name="link">The link as resolved.</param>
    /// <exception cref="CliException">
    /// The link is quarantined: <c>Link &lt;short&gt; is quarantined, so it cannot be changed.</c>, with a
    /// hint that names the two causes of a quarantine and <c>kyberware abuse reports</c> (exit code
    /// <see cref="ExitCodes.InvalidData"/>).
    /// </exception>
    public static void EnsureWritable(LinkResponse link)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (link.QuarantinedAt is not null)
        {
            throw new CliException(
                "Link " + LinkDisplay.ShortLink(link) + " is quarantined, so it cannot be changed.",
                ExitCodes.InvalidData,
                "A link is quarantined after an abuse report or a failed safety check, and only the instance operator can "
                    + "release it; `kyberware abuse reports` shows the reports against your links.");
        }
    }
}
