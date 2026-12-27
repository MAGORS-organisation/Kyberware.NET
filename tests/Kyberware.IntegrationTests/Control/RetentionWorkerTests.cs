using Kyberware.Control.Configuration;

namespace Kyberware.IntegrationTests.Control;

/// <summary>One pass of the retention worker, as the control plane runs it.</summary>
public sealed class RetentionWorkerTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>
    /// The tables that the worker cleans outside the analytics module. Each row has its own end, and the worker keeps it for
    /// one more day.
    /// </summary>
    [RequiresDockerFact]
    public async Task APass_DeletesWhatExpired_AndKeepsTheRest()
    {
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO tenants (slug, name) VALUES ('retention', 'Retention');
            INSERT INTO claim_codes (tenant_id, code_hash, click_id, expires_at)
                SELECT id, decode(word, 'escape'), word, end_at FROM tenants, (VALUES ('old', now() - interval '2 days'), ('kept', now())) AS v (word, end_at);
            INSERT INTO click_login_hints (tenant_id, login_key_hash, click_id, occurred_at, expires_at)
                SELECT id, decode(word, 'escape'), word, end_at, end_at FROM tenants, (VALUES ('old', now() - interval '2 days'), ('kept', now())) AS v (word, end_at);
            INSERT INTO idempotency_records (tenant_id, endpoint, key, request_hash, response_status, expires_at)
                SELECT id, 'POST /', word, '', 201, end_at FROM tenants, (VALUES ('old', now() - interval '2 days'), ('kept', now() + interval '1 hour')) AS v (word, end_at);
            """,
            cancellationToken: Ct);

        KyberwareTestHost<KyberwareControlOptions> control = StartControl(settings => KyberwareTestSettings.RunOnly(settings, "Retention"));
        using HttpClient client = control.CreateClient();

        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM analytics_retention_runs WHERE status = 'ok'", cancellationToken: Ct) == 1,
            "the retention worker records a successful pass",
            Ct,
            TimeSpan.FromSeconds(30));

        Assert.Equal(
            ["claim_codes kept", "click_login_hints kept", "idempotency_records kept"],
            await Sql.StringsAsync(
                Database.DataSource,
                """
                SELECT 'claim_codes ' || click_id FROM claim_codes
                UNION ALL SELECT 'click_login_hints ' || click_id FROM click_login_hints
                UNION ALL SELECT 'idempotency_records ' || key FROM idempotency_records
                ORDER BY 1
                """,
                cancellationToken: Ct));
    }
}
