namespace Kyberware.Cli.Watch;

/// <summary>Where a session of <c>kyberware watch</c> shows what it knows: the panel or the feed.</summary>
internal interface IWatchSink
{
    /// <summary>Starts the output: the panel takes the screen, the CSV feed writes its header.</summary>
    void Start();

    /// <summary>Writes the record of a stream event; the panel ignores it.</summary>
    /// <param name="record">The record.</param>
    void Record(WatchRecord record);

    /// <summary>
    /// Reports a notice as a status line on standard error (the feed: a Warning for a stream failure, an Info for a
    /// wait); the panel ignores it, because its state shows the notice.
    /// </summary>
    /// <param name="notice">The notice.</param>
    void Report(WatchNotice notice);

    /// <summary>Draws the panel when its rules ask for a frame; the feed ignores it.</summary>
    /// <param name="state">The state of the session.</param>
    /// <param name="settings">The settings of the session.</param>
    /// <param name="now">The current instant.</param>
    void Refresh(WatchState state, WatchSettings settings, DateTimeOffset now);

    /// <summary>Ends the output: the panel gives the screen back, the feed is flushed. Never throws.</summary>
    void Stop();
}
