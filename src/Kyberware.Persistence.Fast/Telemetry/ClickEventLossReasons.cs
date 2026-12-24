namespace Kyberware.Persistence.Fast.Telemetry;

/// <summary>
/// Why a click event was lost: the <c>reason</c> tag of <c>kyberware.click_events.dropped</c>.
/// </summary>
public static class ClickEventLossReasons
{
    /// <summary>The bounded channel was full, because the writer cannot keep up with the clicks.</summary>
    public const string ChannelFull = "channel_full";

    /// <summary>The batch that held the event could not be written.</summary>
    public const string WriteFailed = "write_failed";

    /// <summary>The host was stopping, and the channel no longer accepted events.</summary>
    public const string Stopping = "stopping";
}
