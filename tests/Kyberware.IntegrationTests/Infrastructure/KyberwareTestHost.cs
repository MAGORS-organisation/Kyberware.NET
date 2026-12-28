using Kyberware.Control.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// A real host, composed by its own <c>Program</c>, wired to the test database and cache.
/// </summary>
/// <typeparam name="TEntryPoint">Any public type from the host's assembly.</typeparam>
/// <remarks>
/// <para>
/// The entry point type is a plain options class rather than <c>Program</c>. Both hosts declare a
/// <c>public partial class Program</c> in the global namespace, so a test assembly that references
/// both cannot name either without an extern alias;
/// <see cref="WebApplicationFactory{TEntryPoint}"/> only ever uses the type to find the assembly,
/// and any public type of that assembly answers the question.
/// </para>
/// <para>
/// The composition root runs exactly as it does in production, with the same module registrations, and a
/// test controls the configuration. A test that replaced <c>ILinkStore</c> with a fake would stop being an
/// integration test somewhere around the first assertion. A test replaces a service only when the test network cannot offer it, as
/// <see cref="PublishedTxtRecords"/>, or when it has to see the call.
/// </para>
/// </remarks>
public class KyberwareTestHost<TEntryPoint> : WebApplicationFactory<TEntryPoint>
    where TEntryPoint : class
{
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _replaceServices;

    /// <summary>Creates the host.</summary>
    /// <param name="settings">Configuration, which entirely replaces the shipped files.</param>
    /// <param name="replaceServices">Replaces services, for example the DNS.</param>
    /// <exception cref="ArgumentNullException"><paramref name="settings"/> is <see langword="null"/>.</exception>
    public KyberwareTestHost(
        IReadOnlyDictionary<string, string?> settings,
        Action<IServiceCollection>? replaceServices = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        _replaceServices = replaceServices;
    }

    /// <summary>
    /// A client that does not follow redirects, because the redirect is what most of these tests
    /// are asserting on. It compares each answer with the OpenAPI document of the control plane, or with the metadata of
    /// the route of the edge node.
    /// </summary>
    /// <returns>The client.</returns>
    public HttpClient CreateDirectClient() => CreateDefaultClient(IsControl ? new DocumentedAnswers() : new DescribedAnswers());

    private static bool IsControl => typeof(TEntryPoint).Assembly == typeof(KyberwareControlOptions).Assembly;

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Testing rather than Development: the shipped appsettings.Development.json turns on
        // developer-facing behaviour that no test should be asserting against.
        builder.UseEnvironment(Environments.Staging);

        // The source folder of the service, so that its shipped appsettings.json is the base layer; every key the tests care about
        // is overridden below. Not the directory of the test binary: the build puts the file of only one of the two services there.
        builder.UseContentRoot(Path.Combine(DocumentedAnswers.Root, "src", typeof(TEntryPoint).Assembly.GetName().Name!));

        // UseSetting, not ConfigureAppConfiguration + AddInMemoryCollection. For a host built with
        // WebApplication.CreateBuilder the factory applies ConfigureAppConfiguration only when the
        // host's Program calls Build(), which is after Program has already read the configuration
        // it uses eagerly at composition time - the NpgsqlDataSource singleton takes its connection
        // string then. Values bound lazily through IOptions saw the override; the connection string
        // did not, and the host under test connected to localhost:5432 from appsettings.json. Host
        // settings are applied before Program runs, so both paths see the same configuration.
        foreach ((string key, string? value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        if (_replaceServices is not null)
        {
            builder.ConfigureTestServices(_replaceServices);
        }

        builder.ConfigureTestServices(static services =>
            services.AddSingleton<IStartupFilter>(IsControl ? new RouteNames() : new DescribedAnswers.Filter()));
    }
}
