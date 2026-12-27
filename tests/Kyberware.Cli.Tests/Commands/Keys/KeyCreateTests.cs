using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Keys;

public sealed class KeyCreateTests
{
    private const string CopyWarning = "! Copy the key now: Kyberware shows it only this once and keeps only a hash of it.";

    private const string SignIn = "· Sign in with it: run `kyberware login` and paste the key, or set KYBERWARE_API_KEY for scripts.";

    private const string NextOwnerKey =
        "· Create the next owner key before 2027-03-01 12:00: an expired owner key cannot create one, and nothing else restores key"
        + " management.";

    private const string ScopesUnknown = "· Scopes: those the role allows, or those of the key in use when it is limited.";

    private const string MaybeCreatedHint =
        "  A key may have been created without its secret reaching you; `kyberware keys list` shows it, and `kyberware keys revoke"
        + " <prefix>` removes it.";

    private const string SecretLine = "  Key  " + WorkspaceFixtures.NewKeySecret;

    private const string AllScopes =
        "Scopes: links:read, links:write, domains:read, domains:write, apps:read, apps:write, tenants:read, tenants:write, keys:read,"
        + " keys:write, analytics:read.";

    /// <summary>Command lines the CLI refuses before any request, with the message, in the order the checks run.</summary>
    public static TheoryData<string[], string> UsageErrors => new()
    {
        { new[] { "--role", "owner" }, "Name the key with --name, for example --name laptop." },
        { new[] { "--name", "  ", "--role", "owner" }, "Name the key with --name, for example --name laptop." },
        { new[] { "--name", "", "--role", "root" }, "Name the key with --name, for example --name laptop." },
        { new[] { "--name", new string('n', 201), "--role", "owner" }, "The key name must be 1 to 200 characters." },
        { new[] { "--name", new string('n', 201), "--role", "root" }, "The key name must be 1 to 200 characters." },
        { new[] { "--name", "laptop" }, "Choose the role with --role owner, admin, editor or viewer." },
        { new[] { "--name", "laptop", "--role", " " }, "Choose the role with --role owner, admin, editor or viewer." },
        { new[] { "--name", "laptop", "--role", "root" }, "--role must be owner, admin, editor or viewer." },
        { new[] { "--name", "laptop", "--role", "root", "--scope", "links:delete" }, "--role must be owner, admin, editor or viewer." },
        {
            new[] { "--name", "laptop", "--role", "owner", "--scope", "links:read, Links:Delete" },
            "Unknown scope \"Links:Delete\". " + AllScopes
        },
        {
            new[] { "--name", "laptop", "--role", "owner", "--scope", "sdk:ingest", "--expires-in", "90d", "--expires-at", "2027-01-01" },
            "Unknown scope \"sdk:ingest\". " + AllScopes
        },
        {
            new[] { "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--expires-at", "2027-01-01" },
            "Use either --expires-in or --expires-at, not both."
        },
        { new[] { "--name", "laptop", "--role", "owner", "--expires-in", "90" }, "--expires-in needs a duration such as 90d, 12h or 30m." },
        { new[] { "--name", "laptop", "--role", "owner", "--expires-in", "30s" }, "--expires-in must be between 1 minute and 3650 days." },
        {
            new[] { "--name", "laptop", "--role", "owner", "--expires-in", "3651d" },
            "--expires-in must be between 1 minute and 3650 days."
        },
        {
            new[] { "--name", "laptop", "--role", "owner", "--expires-at", "2026-12-01T12:00:00Z" },
            "--expires-at is in the past. Give a time in the future."
        },
        {
            new[] { "--name", "laptop", "--role", "owner", "--expires-at", "2026-11-30" },
            "--expires-at is in the past. Give a time in the future."
        },
        {
            new[] { "--name", "laptop", "--role", "owner", "--expires-at", "soon" },
            "\"soon\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z."
        },
    };

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public async Task Invalid_options_are_refused_before_any_request(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["keys", "create", .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Without_name_and_role_both_are_asked_for_with_an_example()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("keys", "create");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Name the key and choose its role.",
                "  For example `kyberware keys create --name laptop --role owner --expires-in 90d`.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_key_pasted_as_a_scope_is_not_repeated()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--scope", CliHarness.OtherApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Unknown scope \"[redacted]\". " + AllScopes, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_key_pasted_as_the_expiry_time_is_not_repeated()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-at", CliHarness.OtherApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            "✗ \"[redacted]\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_body_holds_the_trimmed_name_the_role_in_lower_case_no_scopes_and_the_expiry()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey(), WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "create", "--name", " laptop ", "--role", "Owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath));
        JsonObject expected = new()
        {
            ["name"] = "laptop",
            ["role"] = "owner",
            ["scopes"] = new JsonArray(),
            ["expires_at"] = "2027-03-01T12:00:00+00:00",
        };
        JsonObject body = KeyTestSupport.Body(post);
        Assert.True(JsonNode.DeepEquals(expected, body), "Unexpected body: " + body.ToJsonString());
        Assert.StartsWith("application/json", post.ContentType, StringComparison.Ordinal);
        KeyTestSupport.AssertIdempotencyKey(post);
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Scopes_are_sent_distinct_and_in_lower_case()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceFixtures.ApiKeyCreatedObject("ci-links", "editor"));

        int exit = await cli.RunAsync(
            "keys",
            "create",
            "--name",
            "ci-links",
            "--role",
            "editor",
            "--scope",
            "Links:Read",
            "--scope",
            "links:write, links:read",
            "--expires-in",
            "90d");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = KeyTestSupport.Body(Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath)));
        Assert.True(
            JsonNode.DeepEquals(new JsonArray("links:read", "links:write"), body["scopes"]),
            "Unexpected scopes: " + body.ToJsonString());
    }

    [Fact]
    public async Task Expires_at_without_an_offset_is_local_time()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.LocalTimeZone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-at", "2027-03-01T14:00");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = KeyTestSupport.Body(Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath)));
        Assert.Equal("2027-03-01T14:00:00+02:00", (string?)body["expires_at"]);
        Assert.Equal("✓ API key \"laptop\" created: owner, expires 2027-03-01 14:00.", cli.StdoutLines[0]);
    }

    [Fact]
    public async Task A_name_of_200_characters_after_trimming_is_sent()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string name = new('n', 200);
        AnswerCreated(cli, WorkspaceFixtures.ApiKeyCreatedObject(name));
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey(name));

        int exit = await cli.RunAsync("keys", "create", "--name", "  " + name + " ", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = KeyTestSupport.Body(Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath)));
        Assert.Equal(name, (string?)body["name"]);
    }

    [Fact]
    public async Task Given_scopes_are_shown_without_reading_the_list_and_the_secret_is_shown_once()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceFixtures.ApiKeyCreatedObject("ci-links", "editor"));

        int exit = await cli.RunAsync(
            "keys", "create", "--name", "ci-links", "--role", "editor", "--scope", "links:read,links:write", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ API key \"ci-links\" created: editor, expires 2027-03-01 12:00.",
                "· Scopes: links:read, links:write.",
                SecretLine,
                SignIn,
            ],
            cli.StdoutLines);
        Assert.Equal([CopyWarning], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task An_owner_key_with_an_expiry_reads_its_scopes_back_and_is_reminded_of_its_successor()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey(), WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ API key \"laptop\" created: owner, expires 2027-03-01 12:00.",
                "· Scopes: none: the role alone decides.",
                SecretLine,
                SignIn,
                NextOwnerKey,
            ],
            cli.StdoutLines);
        Assert.Equal([CopyWarning], cli.StderrLines);
        CapturedRequest readBack = Assert.Single(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        Assert.Equal(KeyTestSupport.ListQuery, readBack.Uri.Query);
        KeyTestSupport.AssertNoIdempotencyKey(readBack);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task The_secret_of_a_key_that_an_older_server_created_is_shown()
    {
        // The key exists, so an error here would lose its secret. Only the scopes cannot be read back.
        using CliHarness cli = new() { ServerNamesItsApi = false };
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey(), WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
        Assert.DoesNotContain("too old", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_an_older_server_refused_was_not_created()
    {
        using CliHarness cli = new() { ServerNamesItsApi = false };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, KeyTestSupport.KeysPath, _ => CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed"));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ This server is too old for this CLI client.",
                "  The server must have version 1.0.0-b1 or later. Update it first, or install the CLI client of the server's release.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Scopes_inherited_from_a_limited_key_in_use_are_read_back()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceFixtures.ApiKeyCreatedObject("ci-links", "editor"));
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            NewKey("ci-links", "editor", ["links:read", "links:write"]),
            WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "create", "--name", "ci-links", "--role", "editor", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· Scopes: links:read, links:write.", cli.StdoutLines[1]);
    }

    [Fact]
    public async Task A_refused_read_back_only_changes_the_scopes_sentence()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        KeyTestSupport.RefuseKeyList(cli);

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ScopesUnknown, cli.StdoutLines[1]);
        Assert.Equal(SecretLine, cli.StdoutLines[2]);
        Assert.Equal([CopyWarning], cli.StderrLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task A_read_back_without_the_new_key_only_changes_the_scopes_sentence()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ScopesUnknown, cli.StdoutLines[1]);
    }

    [Fact]
    public async Task A_read_back_that_gets_no_answer_only_changes_the_scopes_sentence()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            KeyTestSupport.KeysPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ScopesUnknown, cli.StdoutLines[1]);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task A_key_without_expiry_is_warned_about_and_gets_no_successor_reminder()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceFixtures.ApiKeyCreatedObject(expiresAt: null));
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ API key \"laptop\" created: owner, no expiry.",
                "· Scopes: none: the role alone decides.",
                SecretLine,
                SignIn,
            ],
            cli.StdoutLines);
        Assert.Equal(
            [CopyWarning, "! The key never expires. Next time add --expires-in, for example --expires-in 90d."],
            cli.StderrLines);
        JsonObject body = KeyTestSupport.Body(Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath)));
        Assert.False(body.ContainsKey("expires_at"));
    }

    [Fact]
    public async Task Json_carries_the_secret_in_the_document_and_reads_no_scopes_back()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode? document = JsonNode.Parse(cli.Stdout);
        Assert.True(
            JsonNode.DeepEquals(WorkspaceFixtures.ApiKeyCreatedObject(), document),
            "Unexpected document: " + cli.Stdout.Replace(WorkspaceFixtures.NewKeySecretPart, "<secret>", StringComparison.Ordinal));
        Assert.Equal(
            [
                "✓ API key \"laptop\" created: owner, expires 2027-03-01 12:00.",
                ScopesUnknown,
                SignIn,
                NextOwnerKey,
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task Json_with_given_scopes_names_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);

        int exit = await cli.RunAsync(
            "keys", "create", "--name", "laptop", "--role", "owner", "--scope", "keys:read", "--expires-in", "90d", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· Scopes: keys:read.", cli.StderrLines[1]);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task Yaml_carries_the_secret_once()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(WorkspaceFixtures.NewKeyId, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(WorkspaceFixtures.NewKeyPrefix, cli.Stdout, StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_secret()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli);

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,name,prefix,role,expires_at,secret",
                WorkspaceFixtures.NewKeyId + ",laptop," + WorkspaceFixtures.NewKeyPrefix + ",owner,2027-03-01T12:00:00.0000000+00:00,"
                    + WorkspaceFixtures.NewKeySecret,
            ],
            cli.StdoutLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
    }

    [Fact]
    public async Task With_verbose_the_secret_is_still_shown_once_and_nothing_is_stored()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Dictionary<string, string> before = KeyTestSupport.ConfigFiles(cli);
        AnswerCreated(cli);
        WorkspaceFixtures.AnswerApiKeys(cli, NewKey());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(SecretLine, cli.StdoutLines);
        Assert.Contains(cli.StderrLines, line => line.StartsWith("POST /api/v1/api-keys → 201", StringComparison.Ordinal));
        cli.AssertSecretShownOnce(WorkspaceFixtures.NewKeySecret);
        Assert.Equal(before, KeyTestSupport.ConfigFiles(cli));
        Assert.Equal(CliHarness.ApiKey, await cli.Store.ReadAsync("default", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_retry_that_finds_the_key_already_created_names_its_prefix_and_how_to_revoke_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Post,
            KeyTestSupport.KeysPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.BadGateway, "upstream-unavailable"),
            () => WorkspaceFixtures.LostSecretResponse());

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The API key was created, but the answer that carried its secret was lost on the way, and the server shows a secret only"
                    + " once. Its prefix is " + WorkspaceFixtures.NewKeyPrefix + ".",
                "  Revoke it with `kyberware keys revoke " + WorkspaceFixtures.NewKeyPrefix + "` and create a new one.",
            ],
            cli.StderrLines);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath);
        Assert.Equal(2, posts.Count);
        Assert.Single(posts.Select(KeyTestSupport.AssertIdempotencyKey).Distinct());
        Assert.DoesNotContain(WorkspaceFixtures.NewKeySecretPart, cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WorkspaceFixtures.NewKeyId, WorkspaceFixtures.NewKeyId)]
    [InlineData(null, "<prefix>")]
    public async Task A_lost_secret_without_a_prefix_names_the_id_or_a_placeholder(string? issuedId, string expected)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, KeyTestSupport.KeysPath, _ => WorkspaceFixtures.LostSecretResponse(issuedId, issuedPrefix: null));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The API key was created, but the answer that carried its secret was lost on the way, and the server shows a secret only"
                    + " once.",
                "  Revoke it with `kyberware keys revoke " + expected + "` and create a new one.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task No_answer_after_the_retries_may_have_created_a_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            KeyTestSupport.KeysPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ Cannot reach the Kyberware server at ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Equal(MaybeCreatedHint, cli.StderrLines[^1]);
        Assert.Equal(3, cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath).Count);
    }

    [Fact]
    public async Task An_unreadable_answer_may_have_created_a_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Post, KeyTestSupport.KeysPath, HttpStatusCode.Created, "{\"id\":");

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(MaybeCreatedHint, cli.StderrLines[^1]);
    }

    [Fact]
    public async Task Ctrl_c_while_the_key_is_created_exits_with_130_and_says_how_to_find_the_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, KeyTestSupport.KeysPath, _ =>
        {
            interrupt.Cancel();
            throw new OperationCanceledException(interrupt.Token);
        });

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.Cancelled, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, "✗ The command was cancelled.");
        Assert.True(error >= 0, "The cancellation is missing: " + cli.Stderr);
        Assert.Equal(MaybeCreatedHint, lines[error + 1]);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_create_keys_gets_the_create_keys_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Post, KeyTestSupport.KeysPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, "✗ This API key may not create API keys: that needs an owner key with the keys:write scope.");
        Assert.True(error >= 0, "The refusal is missing: " + cli.Stderr);
        Assert.Equal(KeyTestSupport.RefusedLine("POST", KeyTestSupport.KeysPath), lines[error + 1]);
        Assert.Equal(KeyTestSupport.WhoamiHint, lines[error + 2]);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath));
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Field_errors_of_the_server_exit_with_5()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            KeyTestSupport.KeysPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "The key cannot be issued as described.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["role"] = ["A key may not be issued with a role stronger than the role of the credential issuing it."],
                }));

        int exit = await cli.RunAsync("keys", "create", "--name", "laptop", "--role", "owner", "--expires-in", "90d");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The server rejected the request because some values are not valid.",
                "  role: A key may not be issued with a role stronger than the role of the credential issuing it.",
                "  Correct the listed values and run the command again.",
            ],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, KeyTestSupport.KeysPath));
    }

    [Fact]
    public void Every_grantable_scope_is_known_in_the_documented_order()
    {
        Assert.Equal(
            [
                "links:read", "links:write", "domains:read", "domains:write", "apps:read", "apps:write", "tenants:read", "tenants:write",
                "keys:read", "keys:write", "analytics:read",
            ],
            KeyScopes.All.ToArray());
        Assert.True(KeyScopes.IsKnown("analytics:read"));
        Assert.False(KeyScopes.IsKnown("Links:Read"));
        Assert.False(KeyScopes.IsKnown("sdk:ingest"));
    }

    /// <summary>Answers <c>POST /api/v1/api-keys</c> with a created key (by default <c>laptop</c>, owner, expiring 2027-03-01).</summary>
    private static void AnswerCreated(CliHarness cli, JsonObject? created = null) =>
        cli.Answer(
            HttpMethod.Post,
            KeyTestSupport.KeysPath,
            HttpStatusCode.Created,
            (created ?? WorkspaceFixtures.ApiKeyCreatedObject()).ToJsonString());

    /// <summary>The created key as the key list holds it.</summary>
    private static JsonObject NewKey(string name = WorkspaceFixtures.InUseKeyName, string role = "owner", string[]? scopes = null) =>
        WorkspaceFixtures.ApiKeyObject(
            name,
            WorkspaceFixtures.NewKeyPrefix,
            role,
            WorkspaceFixtures.NewKeyId,
            scopes,
            WorkspaceFixtures.InUseKeyExpiresAt,
            createdAt: "2026-12-01T12:00:00+00:00");
}
