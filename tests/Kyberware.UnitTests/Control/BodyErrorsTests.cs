using System.Text.Json;

using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// What a client reads about a body that the control plane cannot read. The errors come from the real JSON reader with
/// the real options, so a new version of .NET that changes its texts fails here.
/// </summary>
public sealed class BodyErrorsTests
{
    private const string Required = """ "domain_id": "0198c6f0-0000-7000-8000-000000000001", "target_url": "https://example.com" """;

    private const string UnknownMember = "This member does not exist. The names of all members are in snake_case.";
    private const string Twice = "This member is in the body more than once.";
    private const string WrongValue = "The value does not have the correct type or form.";
    private const string NoAction = "The value must be one of: web, app_or_store, store_only, app_only, block.";
    private const string NoJson = "The body is not valid JSON.";

    [Theory]
    [InlineData("{" + Required + """, "domainId": 1}""", "domainId", UnknownMember)]
    [InlineData("{" + Required + """, "a b": 1}""", "['a b']", UnknownMember)]
    [InlineData("{" + Required + """, "routing_rules": [{"id": "a", "when": {"plattform": ["ios"]}}]}""", "routing_rules[0].when.plattform", UnknownMember)]
    [InlineData("{" + Required + """, "slug": "a", "slug": "b"}""", "slug", Twice)]
    [InlineData("{" + Required + """, "utm": {"source": "a", "source": "b"}}""", "utm.source", Twice)]
    [InlineData("{" + Required + """, "tags": "a"}""", "tags", WrongValue)]
    [InlineData("{" + Required + """, "is_active": null}""", "is_active", WrongValue)]
    [InlineData("{" + Required + """, "title": "\ud800"}""", "title", WrongValue)]
    [InlineData("{" + Required + """, "routing_rules": [{"id": "a", "then": {"action": 1}}]}""", "routing_rules[0].then.action", NoAction)]
    [InlineData("{" + Required + """, "routing_rules": [{"id": "a", "then": {"action": "Web"}}]}""", "routing_rules[0].then.action", NoAction)]
    [InlineData("{" + Required + """, "starts_at": "2026-12-24T18:00:00"}""", "starts_at", Rfc3339.Expected)]
    [InlineData("{" + Required + """, "starts_at": 5}""", "starts_at", Rfc3339.Expected)]
    [InlineData("[]", "body", WrongValue)]
    [InlineData("{", "body", NoJson)]
    [InlineData("{" + Required + "} {}", "body", NoJson)]
    [InlineData("{" + Required + ",}", "body", NoJson)]
    public void AnUnreadableBody_NamesTheMember(string body, string member, string sentence)
    {
        JsonException exception = Read(body);

        KeyValuePair<string, string[]> error = Assert.Single(BodyErrors.From(DocumentOf(exception)));

        Assert.Equal(member, error.Key);
        Assert.Equal([sentence], error.Value);
        Assert.Equal(member + ": " + sentence, BodyErrors.Describe(exception));
    }

    [Theory]
    [InlineData("""{"slug": "a"}""", "domain_id", "target_url")]
    [InlineData("{" + Required + """, "routing_rules": [{}]}""", "routing_rules[0].id", "routing_rules[0].then")]
    public void EachMissingMember_IsNamed(string body, params string[] members)
    {
        JsonException exception = Read(body);
        Dictionary<string, string[]> errors = BodyErrors.From(DocumentOf(exception));

        Assert.Equal(members, errors.Keys);
        Assert.All(errors.Values, sentences => Assert.Equal(["This member is required."], sentences));
        Assert.Equal(string.Join(' ', members.Select(member => member + ": This member is required.")), BodyErrors.Describe(exception));
    }

    [Theory]
    [InlineData("Kyberware.Domain.Contracts.CreateLinkRequest cannot be read.")]
    [InlineData("JSON deserialization for type 'Kyberware.Domain.Contracts.CreateLinkRequest' needs more members.")]
    [InlineData("A new text: 'Kyberware.Domain.Contracts.CreateLinkRequest'")]
    public void AnUnknownTextOfTheFramework_DoesNotReachTheClient(string text)
    {
        JsonException exception = new(text, "$.utm", null, null);

        KeyValuePair<string, string[]> error = Assert.Single(BodyErrors.From(DocumentOf(exception)));

        Assert.Equal("utm", error.Key);
        Assert.Equal([NoJson], error.Value);
        Assert.Equal("utm: " + NoJson, BodyErrors.Describe(exception));
    }

    [Fact]
    public void ANameOfTheClient_DoesNotDecideTheSentence()
    {
        // The text of the framework has the name of the member. The name must not look like a different error.
        JsonException exception = Read(
            "{" + Required + """, "was missing required properties including: 'secret'": 1}""");

        KeyValuePair<string, string[]> error = Assert.Single(BodyErrors.From(DocumentOf(exception)));

        Assert.Equal([UnknownMember], error.Value);
    }

    [Fact]
    public void ADocumentWithoutErrors_IsAboutTheBody()
    {
        // The framework answers so for an empty body and for the text null.
        KeyValuePair<string, string[]> error = Assert.Single(BodyErrors.From(new ProblemDetails { Status = 400 }));

        Assert.Equal("body", error.Key);
        Assert.Equal(["The route needs a JSON object as the body."], error.Value);
    }

    private static JsonException Read(string body) =>
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<CreateLinkRequest>(body, ControlCore.Json));

    /// <summary>The document that the framework makes from an exception of the JSON reader.</summary>
    private static HttpValidationProblemDetails DocumentOf(JsonException exception) => new(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [exception.Path ?? "$"] = [exception.Message] });
}
