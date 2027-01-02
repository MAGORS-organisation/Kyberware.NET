using Kyberware.Edge.Rendering;

namespace Kyberware.SecurityTests.Enumeration;

/// <summary>
/// The anti-enumeration budget, and its independence from the success budget.
/// </summary>
/// <remarks>
/// <para>
/// The limit on 404 responses is the most important rate limit, because it is the
/// primary defence against slug enumeration, and it must be separate from the limit on successful
/// requests, or a legitimate campaign peak would switch the protection off. Two counters, two budgets, exhaustible
/// independently — that is the property, and it is the one a single shared counter would quietly
/// break while every other test still passed.
/// </para>
/// <para>
/// This class builds its own host rather than sharing the suite's, because a rate limiter is process
/// state: a budget drained here would silently change what every other test in the assembly is
/// looking at. Each test also uses its own network prefix, because the shadow ban outlives the request
/// that armed it, and it can grow to the whole prefix.
/// </para>
/// </remarks>
public sealed class NotFoundBudgetTests : IAsyncLifetime
{
    /// <summary>The shipped defaults this host runs with: 20 tokens a minute, burst 40, ban 15 minutes.</summary>
    private const int Burst = 40;

    private const string Slug = "ab3xk9pq";

    private const string TargetUrl = "https://www.example.com/promo/autumn";

    private EdgeApiFactory _edge = null!;

    /// <inheritdoc />
    public ValueTask InitializeAsync()
    {
        _edge = new EdgeApiFactory();

        // Only the resolve sliding window is lifted, and only so that a test making a few hundred
        // requests from one address does not trip the *other* limit and mask the one under test. The
        // 404 budget keeps its default burst and rate per period, which is the whole subject here.
        _edge.Overrides["Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow"] = "100000";

        // The bucket gets new tokens after each period. A run slower than the default of one minute (CI under
        // coverage instrumentation) would get them mid-test, so the "drain exactly the burst" steps below
        // would miss the ban. A period of an hour leaves the burst intact.
        _edge.Overrides["Kyberware:RateLimits:Edge:NotFound:ReplenishmentPeriodSeconds"] = "3600";

        _edge.Links.Add(FakeDomainConfigStore.KnownHost, FakeLinkStore.WebLink(Slug, TargetUrl));

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _edge.Dispose();

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Resolve_ManyDistinctMissingSlugsFromOneAddress_ExhaustsThe404BudgetAndShadowBansTheAddress()
    {
        using HttpClient scanner = _edge.CreateClientFrom("203.0.113.7");

        List<HttpStatusCode> answers = [];

        for (int i = 0; i < Burst + 5; i++)
        {
            answers.Add(await StatusOfAsync(scanner, "/missing" + i.ToString(CultureInfo.InvariantCulture)));
        }

        // The bucket holds `Burst` tokens, so the first `Burst` misses are ordinary 404s and the one
        // that drains it is answered 429 — once. After that the address is shadow banned and every
        // request looks exactly like an ordinary miss again, which is the point: the scanner
        // must not be handed a reliable "you have been detected" oracle.
        Assert.All(answers.Take(Burst), status => Assert.Equal(HttpStatusCode.NotFound, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[Burst]);

        Assert.All(
            answers.Skip(Burst + 1),
            status => Assert.Equal(HttpStatusCode.NotFound, status));
    }

    [Fact]
    public async Task Resolve_AShadowBannedClient_IsAnsweredWithoutTouchingTheStore()
    {
        using HttpClient scanner = _edge.CreateClientFrom("192.0.2.7");

        for (int i = 0; i <= Burst; i++)
        {
            _ = await StatusOfAsync(scanner, "/absent" + i.ToString(CultureInfo.InvariantCulture));
        }

        long before = _edge.Links.Lookups;

        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(scanner, "/" + Slug));
        }

        // Ten requests for a slug that certainly exists, and the store was never asked. That is the
        // point of the ban: a scan that has proved what it is costs the service nothing, and the
        // defence cannot itself be turned into the denial of service it was installed to prevent.
        Assert.Equal(before, _edge.Links.Lookups);
    }

