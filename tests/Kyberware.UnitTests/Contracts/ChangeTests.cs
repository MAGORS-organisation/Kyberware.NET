using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Serialization;
using Kyberware.UnitTests.Control;

using Xunit;

namespace Kyberware.UnitTests.Contracts;

/// <summary>
/// A member of a <c>PATCH</c> body is absent, <c>null</c> or a value. The three must stay different on their way through
/// the CLI client, the HTTP pipeline and generated JSON metadata.
/// </summary>
public sealed partial class ChangeTests
{
    /// <summary>The options that read and write such a body, by name.</summary>
    private static readonly Dictionary<string, JsonSerializerOptions> Formats = new(StringComparer.Ordinal)
    {
        ["the shared wire format"] = KyberwareJson.Default,
        ["the HTTP pipeline"] = ControlCore.Json,
        ["generated metadata"] = new(JsonSerializerDefaults.General)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = BodyContext.Default.WithAddedModifier(Change.UseValues),
        },
    };

    /// <summary>The names of the options.</summary>
    public static TheoryData<string> FormatNames => [.. Formats.Keys];

    [Theory]
    [MemberData(nameof(FormatNames))]
    public void AnAbsentMember_IsNotGiven(string format)
    {
        Body body = JsonSerializer.Deserialize<Body>("{}", Formats[format])!;

        Assert.Equal(new Body(), body);
        Assert.False(body.Name.IsGiven);
        Assert.False(body.ExpiresAt.IsGiven);
        Assert.Equal("{}", JsonSerializer.Serialize(body, Formats[format]));
    }

    [Theory]
    [MemberData(nameof(FormatNames))]
    public void Null_IsGiven_AndClears(string format)
    {
        const string json = """{"title":null,"expires_at":null,"campaign_id":null,"tags":null,"og":null}""";

        Body body = JsonSerializer.Deserialize<Body>(json, Formats[format])!;

        Assert.True(body.Title is { IsGiven: true, Value: null });
        Assert.True(body.ExpiresAt is { IsGiven: true, Value: null });
        Assert.True(body.CampaignId is { IsGiven: true, Value: null });
        Assert.True(body.Tags is { IsGiven: true, Value: null });
        Assert.True(body.Og is { IsGiven: true, Value: null });
        Assert.Null(body.Title.Or("stored"));
        Assert.Null(body.CampaignId.Or(Guid.NewGuid()));

        // A serializer that omits null must not omit this one, or the other side would find an absent member.
        Assert.Equal(json, JsonSerializer.Serialize(body, Formats[format]));
    }

    [Theory]
    [MemberData(nameof(FormatNames))]
    public void AValue_ReplacesTheStoredOne(string format)
    {
        const string json =
            """
            {"name":"Autumn","title":"","is_active":false,"expires_at":"2026-12-24T18:00:00+00:00","tags":["a"],"og":{"title":"Sale"}}
            """;

        Body body = JsonSerializer.Deserialize<Body>(json, Formats[format])!;

        Assert.Equal(Change.To("Autumn"), body.Name);
        Assert.Equal("Autumn", body.Name.Or("stored"));
        Assert.Equal(string.Empty, body.Title.Or("stored"));
        Assert.True(body.IsActive.IsGiven);
        Assert.False(body.IsActive.Or(true));
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero), body.ExpiresAt.Or(null));
        Assert.Equal(["a"], body.Tags.Value);
        Assert.Equal("Sale", body.Og.Value?.Title);
        Assert.Equal(json, JsonSerializer.Serialize(body, Formats[format]));
    }

    [Theory]
    [MemberData(nameof(FormatNames))]
    public void AnError_NamesTheMember(string format)
    {
        Assert.Equal("$.expires_at", PathOf("""{"expires_at":"tomorrow"}""", Formats[format]));
        Assert.Equal("$.is_active", PathOf("""{"is_active":"yes"}""", Formats[format]));
        Assert.Equal("$.tags[1]", PathOf("""{"tags":["a",1]}""", Formats[format]));
        Assert.Equal("$.og.title", PathOf("""{"og":{"title":1}}""", Formats[format]));
    }

    [Theory]
    [MemberData(nameof(FormatNames))]
    public void Null_ForAMemberThatMustHaveAValue_IsRefusedWithItsName(string format)
    {
        Assert.Equal("$.name", PathOf("""{"title":null,"name":null}""", Formats[format]));
        Assert.Equal("$.is_active", PathOf("""{"is_active":null}""", Formats[format]));
    }

    [Fact]
    public void AClient_ReadsWhyNullIsRefused()
    {
        JsonException exception = Assert.ThrowsAny<JsonException>(
            () => JsonSerializer.Deserialize<Body>("""{"name":null}""", ControlCore.Json));

        Assert.Equal("name: The value cannot be null. Leave the member out if it must not change.", BodyErrors.Describe(exception));
    }

    [Fact]
    public void AMemberThatNobodySets_ChangesNothing()
    {
        Guid stored = Guid.NewGuid();

        Assert.Equal(default, Change.IfNotNull<string>(null));
        Assert.Equal("stored", Change.IfNotNull<string>(null).Or("stored"));
        Assert.Equal(stored, new Body().CampaignId.Or(stored));
        Assert.True(new Body().IsActive.Or(true));
        Assert.Equal(Change.To<string?>("new"), Change.IfNotNull("new"));
    }

    [Fact]
    public void TheGivenMembers_HaveTheNamesOfTheBody_AlsoWhenTheyAreCleared()
    {
        Body body = JsonSerializer.Deserialize<Body>("""{"tags":null,"is_active":false,"expires_at":null,"title":""}""", ControlCore.Json)!;

        Assert.Equal(["title", "is_active", "expires_at", "tags"], Change.GivenMembers(body));
        Assert.Empty(Change.GivenMembers(new Body()));

        // A note about the change is no member of the resource.
        Assert.Equal(["title"], Change.GivenMembers(new UpdateLinkRequest { Title = Change.To<string?>("New"), ChangeNote = "Why" }));
    }

    private static string? PathOf(string json, JsonSerializerOptions options) =>
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Body>(json, options)).Path;

    /// <summary>One member of each kind that the bodies of the management API have.</summary>
    internal sealed record Body
    {
        public Change<string> Name { get; init; }

        public Change<string?> Title { get; init; }

        public Change<bool> IsActive { get; init; }

        public Change<DateTimeOffset?> ExpiresAt { get; init; }

        public Change<Guid?> CampaignId { get; init; }

        public Change<IReadOnlyList<string>?> Tags { get; init; }

        public Change<OgMeta?> Og { get; init; }
    }

    [JsonSerializable(typeof(Body))]
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
    private sealed partial class BodyContext : JsonSerializerContext;
}
