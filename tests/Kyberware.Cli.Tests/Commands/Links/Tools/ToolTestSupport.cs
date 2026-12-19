using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

/// <summary>Fixtures and fake server answers shared by the tests of <c>links import</c>, <c>qr</c> and <c>test</c>.</summary>
internal static class ToolTestSupport
{
    public const string LinksPath = "/api/v1/links";

    public const string BulkPath = "/api/v1/links/bulk";

    public const string DomainsPath = "/api/v1/domains";

    public const string TemplatesPath = "/api/v1/links/templates";

    public const string SimulatePath = LinkFixtures.LinkPath + "/simulate";

    public const string QrPath = "/" + LinkFixtures.Slug + "/qr";

    public const string TemplatePath = TemplatesPath + "/" + LinkFixtures.TemplateId;

    /// <summary>The start of a PNG image of the given width: signature and IHDR chunk.</summary>
    public static byte[] Png(int width)
    {
        byte[] bytes = new byte[33];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)width);
        bytes[24] = 8;
        return bytes;
    }

    /// <summary>A binary answer with a media type.</summary>
    public static HttpResponseMessage Bytes(byte[] body, string mediaType, HttpStatusCode status = HttpStatusCode.OK)
    {
        ByteArrayContent content = new(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(status) { Content = content };
    }

    /// <summary>Signs in and answers the fixture link by its id and the domain list with the fixture domain.</summary>
    public static async Task SignInWithLinkAsync(CliHarness cli, Action<JsonObject>? change = null, bool domainActive = true)
    {
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, change is null ? LinkFixtures.Link() : LinkFixtures.Link(change));
        AnswerDomains(cli, domainActive);
    }

    /// <summary>Answers the domain list with the fixture domain, the default one.</summary>
    public static void AnswerDomains(CliHarness cli, bool active = true) =>
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject(isActive: active)));

    /// <summary>The rows of a bulk request body: one JSON object per line.</summary>
    public static List<JsonObject> BulkRows(CapturedRequest request)
    {
        Assert.NotNull(request.Body);
        Assert.EndsWith("\n", request.Body, StringComparison.Ordinal);
        return request.Body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Assert.IsType<JsonObject>(JsonNode.Parse(line)))
            .ToList();
    }

    /// <summary>The <c>ref</c> of every row of a bulk request.</summary>
    public static List<string> Refs(CapturedRequest request) =>
        BulkRows(request).Select(row => (string)row["ref"]!).ToList();

    /// <summary>A success line for a row.</summary>
    public static string Created(string reference, string id, string slug) =>
        new JsonObject
        {
            ["ref"] = reference,
            ["ok"] = true,
            ["id"] = id,
            ["short_url"] = "https://" + LinkFixtures.LinkHost + "/" + slug,
        }.ToJsonString();

    /// <summary>A failure line for a row.</summary>
    public static string Failed(string? reference, string type, string detail)
    {
        JsonObject line = new()
        {
            ["ok"] = false,
            ["error"] = "https://kyberware.net/problems/" + type,
            ["detail"] = detail,
        };
        if (reference is not null)
        {
            line["ref"] = reference;
        }

        return line.ToJsonString();
    }

    /// <summary>Answers every bulk request with a success line per row it carries, ids counting up from 1001.</summary>
    public static void AnswerBulkCreated(CliHarness cli)
    {
        int next = 1001;
        cli.AnswerWith(HttpMethod.Post, BulkPath, _ =>
        {
            List<JsonObject> rows = BulkRows(cli.Requests[^1]);
            List<string> lines = [];
            foreach (JsonObject row in rows)
            {
                string id = (next++).ToString(CultureInfo.InvariantCulture);
                string slug = row["link"]?["slug"]?.GetValue<string>() ?? "gen" + id;
                lines.Add(Created((string)row["ref"]!, id, slug));
            }

            return CliHarness.NdjsonResponse(lines);
        });
    }
}