    [Fact]
    public async Task Resolve_LegitimateTrafficFromAnotherPrefix_IsUnaffectedByAScanElsewhere()
    {
        using HttpClient scanner = _edge.CreateClientFrom("198.51.100.7");

        for (int i = 0; i <= Burst + 20; i++)
        {
            _ = await StatusOfAsync(scanner, "/nothere" + i.ToString(CultureInfo.InvariantCulture));
        }

        using HttpClient ordinary = _edge.CreateClientFrom("198.18.7.7");

        for (int i = 0; i < 25; i++)
        {
            Assert.Equal(HttpStatusCode.Found, await StatusOfAsync(ordinary, "/" + Slug));
        }
    }

    [Fact]
    public async Task Resolve_AScanFromOneAddress_DoesNotTakeTheLinksFromItsNeighbours()
    {
        await ScanAsync("203.0.114.7");

        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync("203.0.114.7"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync("203.0.114.8"));
    }

    [Fact]
    public async Task Resolve_AScanOfOneHost_DoesNotTakeTheLinksOfAnotherHost()
    {
        const string otherHost = "links.other-tenant.example";
        _edge.Links.Add(otherHost, FakeLinkStore.WebLink(Slug, TargetUrl));

        await ScanAsync("203.0.115.7");

        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync("203.0.115.7"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync("203.0.115.7", host: otherHost));
    }

