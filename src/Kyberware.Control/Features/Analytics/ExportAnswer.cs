using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Analytics;

/// <summary>The answer of an export: a file that goes to the client while the control plane writes it.</summary>
internal static partial class ExportAnswer
{
    /// <summary>Makes the answer. It keeps the place of the export until its end.</summary>
    /// <param name="context">The request.</param>
    /// <param name="place">The place of the export.</param>
    /// <param name="longest">
    /// The longest time for the file. A client decides how fast it reads, so without an end it could keep the place, and the
    /// database connection of the archive, as long as it wants. Then the connection to the client breaks, so that the client
    /// does not take a part of the file for the complete one.
    /// </param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="write">Writes the file.</param>
    /// <param name="contentType">The media type.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <returns>The answer.</returns>
    internal static IResult Create(
        HttpContext context,
        IDisposable place,
        TimeSpan longest,
        TimeProvider timeProvider,
        Func<Stream, CancellationToken, Task> write,
        string contentType,
        string fileName) =>
        TypedResults.Stream(
            async body =>
            {
                using (place)
                {
                    using CancellationTokenSource end = new(longest, timeProvider);
                    await using CancellationTokenRegistration abort = end.Token.Register(() =>
                    {
                        LogTooSlow(
                            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ExportAnswer)),
                            fileName,
                            longest.TotalMinutes);
                        context.Abort();
                    });

                    await write(body, context.RequestAborted);
                }
            },
            contentType,
            fileName);

    [LoggerMessage(
        EventId = 6210,
        Level = LogLevel.Warning,
        Message = "The export {FileName} was not complete after {Minutes} minutes, so the control plane ended it. "
                  + "The client probably reads too slowly.")]
    private static partial void LogTooSlow(ILogger logger, string fileName, double minutes);
}
