using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;

using Kyberware.Control.Configuration;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The refresh of the GeoIP database in a running control plane: the worker starts with the host, takes its
/// advisory lock, downloads through the registered client and installs the file for the edge nodes.
/// </summary>
/// <remarks>
/// The unit tests say what the refresh accepts from a source. This is the wiring, which only a host has.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "KyberwareIntegrationTest disposes the host and the source at the end of the test.")]
public sealed class GeoIpRefreshTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private readonly string _directory = Directory.CreateTempSubdirectory("kyberware-geoip-").FullName;

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    [RequiresDockerFact]
    public async Task TheFirstDatabase_IsInstalled_WhenTheControlPlaneStarts()
    {
        // Not a readable database, but it has what the refresh looks for: the marker and the edition.
        byte[] database = [.. new byte[1024], 0xAB, 0xCD, 0xEF, .. "MaxMind.com"u8, 0x4D, .. "database_type"u8, 0x50, .. "GeoLite2-Country"u8];
        string source = await StartSourceAsync(database);
        string installed = Path.Combine(_directory, "geoip.mmdb");

        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
        {
            settings["Kyberware:Workers:Enabled"] = "true";
            settings["Kyberware:Workers:StartupJitterSeconds"] = "0";

            foreach (string other in (string[])["DomainVerification", "Rollup", "Retention", "WebhookDispatch", "UrlReputation"])
            {
                settings[$"Kyberware:Workers:{other}:Enabled"] = "false";
            }

            settings["Kyberware:Workers:GeoIpUpdate:Enabled"] = "true";
            settings["Kyberware:Workers:GeoIpUpdate:DownloadUrl"] = source + "/geoip.mmdb";
            settings["Kyberware:Workers:GeoIpUpdate:ChecksumUrl"] = source + "/geoip.mmdb.sha256";
            settings["Kyberware:Workers:GeoIpUpdate:AllowPrivateSource"] = "true";
            settings["Kyberware:Workers:GeoIpUpdate:DatabasePath"] = installed;
        });
        using HttpClient client = host.CreateDirectClient();

        await Eventually.TrueAsync(
            () => Task.FromResult(File.Exists(installed + ".source")),
            "the first pass of the refresh",
            Ct);

        Assert.Equal(database, await File.ReadAllBytesAsync(installed, Ct));
        using HttpResponseMessage health = await client.GetAsync("/healthz", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    /// <summary>Starts a mirror on loopback with the database and its checksum.</summary>
    private async Task<string> StartSourceAsync(byte[] database)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        WebApplication server = builder.Build();
        DisposeWithTest(server);
        server.MapGet("/geoip.mmdb", () => Results.Bytes(database));
        server.MapGet("/geoip.mmdb.sha256", () => Results.Text(Convert.ToHexStringLower(SHA256.HashData(database)) + "  geoip.mmdb\n"));
        await server.StartAsync(Ct);

        return server.Urls.First();
    }
}
