using Kyberware.Domain.Contracts;

using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Builds the RFC 9457 problem documents the control plane answers with.
/// </summary>
/// <remarks>
/// <para>
/// Every failure leaves through here so that the <c>type</c> member is always one of the stable
/// identifiers in <see cref="ProblemCodes"/> and never an ad hoc string. Integrators branch on
/// that member, which makes it API surface.
/// </para>
/// <para>
/// The document is written through <see cref="IProblemDetailsService"/> when the host registered
/// one, so a deployment that customises problem documents once — adding a trace identifier, a
/// support contact — customises them everywhere, including here. When no service is registered the
/// result falls back to writing the same document directly, because an error path that depends on
/// optional configuration is an error path that fails when it is needed most.
/// </para>
/// </remarks>
internal static class KyberwareProblemResults
{
    /// <summary>Answers 400 with a validation problem.</summary>
    /// <param name="detail">What was wrong, in terms the caller can act on.</param>
    /// <param name="errors">Per field messages, published as the <c>errors</c> extension.</param>
    /// <returns>The result.</returns>
    internal static IResult ValidationFailed(
        string detail,
        IReadOnlyDictionary<string, string[]> errors) => KyberwareProblem.Validation(errors, detail);

    /// <summary>Answers 401 when no usable credential established a tenant.</summary>
    /// <param name="detail">What the caller has to supply.</param>
    /// <returns>The result.</returns>
    internal static IResult Unauthorized(string detail) => Create(
        StatusCodes.Status401Unauthorized,
        ProblemCodes.Unauthorized,
        "The request carries no usable credential.",
        detail);

    /// <summary>
    /// Answers 404. Also the answer for a resource that belongs to another tenant: a 403 there
    /// would confirm that the identifier exists, which is exactly the disclosure
    /// to avoid.
    /// </summary>
    /// <param name="detail">What was not found, without echoing anything the caller did not send.</param>
    /// <returns>The result.</returns>
    internal static IResult NotFound(string detail) => Create(
        StatusCodes.Status404NotFound,
        ProblemCodes.NotFound,
        "The resource does not exist.",
        detail);

    /// <summary>Answers 409 when a request conflicts with the current state of the resource.</summary>
    /// <param name="type">One of the identifiers on <see cref="ProblemCodes"/>.</param>
    /// <param name="detail">What conflicts.</param>
    /// <returns>The result.</returns>
    internal static IResult Conflict(string type, string detail) => Create(
        StatusCodes.Status409Conflict,
        type,
        "The request conflicts with the current state.",
        detail);

    /// <summary>Answers 503 when a dependency the request needs is unavailable.</summary>
    /// <param name="detail">Which dependency failed, without leaking connection details.</param>
    /// <returns>The result.</returns>
    internal static IResult DependencyUnavailable(string detail) => Create(
        StatusCodes.Status503ServiceUnavailable,
        ProblemCodes.DependencyUnavailable,
        "A dependency of this operation is unavailable.",
        detail);

    /// <summary>Builds a problem document with an explicit status and type.</summary>
    /// <param name="status">HTTP status code.</param>
    /// <param name="type">Problem type identifier, from <see cref="ProblemCodes"/>.</param>
    /// <param name="title">Short, stable, human readable summary.</param>
    /// <param name="detail">Explanation of this occurrence.</param>
    /// <param name="extensions">Extra members, or <see langword="null"/>.</param>
    /// <returns>The result.</returns>
    internal static IResult Create(
        int status,
        string type,
        string title,
        string? detail = null,
        IDictionary<string, object?>? extensions = null)
    {
        return KyberwareProblem.Create(status, type, title, detail, extensions?.AsReadOnly());
    }
}
