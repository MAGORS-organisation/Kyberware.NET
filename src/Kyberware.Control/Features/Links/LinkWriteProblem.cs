using Kyberware.Control.Infrastructure;

namespace Kyberware.Control.Features.Links;

/// <summary>
/// Renders a <see cref="LinkWriteOutcome"/> as an RFC 9457 problem document, or as one line of a
/// bulk result.
/// </summary>
/// <remarks>
/// The two renderings share one source so that a rule cannot be reported differently depending on
/// which endpoint hit it. An integrator who learns that a missing default rule is
/// <see cref="ProblemCodes.MissingDefaultRule"/> on the single-link route finds the same identifier
/// in the <c>error</c> member of a failed bulk line.
/// </remarks>
internal static class LinkWriteProblem
{
    /// <summary>The most field messages one bulk line lists in its detail.</summary>
    internal const int MaxBulkFieldErrors = 10;

    /// <summary>What <see cref="LinkWriteError.Quarantined"/> tells the tenant of the link.</summary>
    internal const string QuarantinedDetail =
        "The link was withdrawn after an abuse report or a failed safety check. It cannot be changed, archived or "
        + "deleted until an operator of this instance releases it.";

    /// <summary>Maps a failure onto its stable problem type.</summary>
    /// <param name="error">The failure.</param>
    /// <returns>One of the identifiers on <see cref="ProblemCodes"/>.</returns>
    internal static string TypeOf(LinkWriteError error) => error switch
    {
        LinkWriteError.SlugInvalid => ProblemCodes.SlugInvalid,
        LinkWriteError.SlugTaken => ProblemCodes.SlugTaken,
        LinkWriteError.UnsafeTarget => ProblemCodes.UnsafeTarget,
        LinkWriteError.MissingDefaultRule => ProblemCodes.MissingDefaultRule,
        LinkWriteError.InvalidRoutingRules => ProblemCodes.InvalidRoutingRules,
        LinkWriteError.DomainNotFound => ProblemCodes.Base + "not-found",
        LinkWriteError.LinkNotFound => ProblemCodes.Base + "not-found",
        LinkWriteError.Conflict => ProblemCodes.WriteConflict,
        LinkWriteError.TooLarge => ProblemCodes.LinkTooLarge,
        LinkWriteError.Quarantined => ProblemCodes.LinkQuarantined,
        LinkWriteError.Validation => ProblemCodes.ValidationFailed,
        LinkWriteError.None => ProblemCodes.ValidationFailed,
        _ => ProblemCodes.ValidationFailed,
    };

    /// <summary>Renders a failure as a problem document.</summary>
    /// <param name="outcome">The failed outcome.</param>
    /// <returns>The result to return from the endpoint.</returns>
    internal static IResult ToResult(LinkWriteOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        string detail = outcome.Detail ?? "The link could not be written.";

        return outcome.Error switch
        {
            // A resource of another tenant is filtered out of the queryable before any handler sees
            // it, so it arrives here as an ordinary miss and leaves as 404 — never 403.
            LinkWriteError.DomainNotFound or LinkWriteError.LinkNotFound => KyberwareProblem.NotFound(detail),

            LinkWriteError.SlugTaken => KyberwareProblem.Conflict(
                ProblemCodes.SlugTaken,
                "The slug is already in use.",
                detail),
            LinkWriteError.Conflict => KyberwareProblem.Conflict(
                ProblemCodes.WriteConflict,
                "The link changed since it was read.",
                detail),
            LinkWriteError.Quarantined => KyberwareProblem.Conflict(
                ProblemCodes.LinkQuarantined,
                "The link is quarantined.",
                detail),
            LinkWriteError.TooLarge => KyberwareProblem.Create(
                StatusCodes.Status422UnprocessableEntity,
                ProblemCodes.LinkTooLarge,
                "The link is too large for the resolve index.",
                detail),

            LinkWriteError.UnsafeTarget => KyberwareProblem.Create(
                StatusCodes.Status422UnprocessableEntity,
                ProblemCodes.UnsafeTarget,
                "The target URL was refused.",
                detail,
                Extensions(outcome)),

            LinkWriteError.MissingDefaultRule => KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.MissingDefaultRule,
                "The routing rule set has no default rule.",
                detail,
                Extensions(outcome)),

            LinkWriteError.InvalidRoutingRules => KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.InvalidRoutingRules,
                "The routing rules are invalid.",
                detail,
                Extensions(outcome)),

            LinkWriteError.SlugInvalid => KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.SlugInvalid,
                "The slug cannot be used.",
                detail,
                Extensions(outcome)),

            LinkWriteError.Validation or LinkWriteError.None => outcome.FieldErrors is null
                ? KyberwareProblem.Create(
                    StatusCodes.Status400BadRequest,
                    ProblemCodes.ValidationFailed,
                    "The request failed validation.",
                    detail)
                : KyberwareProblem.Validation(outcome.FieldErrors, detail),

            _ => KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.ValidationFailed,
                "The request failed validation.",
                detail),
        };
    }

    /// <summary>Renders a failure as one line of a bulk result.</summary>
    /// <param name="reference">The caller's correlation key for the line.</param>
    /// <param name="outcome">The failed outcome.</param>
    /// <returns>The line to write back.</returns>
    internal static BulkLinkResult ToBulkLine(string? reference, LinkWriteOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return new BulkLinkResult
        {
            Ref = reference,
            Ok = false,
            Error = TypeOf(outcome.Error),
            Detail = BulkDetail(outcome),
        };
    }

    /// <summary>The detail of a failed bulk line, with the field messages folded in.</summary>
    /// <param name="outcome">The failed outcome.</param>
    /// <returns>The detail, or <see langword="null"/> when the outcome carries none.</returns>
    /// <remarks>
    /// A bulk line has no <c>errors</c> member, so without the messages a row refused by the routing rule
    /// validator would say only that the rules are invalid, and the integrator would have to replay it
    /// against the single-link route to learn which rule. The fields are listed in ordinal order, so the
    /// same row always produces the same line, and at most <see cref="MaxBulkFieldErrors"/> messages are
    /// listed, so a row with hundreds of broken rules cannot turn its line into a copy of the request.
    /// </remarks>
    private static string? BulkDetail(LinkWriteOutcome outcome)
    {
        if (outcome.FieldErrors is not { Count: > 0 } fieldErrors)
        {
            return outcome.Detail;
        }

        List<string> messages = [];

        foreach (KeyValuePair<string, string[]> field in fieldErrors.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            foreach (string message in field.Value)
            {
                messages.Add(string.Concat(field.Key, ": ", message));
            }
        }

        if (messages.Count == 0)
        {
            return outcome.Detail;
        }

        string listed = string.Join("; ", messages.Take(MaxBulkFieldErrors));

        if (messages.Count > MaxBulkFieldErrors)
        {
            listed = string.Create(
                CultureInfo.InvariantCulture,
                $"{listed}; and {messages.Count - MaxBulkFieldErrors} more");
        }

        return string.IsNullOrEmpty(outcome.Detail) ? listed : string.Concat(outcome.Detail, " ", listed);
    }

    /// <summary>Wraps the field errors as the <c>errors</c> extension member.</summary>
    /// <param name="outcome">The failed outcome.</param>
    /// <returns>The extension members, or <see langword="null"/>.</returns>
    private static Dictionary<string, object?>? Extensions(LinkWriteOutcome outcome) =>
        outcome.FieldErrors is null
            ? null
            : new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [KyberwareProblem.ErrorsExtension] = outcome.FieldErrors,
            };
}
