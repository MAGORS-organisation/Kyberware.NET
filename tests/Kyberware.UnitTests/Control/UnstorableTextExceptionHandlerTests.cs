using System.Text.Json;

using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>PostgreSQL cannot store U+0000. The request is wrong then and not the server, so the answer is 400.</summary>
public sealed class UnstorableTextExceptionHandlerTests
{
    [Theory]
    [InlineData("22021")] // character_not_in_repertoire: in a text
    [InlineData("22P05")] // untranslatable_character: in a JSON document
    public async Task ATextThatPostgresCannotStore_IsAValidationProblem(string sqlState)
    {
        Exception stored = new DbUpdateException("An error occurred while saving the entity changes.", Refused(sqlState));
        DefaultHttpContext http = new()
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            Response = { Body = new MemoryStream() },
        };

        Assert.True(await new UnstorableTextExceptionHandler().TryHandleAsync(http, stored, TestContext.Current.CancellationToken));

        Assert.Equal(StatusCodes.Status400BadRequest, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        using JsonDocument problem = await JsonDocument.ParseAsync(
            http.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.Contains("U+0000", problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("23505")] // unique_violation
    [InlineData("22P02")] // invalid_text_representation
    [InlineData("57P01")] // admin_shutdown
    public void AnotherAnswerOfTheServer_IsNotAboutTheText(string sqlState) =>
        Assert.False(UnstorableTextExceptionHandler.IsUnstorableText(Refused(sqlState)));

    [Fact]
    public async Task AnythingElse_IsLeftToTheOtherHandlers()
    {
        DefaultHttpContext http = new();

        Assert.False(await new UnstorableTextExceptionHandler().TryHandleAsync(
            http, new InvalidOperationException("bug"), TestContext.Current.CancellationToken));
        Assert.False(UnstorableTextExceptionHandler.IsUnstorableText(new NpgsqlException("connection reset")));
        Assert.Equal(StatusCodes.Status200OK, http.Response.StatusCode);
    }

    private static PostgresException Refused(string sqlState) => new("refused", "ERROR", "ERROR", sqlState);
}
