using System.Buffers.Binary;

using Kyberware.Control.Features.Attribution;
using Kyberware.Domain.Contracts;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// An SDK that got no answer sends its events again, and the database stores an identifier only one time. So the same event has
/// the same identifier in each request, and two different events never have the same one.
/// </summary>
public sealed class EventIdentifierTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 28, 23, 59, 59, 999, TimeSpan.Zero);

    private static readonly SdkCaller Caller = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Guid.Parse("33333333-3333-3333-3333-333333333333"));

    private static readonly EventDto Purchase = new()
    {
        Type = "conversion",
        Name = "purchase",
        Value = 24.90m,
        Currency = "EUR",
        Ts = At,
        Properties = new Dictionary<string, string> { ["item"] = "1", ["shop"] = "2" },
    };

    /// <summary>A dictionary of Swift has a different order after each start of the app, and an old SDK can write the time in another way.</summary>
    [Fact]
    public void ARepeatedEvent_HasTheSameIdentifier()
    {
        Guid first = IdOf(Purchase);

        Assert.Equal(first, IdOf(Purchase));
        Assert.Equal(first, IdOf(Purchase with { Properties = new Dictionary<string, string> { ["shop"] = "2", ["item"] = "1" } }));
        Assert.Equal(first, IdOf(Purchase with { Ts = At.ToOffset(TimeSpan.FromHours(2)) }));
    }

    [Fact]
    public void DifferentEvents_HaveDifferentIdentifiers()
    {
        EventDto open = new() { Type = "link_open", Ts = At };
        EventDto[] events =
        [
            Purchase,
            Purchase with { Type = "custom" },
            Purchase with { Name = "purchase2" },
            Purchase with { Value = 24.91m },
            Purchase with { Value = null },
            Purchase with { Currency = "USD" },
            Purchase with { Ts = At.AddMilliseconds(-1) },
            Purchase with { Ts = At.AddTicks(1) },
            With(("item", "2"), ("shop", "1")),
            With(("item", "1")),

            // A missing value is not an empty one.
            open,
            open with { Name = "" },
            open with { Url = "" },
            open with { Currency = "" },
            open with { Properties = new Dictionary<string, string>() },
            open with { Value = 0 },
            With(("item", "")),
            With(("item", null!)),
            With(("", "item")),

            // A text can have each character that separates two values.
            open with { Name = "a", Url = "b" },
            open with { Name = "ab" },
            open with { Name = "a", Url = "", Currency = "b" },
            open with { Url = "a\0b" },
            open with { Url = "a", Currency = "b" },
            open with { Url = "a\01.5\0EUR" },
            open with { Url = "a", Value = 1.5m, Currency = "EUR" },
            open with { Name = "a\",\"url\":\"b" },
            With(("item", "1\",\"shop\":\"2")),
            With(("item", "1,shop:2")),
            With(("item\":\"1", "2")),
        ];

        Guid[] identifiers =
        [
            .. events.Select(static candidate => IdOf(candidate)),
            IdOf(Purchase, installId: "install-2"),
            IdOf(Purchase, caller: Caller with { TenantId = Caller.AppId }),
            IdOf(Purchase, caller: Caller with { AppId = Caller.TenantId }),
        ];

        Assert.Equal(identifiers.Length, identifiers.Distinct().Count());

        static EventDto With(params (string Name, string Value)[] properties) =>
            Purchase with { Properties = properties.ToDictionary(static property => property.Name, static property => property.Value) };
    }

    /// <summary>A game can report three equal levels in one millisecond. All of them count, and a repetition of the batch adds none.</summary>
    [Fact]
    public void EqualEventsOfOneBatch_AllStay()
    {
        Guid[] first = IdentifiersOfABatch();

        Assert.Equal(3, first.Distinct().Count());
        Assert.Equal(first, IdentifiersOfABatch());

        static Guid[] IdentifiersOfABatch()
        {
            HashSet<Guid> batch = [];

            return [.. Enumerable.Range(0, 3).Select(_ => IdOf(Purchase, batch: batch))];
        }
    }

    /// <summary>Nobody can say whether it is the same event.</summary>
    [Fact]
    public void AnEventWithoutATime_IsANewOneEachTime() =>
        Assert.NotEqual(IdOf(Purchase with { Ts = null }), IdOf(Purchase with { Ts = null }));

    [Fact]
    public void TheIdentifier_StartsWithTheTimeOfTheEvent()
    {
        Guid identifier = IdOf(Purchase);
        byte[] bytes = identifier.ToByteArray(bigEndian: true);

        Assert.Equal(At.ToUnixTimeMilliseconds(), BinaryPrimitives.ReadInt64BigEndian([0, 0, .. bytes.AsSpan(0, 6)]));
        Assert.Equal(7, identifier.Version);
        Assert.InRange(identifier.Variant, 8, 11);
    }

    private static Guid IdOf(EventDto candidate, string installId = "install-1", SdkCaller? caller = null, HashSet<Guid>? batch = null) =>
        RecordEvents.IdOf(caller ?? Caller, installId, candidate, (candidate.Ts ?? At).ToUniversalTime(), batch ?? []);
}
