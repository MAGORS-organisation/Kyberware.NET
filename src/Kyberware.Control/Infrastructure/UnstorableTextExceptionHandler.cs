using Microsoft.AspNetCore.Diagnostics;

using Npgsql;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Turns a text that PostgreSQL cannot store into a <c>400</c> problem document.
/// </summary>
/// <remarks>
/// PostgreSQL has no character U+0000, and JSON can carry it as <c>\u0000</c>. The request is wrong and not the server,
/// so a <c>500</c> would be the wrong answer: an SDK repeats a request after it, and its queue would never move on. A
/// field with a rule of its own names itself in the answer (<c>DisplayName</c>). This is the answer for each other text.
/// </remarks>
public sealed class UnstorableTextExceptionHandler : IExceptionHandler
{
    /// <summary>What the answer says about the text.</summary>
    internal const string Detail = "A text has the character U+0000, which cannot be stored.";

    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        if (!IsUnstorableText(exception))
        {
            return false;
        }

        await KyberwareProblem.Create(
                StatusCodes.Status400BadRequest,
                ProblemCodes.ValidationFailed,
                "The request failed validation.",
                Detail)
            .ExecuteAsync(httpContext);

        return true;
    }

    /// <summary>Whether PostgreSQL refused a text for its characters.</summary>
    /// <param name="exception">The exception, at any depth of wrapping.</param>
    /// <returns><see langword="true"/> for U+0000 in a text, or in a JSON document.</returns>
    internal static bool IsUnstorableText(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return postgres.SqlState is PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter;
            }
        }

        return false;
    }
}
