using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Keys;

public sealed class KeyRevokeTests
{
    private const string EditorQuestion =
        "Type ci-links to revoke API key \"ci-links\" (" + WorkspaceFixtures.EditorPrefix + ", editor; this cannot be undone):";

    private const string EditorRevoked = "✓ API key \"ci-links\" (" + WorkspaceFixtures.EditorPrefix + ") revoked.";

    private const string WholeKeyWarning =
        "! Name keys by their prefix (" + WorkspaceFixtures.EditorPrefix + "): a whole key on a command line can end up in the shell"
        + " history.";

    private const string HistoryWarning = "! The whole key is now in your shell history; if it still works anywhere, revoke it there.";

    private const string ListHint = "  `kyberware keys list --all` shows the keys.";

    private const string LastOwnerError =
        "✗ \"laptop\" (" + CliHarness.KeyPrefix + ") is the last active owner key that can manage API keys; without it nobody can"
        + " create or revoke keys in this workspace.";

    private const string LastOwnerHint =
        "  Create another owner key first with `kyberware keys create --name <name> --role owner`, sign in with it, then revoke this"
        + " one.";

    private static readonly string EditorPath = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.EditorKeyId);

    [Fact]
    public async Task Typing_the_name_revokes_the_key()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Prompt.Answers.Enqueue("  CI-LINKS ");

        int exit = await cli.RunAsync("keys", "revoke", "ci-links");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { EditorQuestion }, cli.Prompt.Questions);
        Assert.Equal([EditorRevoked], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);

        CapturedRequest list = Assert.Single(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        Assert.Equal(KeyTestSupport.IncludeRevokedQuery, list.Uri.Query);
        KeyTestSupport.AssertNoIdempotencyKey(list);
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        KeyTestSupport.AssertIdempotencyKey(delete);
        Assert.Null(delete.Body);
        Assert.Equal(2, cli.Requests.Count);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData(WorkspaceFixtures.EditorPrefix)]
    [InlineData(WorkspaceFixtures.EditorKeyId)]
    [InlineData(" ci-links ")]
    public async Task The_key_is_found_by_prefix_id_or_name(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", reference, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, KeyTestSupport.KeysPath));
        Assert.Equal([EditorRevoked], cli.StdoutLines);
    }

    [Fact]
    public async Task The_prefix_is_compared_with_its_case()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "edit0001", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ There is no API key with the name, prefix or id edit0001.", ListHint], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, EditorPath));
    }

    [Fact]
    public async Task The_bootstrap_key_is_revoked_by_its_name_as_the_bootstrap_texts_say()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.BootstrapKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "root-bootstrap", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, path));
        Assert.Equal(["✓ API key \"root-bootstrap\" (" + WorkspaceFixtures.BootstrapPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task A_whole_key_is_used_as_its_prefix_with_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Equal([WholeKeyWarning], cli.StderrLines);
        Assert.Equal([EditorRevoked], cli.StdoutLines);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task A_whole_key_that_is_kept_is_pointed_out_in_the_shell_history()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Equal([WholeKeyWarning, HistoryWarning], cli.StderrLines);
        Assert.Equal(["· API key \"ci-links\" was kept."], cli.StdoutLines);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task A_whole_key_that_is_kept_warns_before_the_document()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([WholeKeyWarning, HistoryWarning, "· API key \"ci-links\" was kept."], cli.StderrLines);
        AssertResult(cli.Stdout, WorkspaceFixtures.EditorKeyId, "ci-links", WorkspaceFixtures.EditorPrefix, revoked: false);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task A_whole_key_that_is_not_found_is_pointed_out_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.BootstrapKeyObject());

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey, "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                WholeKeyWarning,
                HistoryWarning,
                "✗ There is no API key with the name, prefix or id " + WorkspaceFixtures.EditorPrefix + ".",
                ListHint,
            ],
            cli.StderrLines);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task A_whole_key_refused_by_the_server_is_pointed_out_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        KeyTestSupport.RefuseKeyList(cli);

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                WholeKeyWarning,
                HistoryWarning,
                "✗ This API key may not revoke API keys: that needs an owner key with the keys:read and keys:write scopes.",
                KeyTestSupport.WhoamiHint,
            ],
            cli.StderrLines);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task Part_of_a_key_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.PartialEditorKey, "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ This looks like part of a key, not a whole key or a prefix.",
                "  Name the key by its prefix; `kyberware keys list` shows the prefixes.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
        Assert.DoesNotContain("wHoLeKeY", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_key_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("keys", "revoke", " ", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Name the API key by its name, prefix or id.", ListHint], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_name_that_two_active_keys_share_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.ApiKeyObject("ci", "CiCi0001", "editor", WorkspaceFixtures.NumberedId(1)),
            WorkspaceFixtures.ApiKeyObject("CI", "CiCi0002", "viewer", WorkspaceFixtures.NumberedId(2)));

        int exit = await cli.RunAsync("keys", "revoke", "ci", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Several API keys are named \"ci\": CiCi0001, CiCi0002.",
                "  Use the prefix, for example `kyberware keys revoke CiCi0001`.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task An_active_key_wins_over_a_revoked_key_of_the_same_name()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            Revoked("ci-links", "OlDc0001", "editor", 1, "2026-11-20T10:00:00+00:00"),
            WorkspaceFixtures.EditorKeyObject());
        cli.Answer(HttpMethod.Delete, EditorPath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Equal([EditorRevoked], cli.StdoutLines);
    }

    [Fact]
    public async Task A_name_that_two_revoked_keys_share_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            Revoked("old", "OlDd0001", "viewer", 1, "2026-11-20T10:00:00+00:00"),
            Revoked("old", "OlDd0002", "viewer", 2, "2026-11-21T10:00:00+00:00"));

        int exit = await cli.RunAsync("keys", "revoke", "old", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Several API keys are named \"old\": OlDd0001, OlDd0002.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task An_unknown_key_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "nobody", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ There is no API key with the name, prefix or id nobody.", ListHint], cli.StderrLines);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task An_already_revoked_key_needs_no_request_and_no_question()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "old-laptop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· API key \"old-laptop\" (" + WorkspaceFixtures.RevokedPrefix + ") is already revoked."], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task An_already_revoked_key_is_reported_as_revoked_in_json()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", WorkspaceFixtures.RevokedPrefix, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AssertResult(cli.Stdout, WorkspaceFixtures.RevokedKeyId, "old-laptop", WorkspaceFixtures.RevokedPrefix, revoked: true);
        Assert.Equal(["· API key \"old-laptop\" (" + WorkspaceFixtures.RevokedPrefix + ") is already revoked."], cli.StderrLines);
    }

    [Fact]
    public async Task A_name_that_cannot_be_typed_is_confirmed_with_the_prefix_and_shown_with_its_hidden_character()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(),
            WorkspaceFixtures.ApiKeyObject("ci\u202Elinks", WorkspaceFixtures.EditorPrefix, "editor", WorkspaceFixtures.EditorKeyId));
        cli.Answer(HttpMethod.Delete, EditorPath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue(WorkspaceFixtures.EditorPrefix);

        int exit = await cli.RunAsync("keys", "revoke", WorkspaceFixtures.EditorKeyId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "Type " + WorkspaceFixtures.EditorPrefix + " to revoke API key \"ci\uFFFDlinks\" (" + WorkspaceFixtures.EditorPrefix
                    + ", editor; this cannot be undone):",
            },
            cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Equal(["✓ API key \"ci\uFFFDlinks\" (" + WorkspaceFixtures.EditorPrefix + ") revoked."], cli.StdoutLines);
        Assert.DoesNotContain("\u202E", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_pasted_as_a_name_is_neither_shown_nor_asked_for()
    {
        const string PastedName = "kyberware_NaMe0001_" + KeyTestSupport.WholeKeySecretPart;
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(),
            WorkspaceFixtures.ApiKeyObject(PastedName, "NaMe0001", "viewer", WorkspaceFixtures.EditorKeyId));
        cli.Answer(HttpMethod.Delete, EditorPath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue("NaMe0001");

        int exit = await cli.RunAsync("keys", "revoke", "NaMe0001");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[] { "Type NaMe0001 to revoke API key \"[redacted]\" (NaMe0001, viewer; this cannot be undone):" },
            cli.Prompt.Questions);
        Assert.Equal(["✓ API key \"[redacted]\" (NaMe0001) revoked."], cli.StdoutLines);
        AssertWholeKeyNotShown(cli);
    }

    [Fact]
    public async Task Another_answer_keeps_the_key()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Prompt.Answers.Enqueue("ci-link");

        int exit = await cli.RunAsync("keys", "revoke", "ci-links");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, EditorPath));
        Assert.Equal(["· API key \"ci-links\" was kept."], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task The_key_the_cli_is_signed_in_with_is_named_in_the_question_and_warned_about_after()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        Dictionary<string, string> before = KeyTestSupport.ConfigFiles(cli);
        AnswerWorkspace(cli);
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.InUseKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue("laptop");

        int exit = await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "Type laptop to revoke API key \"laptop\" (" + CliHarness.KeyPrefix
                    + ", owner), the key this CLI is signed in with (this cannot be undone):",
            },
            cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, path));
        Assert.Equal(["✓ API key \"laptop\" (" + CliHarness.KeyPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal(
            [
                "! Profile default signed in with this key, so the server now refuses its commands. Sign in with another key:"
                    + " `kyberware login`; `kyberware logout` removes the stored key.",
            ],
            cli.StderrLines);
        Assert.Equal(before, KeyTestSupport.ConfigFiles(cli));
        Assert.Equal(CliHarness.ApiKey, await cli.Store.ReadAsync("default", TestContext.Current.CancellationToken));
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_warning_for_the_stored_key_names_the_profile_in_its_commands()
    {
        using CliHarness cli = new();
        await cli.SeedProfileAsync("work");
        AnswerWorkspace(cli);
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.InUseKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", CliHarness.KeyPrefix, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Profile work signed in with this key, so the server now refuses its commands. Sign in with another key:"
                    + " `kyberware login --profile work`; `kyberware logout --profile work` removes the stored key.",
            ],
            cli.StderrLines);
        Assert.Equal(CliHarness.ApiKey, await cli.Store.ReadAsync("work", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_key_in_kyberware_api_key_is_named_in_the_question_and_warned_about_after()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.Variables[CliEnvironment.ApiKeyVariable] = CliHarness.OtherApiKey;
        string id = WorkspaceFixtures.NumberedId(1);
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.ApiKeyObject("ci-deploy", CliHarness.OtherKeyPrefix, "admin", id),
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject());
        cli.Answer(HttpMethod.Delete, WorkspaceFixtures.ApiKeyPath(id), HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue("ci-deploy");

        int exit = await cli.RunAsync("keys", "revoke", "ci-deploy");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[]
            {
                "Type ci-deploy to revoke API key \"ci-deploy\" (" + CliHarness.OtherKeyPrefix
                    + ", admin), the key in KYBERWARE_API_KEY (this cannot be undone):",
            },
            cli.Prompt.Questions);
        Assert.Equal(["✓ API key \"ci-deploy\" (" + CliHarness.OtherKeyPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal(
            ["! KYBERWARE_API_KEY holds this key, so the server now refuses it. Set it to another key or unset it."],
            cli.StderrLines);
        Assert.Equal(CliHarness.ApiKey, await cli.Store.ReadAsync("default", TestContext.Current.CancellationToken));
        cli.AssertNoSecretLeaked();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_owner_key_that_can_manage_keys_is_refused_before_asking(bool yes)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.EditorKeyObject(),
            WorkspaceFixtures.ExpiredKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(revokedAt: "2026-11-30T10:00:00+00:00"));

        int exit = yes
            ? await cli.RunAsync("keys", "revoke", "laptop", "--yes")
            : await cli.RunAsync("keys", "revoke", "laptop");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([LastOwnerError, LastOwnerHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task An_owner_key_scoped_without_keys_write_does_not_count_as_another_manager()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.ScopedOwnerKeyObject());

        int exit = await cli.RunAsync("keys", "revoke", "laptop", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([LastOwnerError, LastOwnerHint], cli.StderrLines);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task An_owner_key_scoped_with_keys_write_counts_as_another_manager()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string id = WorkspaceFixtures.NumberedId(1);
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.ApiKeyObject("keys-admin", "KeYs0001", "owner", id, ["keys:read", "keys:write"]));
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.InUseKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "laptop", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, path));
    }

    [Fact]
    public async Task A_key_that_cannot_manage_keys_may_be_revoked_even_when_only_one_owner_key_is_left()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(cli, WorkspaceFixtures.InUseKeyObject(), WorkspaceFixtures.EditorKeyObject());
        cli.Answer(HttpMethod.Delete, EditorPath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, EditorPath));
    }

    [Fact]
    public async Task Owner_keys_that_all_expire_soon_are_pointed_out_after_the_revocation()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-10T12:00:00+00:00"),
            WorkspaceFixtures.BootstrapKeyObject(),
            WorkspaceFixtures.EditorKeyObject());
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.BootstrapKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "root-bootstrap", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ API key \"root-bootstrap\" (" + WorkspaceFixtures.BootstrapPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal(
            [
                "! Every remaining owner key that can manage API keys expires by 2026-12-10 12:00. Create the next one before then:"
                    + " `kyberware keys create --name <name> --role owner --expires-in 90d`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Owner_keys_that_expire_later_than_14_days_are_not_pointed_out()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(expiresAt: "2026-12-15T12:00:01+00:00"),
            WorkspaceFixtures.BootstrapKeyObject());
        string path = WorkspaceFixtures.ApiKeyPath(WorkspaceFixtures.BootstrapKeyId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "root-bootstrap", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ API key \"root-bootstrap\" (" + WorkspaceFixtures.BootstrapPrefix + ") revoked."], cli.StdoutLines);
        Assert.Equal(string.Empty, cli.Stderr);
    }

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_revoked()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Revoking API key \"ci-links\" needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to revoke it without asking.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Ctrl_c_at_the_question_keeps_the_key()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.InterruptAtNextQuestion();

        int exit = await cli.RunAsync("keys", "revoke", KeyTestSupport.WholeEditorKey);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(new[] { EditorQuestion }, cli.Prompt.Questions);
        string[] lines = cli.StderrLines;
        Assert.Equal(WholeKeyWarning, lines[0]);
        Assert.Equal(HistoryWarning, lines[1]);
        Assert.Contains("✗ The command was cancelled.", lines);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task A_key_revoked_meanwhile_is_no_longer_there()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(
            HttpMethod.Delete,
            EditorPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found", "There is no API key with that identifier."));

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ API key \"ci-links\" is no longer there; it may have been revoked meanwhile.", ListHint],
            cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_list_gets_the_revoke_keys_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        KeyTestSupport.RefuseKeyList(cli);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AssertRefused(cli, "GET", KeyTestSupport.KeysPath);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task A_key_that_may_not_revoke_gets_the_revoke_keys_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.AnswerWith(HttpMethod.Delete, EditorPath, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AssertRefused(cli, "DELETE", EditorPath);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Json_reports_the_revoked_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AssertResult(cli.Stdout, WorkspaceFixtures.EditorKeyId, "ci-links", WorkspaceFixtures.EditorPrefix, revoked: true);
        Assert.Equal([EditorRevoked], cli.StderrLines);
    }

    [Fact]
    public async Task Json_after_a_declined_question_reports_that_nothing_was_revoked()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);
        cli.Prompt.Answers.Enqueue(string.Empty);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AssertResult(cli.Stdout, WorkspaceFixtures.EditorKeyId, "ci-links", WorkspaceFixtures.EditorPrefix, revoked: false);
        Assert.Equal(["· API key \"ci-links\" was kept."], cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, EditorPath));
    }

    [Fact]
    public async Task Csv_is_one_row_of_the_result()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerWorkspace(cli);

        int exit = await cli.RunAsync("keys", "revoke", "ci-links", "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["id,name,prefix,revoked", WorkspaceFixtures.EditorKeyId + ",ci-links," + WorkspaceFixtures.EditorPrefix + ",true"],
            cli.StdoutLines);
    }

    /// <summary>
    /// The key list of most tests (the key in use, the bootstrap key, an editor key and a revoked key),
    /// and a 204 for revoking the editor key.
    /// </summary>
    private static void AnswerWorkspace(CliHarness cli)
    {
        WorkspaceFixtures.AnswerApiKeys(
            cli,
            WorkspaceFixtures.InUseKeyObject(),
            WorkspaceFixtures.BootstrapKeyObject(),
            WorkspaceFixtures.EditorKeyObject(),
            WorkspaceFixtures.RevokedKeyObject());
        cli.Answer(HttpMethod.Delete, EditorPath, HttpStatusCode.NoContent, string.Empty);
    }

    /// <summary>A revoked key with a numbered id.</summary>
    private static JsonObject Revoked(string name, string prefix, string role, int number, string revokedAt) =>
        WorkspaceFixtures.ApiKeyObject(name, prefix, role, WorkspaceFixtures.NumberedId(number), revokedAt: revokedAt);

    /// <summary>Asserts the refusal of <c>keys revoke</c> with the verbose line of the refused request.</summary>
    private static void AssertRefused(CliHarness cli, string method, string path)
    {
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(
            lines,
            "✗ This API key may not revoke API keys: that needs an owner key with the keys:read and keys:write scopes.");
        Assert.True(error >= 0, "The refusal is missing: " + cli.Stderr);
        Assert.Equal(KeyTestSupport.RefusedLine(method, path), lines[error + 1]);
        Assert.Equal(KeyTestSupport.WhoamiHint, lines[error + 2]);
    }

    /// <summary>Asserts the document of <c>keys revoke</c>: exactly id, name, prefix and revoked.</summary>
    private static void AssertResult(string stdout, string id, string name, string prefix, bool revoked)
    {
        using JsonDocument document = JsonDocument.Parse(stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(id, root.GetProperty("id").GetString());
        Assert.Equal(name, root.GetProperty("name").GetString());
        Assert.Equal(prefix, root.GetProperty("prefix").GetString());
        Assert.Equal(revoked, root.GetProperty("revoked").GetBoolean());
        Assert.Equal(4, root.EnumerateObject().Count());
    }

    /// <summary>Asserts that the secret part of the whole key given as the argument was printed nowhere.</summary>
    private static void AssertWholeKeyNotShown(CliHarness cli)
    {
        Assert.DoesNotContain(KeyTestSupport.WholeKeySecretPart, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(KeyTestSupport.WholeKeySecretPart, cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(
            cli.Requests,
            request => request.Uri.OriginalString.Contains(KeyTestSupport.WholeKeySecretPart, StringComparison.Ordinal));
        cli.AssertNoSecretLeaked();
    }
}
