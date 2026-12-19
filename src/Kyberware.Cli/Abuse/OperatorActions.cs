namespace Kyberware.Cli.Abuse;

/// <summary>
/// The actions the instance-operator refusals of the abuse commands name
/// (<c>AccessDenied.InstanceOperator</c>), word for word the fixed actions every area shares, and the
/// alternative the queue's refusal offers.
/// </summary>
internal static class OperatorActions
{
    /// <summary>The action of <c>kyberware abuse queue</c>.</summary>
    public const string ReadQueue = "read the abuse queue of the server";

    /// <summary>The action of <c>kyberware abuse decide</c>.</summary>
    public const string Decide = "decide abuse reports";

    /// <summary>The action of <c>kyberware abuse quarantine</c>.</summary>
    public const string Quarantine = "quarantine links";

    /// <summary>The action of <c>kyberware abuse release</c>.</summary>
    public const string Release = "release links from quarantine";

    /// <summary>
    /// The alternative of the queue's refusal, for the workspace owner who wanted their own reports; passed
    /// only by <c>kyberware abuse queue</c>.
    /// </summary>
    public const string QueueAlternative = "`kyberware abuse reports` lists the reports against your own links.";
}
