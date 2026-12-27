using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;

// .NET Aspire app host for local development. One command brings up the
// backing services, both processes and the dashboard:
//
//     aspire run --project deploy/aspire/Kyberware.AppHost
//
// This file exists only to describe the local topology. It is not a deployment mechanism: production
// runs the two container images from deploy/ with their own configuration, so nothing here may be the
// only place a required setting is written down.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

// Persistent rather than session-scoped, and on a named volume, so that the schema a developer
// migrated and the links they created survive stopping the app host. A throwaway database would mean
// re-running the migration and re-seeding before every debugging session.
IResourceBuilder<PostgresServerResource> postgres = builder
    .AddPostgres("postgres")
    .WithImageTag("19")
    .WithDataVolume("kyberware-postgres-data")
    .WithLifetime(ContainerLifetime.Persistent);

// The resource name is the connection string name only when WithReference does not override it; the
// database itself is "kyberware", matching the migration and the compose file in deploy/.
IResourceBuilder<PostgresDatabaseResource> database = postgres.AddDatabase("kyberware-postgres", "kyberware");

// Valkey rather than Redis. Aspire ships no Valkey-specific resource, and none is needed: the
// wire protocol and the health check are the same, so the Redis resource with the Valkey image is the
// whole difference. Pinned to the major tag rather than latest so that a rebuild months from now
// still starts the container a developer last tested against.
IResourceBuilder<RedisResource> valkey = builder
    .AddRedis("valkey")
    .WithImage("valkey/valkey", "8")
    .WithLifetime(ContainerLifetime.Persistent);

// The connection strings are named Postgres and Valkey, and both processes read exactly those keys.
// connectionName pins that contract here rather than forcing the resource names to double as
// configuration keys.
//
// The control plane has the workers and the administrative API. The migrations own the schema, so apply
// them first (dotnet ef database update). The control plane waits for the database because it looks for a
// tenant when it starts. On an empty database it creates the first tenant with the owner key
// KYBERWARE_BOOTSTRAP_INITIAL_API_KEY: from the environment, else from deploy/.env (which setup-dev.ps1 /
// setup-dev.sh write). With neither, the variable is left unset, so a key in Kyberware.Control's own user
// secrets still applies.
string? ownerKey = builder.Configuration["KYBERWARE_BOOTSTRAP_INITIAL_API_KEY"];

if (string.IsNullOrWhiteSpace(ownerKey))
{
    const string Setting = "KYBERWARE_BOOTSTRAP_INITIAL_API_KEY=";
    string envFile = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", ".env"));

    if (File.Exists(envFile))
    {
        ownerKey = File.ReadLines(envFile)
            .Where(line => line.StartsWith(Setting, StringComparison.Ordinal))
            .Select(line => line[Setting.Length..].Trim())
            .LastOrDefault();
    }
}

// The services are registered by project path (relative to this directory) rather than through
// generated Projects.* types, which Aspire 17 made obsolete together with Aspire.AppHost.Sdk.
IResourceBuilder<DotnetProjectResource> control = builder
    .AddDotnetProject("kyberware-control", "../../../src/Kyberware.Control/Kyberware.Control.csproj")
    .WithReference(database, connectionName: "Postgres")
    .WithReference(valkey, connectionName: "Valkey");

if (!string.IsNullOrWhiteSpace(ownerKey))
{
    control = control.WithEnvironment("Kyberware__Bootstrap__InitialApiKey", ownerKey);
}

control
    .WaitFor(database)
    .WaitFor(valkey)
    .WithHttpHealthCheck("/healthz")
    .WithExternalHttpEndpoints();

// The data plane. It deliberately does not wait for the control plane: the edge must
// start and serve from cache when its dependencies are unavailable, and a start-up ordering
// constraint here would quietly hide a regression in that behaviour.
builder
    .AddDotnetProject("kyberware-edge", "../../../src/Kyberware.Edge/Kyberware.Edge.csproj")
    .WithReference(database, connectionName: "Postgres")
    .WithReference(valkey, connectionName: "Valkey")
    .WaitFor(database)
    .WaitFor(valkey)
    .WithHttpHealthCheck("/healthz")
    .WithExternalHttpEndpoints();

await builder.Build().RunAsync();
