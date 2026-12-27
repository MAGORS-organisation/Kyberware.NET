using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// JSON answers of the link API for the fake server: links, link pages, domains, apps, templates and
/// simulations, each as a <see cref="JsonObject"/> a test can change before it is serialized. The
/// examples use the slug <c>autumn</c> on <c>go.example.com</c>.
/// </summary>
internal static class LinkFixtures
{
    public const string LinkId = "7319422148110589953";

    public const string OtherLinkId = "7319422148110589954";

    public const string LinkHost = "go.example.com";

    public const string OtherHost = "links.example.org";

    public const string Slug = "autumn";

    public const string ShortLink = LinkHost + "/" + Slug;

    public const string ShortUrl = "https://" + ShortLink;

    public const string TargetUrl = "https://shop.example.com/autumn";

    public const string TenantId = "0193a7c2-5b1e-7c3d-9f00-1234567890ab";

    public const string DomainId = "0193a7c2-0000-7000-8000-00000000d001";

    public const string OtherDomainId = "0193a7c2-0000-7000-8000-00000000d002";

    public const string AppId = "0193a7c2-0000-7000-8000-00000000a001";

    public const string AndroidAppId = "0193a7c2-0000-7000-8000-00000000a002";

    public const string TemplateId = "0193a7c2-0000-7000-8000-00000000c001";

    /// <summary>The path of the link with <see cref="LinkId"/>.</summary>
    public const string LinkPath = "/api/v1/links/" + LinkId;

    /// <summary>
    /// A link: active, version 3, one default web rule to <see cref="TargetUrl"/>, no tags, UTM or
    /// Open Graph metadata.
    /// </summary>
    public static JsonObject LinkObject(
        string slug = Slug,
        string id = LinkId,
        string host = LinkHost,
        string domainId = DomainId,
        int version = 3) =>
        new()
        {
            ["id"] = id,
            ["tenant_id"] = TenantId,
            ["domain_id"] = domainId,
            ["host"] = host,
            ["slug"] = slug,
            ["short_url"] = "https://" + host + "/" + slug,
            ["qr_url"] = "https://" + host + "/" + slug + "/qr",
            ["title"] = "Autumn sale",
            ["target_url"] = TargetUrl,
            ["routing_rules"] = new JsonArray(DefaultRule()),
            ["og"] = new JsonObject(),
            ["utm"] = new JsonObject(),
            ["tags"] = new JsonArray(),
            ["is_active"] = true,
            ["version"] = version,
            ["created_at"] = "2026-11-20T10:00:00+00:00",
            ["updated_at"] = "2026-11-28T09:30:00+00:00",
        };

    /// <summary>A link as JSON text.</summary>
    public static string Link(string slug = Slug, string id = LinkId, string host = LinkHost, string domainId = DomainId, int version = 3) =>
        LinkObject(slug, id, host, domainId, version).ToJsonString();

    /// <summary>The default link changed by <paramref name="change"/>, as JSON text.</summary>
    public static string Link(Action<JsonObject> change)
    {
        JsonObject link = LinkObject();
        change(link);
        return link.ToJsonString();
    }

    /// <summary>The default rule: <c>{"id":"default","then":{"action":"web","url":&lt;target&gt;}}</c>.</summary>
    public static JsonObject DefaultRule(string url = TargetUrl) =>
        new()
        {
            ["id"] = "default",
            ["then"] = new JsonObject { ["action"] = "web", ["url"] = url },
        };

    /// <summary>A page of <c>GET /api/v1/links</c>.</summary>
    public static string Page(IEnumerable<JsonObject> items, string? nextCursor = null)
    {
        JsonObject page = new()
        {
            ["items"] = new JsonArray(items.Select(item => (JsonNode?)item).ToArray()),
        };
        if (nextCursor is not null)
        {
            page["next_cursor"] = nextCursor;
        }

        return page.ToJsonString();
    }

    /// <summary>A page of <c>GET /api/v1/links</c> with the given links and no further page.</summary>
    public static string Page(params JsonObject[] items) => Page(items, nextCursor: null);