    /// <summary>
    /// A page can make a browser load any number of images from here, and also any number of links before somebody opens one
    /// of them. Its script can also open any number of links without a click. The person in front of it must still reach the
    /// links.
    /// </summary>
    [Theory]
    [InlineData("203.0.116.7", "image", null)]
    [InlineData("203.0.117.7", "iframe", null)]
    [InlineData("203.0.118.7", "empty", null)]
    [InlineData("203.0.121.7", "document", "prefetch")]
    [InlineData("203.0.122.7", "document", "prefetch;prerender")]
    [InlineData("203.0.124.7", "document", null, "cross-site")]
    [InlineData("203.0.125.7", "document", null, "same-site")]
    public async Task Resolve_RequestsOfAForeignPage_DoNotTakeTheLinksFromTheVisitor(
        string address, string destination, string? purpose, string? site = null)
    {
        await ScanAsync(address, destination, purpose, site: site);

        // They have a budget and a ban of their own, so the headers give a scanner nothing.
        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync(address, destination, purpose, site: site));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync(address, "document"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync(address, "document", site: "cross-site", user: "?1"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync(address, "document", site: "none"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync(address));
    }

    /// <summary>A page can redirect to a short link with a script, and the images of another page must not stop it.</summary>
    [Fact]
    public async Task Resolve_ImagesOfAForeignPage_DoNotStopARedirectWithAScript()
    {
        await ScanAsync("203.0.126.7", "image", site: "cross-site");

        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync("203.0.126.7", "image", site: "cross-site"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync("203.0.126.7", "document", site: "cross-site"));
    }

    /// <summary>The network has five times the budget of an address, so many addresses give a scanner no more than five of them.</summary>
    [Theory]
    [InlineData("203.0.119.{0}", "203.0.119.200")]
    [InlineData("2001:db8:77:{0}::1", "2001:db8:77:beef::1")]
    public async Task Resolve_AScanThatSpreadsOverManyAddresses_IsStoppedForTheWholeNetwork(string addresses, string neighbour)
    {
        const int guesses = 10;

        for (int i = 1; i <= 5 * Burst / guesses; i++)
        {
            await ScanAsync(string.Format(CultureInfo.InvariantCulture, addresses, i), guesses: guesses);
        }

        Assert.Equal(HttpStatusCode.Found, await VisitAsync(neighbour));

        using HttpClient next = _edge.CreateClientFrom(string.Format(CultureInfo.InvariantCulture, addresses, 99));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusOfAsync(next, "/one-more"));
        long before = _edge.Links.Lookups;

        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync(neighbour));
        Assert.Equal(before, _edge.Links.Lookups);
    }

    [Fact]
    public async Task Resolve_ManyRequestsOfOneAddressAtTheSameTime_DoNotTakeTheLinksFromItsNeighbours()
    {
        using HttpClient scanner = _edge.CreateClientFrom("203.0.123.7");
        _ = await Task.WhenAll(Enumerable.Range(0, 10 * Burst).Select(i => StatusOfAsync(scanner, $"/together{i}")));

        Assert.Equal(HttpStatusCode.NotFound, await VisitAsync("203.0.123.7"));
        Assert.Equal(HttpStatusCode.Found, await VisitAsync("203.0.123.8"));
    }

    [Fact]
    public async Task Resolve_SuccessfulTraffic_DoesNotConsumeThe404Budget()
    {
        // The independence claim, from the side that a shared counter would break first. This client
        // resolves a real link two hundred times — a modest campaign spike — and only then starts
        // missing. If the two budgets were one counter, the ban would already have been armed and the
        // very first miss would be answered 429; because they are separate, the full burst is still
        // there.
        using HttpClient client = _edge.CreateClientFrom("198.18.8.8");

        for (int i = 0; i < 200; i++)
        {
            Assert.Equal(HttpStatusCode.Found, await StatusOfAsync(client, "/" + Slug));
        }

        for (int i = 0; i < Burst; i++)
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                await StatusOfAsync(client, "/after" + i.ToString(CultureInfo.InvariantCulture)));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusOfAsync(client, "/after-last"));
    }

    [Fact]
    public async Task Resolve_ExhaustingThe404Budget_DoesNotConsumeAnotherPrefixesBudget()
    {
        // The same independence, across prefixes rather than across budgets: the guard's key space is
        // chosen by the attacker, and a scan from one allocation must not spend anybody else's tokens.
        using HttpClient first = _edge.CreateClientFrom("198.18.9.9");

        for (int i = 0; i <= Burst; i++)
        {
            _ = await StatusOfAsync(first, "/x" + i.ToString(CultureInfo.InvariantCulture));
        }

        using HttpClient second = _edge.CreateClientFrom("198.18.10.10");

        for (int i = 0; i < Burst; i++)
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                await StatusOfAsync(second, "/y" + i.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>
    /// The ban must stay invisible in every language: a banned client gets the page of an ordinary miss,
    /// in the language of its own request.
    /// </summary>
    [Fact]
    public async Task Resolve_AShadowBannedClient_GetsThePageOfAnOrdinaryMissInItsOwnLanguage()
    {
        using HttpClient scanner = _edge.CreateClientFrom("203.0.113.77");
        scanner.DefaultRequestHeaders.AcceptLanguage.ParseAdd("sk-SK,sk;q=0.9");

        (string miss, string missLanguage) = await PageOfAsync(scanner, "/first-miss");

        for (int i = 0; i < Burst; i++)
        {
            _ = await StatusOfAsync(scanner, "/gone" + i.ToString(CultureInfo.InvariantCulture));
        }

        (string banned, string bannedLanguage) = await PageOfAsync(scanner, "/" + Slug);

        Assert.Equal("sk", missLanguage);
        Assert.Equal("sk", bannedLanguage);
        Assert.Equal(miss, banned);
    }

    /// <summary>
    /// The limiter answers before any endpoint runs, so it proves that the language does not come from the
    /// resolver. A program that asks for JSON gets the problem document, which has one language.
    /// </summary>
    [Fact]
    public async Task RateLimited_APersonGetsTheirLanguageAndAProgramGetsTheProblemDocument()
    {
        _edge.Overrides["Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow"] = "1";
        _edge.Overrides["Kyberware:RateLimits:Edge:Resolve:SegmentsPerWindow"] = "1";

        using HttpClient client = _edge.CreateClientFrom("203.0.113.78");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE,de;q=0.9");

        Assert.Equal(HttpStatusCode.Found, await StatusOfAsync(client, "/" + Slug));

        using HttpRequestMessage person = new(HttpMethod.Get, "/" + Slug);
        person.Headers.Accept.ParseAdd("text/html");
        using HttpResponseMessage page = await client.SendAsync(person, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, page.StatusCode);
        Assert.Equal("de", Assert.Single(page.Content.Headers.ContentLanguage));

        string pageText = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(PageStrings.German.TooManyHeading, pageText, StringComparison.Ordinal);

        using HttpRequestMessage program = new(HttpMethod.Get, "/" + Slug);
        program.Headers.Accept.ParseAdd("application/json");
        using HttpResponseMessage problem = await client.SendAsync(program, TestContext.Current.CancellationToken);

        Assert.Equal("application/problem+json", problem.Content.Headers.ContentType?.MediaType);
        Assert.Empty(problem.Content.Headers.ContentLanguage);

        string problemText = await problem.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Too many requests.", problemText, StringComparison.Ordinal);
    }

    /// <summary>
    /// Routing ignores a slash at the end of the path. A limit that does not know this path would permit any number of
    /// consent forms.
    /// </summary>
    [Theory]
    [InlineData("/_dl/consent")]
    [InlineData("/_dl/consent/")]
    public async Task ConsentForm_HasTheRequestLimit_AlsoWithASlashAtTheEnd(string path)
    {
        _edge.Overrides["Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow"] = "3";
        _edge.Overrides["Kyberware:RateLimits:Edge:Resolve:SegmentsPerWindow"] = "1";

        using HttpClient client = _edge.CreateClientFrom("203.0.113.79");
        List<HttpStatusCode> answers = [];

        for (int i = 0; i < 5; i++)
        {
            using FormUrlEncodedContent form = new([]);
            using HttpResponseMessage response = await client.PostAsync(
                new Uri(path, UriKind.Relative), form, TestContext.Current.CancellationToken);
            answers.Add(response.StatusCode);
        }

        Assert.Equal(
            [
                HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound,
                HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests,
            ],
            answers);
    }

    /// <summary>
    /// The handler removes white space around the slug, so each of these paths names the same code. The request limiter
    /// knows no slug with more than 64 characters, so such a path must not reach the handler.
    /// </summary>
    [Theory]
    [InlineData(0, 3)]
    [InlineData(20, 3)]
    [InlineData(60, 0)]
    public async Task QrCode_HasTheRequestLimit_AlsoWithWhiteSpaceBeforeTheSlug(int spaces, int codes)
    {
        _edge.Overrides["Kyberware:RateLimits:Edge:Qr:PermitsPerWindow"] = "3";
        _edge.Overrides["Kyberware:RateLimits:Edge:Qr:SegmentsPerWindow"] = "1";

        using HttpClient client = _edge.CreateClientFrom("203.0.113.80");
        string path = string.Concat("/", string.Concat(Enumerable.Repeat("%20", spaces)), Slug, "/qr");
        List<HttpStatusCode> answers = [];

        for (int i = 0; i < 5; i++)
        {
            answers.Add(await StatusOfAsync(client, path));
        }

        Assert.Equal(codes, answers.Count(static answer => answer == HttpStatusCode.OK));
    }

    /// <summary>Uses up the budget of an address, or only a part of it.</summary>
    private async Task ScanAsync(string address, string? destination = null, string? purpose = null, int guesses = Burst, string? site = null)
    {
        for (int i = 0; i < guesses; i++)
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                await VisitAsync(address, destination, purpose, site: site, slug: "scan" + i.ToString(CultureInfo.InvariantCulture)));
        }

        if (guesses == Burst)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, await VisitAsync(address, destination, purpose, site: site, slug: "scan-last"));
        }
    }

    private async Task<HttpStatusCode> VisitAsync(
        string address,
        string? destination = null,
        string? purpose = null,
        string host = FakeDomainConfigStore.KnownHost,
        string slug = Slug,
        string? site = null,
        string? user = null)
    {
        using HttpClient client = _edge.CreateClientFrom(address, host);

        foreach ((string name, string? value) in (List<(string, string?)>)
        [
            ("Sec-Fetch-Dest", destination),
            ("Sec-Purpose", purpose),
            ("Sec-Fetch-Site", site),
            ("Sec-Fetch-User", user),
        ])
        {
            if (value is not null)
            {
                client.DefaultRequestHeaders.Add(name, value);
            }
        }

        return await StatusOfAsync(client, "/" + slug);
    }

    private static async Task<(string Page, string Language)> PageOfAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken);

        string page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        return (
            System.Text.RegularExpressions.Regex.Replace(page, "nonce=\"[A-Za-z0-9_-]{22}\"", "nonce"),
            Assert.Single(response.Content.Headers.ContentLanguage));
    }

    private static async Task<HttpStatusCode> StatusOfAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken);

        return response.StatusCode;
    }
}
