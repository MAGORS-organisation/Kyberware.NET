using Microsoft.AspNetCore.Diagnostics;

using Npgsql;

namespace Kyberware.Control.Infrastructure;

/// <summary>
/// Turns the refusal of PostgreSQL to store the character U+0000 into a <c>400</c>. JSON permits this character in a
/// text, PostgreSQL does not, and the request is wrong and not the server.
/// </summary>
public sealed class RefusedTextExceptionHandler : IExceptionHandler
{
    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);

        PostgresException? refusal = exception as PostgresException ?? exception.InnerException as PostgresException;

        if (refusal?.SqlState is not (PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter))
        {
            return false;
        }

        await KyberwareProblem
            .Validation(BodyErrors.Body, "A text has the character U+0000, which is not permitted.")
            .ExecuteAsync(httpContext);

        return true;
    }
}
