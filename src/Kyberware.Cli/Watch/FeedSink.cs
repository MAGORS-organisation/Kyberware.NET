using Kyberware.Cli.Output;

namespace Kyberware.Cli.Watch;

/// <summary>The feed of <c>kyberware watch</c>: one record per stream event on standard output, status lines on standard error.</summary>
internal sealed class FeedSink : IWatchSink
{
    /// <summary>Writes the records.</summary>
    private readonly WatchFeed _feed;

    /// <summary>Writes the status lines; in a machine format they go to standard error.</summary>
    private readonly IOutputWriter _output;

    /// <summary>Creates the sink.</summary>
    /// <param name="feed">Writes the records to standard output.</param>
    /// <param name="output">The output writer of the command, in the format of the feed.</param>
    public FeedSink(WatchFeed feed, IOutputWriter output)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(output);

        _feed = feed;
        _output = output;
    }

    /// <inheritdoc/>
    public void Start() => _feed.Start();

    /// <inheritdoc/>
    public void Record(WatchRecord record) => _feed.Write(record);

    /// <inheritdoc/>
    public void Report(WatchNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);

        if (notice.Warning)
        {
            _output.Warning(notice.Text);
        }
        else
        {
            _output.Info(notice.Text);
        }
    }

    /// <inheritdoc/>
    public void Refresh(WatchState state, WatchSettings settings, DateTimeOffset now)
    {
    }

    /// <inheritdoc/>
    public void Stop() => _feed.TryFlush();
}
