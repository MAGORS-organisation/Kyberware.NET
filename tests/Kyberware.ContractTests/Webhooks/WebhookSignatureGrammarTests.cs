using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using Kyberware.Control.Features.Webhooks;
using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kyberware.ContractTests.Webhooks;

/// <summary>
/// The <c>Kyberware-Signature</c> and <c>Kyberware-Alg</c> header grammar.
/// </summary>
/// <remarks>
/// <para>
/// The header has four members today — <c>t=</c>, <c>v1=</c>, <c>v2=</c> and <c>kid=</c> — with
/// <c>Kyberware-Alg: HS256+Ed25519</c> alongside. Every receiver in every language parses that by splitting
/// on commas and on the first equals sign, so the member names, their separators and the encoding of
/// their values are as much a wire contract as any JSON property.
/// </para>
/// <para>
/// The forward-compatibility clause is asserted as well, because it is the whole reason the header has
/// this shape. A third slot, <c>v3=&lt;ML-DSA-65&gt;</c>, is planned. That is only a non-breaking
/// change if today's parser already ignores members it does not recognise — so a test that an unknown
/// member is tolerated is a test of the post-quantum migration path, not a test of a parser detail.
/// </para>
/// </remarks>
public sealed class WebhookSignatureGrammarTests
{
    /// <summary>One member of the header. A receiver reads the ones that it knows, and ignores each other one.</summary>
    /// <remarks>
    /// Written independently of <see cref="WebhookSignature"/> on purpose. Parsing the product's
    /// output with the product's own parser would pass for any header the product can emit, including
    /// one no third-party receiver could read.
    /// </remarks>
    private static readonly Regex Member = new(
        "^(?<name>[a-z][a-z0-9]*)=(?<value>[A-Za-z0-9+/_.:-]+={0,2})$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));

    private static readonly DateTimeOffset Moment = new(2026, 9, 3, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid WebhookId = Guid.Parse("0199af3c-5b1e-7c44-9d2a-1f0e6b7a8c9d");

    private static readonly byte[] Secret = Encoding.UTF8.GetBytes("a-webhook-subscription-secret-0001");

    private static readonly byte[] Body =
        Encoding.UTF8.GetBytes("""{"event":"webhook.test","id":"1","occurred_at":"2026-09-03T10:00:00+00:00","data":{}}""");

    [Fact]
    public void SignatureHeader_MatchesThePublishedGrammar()
    {
        Dictionary<string, string> members = Read(WebhookSignature.Create(WebhookId, Body, Secret, signer: null, Moment));

        // The v1 slot is mandatory: it is the one every receiver starts with.
        Assert.Equal(["t", "v1"], members.Keys);
        Assert.Equal(Moment.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), members["t"]);
    }

    [Fact]
    public void SignatureHeader_TimestampIsUnixSecondsNotMilliseconds()
    {
        // t is Unix seconds, as in t=1756900000. A receiver comparing a millisecond value against its own
        // clock would reject every delivery as stale by fifty thousand years.
        string header = WebhookSignature.Create(WebhookId, Body, Secret, signer: null, Moment);

        long stamp = long.Parse(Read(header)["t"], CultureInfo.InvariantCulture);

        Assert.Equal(Moment.ToUnixTimeSeconds(), stamp);
    }

    [Fact]
    public void SignatureHeader_V1IsBase64HmacSha256OverTimestampDotBody()
    {
        // The signing input of v1 is published as t + "." + body. Recomputing it here, from the
        // published definition rather than from the implementation, is what makes this a contract test: a
        // receiver written against the documentation must arrive at the same bytes.
        string header = WebhookSignature.Create(WebhookId, Body, Secret, signer: null, Moment);

        byte[] signingInput =
        [
            .. Encoding.ASCII.GetBytes(Moment.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            (byte)'.',
            .. Body,
        ];

        string expected = Convert.ToBase64String(HMACSHA256.HashData(Secret, signingInput));

        Assert.Equal(expected, Read(header)["v1"]);
    }

    [Fact]
    public void SignatureHeader_V2SignsTimestampDotWebhookDotBody()
    {
        SigningKeyMaterial material = SigningKeyFactory.Generate(
            SignatureAlgorithms.Ed25519, SigningKeyPurposes.Webhook, Moment.AddDays(-1), Moment.AddDays(1));

        string header = WebhookSignature.Create(
            WebhookId, Body, Secret, SigningKeyFactory.CreateSigner(material), Moment);

        // From the published definition too: 2026-09-03T10:00:00Z, and the id as the API writes it.
        byte[] signingInput = [.. "1788429600.0199af3c-5b1e-7c44-9d2a-1f0e6b7a8c9d."u8, .. Body];

        Assert.True(SigningKeyFactory.CreateVerificationKey(material)
            .Verify(signingInput, Convert.FromBase64String(Read(header)["v2"])));
    }

    [Fact]
    public async Task AlgorithmHeader_NamesBothSlots()
    {
        using WebhookSigningKeys keys = new(
            new InMemorySigningKeyStore(),
            Options.Create(new CryptoOptions { MasterSecret = "kyberware-contract-tests-master-secret-0000000000000000" }),
            TimeProvider.System,
            NullLogger<WebhookSigningKeys>.Instance);

        ISigner signer = await keys.GetSignerAsync(TestContext.Current.CancellationToken);

        // What a receiver of a default installation sees. It must not change when a key is replaced.
        Assert.Equal("HS256+Ed25519", WebhookSignature.AlgorithmsOf(signer));
        Assert.Equal(["t", "v1", "v2", "kid"], Read(WebhookSignature.Create(WebhookId, Body, Secret, signer, Moment)).Keys);
    }

    [Fact]
    public void TheHeadersOfAWebhook_KeepTheirNames()
    {
        Assert.Equal("Kyberware-Signature", WebhookSignature.SignatureHeader);
        Assert.Equal("Kyberware-Alg", WebhookSignature.AlgorithmHeader);
        Assert.Equal("Kyberware-Event", WebhookSignature.EventHeader);
    }

    [Fact]
    public void AReceiverOfToday_AcceptsAHeaderWithAFurtherVersion()
    {
        // The size of an ML-DSA-65 signature: a receiver must also be able to read such a long header.
        string further = ", v3=" + Convert.ToBase64String(new byte[3309]) + ", kid3=whk-further";
        string header = WebhookSignature.Create(WebhookId, Body, Secret, signer: null, Moment) + further;

        Assert.Equal(["t", "v1", "v3", "kid3"], Read(header).Keys);
        Assert.True(WebhookSignature.VerifySymmetric(header, Body, Secret, Moment, TimeSpan.FromMinutes(5)));
    }

    [Theory]
    [InlineData("t=1756900000, v1=Zm9v", true)]
    [InlineData("t=1756900000, v1=Zm9v, v2=YmFy, kid=k_2026_09", true)]
    [InlineData("t=1756900000, v1=Zm9v, v2=YmFy, v3=YmF6, kid=k_2026_09", true)]
    [InlineData("t=1756900000", false)]
    [InlineData("v1=Zm9v", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Parser_AcceptsAHeaderWithATimestampAndAtLeastOneSlot(string? header, bool expected)
    {
        // The v3 case is the forward-compatibility clause: an unknown member must be
        // ignored, not refused, or adding a post-quantum signature later breaks every receiver.
        Assert.Equal(expected, WebhookSignature.TryParse(header, out _));
    }

    [Fact]
    public void Parser_IgnoresAnUnknownMemberWithoutLosingTheKnownOnes()
    {
        const string header = "t=1756900000, v1=Zm9v, v3=YmF6, kid=k_2026_09";

        Assert.True(WebhookSignature.TryParse(header, out WebhookSignatureHeader parsed));

        Assert.Equal(1756900000L, parsed.UnixSeconds);
        Assert.Equal("k_2026_09", parsed.Kid);
        Assert.NotNull(parsed.V1);
        Assert.Null(parsed.V2);
    }

    /// <summary>The members of a header, in their order.</summary>
    private static Dictionary<string, string> Read(string header) => header.Split(',', StringSplitOptions.TrimEntries)
        .Select(member => Member.Match(member))
        .Select(match => match.Success ? match : throw new InvalidOperationException("The header does not match the published grammar: " + header))
        .ToDictionary(match => match.Groups["name"].Value, match => match.Groups["value"].Value, StringComparer.Ordinal);

    [Fact]
    public void Parser_IsIndifferentToWhitespaceAndMemberOrder()
    {
        // A receiver splits on commas and looks members up by name, so neither the order of the members
        // nor the spacing around each comma carries any meaning, and the parser has to accept both.
        Assert.True(WebhookSignature.TryParse("kid=k_2026_09,v1=Zm9v,t=1756900000", out WebhookSignatureHeader compact));
        Assert.True(WebhookSignature.TryParse("t=1756900000,   v1=Zm9v ,  kid=k_2026_09", out WebhookSignatureHeader spaced));

        Assert.Equal(compact.UnixSeconds, spaced.UnixSeconds);
        Assert.Equal(compact.Kid, spaced.Kid);
    }
}
