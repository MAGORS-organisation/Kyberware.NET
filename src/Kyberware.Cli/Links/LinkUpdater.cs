using System.Globalization;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Links;

/// <summary>
/// Writes a link: <c>PATCH /api/v1/links/{id}</c> and <c>POST /api/v1/links/{id}/archive</c>, each with
/// a fresh idempotency key, after <see cref="LinkGuards.EnsureWritable"/>.
/// </summary>
/// <remarks>
/// <para>
/// A 409 <c>write-conflict</c> means the server's read/write window met a concurrent change. When
/// asked to, the write is tried once more: the link is read again, the body rebuilt from it and sent
/// with a new key.
/// </para>
/// <para>
/// A read-modify-write (a value computed from the current link, such as merged tags or edited rules)
/// compares the version the server answers with the version it started from: every write adds exactly
/// one, so a larger jump means someone else wrote in between, and a warning says so.
/// </para>
/// </remarks>
internal static class LinkUpdater
{
    /// <summary>Patches a link.</summary>
    /// <param name="context">The context of the invocation, for the version warning.</param>
    /// <param name="api">The API client.</param>
    /// <param name="current">The link as resolved.</param>
    /// <param name="build">
    /// Builds the request body from a link: called with <paramref name="current"/>, and again with the
    /// link read anew after a write conflict. It may throw a <see cref="CliException"/>.
    /// </param>
    /// <param name="readModifyWrite">Whether the body holds values computed from the link, which turns the version check on.</param>
    /// <param name="retryOnConflict">Whether a write conflict is retried once.</param>
    /// <param name="reference">The reference hints repeat (<see cref="LinkDisplay.HintReference(ResolvedLink)"/>).</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link the body was built from and the link the server returned.</returns>
    /// <exception cref="CliException">
    /// The link is quarantined, or the server kept a value that the body removes (exit code <see cref="ExitCodes.ServerError"/>).
    /// </exception>
    /// <exception cref="KyberwareApiException">The server refused the write.</exception>
    public static async Task<LinkUpdate> PatchAsync(
        CliContext context,
        KyberwareApiClient api,
        LinkResponse current,
        Func<LinkResponse, UpdateLinkRequest> build,
        bool readModifyWrite,
        bool retryOnConflict,
        string reference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(reference);

        LinkGuards.EnsureWritable(current);
        LinkResponse before = current;
        LinkResponse after;
        try
        {
            after = await SendPatchAsync(api, before, build(before), cancellationToken);
        }
        catch (KyberwareApiException ex) when (retryOnConflict && IsWriteConflict(ex))
        {
            before = await api.GetAsync<LinkResponse>(LinkApi.Link(current.Id), null, cancellationToken);
            LinkGuards.EnsureWritable(before);
            after = await SendPatchAsync(api, before, build(before), cancellationToken);
        }

        if (readModifyWrite)
        {
            WarnIfChangedMeanwhile(context, before, after, reference);
        }

        return new LinkUpdate(before, after);
    }

    /// <summary>
    /// Archives a link (switches it off). A write conflict is tried once more after reading the link
    /// again; when that read shows the link already archived, nothing more is sent.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="api">The API client.</param>
    /// <param name="current">The link as resolved; the caller has checked that it is not archived yet.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The link before and after.</returns>
    /// <exception cref="CliException">The link is quarantined.</exception>
    /// <exception cref="KyberwareApiException">The server refused the archive.</exception>
    public static async Task<LinkUpdate> ArchiveAsync(
        CliContext context,
        KyberwareApiClient api,
        LinkResponse current,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(current);

        LinkGuards.EnsureWritable(current);
        try
        {
            LinkResponse archived = await SendArchiveAsync(api, current, cancellationToken);
            return new LinkUpdate(current, archived);
        }
        catch (KyberwareApiException ex) when (IsWriteConflict(ex))
        {
            LinkResponse fresh = await api.GetAsync<LinkResponse>(LinkApi.Link(current.Id), null, cancellationToken);
            LinkGuards.EnsureWritable(fresh);
            if (!fresh.IsActive)
            {
                // Someone else archived it meanwhile; archiving again would only add a revision.
                return new LinkUpdate(fresh, fresh);
            }

            LinkResponse archived = await SendArchiveAsync(api, fresh, cancellationToken);
            return new LinkUpdate(fresh, archived);
        }
    }

    /// <summary>Whether a refusal is a 409 <c>write-conflict</c>.</summary>
    /// <param name="exception">The refusal.</param>
    /// <returns><see langword="true"/> for a write conflict.</returns>
    public static bool IsWriteConflict(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.StatusCode == 409
            && string.Equals(exception.Problem?.Type, ProblemCodes.WriteConflict, StringComparison.Ordinal);
    }

    /// <summary>
    /// The warning for a read-modify-write whose answer is more than one version past the link it was
    /// built from: <c>The link changed on the server while this command ran (version &lt;before&gt; →
    /// &lt;after&gt;). Check that nothing was overwritten with `kyberware links versions &lt;ref&gt;`.</c>
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="before">The link the body was built from.</param>
    /// <param name="after">The link the server returned.</param>
    /// <param name="reference">The reference hints repeat.</param>
    internal static void WarnIfChangedMeanwhile(CliContext context, LinkResponse before, LinkResponse after, string reference)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        if (after.Version > before.Version + 1)
        {
            context.Output.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"The link changed on the server while this command ran (version {before.Version} → {after.Version}). Check that nothing was overwritten with `kyberware links versions {reference}`."));
        }
    }

    /// <summary>Sends one <c>PATCH</c> with a fresh idempotency key.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="link">The link.</param>
    /// <param name="body">The request body.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The link as the server returned it.</returns>
    /// <exception cref="CliException">The server kept a value that the body removes.</exception>
    private static async Task<LinkResponse> SendPatchAsync(
        KyberwareApiClient api,
        LinkResponse link,
        UpdateLinkRequest body,
        CancellationToken cancellationToken)
    {
        LinkResponse after = await api.SendAsync<UpdateLinkRequest, LinkResponse>(
            HttpMethod.Patch,
            LinkApi.Link(link.Id),
            body,
            IdempotencyKeys.New(),
            cancellationToken);

        // For a server from before 1.0.0-b1, null means "no change". Such a server can answer this request also when a new one
        // answered the request before it: during an update both of them work.
        string? kept = body.StartsAt is { IsGiven: true, Value: null } && after.StartsAt is not null ? "start time"
            : body.ExpiresAt is { IsGiven: true, Value: null } && after.ExpiresAt is not null ? "expiry"
            : body.CampaignId is { IsGiven: true, Value: null } && after.CampaignId is not null ? "template"
            : null;

        return kept is null
            ? after
            : throw new CliException(
                "The server did not remove the " + kept + " of this link.",
                ExitCodes.ServerError,
                KyberwareApiClient.OldServerHint);
    }

    /// <summary>Sends one archive request, without a body, with a fresh idempotency key.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="link">The link.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The link as the server returned it.</returns>
    private static Task<LinkResponse> SendArchiveAsync(KyberwareApiClient api, LinkResponse link, CancellationToken cancellationToken) =>
        api.SendAsync<LinkResponse>(HttpMethod.Post, LinkApi.Archive(link.Id), IdempotencyKeys.New(), cancellationToken);
}
