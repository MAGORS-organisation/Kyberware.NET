using System.CommandLine;

namespace Kyberware.Cli.Commands.Abuse;

/// <summary>The <c>--reason &lt;text&gt;</c> option of <c>kyberware abuse quarantine</c> and <c>release</c>.</summary>
internal static class QuarantineReasonOption
{
    /// <summary>The help text of <c>--reason</c> for a quarantine.</summary>
    public const string QuarantineDescription =
        "Why the link is withdrawn, 1 to 1000 characters. It goes to the audit log and, in the link.quarantined webhook event, "
        + "to the workspace that owns the link. A link that is already quarantined stays as it is, and no event is sent.";

    /// <summary>The help text of <c>--reason</c> for a release.</summary>
    public const string ReleaseDescription =
        "Why the quarantine is lifted, 1 to 1000 characters. It goes to the audit log and, in the link.released webhook event, "
        + "to the workspace that owns the link. A link that is not quarantined stays as it is, and no event is sent.";

    /// <summary>Creates <c>--reason</c>.</summary>
    /// <param name="lifting"><see langword="true"/> for the release, whose help speaks of lifting the quarantine.</param>
    /// <returns>The option.</returns>
    public static Option<string?> Create(bool lifting) =>
        new("--reason")
        {
            Description = lifting ? ReleaseDescription : QuarantineDescription,
            HelpName = "text",
            Arity = ArgumentArity.ExactlyOne,
        };
}
