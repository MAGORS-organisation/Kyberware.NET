using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// What the OpenAPI document says about a request, against the control plane: it accepts each listed value and each length up
/// to a limit, and it refuses the next one.
/// </summary>
/// <remarks>
/// <see cref="DocumentedAnswers"/> does the same for the answers. The members and the parameters come from the document, so a
/// new one is in this test without a change. Without it, a stricter check could leave the document as it is, and no other test
/// would notice that a client is refused now.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class DocumentedRequestsTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>A public address, so that no test asks the DNS.</summary>
    private const string PublicUrl = "https://93.184.215.14/";

    /// <summary>What a parameter, or one of its values, needs next to it.</summary>
    private static readonly Dictionary<string, string> Together = new(StringComparer.Ordinal)
    {
        ["GET /api/v1/analytics/export report=breakdown"] = "dimension=country&",
        ["GET /api/v1/analytics/export dimension"] = "report=breakdown&",
        ["GET /api/v1/analytics/export limit"] = "report=breakdown&dimension=country&",
        ["GET /api/v1/analytics/breakdown limit"] = "dimension=country&",
        ["GET /api/v1/analytics/breakdown platform"] = "dimension=country&",
    };

    private readonly List<string> _different = [];
    private int _request;

    [RequiresDockerFact]
    public async Task EachLimitAndEachValueOfABody_IsTheOneOfTheControlPlane()
    {
        await using Installation installation = await InstallAsync("documented-bodies");
        int members = 0;

        foreach ((string operation, string schema) in Bodies())
        {
            if (!installation.Bodies.TryGetValue(operation, out (string Path, string Body) request))
            {
                Assert.Fail($"Give this test a body for {operation}. The control plane must accept it.");
            }

            string method = operation.Split(' ')[0];

            async Task<string> AnswerAsync(string? member, JsonNode? value)
            {
                JsonObject body = JsonNode.Parse(Unique(request.Body))!.AsObject();

                if (member is not null)
                {
                    body[member] = value;
                }

                return await installation.AnswerAsync(method, Unique(request.Path), body.ToJsonString());
            }

            Expect(await AnswerAsync(null, null), isAccepted: true, $"{operation} {request.Body}");

            foreach ((string member, JsonNode? described) in DocumentedAnswers.Schema(schema)["properties"]!.AsObject())
            {
                JsonObject facts = described!.AsObject();
                JsonObject text = facts["items"] as JsonObject ?? facts;
                bool isList = facts["items"] is not null;
                string place = $"{operation} {member}";
                members++;

                foreach (string value in Values(text))
                {
                    Expect(await AnswerAsync(member, Listed(value)), isAccepted: true, $"{place} = {value}");
                }

                if (text["enum"] is not null)
                {
                    Expect(await AnswerAsync(member, Listed("no-such-value")), isAccepted: false, $"{place} = no-such-value");
                }

                await CompareLimitsAsync(place, text, "minLength", "maxLength", async length => await AnswerAsync(member, Listed(TextOf(member, length, request.Body))));
                await CompareLimitsAsync(place, facts, "minItems", "maxItems", async count => await AnswerAsync(member, ListOf(member, count)));
                await CompareLimitsAsync(place, facts, "minProperties", "maxProperties", async count => await AnswerAsync(member, MapOf(count)));

                if (facts["propertyNames"] is JsonObject name)
                {
                    await CompareLimitsAsync($"{place} name", name, "minLength", "maxLength", async length => await AnswerAsync(member, MapOf(1, nameLength: length)));
                }

                if (facts["additionalProperties"] is JsonObject entry)
                {
                    await CompareLimitsAsync($"{place} value", entry, "minLength", "maxLength", async length => await AnswerAsync(member, MapOf(1, valueLength: length)));
                }

                if (IsTextWithoutALimit(member, facts)
                    && await AnswerAsync(member, TextOf(member, 10_000, request.Body)) is ['4', ..] refusal
                    && !((string)described["description"]!).Contains("characters", StringComparison.Ordinal))
                {
                    _different.Add($"{place}: a long text is refused, and neither the schema nor the description says how long it can be: {refusal}");
                }

                JsonNode Listed(string value) => isList ? new JsonArray(value) : value;
            }
        }

        AssertNoneIsDifferent();
        Assert.True(members > 100, $"Only {members} members were found.");
    }

    [RequiresDockerFact]
    public async Task EachRangeEachValueAndEachDefaultOfAParameter_IsTheOneOfTheControlPlane()
    {
        await using Installation installation = await InstallAsync("documented-parameters");
        int parameters = 0;

        foreach ((string operation, JsonObject described) in DocumentedAnswers.Operations())
        {
            foreach (JsonNode parameter in (described["parameters"] as JsonArray ?? []).OfType<JsonNode>().Where(parameter => parameter["schema"] is not null))
            {
                string name = (string)parameter["name"]!;
                string place = $"{operation} {name}";
                JsonObject facts = parameter["schema"]!.AsObject();
                bool isInThePath = (string?)parameter["in"] == "path";
                parameters++;

                Task<string> AnswerAsync(object? value)
                {
                    string path = operation.Split(' ')[1];
                    string text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
                    string next = Together.GetValueOrDefault($"{place}={text}") ?? Together.GetValueOrDefault(place) ?? string.Empty;
                    path = isInThePath
                        ? path.Replace($"{{{name}}}", text, StringComparison.Ordinal)
                        : $"{path}?{next}{(value is null ? string.Empty : $"{name}={text}")}";

                    return installation.AnswerAsync(operation.Split(' ')[0], installation.WithIdentifiers(path), body: null);
                }

                foreach (string value in Values(facts))
                {
                    Expect(await AnswerAsync(value), isAccepted: true, $"{place} = {value}");
                }

                if (facts["enum"] is not null)
                {
                    Expect(await AnswerAsync("no-such-value"), isAccepted: false, $"{place} = no-such-value");
                }

                await CompareLimitsAsync(place, facts, "minimum", "maximum", async number => await AnswerAsync(number));

                if (isInThePath)
                {
                    await CompareLimitsAsync(place, facts, "none", "maxLength", async length => await AnswerAsync(new string('a', length)));
                }

                // A stream has the time of the request in its first event.
                if (facts["default"] is { } standard && !operation.EndsWith("/stream", StringComparison.Ordinal))
                {
                    string absent = await AnswerAsync(null);
                    string given = await AnswerAsync(standard.ToString().ToLowerInvariant());

                    if (absent != given)
                    {
                        _different.Add($"{place}: the default {standard} gives {given}, but without the parameter the answer is {absent}");
                    }
                }
            }
        }

        AssertNoneIsDifferent();
        Assert.True(parameters > 80, $"Only {parameters} parameters were found.");
    }

    [RequiresDockerFact]
    public async Task AnEventWithAValueBeyondTheLimit_IsRejected()
    {
        await using Installation installation = await InstallAsync("documented-value");
        JsonObject value = DocumentedAnswers.Schema("EventDto")["properties"]!["value"]!.AsObject();
        decimal most = decimal.Parse(value["exclusiveMaximum"]!.ToString(), CultureInfo.InvariantCulture);
        decimal least = decimal.Parse(value["exclusiveMinimum"]!.ToString(), CultureInfo.InvariantCulture);

        Assert.Equal("""202 {"accepted":2,"rejected":0}""", await SendAsync(most - 1, least + 1));
        Assert.Equal("""202 {"accepted":0,"rejected":2}""", await SendAsync(most, least));

        Task<string> SendAsync(decimal one, decimal other) => installation.AnswerAsync(
            "POST",
            "/v1/events",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"install_id": "value", "events": [{"type": "conversion", "value": {{one}}}, {"type": "conversion", "value": {{other}}}]}"""));
    }

    /// <summary>The operations that read a JSON object, with its schema.</summary>
    private static IEnumerable<(string Operation, string Schema)> Bodies() =>
        from operation in DocumentedAnswers.Operations()
        let schema = (string?)operation.Value["requestBody"]?["content"]?["application/json"]?["schema"]?["$ref"]
        where schema is not null
        select (operation.Key, schema.Split('/')[^1]);

    /// <summary>The values that the document lists as the only ones. JSON null has a test of its own.</summary>
    private static IEnumerable<string> Values(JsonObject schema) => (schema["enum"] as JsonArray ?? []).Select(value => (string?)value).OfType<string>();

    /// <summary>
    /// Whether the document permits a text of any length. The limit of such a member can be a setting, for example the one of an
    /// installation ID, or the member can be the same as in another request. Then its description says it.
    /// </summary>
    private static bool IsTextWithoutALimit(string member, JsonObject schema) =>
        (schema["type"] is JsonArray types ? types.Any(type => (string?)type == "string") : (string?)schema["type"] == "string")
        && schema["maxLength"] is null && schema["enum"] is null && schema["format"] is null

        // The number of a short link in decimal digits.
        && member != "link_id";

    /// <summary>Sends the least and the most, and one less and one more.</summary>
    private async Task CompareLimitsAsync(string place, JsonObject schema, string least, string most, Func<int, Task<string>> answerAsync)
    {
        foreach ((string keyword, int step) in ((string, int)[])[(least, -1), (most, 1)])
        {
            if (schema[keyword] is not { } limit)
            {
                continue;
            }

            int number = int.Parse(limit.ToString(), CultureInfo.InvariantCulture);
            string permitted = await answerAsync(number);
            string beyond = await answerAsync(number + step);

            // No text of this length is a click identifier, so another check refuses it. But the refusal of the length is a different one.
            Expect(permitted, isAccepted: true, $"{place} {keyword} {number}", unless: "This is no click identifier.");
            Expect(beyond, isAccepted: false, $"{place} {keyword} {number + step}");

            if (permitted == beyond)
            {
                _different.Add($"{place} {keyword}: {number} and {number + step} give the same answer {permitted}");
            }
        }
    }

    private void Expect(string answer, bool isAccepted, string request, string unless = "\0")
    {
        if (answer.StartsWith('2') != isAccepted && !answer.Contains(unless, StringComparison.Ordinal))
        {
            _different.Add($"{request}: the document {(isAccepted ? "permits" : "refuses")} it, but the answer is {answer}");
        }
    }

    private void AssertNoneIsDifferent() =>
        Assert.True(
            _different.Count == 0,
            $"The control plane does not do what the OpenAPI document says. Correct {nameof(Kyberware.Control)}, or KnownLimits and KnownValues:\n{string.Join('\n', _different)}");

    /// <summary>Puts a number that no other request has in the place of each <c>#</c>.</summary>
    private string Unique(string text) => text.Replace("#", (++_request).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>A text with this number of characters that is valid for the member, apart from its length.</summary>
    private string TextOf(string member, int length, string body)
    {
        string start = member switch
        {
            // The URL of the body is one that the route accepts, for example the short link of this test.
            "url" => (string)JsonNode.Parse(Unique(body))!["url"]! + "?",
            "target_url" or "expired_url" or "store_url" => PublicUrl,
            "deeplink_path" => "/",
            "bundle_id" or "app_clip_bundle_id" => "com.example.",
            _ => string.Empty,
        };

        // Two short links cannot have the same slug, and two domains not the same host.
        start += Unique("a#");
        string text = start.PadRight(length, 'a')[..length];

        // A label of a host has at most 63 characters.
        return member == "host" ? string.Concat(text.Select((character, index) => index % 60 == 59 ? '.' : character)) : text;
    }

    /// <summary>A list with this number of items that is valid for the member, apart from their number.</summary>
    private static JsonArray ListOf(string member, int count) => new(
        [.. Enumerable.Range(1, count).Select(item => member switch
        {
            "event_types" => JsonValue.Create("link.created"),
            "events" => new JsonObject { ["type"] = "session" },
            "cert_fingerprints" or "play_signing_fingerprints" => (JsonNode)item.ToString("x64", CultureInfo.InvariantCulture),
            "routing_rules" => new JsonObject
            {
                ["id"] = $"r{item}",
                ["when"] = item == count ? null : new JsonObject { ["country"] = new JsonArray("SK") },
                ["then"] = new JsonObject { ["action"] = "web", ["url"] = "https://example.com/" },
            },
            _ => (JsonNode)$"t{item}",
        })]);

    /// <summary>An object with this number of members, whose names a client chooses.</summary>
    private static JsonObject MapOf(int count, int nameLength = 10, int valueLength = 1) => new(
        [.. Enumerable.Range(1, count).Select(item => KeyValuePair.Create(
            string.Create(CultureInfo.InvariantCulture, $"utm_{item}").PadRight(nameLength, '_'),
            (JsonNode?)new string('a', valueLength)))]);

    private async Task<Installation> InstallAsync(string name)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, "full", Ct);
        Guid otherTenantId = await TestSeed.TenantAsync(Database, name + "-other", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);

        foreach (long linkId in (long[])[6000, 6001])
        {
            _ = await TestSeed.LinkAsync(
                Database, tenantId, domainId, $"link-{linkId}", "https://example.com/", linkId: linkId, cancellationToken: Ct);
        }

        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Documented') RETURNING id", [tenantId], Ct);
        Guid reportId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES (6000, $1, 'spam', 'new') RETURNING id",
            [tenantId],
            Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(settings =>
        {
            settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString();
            settings["Kyberware:Webhooks:MaxSubscriptionsPerTenant"] = "1000";
            settings["Kyberware:RateLimits:LoginHintPermitLimit"] = "1000";
            settings["Kyberware:RateLimits:LinkResolveAnonymousPerMinute"] = "1000";
            settings["Kyberware:RateLimits:EventsBurstLimit"] = "1000";
        });

        return new Installation(
            control.CreateDirectClient(),
            await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct),
            await ControlCredentials.IssueSdkKeyAsync(control, Database, tenantId, appId, Ct),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["/links/{id}"] = "/links/6000",
                ["/links/{link_id}"] = "/links/6001",
                ["/campaigns/{id}"] = $"/campaigns/{campaignId}",
                ["/domains/{id}"] = $"/domains/{domainId}",
                ["/apps/{id}"] = $"/apps/{appId}",
                ["/tenants/{id}"] = $"/tenants/{otherTenantId}",
                ["/abuse-reports/{report_id}"] = $"/abuse-reports/{reportId}",
            },
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // "#" is a number that no other request has.
                ["POST /api/v1/links"] = $$"""{"domain_id": "{{domainId}}", "target_url": "https://example.com/"}""",
                ["PATCH /api/v1/links/{id}"] = """{"target_url": "https://example.com/"}""",
                ["POST /api/v1/links/{id}/simulate"] = "{}",
                ["POST /api/v1/campaigns"] = """{"name": "Documented #"}""",
                ["PATCH /api/v1/campaigns/{id}"] = """{"name": "Documented #"}""",
                ["POST /api/v1/domains"] = """{"host": "documented-#.kyberware.test"}""",
                ["PATCH /api/v1/domains/{id}"] = """{"is_active": true}""",
                ["POST /api/v1/apps"] = """{"platform": "ios", "bundle_id": "com.example.documented#", "team_id": "ABCDE12345"}""",
                ["PATCH /api/v1/apps/{id}"] = """{"store_id": "id#"}""",
                ["POST /api/v1/tenants"] = """{"slug": "documented-#", "name": "Documented"}""",
                ["PATCH /api/v1/tenants/{id}"] = """{"name": "Documented #"}""",
                ["PATCH /api/v1/tenants/me"] = """{"name": "Documented #"}""",
                ["POST /api/v1/api-keys"] = """{"name": "Documented", "role": "viewer"}""",
                ["POST /api/v1/webhooks"] = $$"""{"url": "{{PublicUrl}}", "event_types": ["link.created"]}""",
                // Without the short link, the domains that this test made with a stricter consent mode count.
                ["POST /api/v1/claim-codes"] =
                    $$"""{"click_id": "{{control.Services.GetRequiredService<IClickIdCodec>().New(DateTimeOffset.UtcNow)}}", "link_id": "6000"}""",
                ["POST /api/v1/admin/abuse-reports/{report_id}/decision"] = """{"status": "triaged", "resolution_note": "Documented."}""",
                ["POST /api/v1/admin/links/{link_id}/quarantine"] = """{"reason": "Documented."}""",
                ["POST /api/v1/admin/links/{link_id}/quarantine/release"] = """{"reason": "Documented."}""",
                ["POST /abuse-reports"] = $$"""{"url": "https://{{host}}/link-6000", "reason": "spam"}""",
                ["POST /v1/resolve"] = """{"install_id": "documented-#", "platform": "ios"}""",
                ["POST /v1/resolve-link"] = $$"""{"url": "https://{{host}}/link-6000"}""",
                ["POST /v1/events"] = """{"install_id": "documented-#", "events": [{"type": "session"}]}""",
                ["POST /v1/login-hints"] = $$$"""{"login_key": "documented", "url": "https://{{{host}}}/link-6000", "consent": {"analytics": true, "attribution": true}}""",
            });
    }

    /// <summary>A control plane with one resource of each kind.</summary>
    private sealed class Installation(
        HttpClient client,
        ControlCredentials key,
        ControlCredentials sdkKey,
        Dictionary<string, string> identifiers,
        Dictionary<string, string> bodies) : IAsyncDisposable
    {
        /// <summary>For each operation, its path and a body that the control plane accepts.</summary>
        internal Dictionary<string, (string Path, string Body)> Bodies =>
            bodies.ToDictionary(entry => entry.Key, entry => (WithIdentifiers(entry.Key.Split(' ')[1]), entry.Value), StringComparer.Ordinal);

        /// <summary>The path of the resources of this test.</summary>
        internal string WithIdentifiers(string path) =>
            identifiers.Aggregate(path, (result, identifier) => result.Replace(identifier.Key, identifier.Value, StringComparison.Ordinal));

        /// <summary>The status and the body of an answer. For a refusal, what is wrong with which member.</summary>
        internal async Task<string> AnswerAsync(string method, string path, string? body)
        {
            ControlCredentials credential = path.StartsWith("/v1/", StringComparison.Ordinal) ? sdkKey : key;

            if (path.Contains("/stream", StringComparison.Ordinal))
            {
                // Nobody reads the stream to its end.
                using HttpResponseMessage stream = await credential.OpenAsync(client, path, Ct);

                return ((int)stream.StatusCode).ToString(CultureInfo.InvariantCulture);
            }

            using HttpResponseMessage response = await credential.SendRawAsync(client, new HttpMethod(method), path, body, headers: null, Ct);
            string text = await response.Content.ReadAsStringAsync(Ct);

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                JsonNode problem = JsonNode.Parse(text)!;
                text = problem["errors"]?.ToJsonString() ?? $"{problem["type"]} {problem["detail"]}";
            }

            return $"{(int)response.StatusCode} {text}";
        }

        public ValueTask DisposeAsync()
        {
            client.Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