    /// <summary>A domain.</summary>
    public static JsonObject DomainObject(string host = LinkHost, string id = DomainId, bool isDefault = true, bool isActive = true) =>
        new()
        {
            ["id"] = id,
            ["tenant_id"] = TenantId,
            ["host"] = host,
            ["is_default"] = isDefault,
            ["is_active"] = isActive,
            ["tls_status"] = "ok",
            ["aasa_status"] = "ok",
            ["assetlinks_status"] = "ok",
            ["created_at"] = "2026-11-01T10:00:00+00:00",
        };

    /// <summary>The answer of <c>GET /api/v1/domains</c>.</summary>
    public static string Domains(params JsonObject[] domains) =>
        new JsonObject
        {
            ["items"] = new JsonArray(domains.Select(domain => (JsonNode?)domain).ToArray()),
        }.ToJsonString();

    /// <summary>A registered app paired with the link domain.</summary>
    public static JsonObject AppObject(
        string platform = "ios",
        string bundleId = "com.example.shop",
        string id = AppId,
        string? storeUrl = null,
        string? storeId = "id123456789",
        string domainId = DomainId)
    {
        JsonObject app = new()
        {
            ["id"] = id,
            ["tenant_id"] = TenantId,
            ["platform"] = platform,
            ["bundle_id"] = bundleId,
            ["cert_fingerprints"] = new JsonArray(),
            ["domain_ids"] = new JsonArray((JsonNode?)domainId),
            ["warnings"] = new JsonArray(),
            ["created_at"] = "2026-11-02T10:00:00+00:00",
        };
        if (storeUrl is not null)
        {
            app["store_url"] = storeUrl;
        }

        if (storeId is not null)
        {
            app["store_id"] = storeId;
        }

        return app;
    }

    /// <summary>The answer of <c>GET /api/v1/apps</c>.</summary>
    public static string Apps(params JsonObject[] apps) =>
        new JsonObject
        {
            ["items"] = new JsonArray(apps.Select(app => (JsonNode?)app).ToArray()),
        }.ToJsonString();

    /// <summary>A link template with UTM defaults and no rules.</summary>
    public static JsonObject TemplateObject(string name = "Autumn", string id = TemplateId) =>
        new()
        {
            ["id"] = id,
            ["name"] = name,
            ["utm"] = new JsonObject { ["utm_campaign"] = "autumn" },
            ["routing_rules"] = new JsonArray(),
            ["og"] = new JsonObject(),
            ["tags"] = new JsonArray((JsonNode?)"q4"),
            ["created_at"] = "2026-11-10T10:00:00+00:00",
        };

    /// <summary>The answer of <c>GET /api/v1/campaigns</c>.</summary>
    public static string Templates(params JsonObject[] templates) =>
        new JsonObject
        {
            ["items"] = new JsonArray(templates.Select(template => (JsonNode?)template).ToArray()),
        }.ToJsonString();

    /// <summary>One item of <c>trace</c> in the answer of a simulation.</summary>
    public static JsonObject Step(int number, string id, string result, string reason, string? detail = null)
    {
        JsonObject step = new()
        {
            ["rule_number"] = number,
            ["rule_id"] = id,
            ["result"] = result,
            ["reason"] = reason,
        };
        if (detail is not null)
        {
            step["detail"] = detail;
        }

        return step;
    }

    /// <summary>The answer of <c>POST /api/v1/links/{id}/simulate</c>.</summary>
    public static string Simulate(
        string? matchedRuleId = "default",
        string decision = "web",
        string? url = TargetUrl,
        string? storeUrl = null,
        params JsonObject[] trace)
    {
        JsonObject result = new()
        {
            ["decision"] = decision,
            ["ab_bucket"] = 82,
            ["consent_mode"] = "aggregate_only",
            ["trace"] = new JsonArray(trace.Select(step => (JsonNode?)step).ToArray()),
        };
        if (matchedRuleId is not null)
        {
            result["matched_rule_id"] = matchedRuleId;
        }

        if (url is not null)
        {
            result["url"] = url;
        }

        if (storeUrl is not null)
        {
            result["store_url"] = storeUrl;
        }

        return result.ToJsonString();
    }
}
