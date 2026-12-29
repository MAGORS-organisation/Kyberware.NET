using System.Reflection;
using System.Text.Json;
using Kyberware.Cli.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Http;

public sealed class ProblemTranslatorTests
{
    /// <summary>An HTTP status no problem code is produced with, so only the type can explain it.</summary>
    private const int NeutralStatus = 418;

    [Fact]
    public void Every_problem_code_has_its_own_english_sentence()
    {
        List<string> codes = DeclaredProblemCodes();
        string generic = Translate(NeutralStatus, new ApiProblem { Type = "https://example.com/problems/unknown" }).Message;
        Dictionary<string, string> firstLines = new(StringComparer.Ordinal);
        List<string> failures = [];

        foreach (string code in codes)
        {
            if (!ProblemTranslator.HasTranslation(code))
            {
                failures.Add($"{code} has no translation in ProblemTranslator.");
                continue;
            }

            CliError error = Translate(NeutralStatus, new ApiProblem { Type = code, Title = "Server title" });
            string firstLine = FirstLine(error.Message);
            if (firstLine == FirstLine(generic) || firstLine == "Server title")
            {
                failures.Add($"{code} falls back to a generic message.");
            }

            if (firstLines.TryGetValue(firstLine, out string? other))
            {
                failures.Add($"{code} shares its sentence with {other}.");
            }

            firstLines[firstLine] = code;
            AssertEnglishSentence(error.Message);
            if (error.Hint is not null)
            {
                AssertEnglishSentence(error.Hint);
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void The_reflected_codes_are_exactly_the_published_catalogue()
    {
        Assert.Equal(
            ProblemCodes.All.Order(StringComparer.Ordinal).ToArray(),
            DeclaredProblemCodes().Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [InlineData(ProblemCodes.PayloadTooLarge, 413, "The request body is larger than the server accepts.", ExitCodes.InvalidData)]
    [InlineData(ProblemCodes.MethodNotAllowed, 405, "The server does not support this operation. It may run a different Kyberware version.", ExitCodes.ServerError)]
    [InlineData(ProblemCodes.UnsupportedMediaType, 415, "The server did not accept the format of the request body.", ExitCodes.InvalidData)]
    [InlineData(ProblemCodes.InternalError, 500, "The Kyberware server failed while handling the request.", ExitCodes.ServerError)]
    public void A_fixed_detail_for_the_author_of_a_client_is_left_out(string type, int status, string sentence, int exitCode)
    {
        CliError error = Translate(status, new ApiProblem { Type = type, Status = status, Detail = "The Allow header has the methods." });

        Assert.Equal(sentence, error.Message);
        Assert.NotNull(error.Hint);
        Assert.Equal(exitCode, error.ExitCode);
    }

    [Theory]
    [InlineData("Install the CLI client 1.0.0-b1 or later: https://kyberware.net", null)]
    [InlineData(null, "Install the CLI client of the server's release.")]
    public void A_client_that_is_too_old_is_told_what_to_install(string? detail, string? hint)
    {
        CliError error = Translate(400, new ApiProblem { Type = ProblemCodes.ClientTooOld, Status = 400, Detail = detail });

        string[] expected = detail is null
            ? ["This CLI client is too old for this server."]
            : ["This CLI client is too old for this server.", detail];
        Assert.Equal(expected, error.Message.Split(Environment.NewLine));
        Assert.Equal(hint, error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_path_that_the_server_does_not_have_is_no_missing_object()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """
            {"type":"https://kyberware.net/problems/not-found","title":"This server has no such path.","status":404,
             "detail":"Look at the path, and at the form of each identifier in it.","reason":"unknown_path","trace_id":"t-404"}
            """);
        KyberwareApiException unknownPath = new("GET", "/api/v1/campaigns", 404, problem, null);
        KyberwareApiException missing = new("GET", "/api/v1/campaigns/1", 404, new ApiProblem { Type = ProblemCodes.NotFound }, null);

        CliError error = ProblemTranslator.Translate(unknownPath);

        // A script reads exit code 3 as "already gone", and the server says nothing about the object.
        Assert.Equal("The server does not have this operation. It may run a different Kyberware version.", error.Message);
        Assert.Equal(KyberwareApiClient.VersionHint, error.Hint);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
        Assert.False(unknownPath.IsNotFound);
        Assert.True(missing.IsNotFound);
        Assert.Equal(ExitCodes.NotFound, ProblemTranslator.Translate(missing).ExitCode);
    }

    [Fact]
    public void Not_found_and_tenant_slug_taken_say_what_happened()
    {
        CliError notFound = Translate(404, new ApiProblem { Type = ProblemCodes.NotFound, Detail = "There is no key with that identifier." });
        CliError slugTaken = Translate(409, new ApiProblem { Type = ProblemCodes.TenantSlugTaken });

        Assert.StartsWith("The requested object was not found", notFound.Message, StringComparison.Ordinal);
        Assert.Contains("There is no key with that identifier.", notFound.Message, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.NotFound, notFound.ExitCode);
        Assert.StartsWith("That workspace slug is already taken.", slugTaken.Message, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidData, slugTaken.ExitCode);
    }

    [Theory]
    [InlineData("https://tools.ietf.org/html/rfc9110#section-15.5.2")]
    [InlineData(ProblemCodes.Unauthorized)]
    [InlineData(ProblemCodes.ValidationFailed)]
    [InlineData(null)]
    public void A_401_is_decided_on_the_status_whatever_the_type(string? type)
    {
        CliError error = Translate(401, type is null ? null : new ApiProblem { Type = type, Title = "Unauthorized", Status = 401 });

        Assert.Equal(ProblemTranslator.UnauthorizedMessage, error.Message);
        Assert.Equal(
            "The server did not accept the credential. Sign in again with `kyberware login`.",
            error.Message);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
    }

    [Theory]
    [InlineData("https://tools.ietf.org/html/rfc9110#section-15.5.4")]
    [InlineData(ProblemCodes.Forbidden)]
    [InlineData(ProblemCodes.SlugTaken)]
    [InlineData(null)]
    public void A_403_is_decided_on_the_status_whatever_the_type(string? type)
    {
        CliError error = Translate(403, type is null ? null : new ApiProblem { Type = type, Title = "Forbidden", Status = 403 });

        Assert.Equal("This key is not allowed to do that.", error.Message);
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.NotNull(error.Hint);
    }

    [Fact]
    public void A_401_shows_a_server_title_that_says_more_than_the_reason_phrase_then_the_detail()
    {
        CliError error = Translate(
            401,
            new ApiProblem
            {
                Type = ProblemCodes.Unauthorized,
                Title = "The request carries no usable credential.",
                Detail = "The key has expired.",
                Status = 401,
            });

        Assert.Equal(
            new[] { ProblemTranslator.UnauthorizedMessage, "The request carries no usable credential.", "The key has expired." },
            error.Message.Split(Environment.NewLine));
        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
    }

    [Theory]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "Forbidden.")]
    [InlineData(403, "  ")]
    public void A_title_that_only_repeats_the_reason_phrase_is_left_out(int status, string title)
    {
        CliError error = Translate(status, new ApiProblem { Type = "https://tools.ietf.org/html/rfc9110", Title = title, Status = status });

        Assert.Single(error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_403_detail_follows_the_sentence()
    {
        CliError error = Translate(
            403,
            new ApiProblem { Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4", Title = "Forbidden", Detail = "The key lacks the links:write scope." });

        Assert.Equal(
            new[] { ProblemTranslator.ForbiddenMessage, "The key lacks the links:write scope." },
            error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void Validation_errors_are_listed_as_field_and_message_lines()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.ValidationFailed,
            Status = 400,
            Detail = "The page size must be between 1 and 200.",
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["limit"] = ["The page size must be between 1 and 200."],
                ["routing_rules[0].then.url"] = ["The URL is not absolute.", "The URL is too long."],
            },
        };

        CliError error = Translate(400, problem);
        string[] lines = error.Message.Split(Environment.NewLine);

        Assert.Equal(
            new[]
            {
                "The server rejected the request because some values are not valid.",
                "limit: The page size must be between 1 and 200.",
                "routing_rules[0].then.url: The URL is not absolute.",
                "routing_rules[0].then.url: The URL is too long.",
            },
            lines);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.NotNull(error.Hint);
    }

    [Theory]
    [InlineData("target_url", "syntax", "The target URL is not an absolute URL.")]
    [InlineData("expired_url", "private_ip", "The host of the target URL is a special use or internal name that never resolves to a public target.")]
    [InlineData("routing_rules[2].then.store_url", "syntax", "The target URL embeds credentials (user:pass@host), which are used to disguise the real host.")]
    public void A_refused_target_names_the_field_and_its_reason_once(string field, string source, string reason)
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.UnsafeTarget,
            Status = 422,
            Title = "The target URL was refused.",
            Detail = "The target was refused by the " + source + " check: " + reason,
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [reason] },
        };

        CliError error = Translate(422, problem);

        Assert.Equal(
            new[] { "The server's URL safety policy refused the target URL.", field + ": " + reason },
            error.Message.Split(Environment.NewLine));
        Assert.Equal(
            "Check the URL: malformed URLs, addresses on private networks and hosts with a bad reputation are refused.",
            error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_detail_that_does_not_end_with_a_field_error_still_follows_the_sentence()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.UnsafeTarget,
            Status = 422,
            Detail = "The target is not safe.",
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["target_url"] = ["The target is on a blocklist."] },
        };

        CliError error = Translate(422, problem);

        Assert.Equal(
            new[] { "The server's URL safety policy refused the target URL.", "The target is not safe.", "target_url: The target is on a blocklist." },
            error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_validation_failure_with_field_errors_leaves_the_server_summary_out()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.ValidationFailed,
            Status = 400,
            Title = "The request failed validation.",
            Detail = "One or more fields are unusable.",
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["expires_at"] = ["The expiry must be later than the activation instant."],
            },
        };

        CliError error = Translate(400, problem);

        Assert.Equal(
            new[]
            {
                "The server rejected the request because some values are not valid.",
                "expires_at: The expiry must be later than the activation instant.",
            },
            error.Message.Split(Environment.NewLine));
        Assert.Equal("Correct the listed values and run the command again.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_validation_failure_without_field_errors_shows_the_detail()
    {
        CliError error = Translate(
            400,
            new ApiProblem { Type = ProblemCodes.ValidationFailed, Status = 400, Detail = "Query parameter 'ecc' is not valid." });

        Assert.Equal(
            new[] { "The server rejected the request because some values are not valid.", "Query parameter 'ecc' is not valid." },
            error.Message.Split(Environment.NewLine));
    }

    [Theory]
    [InlineData(
        ProblemCodes.InvalidRoutingRules,
        "The routing rules are invalid.",
        "routing_rules[0].then.url",
        "The url must be absolute, including the scheme and host.",
        "The routing rules are not valid.")]
    [InlineData(
        ProblemCodes.MissingDefaultRule,
        "The rule set has no default rule. Exactly one rule must omit \"when\", and it must be last, so that every client resolves to a target.",
        "routing_rules",
        "A default rule is required: exactly one rule must omit \"when\" so that every client resolves to a target.",
        "The routing rules have no default rule, so they cannot be saved.")]
    public void A_rule_problem_with_field_errors_lists_only_the_fields(string type, string detail, string field, string message, string sentence)
    {
        ApiProblem problem = new()
        {
            Type = type,
            Status = 400,
            Detail = detail,
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [field] = [message] },
        };

        CliError error = Translate(400, problem);

        Assert.Equal(new[] { sentence, field + ": " + message }, error.Message.Split(Environment.NewLine));
        Assert.NotNull(error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Theory]
    [InlineData(ProblemCodes.InvalidRoutingRules, "The routing rules are not valid.")]
    [InlineData(ProblemCodes.MissingDefaultRule, "The routing rules have no default rule, so they cannot be saved.")]
    public void A_rule_problem_without_field_errors_shows_the_detail(string type, string sentence)
    {
        CliError error = Translate(400, new ApiProblem { Type = type, Status = 400, Detail = "Rule \"ios\" cannot be read." });

        Assert.Equal(new[] { sentence, "Rule \"ios\" cannot be read." }, error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_taken_slug_is_one_sentence_when_the_detail_says_the_same()
    {
        CliError error = Translate(
            409,
            new ApiProblem { Type = ProblemCodes.SlugTaken, Status = 409, Title = "The slug is already in use.", Detail = "That slug is already in use on this domain." });

        Assert.Equal("That slug is already in use on this domain.", error.Message);
        Assert.Equal("Choose a different slug or another domain.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_taken_slug_keeps_a_detail_that_says_more()
    {
        CliError error = Translate(
            409,
            new ApiProblem
            {
                Type = ProblemCodes.SlugTaken,
                Status = 409,
                Detail = "No free generated slug was found on this domain; retry the request.",
            });

        Assert.Equal(
            new[] { "That slug is already in use on this domain.", "No free generated slug was found on this domain; retry the request." },
            error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void A_link_too_large_answer_is_one_sentence_and_a_hint()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.LinkTooLarge,
            Status = 422,
            Title = "The link is too large for the resolve index.",
            Detail = "The link's resolve-time fields (target URL, deep link path, expired URL, title, UTM set, routing rules, "
                + "Open Graph metadata) are together too large for the resolve index. Shorten them; the "
                + "limit is roughly 2.7 kB after compression.",
        };

        CliError error = Translate(422, problem);

        Assert.Equal(
            "The link is too large to store: its URLs, deep link path, title, UTM parameters, Open Graph metadata and routing rules "
                + "together exceed the server's limit of about 2.7 kB after compression.",
            error.Message);
        Assert.Equal(
            "Shorten the target URL, the expired URL, the deep link path, the title, the UTM parameters, the Open Graph metadata "
                + "or the routing rules.",
            error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_detail_that_adds_information_follows_the_sentence()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.WriteConflict,
            Status = 409,
            Detail = "A reported link cannot be deleted until the report is closed. Deactivate the link if it should stop resolving now.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal(
            new[]
            {
                "The object changed while the request was being processed, or its current state does not allow this change.",
                "A reported link cannot be deleted until the report is closed. Deactivate the link if it should stop resolving now.",
            },
            error.Message.Split(Environment.NewLine));
    }

    [Fact]
    public void Link_quarantined_names_both_causes_and_who_can_release_the_link()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.LinkQuarantined,
            Status = 409,
            Title = "The link is quarantined.",
            Detail = "The link was withdrawn after an abuse report or a failed safety check. It cannot be changed, archived or "
                + "deleted until an operator of this instance releases it.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal("The link is quarantined, so it cannot be changed.", error.Message);
        Assert.Equal(
            "A link is quarantined after an abuse report or a failed safety check, and only the instance operator can release it; "
                + "`kyberware abuse reports` shows the reports against your links.",
            error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void Domain_taken_hides_the_server_detail_that_restates_the_sentence()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.DomainTaken,
            Status = 409,
            Title = "The host is already registered.",
            Detail = "That host is already registered on this instance. A host serves exactly one tenant.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal("That domain is already registered on this Kyberware server.", error.Message);
        Assert.Equal("Use a different host name. If the domain is yours, ask the server operator.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void Domain_not_verified_names_the_commands_and_hides_the_server_detail()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.DomainNotVerified,
            Status = 409,
            Detail = "Publish the TXT record and call POST /api/v1/domains/{id}/verify-ownership before activating the domain.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal("The domain cannot be activated until its DNS ownership is verified.", error.Message);
        Assert.Equal(
            "Publish the TXT record that `kyberware domains get <host>` shows, then run `kyberware domains verify <host>`, "
                + "which switches the domain on.",
            error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void Domain_in_use_says_to_delete_the_links_and_hides_the_server_detail()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.DomainInUse,
            Status = 409,
            Detail = "Delete or move the links on this domain first.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal("The domain still serves links, so it cannot be removed.", error.Message);
        Assert.Equal("Delete the links on this domain first; `kyberware links list --domain <host> --all` shows them.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void App_taken_names_apps_edit_and_hides_the_server_detail()
    {
        ApiProblem problem = new()
        {
            Type = ProblemCodes.AppTaken,
            Status = 409,
            Title = "The application is already registered.",
            Detail = "An application with this platform and bundle identifier already exists in this tenant. "
                + "Update that registration instead of adding a second one.",
        };

        CliError error = Translate(409, problem);

        Assert.Equal("An app with this platform and bundle identifier is already registered in this workspace.", error.Message);
        Assert.Equal("Change the existing app with `kyberware apps edit <app>` instead of adding a second one.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void WithHint_keeps_the_translated_message_and_exit_code_and_attaches_the_failure()
    {
        KyberwareApiException failure = new(
            "DELETE",
            "/api/v1/domains/0193a7c2-0000-7000-8000-000000000001",
            409,
            new ApiProblem { Type = ProblemCodes.DomainInUse, Status = 409, Detail = "Move the links first.", TraceId = "00-trace" },
            null);
        const string Hint = "Delete its links first; `kyberware links list --domain go.example.com --all` shows them.";

        CliException exception = ProblemTranslator.WithHint(failure, Hint);

        Assert.Equal("The domain still serves links, so it cannot be removed.", exception.Message);
        Assert.Equal(ExitCodes.InvalidData, exception.ExitCode);
        Assert.Equal(Hint, exception.Hint);
        Assert.Same(failure, exception.InnerException);
    }

    [Fact]
    public void WithHint_keeps_the_exit_code_of_other_statuses()
    {
        KyberwareApiException failure = new("PATCH", "/api/v1/apps/x", 404, new ApiProblem { Type = ProblemCodes.NotFound, Status = 404 }, null);

        CliException exception = ProblemTranslator.WithHint(failure, "`kyberware apps list` shows the registered apps.");

        Assert.Equal(ExitCodes.NotFound, exception.ExitCode);
        Assert.Equal("`kyberware apps list` shows the registered apps.", exception.Hint);
    }

    [Fact]
    public void A_429_names_the_wait_from_retry_after()
    {
        CliError error = Translate(
            429,
            new ApiProblem { Type = ProblemCodes.RateLimited, Status = 429, Detail = "The Retry-After header says when to try again." },
            TimeSpan.FromSeconds(12));

        Assert.Equal("The server's rate limit was reached. Try again in 12 seconds.", error.Message);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    [Fact]
    public void A_429_without_retry_after_or_problem_still_explains_itself()
    {
        CliError withoutHeader = Translate(429, new ApiProblem { Type = ProblemCodes.RateLimited });
        CliError withoutProblem = Translate(429, null, TimeSpan.FromMinutes(3));

        Assert.Equal("The server's rate limit was reached. Try again in a minute.", withoutHeader.Message);
        Assert.Equal("The server's rate limit was reached. Try again in 3 minutes.", withoutProblem.Message);
        Assert.Equal(ExitCodes.ServerError, withoutProblem.ExitCode);
    }

    [Fact]
    public void A_quota_is_a_conflict_and_keeps_the_detail_that_names_it()
    {
        CliError error = Translate(
            409,
            new ApiProblem { Type = ProblemCodes.QuotaExceeded, Status = 409, Detail = "This tenant has the configured maximum of 20 webhooks." });

        Assert.Equal(
            new[] { "A quota on the server was reached, so the request was refused.", "This tenant has the configured maximum of 20 webhooks." },
            error.Message.Split(Environment.NewLine));

        // The server operator can raise only some of the quotas.
        Assert.Equal("Remove something this workspace no longer needs, then run the command again.", error.Hint);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_dependency_outage_names_the_wait()
    {
        CliError error = Translate(503, new ApiProblem { Type = ProblemCodes.DependencyUnavailable }, TimeSpan.FromSeconds(5));

        Assert.Equal("A service the Kyberware server depends on is unavailable. Try again in 5 seconds.", error.Message);
        Assert.Equal(ExitCodes.ServerError, error.ExitCode);
    }

    [Theory]
    [InlineData("in_progress", "An earlier attempt of this request is still running on the server.")]
    [InlineData("different_request", "The idempotency key of this request was already used for a different request.")]
    [InlineData(null, "This request conflicts with an earlier request that used the same idempotency key.")]
    public void An_idempotency_conflict_is_explained_by_its_reason(string? reason, string expected)
    {
        Dictionary<string, JsonElement> extensions = new(StringComparer.Ordinal);
        if (reason is not null)
        {
            extensions["reason"] = JsonSerializer.SerializeToElement(reason);
        }

        CliError error = Translate(409, new ApiProblem { Type = ProblemCodes.IdempotencyConflict, Extensions = extensions });

        Assert.Equal(expected, error.Message);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Fact]
    public void A_one_time_secret_conflict_names_the_issued_credential()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/idempotency-conflict","status":409,"reason":"one_time_secret","issued_id":"0193a7c2-5b1e-7c3d-9f00-1234567890ab","issued_prefix":"Ab12Cd34"}""");

        CliError error = Translate(409, problem);

        Assert.StartsWith("The credential was already issued by an earlier attempt", error.Message, StringComparison.Ordinal);
        Assert.Contains("Issued credential: prefix Ab12Cd34, id 0193a7c2-5b1e-7c3d-9f00-1234567890ab.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_claim_code_failure_is_explained_by_its_reason()
    {
        ApiProblem? problem = ApiProblem.TryParse(
            """{"type":"https://kyberware.net/problems/claim-code-invalid","status":400,"reason":"expired","can_reissue":true}""");

        CliError error = Translate(400, problem);

        Assert.Equal("The claim code has expired.", error.Message);
        Assert.Equal("Request a new claim code and try again.", error.Hint);
    }

    [Fact]
    public void A_kyberware_code_newer_than_the_cli_shows_the_server_title()
    {
        CliError error = Translate(
            409,
            new ApiProblem { Type = ProblemCodes.Base + "brand-new-code", Title = "Something new happened.", Detail = "More about it." });

        Assert.Equal(new[] { "Something new happened.", "More about it." }, error.Message.Split(Environment.NewLine));
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
    }

    [Theory]
    [InlineData(400, "The server rejected the request as malformed.", ExitCodes.InvalidData)]
    [InlineData(404, "The requested object was not found.", ExitCodes.NotFound)]
    [InlineData(405, "The server does not support this operation. It may run a different Kyberware version.", ExitCodes.ServerError)]
    [InlineData(415, "The server did not accept the format of the request body.", ExitCodes.InvalidData)]
    [InlineData(500, "The Kyberware server failed while handling the request.", ExitCodes.ServerError)]
    [InlineData(502, "A gateway in front of the Kyberware server could not get an answer from it. Try again shortly.", ExitCodes.ServerError)]
    [InlineData(507, "The Kyberware server failed with HTTP status 507.", ExitCodes.ServerError)]
    [InlineData(418, "The server refused the request with HTTP status 418.", ExitCodes.ServerError)]
    public void Framework_and_empty_answers_are_explained_by_status(int status, string expected, int exitCode)
    {
        CliError framework = Translate(status, new ApiProblem { Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1", Title = "Error" });
        CliError empty = Translate(status, null);

        Assert.Equal(expected, framework.Message);
        Assert.Equal(expected, empty.Message);
        Assert.Equal(exitCode, framework.ExitCode);
        Assert.Equal(exitCode, empty.ExitCode);
    }

    [Theory]
    [InlineData(400, ExitCodes.InvalidData)]
    [InlineData(409, ExitCodes.InvalidData)]
    [InlineData(413, ExitCodes.InvalidData)]
    [InlineData(415, ExitCodes.InvalidData)]
    [InlineData(422, ExitCodes.InvalidData)]
    [InlineData(401, ExitCodes.Unauthorized)]
    [InlineData(403, ExitCodes.Unauthorized)]
    [InlineData(404, ExitCodes.NotFound)]
    [InlineData(405, ExitCodes.ServerError)]
    [InlineData(429, ExitCodes.ServerError)]
    [InlineData(500, ExitCodes.ServerError)]
    [InlineData(503, ExitCodes.ServerError)]
    [InlineData(302, ExitCodes.ServerError)]
    public void Exit_codes_follow_the_status(int status, int exitCode)
    {
        Assert.Equal(exitCode, ProblemTranslator.ExitCodeFor(status));
    }

    [Theory]
    [InlineData(0, "0 seconds")]
    [InlineData(1, "1 second")]
    [InlineData(12, "12 seconds")]
    [InlineData(119, "119 seconds")]
    [InlineData(120, "2 minutes")]
    [InlineData(121, "3 minutes")]
    [InlineData(7200, "2 hours")]
    public void Waits_are_rounded_up_to_a_readable_unit(int seconds, string expected)
    {
        Assert.Equal(expected, ProblemTranslator.FormatWait(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void A_zero_wait_asks_to_try_again_now()
    {
        CliError error = Translate(429, null, TimeSpan.Zero);

        Assert.Equal("The server's rate limit was reached. Try again now.", error.Message);
    }

    [Fact]
    public void The_server_failure_hint_names_the_Trace_ID_label_that_verbose_prints()
    {
        CliError error = Translate(500, null);

        Assert.Contains("Trace ID shown by --verbose", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void An_informative_detail_stands_between_the_sentence_and_the_field_errors()
    {
        KyberwareApiException failure = Failure(
            400,
            Validation("The status filter is not a known report status.", ("status", "The status 'opened' is not known.")));

        CliException ex = ProblemTranslator.WithInformativeDetail(failure);

        Assert.Equal(
            new[]
            {
                "The server rejected the request because some values are not valid.",
                "The status filter is not a known report status.",
                "status: The status 'opened' is not known.",
            },
            ex.Message.Split(Environment.NewLine));
        CliError translated = ProblemTranslator.Translate(failure);
        Assert.Equal(translated.Hint, ex.Hint);
        Assert.Equal(translated.ExitCode, ex.ExitCode);
        Assert.Equal(ExitCodes.InvalidData, ex.ExitCode);
        Assert.Same(failure, ex.InnerException);
        Assert.DoesNotContain("The status filter is not a known report status.", translated.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_field_errors_the_informative_translation_is_the_usual_one()
    {
        KyberwareApiException failure = Failure(400, Validation("The installation id is not valid."));

        CliException ex = ProblemTranslator.WithInformativeDetail(failure);

        CliError translated = ProblemTranslator.Translate(failure);
        Assert.Equal(translated.Message, ex.Message);
        Assert.Equal(translated.Hint, ex.Hint);
        Assert.Equal(translated.ExitCode, ex.ExitCode);
        Assert.Contains("The installation id is not valid.", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("The server rejected the request because some values are not valid.")]
    [InlineData("the server rejected the request because some values are not valid")]
    [InlineData("The name must not be empty.")]
    public void A_detail_that_says_nothing_new_is_left_out(string? detail)
    {
        // The last case is the PATCH tenants answer: the detail repeats the single field error.
        KyberwareApiException failure = Failure(400, Validation(detail, ("name", "The name must not be empty.")));

        CliException ex = ProblemTranslator.WithInformativeDetail(failure);

        Assert.Equal(
            new[] { "The server rejected the request because some values are not valid.", "name: The name must not be empty." },
            ex.Message.Split(Environment.NewLine));
    }

    [Theory]
    [InlineData(409, ProblemCodes.SlugTaken)]
    [InlineData(422, ProblemCodes.ValidationFailed)]
    [InlineData(500, null)]
    [InlineData(403, null)]
    public void Any_other_failure_is_translated_as_it_is(int status, string? type)
    {
        ApiProblem problem = new()
        {
            Type = type,
            Status = status,
            Detail = "Something the server says.",
            Errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["slug"] = ["The slug is taken."] },
        };
        KyberwareApiException failure = Failure(status, problem);

        CliException ex = ProblemTranslator.WithInformativeDetail(failure);

        CliError translated = ProblemTranslator.Translate(failure);
        Assert.Equal(translated.Message, ex.Message);
        Assert.Equal(translated.Hint, ex.Hint);
        Assert.Equal(translated.ExitCode, ex.ExitCode);
        Assert.Same(failure, ex.InnerException);
    }

    /// <summary>A failure of a request with a status and a problem document.</summary>
    private static KyberwareApiException Failure(int status, ApiProblem? problem) =>
        new("GET", "/api/v1/abuse-reports", status, problem, null);

    /// <summary>A 400 <c>validation-failed</c> document with a detail and field errors.</summary>
    private static ApiProblem Validation(string? detail, params (string Field, string Message)[] errors)
    {
        Dictionary<string, IReadOnlyList<string>> fields = new(StringComparer.Ordinal);
        foreach ((string field, string message) in errors)
        {
            fields[field] = [message];
        }

        return new ApiProblem { Type = ProblemCodes.ValidationFailed, Status = 400, Detail = detail, Errors = fields };
    }

    private static CliError Translate(int status, ApiProblem? problem, TimeSpan? retryAfter = null) =>
        ProblemTranslator.Translate(new KyberwareApiException("GET", "/api/v1/test", status, problem, retryAfter));

    private static List<string> DeclaredProblemCodes() =>
        typeof(ProblemCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string) && field.Name != nameof(ProblemCodes.Base))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

    private static string FirstLine(string message) => message.Split(Environment.NewLine)[0];

    private static void AssertEnglishSentence(string text)
    {
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.True(char.IsUpper(text[0]), $"'{text}' does not start with a capital letter.");
        Assert.EndsWith(".", text.TrimEnd(), StringComparison.Ordinal);
        Assert.All(text, c => Assert.True(c < 128, $"'{text}' contains a character outside ASCII."));
        Assert.DoesNotContain(" kyberware server", text, StringComparison.Ordinal);
    }
}
