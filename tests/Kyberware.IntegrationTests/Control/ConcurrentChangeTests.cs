using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.ApiKeys;
using Kyberware.Control.Identity;
using Kyberware.Persistence.Repositories;
using Kyberware.Persistence.Tenancy;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Rules that look at other rows before a change, kept while the other rows change at the same moment.
/// </summary>
/// <remarks>
/// The races are made, not hoped for: a second connection holds a lock, every call is started only when the
/// server reports the one before it as waiting, and the lock is released when all of them wait.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class ConcurrentChangeTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>Stops an administrative call after its change, when it stores the audit entry.</summary>
    private const string HoldBackAuditEntries = "LOCK TABLE audit_log IN SHARE ROW EXCLUSIVE MODE";

    [RequiresDockerFact]
    public async Task TwoOwnerKeysThatRevokeThemselves_LeaveOneOfThem()
    {
        Fixture fixture = await SeedAsync("race-owner-keys");
        ControlCredentials other = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, "owner", Ct);
        IReadOnlyList<string> ids = await Sql.StringsAsync(Database.DataSource, "SELECT id::text FROM api_keys ORDER BY created_at", cancellationToken: Ct);
        using HttpClient client = fixture.Host.CreateDirectClient();

        // Both keys are verified before the race. The first use of a key updates its row, and that alone
        // would make the second call wait, long before it comes to the rule.
        foreach (ControlCredentials key in new[] { fixture.Key, other })
        {
            using HttpResponseMessage response = await key.GetAsync(client, "/api/v1/tenants/me", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => fixture.Key.DeleteAsync(client, "/api/v1/api-keys/" + ids[0], Ct),
            () => other.DeleteAsync(client, "/api/v1/api-keys/" + ids[1], Ct));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers);
        Assert.Equal(
            [ids[1]],
            await Sql.StringsAsync(Database.DataSource, "SELECT id::text FROM api_keys WHERE revoked_at IS NULL", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task AKeyThatTwoSignedInOwnersRevoke_IsRevokedAndRecordedOnce()
    {
        // It is also the tenant's only key. An owner who signs in needs none, so the rule for the last key
        // does not apply.
        Fixture fixture = await SeedAsync("race-signed-in");
        Guid id = await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM api_keys", cancellationToken: Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => RevokeAsSignedInOwnerAsync(fixture, id),
            () => RevokeAsSignedInOwnerAsync(fixture, id));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Equal(1L, await EntriesAsync("api_key.revoked"));
    }

    [RequiresDockerFact]
    public async Task ALinkThatIsDeletedTwice_IsDeletedAndRecordedOnce()
    {
        Fixture fixture = await SeedAsync("race-deleted-twice");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Equal(1L, await EntriesAsync("link.deleted"));
    }

    [RequiresDockerFact]
    public async Task ALinkThatIsReportedWhileItIsDeleted_StaysWithItsReport()
    {
        Fixture fixture = await SeedAsync("race-report");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            "INSERT INTO abuse_reports (link_id, tenant_id, reason) VALUES ($1, $2, 'phishing')",
            [fixture.LinkId, fixture.TenantId],
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.Conflict], answers);
        Assert.Equal(["new"], await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task ALinkWhoseReportIsReopenedWhileItIsDeleted_StaysWithItsReport()
    {
        Fixture fixture = await SeedAsync("race-reopened");
        using HttpClient client = fixture.Host.CreateDirectClient();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES ($1, $2, 'phishing', 'rejected')",
            [fixture.LinkId, fixture.TenantId],
            Ct);

        HttpStatusCode[] answers = await BehindAsync(
            "UPDATE abuse_reports SET status = 'confirmed'",
            [],
            () => DeleteLinkAsync(fixture, client));

        Assert.Equal([HttpStatusCode.Conflict], answers);
        Assert.Equal(["confirmed"], await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task AReportAboutALinkThatIsBeingDeleted_IsAcknowledgedLikeAnyOther()
    {
        Fixture fixture = await SeedAsync("race-deleted");
        using HttpClient client = fixture.Host.CreateDirectClient();

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => client.PostAsync(
                new Uri("/abuse-reports", UriKind.Relative),
                new StringContent(
                    $$"""{"url": "https://{{fixture.DomainHost}}/raced", "reason": "phishing"}""",
                    Encoding.UTF8,
                    "application/json"),
                Ct));

        // The form never says whether the link exists, so a link that is gone is no error either.
        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Accepted], answers);
        Assert.Empty(await ReportsAsync());
    }

    [RequiresDockerFact]
    public async Task AReportThatIsDecidedWhileItsLinkIsDeleted_IsNotFound()
    {
        Fixture fixture = await SeedAsync("race-decided");
        using HttpClient client = fixture.Host.CreateDirectClient();
        Guid reportId = await Sql.ScalarAsync<Guid>(
            Database.DataSource,
            "INSERT INTO abuse_reports (link_id, tenant_id, reason, status) VALUES ($1, $2, 'phishing', 'rejected') RETURNING id",
            [fixture.LinkId, fixture.TenantId],
            Ct);

        HttpStatusCode[] answers = await BehindAsync(
            HoldBackAuditEntries,
            [],
            () => DeleteLinkAsync(fixture, client),
            () => fixture.Key.PostRawAsync(
                client,
                "/api/v1/admin/abuse-reports/" + reportId.ToString() + "/decision",
                """{"status": "confirmed", "resolution_note": "The complaint was repeated."}""",
                Ct));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NotFound], answers);
        Assert.Empty(await ReportsAsync());
    }

    /// <summary>
    /// Runs a statement in a transaction of its own, starts the calls in turn behind it, and commits the
    /// statement when all of them wait for a lock.
    /// </summary>
    /// <returns>The status of every call, in the order of the calls.</returns>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The statements are the literals of this class; the values are parameters.")]
    private async Task<HttpStatusCode[]> BehindAsync(
        string statement,
        object[] parameters,
        params Func<Task<HttpResponseMessage>>[] calls)
    {
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(Ct);

        await using (NpgsqlCommand command = new(statement, connection, transaction))
        {
            foreach (object parameter in parameters)
            {
                _ = command.Parameters.Add(new NpgsqlParameter { Value = parameter });
            }

            _ = await command.ExecuteNonQueryAsync(Ct);
        }

        List<Task<HttpResponseMessage>> started = [];

        foreach (Func<Task<HttpResponseMessage>> call in calls)
        {
            started.Add(call());

            // The first call can also be the first one that its host answers at all, and on a busy machine
            // that alone takes longer than the default deadline.
            await Eventually.TrueAsync(
                async () => await WaitingAsync() == started.Count,
                string.Create(CultureInfo.InvariantCulture, $"call {started.Count} to wait for a lock"),
                Ct,
                TimeSpan.FromMinutes(1));
        }

        await transaction.CommitAsync(Ct);

        List<HttpStatusCode> answers = [];

        foreach (Task<HttpResponseMessage> call in started)
        {
            using HttpResponseMessage response = await call;
            answers.Add(response.StatusCode);
        }

        return [.. answers];
    }

    private Task<long> WaitingAsync() =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            cancellationToken: Ct);

    private Task<long> EntriesAsync(string action) =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = $1", [action], Ct);

    private Task<IReadOnlyList<string>> ReportsAsync() =>
        Sql.StringsAsync(Database.DataSource, "SELECT status FROM abuse_reports", cancellationToken: Ct);

    private static Task<HttpResponseMessage> DeleteLinkAsync(Fixture fixture, HttpClient client) =>
        fixture.Key.DeleteAsync(
            client,
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/links/{fixture.LinkId}"),
            Ct);

    /// <summary>Calls the endpoint as an owner who signed in. The test hosts have no identity provider.</summary>
    private static async Task<HttpResponseMessage> RevokeAsSignedInOwnerAsync(Fixture fixture, Guid keyId)
    {
        await using AsyncServiceScope scope = fixture.Host.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        using IDisposable tenant = services.GetRequiredService<ITenantContext>().BeginScope(fixture.TenantId);
        DefaultHttpContext http = new()
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(KyberwareClaimTypes.TenantId, fixture.TenantId.ToString()),
                    new Claim(KyberwareClaimTypes.ActorId, Guid.NewGuid().ToString()),
                    new Claim(KyberwareClaimTypes.ActorType, KyberwareCaller.UserActor),
                    new Claim(KyberwareClaimTypes.Role, KyberwareRoles.Owner),
                ],
                "Test")),
        };

        IResult result = await ManageApiKeys.RevokeAsync(
            keyId,
            http,
            services.GetRequiredService<ApiKeyRepository>(),
            services.GetRequiredService<AuditLogWriter>(),
            services.GetRequiredService<KyberwareCredentialCache>(),
            services.GetRequiredService<TimeProvider>(),
            Ct);

        return new HttpResponseMessage((HttpStatusCode)Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value);
    }

    private async Task<Fixture> SeedAsync(string name)
    {
        string host = TestSeed.UniqueHost(name);
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "raced", "https://example.com/", cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(
            settings => settings["Kyberware:Control:InstanceTenantId"] = tenantId.ToString());
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(controlHost, Database, tenantId, "owner", Ct);

        return new Fixture(controlHost, key, tenantId, linkId, host);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials Key,
        Guid TenantId,
        long LinkId,
        string DomainHost);
}
