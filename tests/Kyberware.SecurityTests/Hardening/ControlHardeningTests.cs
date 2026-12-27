using Kyberware.Control.Configuration;
using Kyberware.Control.Infrastructure;
using Kyberware.SecurityTests.Infrastructure;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kyberware.SecurityTests.Hardening;

/// <summary>
/// Control-plane hardening regressions: OpenAPI/Scalar gating and baseline security headers in
/// Production, plus fallback console CSP hygiene.
/// </summary>
public sealed class ControlHardeningTests
{
    [Fact]
    public async Task Production_WithoutExposeApiDocs_DoesNotServeOpenApiOrScalar()
    {
        using var host = new ControlProdHost(exposeApiDocs: false);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", TestContext.Current.CancellationToken);

        // The answer is the one for a path that does not exist. It does not say that the server could have the document.
        Assert.Equal(HttpStatusCode.NotFound, openApi.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, scalar.StatusCode);
        Assert.Equal("nosniff", Assert.Single(openApi.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(openApi.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(openApi.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task Production_WithExposeApiDocs_ServesOpenApiWithBaselineSecurityHeaders()
    {
        using var host = new ControlProdHost(exposeApiDocs: true);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        Assert.Equal("nosniff", Assert.Single(openApi.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(openApi.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(openApi.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task Production_ByDefault_DoesNotServeMetrics()
    {
        using var host = new ControlProdHost(exposeApiDocs: false);
        using HttpClient client = host.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/metrics", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class ControlProdHost(bool exposeApiDocs) : WebApplicationFactory<KyberwareControlOptions>
    {
        private IReadOnlyDictionary<string, string?> Settings =>
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=kyberware_security_tests;Username=kyberware;Password=kyberware;Timeout=1;Command Timeout=1",
                ["ConnectionStrings:Valkey"] = string.Empty,
                ["Kyberware:Crypto:MasterSecret"] = "kyberware-security-tests-master-secret-000000000000000",
                ["Kyberware:Workers:Enabled"] = "false",
                ["Kyberware:Bootstrap:Enabled"] = "false",
                ["Kyberware:Control:ExposeApiDocs"] = exposeApiDocs ? "true" : "false",
            };

        protected override IHost CreateHost(IHostBuilder builder) =>
            TestHostEnvironment.RunWithEnvironment(Settings, () => base.CreateHost(builder));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(Settings));
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        }
    }
}
