using System.Text.Json;

namespace Kyberware.Cli.Credentials.Oidc;

/// <summary>
/// The answer of the identity provider to a form <c>POST</c> (token, device authorization): a 2xx answer with its
/// JSON object, or an error answer with a JSON <c>error</c> (RFC 6749 §5.2), or a 401 without one, which counts as
/// <c>invalid_client</c>.
/// </summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Body">The JSON object of the answer, or <see langword="null"/> for a 401 without one.</param>
/// <remarks><see cref="ToString"/> leaves the body out: a token answer carries tokens.</remarks>
internal sealed record OidcFormAnswer(int Status, JsonElement? Body)
{
    /// <summary>The error code a 401 without a JSON error stands for.</summary>
    public const string InvalidClient = "invalid_client";

    /// <summary>Whether the status is 2xx.</summary>
    public bool IsSuccess => Status is >= 200 and < 300;

    /// <summary>
    /// The error code of an error answer: the body's <c>error</c>, else <c>invalid_client</c> for a 401;
    /// <see langword="null"/> for a 2xx answer.
    /// </summary>
    public string? Error =>
        IsSuccess ? null
        : Body is { } body && OidcJson.String(body, "error") is { Length: > 0 } error ? error
        : Status == 401 ? InvalidClient
        : null;

    /// <summary>The body's <c>error_description</c>, or <see langword="null"/>.</summary>
    public string? ErrorDescription => Body is { } body ? OidcJson.String(body, "error_description") : null;

    /// <summary>Describes the answer without its body.</summary>
    /// <returns>The status and the error code.</returns>
    public override string ToString() =>
        "OidcFormAnswer { Status = " + Status.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ", Error = " + (Error ?? "none") + " }";
}
