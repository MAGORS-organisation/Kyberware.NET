using System.Diagnostics.CodeAnalysis;

using Kyberware.Control.Identity;

using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Analytics;

/// <summary>Writes the file of an export to the answer.</summary>
/// <param name="body">The body of the answer.</param>
/// <param name="check">Checks the credential of the request again. When it is not valid anymore, the export ends.</param>
/// <param name="cancellationToken">Cancellation token. It ends also when the control plane ends the export.</param>
/// <returns>A task that completes when the file is complete.</returns>
internal delegate Task ExportWriter(Stream body, Func<CancellationToken, Task> check, CancellationToken cancellationToken);

/// <summary>The answer of an export: a file that goes to the client while the control plane writes it.</summary>
/// <remarks>
/// An export keeps a place that other tenants need too, and the archive also a database connection. The client decides how fast
/// it reads. So the control plane ends an export that takes too long, one whose client is too slow (<see cref="PacedBody"/>),
/// and one whose credential is not valid anymore. The connection to the client then breaks, also after an error, so that the
/// client does not take a part of the file for the complete one.
/// </remarks>
internal static partial class ExportAnswer
{
    /// <summary>The longest time between two checks of the credential.</summary>
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>Makes the answer. It keeps the place of the export until its end.</summary>
    /// <param name="context">The request.</param>
    /// <param name="place">The place of the export.</param>
    /// <param name="longest">The longest time for the file.</param>
    /// <param name="credentials">Says if the credential of the request is still valid. Nothing else uses its database context
    /// while the file is written.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="write">Writes the file.</param>
    /// <param name="contentType">The media type.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <returns>The answer.</returns>
    internal static IResult Create(
        HttpContext context,
        IDisposable place,
        TimeSpan longest,
        LiveCredential credentials,
        TimeProvider timeProvider,
        ExportWriter write,
        string contentType,
        string fileName) =>
        TypedResults.Stream(
            async body =>
            {
                using (place)
                {
                    using Run run = new(context, credentials, timeProvider, fileName);
                    await run.WriteAsync(body, longest, write);
                }
            },
            contentType,
            fileName);

    [LoggerMessage(EventId = 6210, Level = LogLevel.Warning, Message = "The control plane ended the export {FileName}: {Reason}.")]
    private static partial void LogEnd(ILogger logger, string fileName, string reason, Exception? exception);

    private sealed class Run(HttpContext context, LiveCredential credentials, TimeProvider timeProvider, string fileName) : IDisposable
    {
        private readonly ILogger _logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ExportAnswer));
        private readonly CancellationTokenSource _end = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        private readonly SemaphoreSlim _oneCheck = new(1, 1);
        private int _isEnded;

        public void Dispose()
        {
            _end.Dispose();
            _oneCheck.Dispose();
        }

        internal async Task WriteAsync(Stream body, TimeSpan longest, ExportWriter write)
        {
            await using ITimer alarm = timeProvider.CreateTimer(
                _ => End(string.Create(CultureInfo.InvariantCulture, $"it was not complete after {longest.TotalMinutes} minutes")),
                null,
                longest,
                Timeout.InfiniteTimeSpan);
            await using PacedBody paced = new(body, timeProvider, () => End("the client takes the file too slowly"));
            using CancellationTokenSource written = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            Task checks = CheckAgainAndAgainAsync(written.Token);

            try
            {
                await write(paced, CheckAsync, _end.Token);
            }
            catch (Exception exception) when (context.Response.HasStarted && !_end.IsCancellationRequested)
            {
                End("an error occurred", exception);
                throw;
            }
            finally
            {
                await written.CancelAsync();
                await checks;
            }
        }

        private async Task CheckAsync(CancellationToken cancellationToken)
        {
            await _oneCheck.WaitAsync(cancellationToken);

            try
            {
                if (!await credentials.IsValidAsync(context, cancellationToken))
                {
                    End("its credential is not valid anymore");
                }
            }
            finally
            {
                _ = _oneCheck.Release();
            }

            _end.Token.ThrowIfCancellationRequested();
        }

        [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Without an answer, nobody knows if the credential is valid.")]
        private async Task CheckAgainAndAgainAsync(CancellationToken cancellationToken)
        {
            try
            {
                using PeriodicTimer timer = new(CheckInterval, timeProvider);

                while (await timer.WaitForNextTickAsync(cancellationToken))
                {
                    await CheckAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // The export ended.
            }
            catch (Exception exception)
            {
                End("the check of its credential failed", exception);
            }
        }

        private void End(string reason, Exception? exception = null)
        {
            if (Interlocked.Exchange(ref _isEnded, 1) == 0)
            {
                LogEnd(_logger, fileName, reason, exception);
                context.Abort();
                _ = _end.CancelAsync();
            }
        }
    }
}
