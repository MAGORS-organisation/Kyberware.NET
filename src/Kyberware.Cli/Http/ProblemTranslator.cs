using System.Globalization;
using System.Net;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Http;

/// <summary>
/// Turns a failed API request into the English message, hint and exit code shown to the user.
/// </summary>
/// <remarks>
/// <para>
/// 401 and 403 are decided on the status code alone, so the answer of a proxy is explained too. The
/// server's <c>title</c> follows the sentence when it says more than the reason phrase
/// (<c>Unauthorized</c>, <c>Forbidden</c>), and the <c>detail</c> after it.
/// </para>
/// <para>
/// Every other answer is explained by its problem <c>type</c> when the type is a Kyberware problem
/// code, and by its status code otherwise, for example <c>about:blank</c> or the answer of a proxy.
/// Every value of <see cref="ProblemCodes"/> has its own sentence. The problem's <c>title</c> is never
/// branched on.
/// </para>
/// <para>
/// The message starts with one sentence. The server's <c>detail</c> follows on its own line when it
/// adds information, and each validation error follows as a <c>field: message</c> line. A detail
/// that only restates a field error is left out, and so is the summary detail of a validation or
/// routing rule failure whose field errors are listed. The trace identifier is not part of the
/// message; <c>--verbose</c> output shows it from <see cref="ApiProblem.TraceId"/>.
/// </para>
/// </remarks>
internal static class ProblemTranslator
{
    /// <summary>The sentence for a 401 answer.</summary>
    internal const string UnauthorizedMessage =
        "The server did not accept the credential. Sign in again with `kyberware login`.";

    /// <summary>The sentence for a 403 answer.</summary>
    internal const string ForbiddenMessage = "This key is not allowed to do that.";

    /// <summary>The sentence for a path that the server does not have (<see cref="KyberwareApiException.IsUnknownPath"/>).</summary>
    internal const string UnknownPathMessage = "The server does not have this operation. It may run a different Kyberware version.";

    /// <summary>Hint for a 401 answer.</summary>
    private const string UnauthorizedHint =
        "If the KYBERWARE_API_KEY environment variable is set, it is used instead of the stored credential.";

    /// <summary>
    /// The generic hint of <see cref="ProblemCodes.DomainNotVerified"/>. A command that knows the host
    /// replaces it with the same text for that host through <see cref="WithHint"/>.
    /// </summary>
    internal const string DomainNotVerifiedHint =
        "Publish the TXT record that `kyberware domains get <host>` shows, then run `kyberware domains verify <host>`, "
        + "which switches the domain on.";

    /// <summary>
    /// The generic hint of <see cref="ProblemCodes.DomainInUse"/>: a link cannot move to another domain,
    /// so its links have to go. A command that knows the host replaces it through <see cref="WithHint"/>.
    /// </summary>
    internal const string DomainInUseHint =
        "Delete the links on this domain first; `kyberware links list --domain <host> --all` shows them.";

    /// <summary>
    /// The generic hint of <see cref="ProblemCodes.AppTaken"/>. A command that knows the app replaces it
    /// through <see cref="WithHint"/>.
    /// </summary>
    internal const string AppTakenHint =
        "Change the existing app with `kyberware apps edit <app>` instead of adding a second one.";

    /// <summary>
    /// The hint of <see cref="ProblemCodes.LinkQuarantined"/>. <see cref="Links.LinkGuards"/> shows it too, when a
    /// command reads the link and finds the quarantine itself.
    /// </summary>
    internal const string LinkQuarantinedHint =
        "A link is quarantined after an abuse report or a failed safety check, and only the instance operator can release it; "
        + "`kyberware abuse reports` shows the reports against your links.";

    /// <summary>Hint for a failure of the server.</summary>
    private const string ServerFailureHint =
        "Try again later. If it keeps failing, give the Trace ID shown by --verbose to the server operator.";

    /// <summary>Hint for a 403 answer.</summary>
    private const string ForbiddenHint =
        "Use a key with the role and scope this needs. `kyberware whoami` shows the key in use.";

    /// <summary>
    /// The failure of a request with a hint the caller knows better than the generic one, for example
    /// one that names the host the command worked on: the translated message and exit code of
    /// <see cref="Translate(KyberwareApiException)"/>, the given hint, and the failure as the inner
    /// exception, so <c>--verbose</c> still shows the request line.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <param name="hint">The hint to show instead of the generic one.</param>
    /// <returns>The exception to throw.</returns>
    public static CliException WithHint(KyberwareApiException exception, string hint)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(hint);

        CliError error = Translate(exception);
        return new CliException(error.Message, error.ExitCode, hint, exception);
    }

    /// <summary>
    /// The failure of a request to an endpoint whose <c>detail</c> says more than its field errors, such as
    /// <c>The status filter is not a known report status.</c>: for a 400 <see cref="ProblemCodes.ValidationFailed"/>
    /// with field errors the message is the usual sentence, then the server's detail (unless it is blank, repeats
    /// the sentence or a field error), then the <c>field: message</c> lines. Hint and exit code are those of
    /// <see cref="Translate(KyberwareApiException)"/>, and any other failure is translated as it is.
    /// </summary>
    /// <param name="exception">The failure.</param>
    /// <returns>
    /// The exception to throw, with the failure as the inner exception, so <c>--verbose</c> still shows the
    /// request line.
    /// </returns>
    /// <remarks>
    /// Elsewhere the detail next to field errors is a summary that only repeats the sentence, so
    /// <see cref="Translate(KyberwareApiException)"/> leaves it out; only the endpoints known to say more go
    /// through here.
    /// </remarks>
    public static CliException WithInformativeDetail(KyberwareApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        CliError error = Translate(exception);
        string message = error.Message;
        if (exception is { StatusCode: 400, Problem: { Type: ProblemCodes.ValidationFailed } problem }
            && ListsFieldErrors(problem)
            && ExplainType(problem.Type, problem, exception.RetryAfter) is { } explained)
        {
            message = Compose(explained.Sentence, null, problem, showDetail: true);
        }

        return new CliException(message, error.ExitCode, error.Hint, exception);
    }

    /// <summary>Translates a failed request.</summary>
    /// <param name="ex">The failure.</param>
    /// <returns>The message, hint and exit code to show.</returns>
    public static CliError Translate(KyberwareApiException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        ApiProblem? problem = ex.Problem;
        (string sentence, string? hint, bool showDetail) = ex.StatusCode switch
        {
            401 => Explain(UnauthorizedMessage, UnauthorizedHint, true),
            403 => Explain(ForbiddenMessage, ForbiddenHint, true),

            // The server's detail speaks of the path, which the user did not type.
            _ when ex.IsUnknownPath => Explain(UnknownPathMessage, KyberwareApiClient.VersionHint, false),
            _ => ExplainType(problem?.Type, problem, ex.RetryAfter)
                ?? ExplainUnknownType(problem, ex.StatusCode, ex.RetryAfter),
        };

        // 401 and 403 are decided on the status, so the server's own title is the only place that says
        // more about the refusal; the bare reason phrase of a framework document says nothing new.
        string? title = ex.StatusCode is 401 or 403 ? InformativeTitle(problem, ex.StatusCode) : null;

        // Exit code 3 would tell a script that the object is gone, and the server says nothing about the object.
        int exitCode = ex.IsUnknownPath ? ExitCodes.ServerError : ExitCodeFor(ex.StatusCode);
        return new CliError(Compose(sentence, title, problem, showDetail), hint, exitCode);
    }

    /// <summary>Maps an HTTP status code to the process exit code.</summary>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>
    /// <see cref="ExitCodes.InvalidData"/> for 400, 409, 413, 415 and 422;
    /// <see cref="ExitCodes.Unauthorized"/> for 401 and 403; <see cref="ExitCodes.NotFound"/> for 404;
    /// <see cref="ExitCodes.ServerError"/> for 429, 5xx and everything else.
    /// </returns>
    public static int ExitCodeFor(int status) => status switch
    {
        400 or 409 or 413 or 415 or 422 => ExitCodes.InvalidData,
        401 or 403 => ExitCodes.Unauthorized,
        404 => ExitCodes.NotFound,
        _ => ExitCodes.ServerError,
    };

    /// <summary>Whether a problem type has a sentence of its own.</summary>
    /// <param name="type">The problem type URI.</param>
    /// <returns><see langword="true"/> when the type is translated specifically.</returns>
    internal static bool HasTranslation(string? type) => ExplainType(type, null, null) is not null;

    /// <summary>Formats a wait for a sentence such as "Try again in 12 seconds.".</summary>
    /// <param name="wait">The wait.</param>
    /// <returns>The wait in seconds, minutes or hours, rounded up.</returns>
    internal static string FormatWait(TimeSpan wait)
    {
        long seconds = (long)Math.Ceiling(Math.Max(wait.TotalSeconds, 0));
        if (seconds < 120)
        {
            return seconds == 1
                ? "1 second"
                : string.Create(CultureInfo.InvariantCulture, $"{seconds} seconds");
        }

        long minutes = (seconds + 59) / 60;
        if (minutes < 120)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minutes} minutes");
        }

        long hours = (seconds + 3599) / 3600;
        return string.Create(CultureInfo.InvariantCulture, $"{hours} hours");
    }

    /// <summary>Explains a Kyberware problem type.</summary>
    /// <param name="type">The problem type URI.</param>
    /// <param name="problem">The problem document, for the extension members.</param>
    /// <param name="retryAfter">The <c>Retry-After</c> wait, if any.</param>
    /// <returns>The sentence, hint and whether to show the server's detail; <see langword="null"/> for an unknown type.</returns>
    private static (string Sentence, string? Hint, bool ShowDetail)? ExplainType(
        string? type,
        ApiProblem? problem,
        TimeSpan? retryAfter)
    {
        switch (type)
        {
            // The field errors say what is wrong; next to them the server's detail is a summary such as
            // "One or more fields are unusable.", which only repeats the sentence.
            case ProblemCodes.ValidationFailed:
                return Explain("The server rejected the request because some values are not valid.",
                    ListsFieldErrors(problem) ? "Correct the listed values and run the command again." : null,
                    !ListsFieldErrors(problem));

            // The sentence is the server's usual detail word for word, so that detail is not repeated;
            // the rarer one about generated slugs still follows.
            case ProblemCodes.SlugTaken:
                return Explain("That slug is already in use on this domain.", "Choose a different slug or another domain.", true);

            case ProblemCodes.SlugInvalid:
                return Explain("The slug is not valid or is reserved.",
                    "Use only lowercase letters, digits, hyphens and underscores, and avoid reserved words.",
                    true);

            case ProblemCodes.UnsafeTarget:
                return Explain("The server's URL safety policy refused the target URL.",
                    "Check the URL: malformed URLs, addresses on private networks and hosts with a bad reputation are refused.",
                    true);

            case ProblemCodes.RateLimited:
                return Explain("The server's rate limit was reached. " + TryAgain(retryAfter, "Try again in a minute."), null, false);

            // The server's detail names what is full, and the number. The server operator can raise only some of the quotas.
            case ProblemCodes.QuotaExceeded:
                return Explain("A quota on the server was reached, so the request was refused.",
                    "Remove something this workspace no longer needs, then run the command again.",
                    true);

            // The server's fixed detail of both rule types restates the sentence and the field errors.
            case ProblemCodes.MissingDefaultRule:
                return Explain("The routing rules have no default rule, so they cannot be saved.",
                    "End the rules with exactly one default rule, a rule without conditions.",
                    !ListsFieldErrors(problem));

            case ProblemCodes.InvalidRoutingRules:
                return Explain("The routing rules are not valid.",
                    "Correct the listed rules and run the command again.",
                    !ListsFieldErrors(problem));

            // The server's detail names a raw API route; the hint names the commands instead.
            case ProblemCodes.DomainNotVerified:
                return Explain("The domain cannot be activated until its DNS ownership is verified.",
                    DomainNotVerifiedHint,
                    false);

            // The server's detail restates this sentence in server words ("instance", "tenant"). It can also name the
            // DNS record that proves the ownership; a command shows that record from the extensions (TakenHost).
            case ProblemCodes.DomainTaken:
                return Explain("That domain is already registered on this Kyberware server.",
                    "Use a different host name. If the domain is yours, ask the server operator.",
                    false);

            // The server's detail suggests moving the links, which the API cannot do.
            case ProblemCodes.DomainInUse:
                return Explain("The domain still serves links, so it cannot be removed.",
                    DomainInUseHint,
                    false);

            case ProblemCodes.IdempotencyConflict:
                return ExplainIdempotencyConflict(problem);

            case ProblemCodes.Unauthorized:
                return Explain(UnauthorizedMessage, UnauthorizedHint, true);

            case ProblemCodes.Forbidden:
                return Explain(ForbiddenMessage, ForbiddenHint, true);

            case ProblemCodes.ClaimCodeInvalid:
                return ExplainClaimCode(problem);

            // The server's detail is a fixed text that says the same as this sentence and the hint.
            case ProblemCodes.LinkQuarantined:
                return Explain("The link is quarantined, so it cannot be changed.",
                    LinkQuarantinedHint,
                    false);

            case ProblemCodes.DependencyUnavailable:
                return Explain("A service the Kyberware server depends on is unavailable. " + TryAgain(retryAfter, "Try again shortly."),
                    "If the problem persists, contact the server operator.",
                    false);

            case ProblemCodes.WriteConflict:
                return Explain("The object changed while the request was being processed, or its current state does not allow this change.",
                    "Read it again and retry with the current state.",
                    true);

            // The server's detail is fixed text whose facts the sentence and the hint already carry.
            case ProblemCodes.LinkTooLarge:
                return Explain(
                    "The link is too large to store: its URLs, deep link path, title, UTM parameters, Open Graph metadata and routing rules "
                        + "together exceed the server's limit of about 2.7 kB after compression.",
                    "Shorten the target URL, the expired URL, the deep link path, the title, the UTM parameters, the Open Graph metadata "
                        + "or the routing rules.",
                    false);

            // The server's detail is a fixed sentence that restates this one and the hint in server words
            // ("tenant"); it never names the app.
            case ProblemCodes.AppTaken:
                return Explain("An app with this platform and bundle identifier is already registered in this workspace.",
                    AppTakenHint,
                    false);

            case ProblemCodes.NotFound:
                return Explain("The requested object was not found: it does not exist, belongs to another workspace, or was removed.",
                    "Check the identifier.",
                    true);

            case ProblemCodes.TenantSlugTaken:
                return Explain("That workspace slug is already taken. Workspace slugs are unique and are never reused.",
                    "Choose a different slug.",
                    true);

            // The details of the server for the next four are fixed texts for the author of an API client.
            case ProblemCodes.PayloadTooLarge:
                return Explain("The request body is larger than the server accepts.", "Send less data in one request.", false);

            case ProblemCodes.MethodNotAllowed:
                return Explain("The server does not support this operation. It may run a different Kyberware version.",
                    KyberwareApiClient.VersionHint,
                    false);

            case ProblemCodes.UnsupportedMediaType:
                return Explain("The server did not accept the format of the request body.", KyberwareApiClient.VersionHint, false);

            case ProblemCodes.InternalError:
                return Explain("The Kyberware server failed while handling the request.", ServerFailureHint, false);

            // The server's detail names the version to install and where to get it.
            case ProblemCodes.ClientTooOld:
                return Explain("This CLI client is too old for this server.",
                    string.IsNullOrWhiteSpace(problem?.Detail) ? "Install the CLI client of the server's release." : null,
                    true);

            case ProblemCodes.TooManyStreams:
                return Explain("Too many analytics streams are open for this workspace. " + TryAgain(retryAfter, "Try again later."),
                    "Close another analytics stream first.",
                    true);

            case ProblemCodes.SingleTenantLimit:
                return Explain("This server runs in single-workspace mode, which allows only one active workspace.", null, true);

            default:
                return null;
        }
    }

    /// <summary>Explains <see cref="ProblemCodes.IdempotencyConflict"/> by its <c>reason</c> member.</summary>
    /// <param name="problem">The problem document.</param>
    /// <returns>The sentence, hint and whether to show the server's detail.</returns>
    private static (string Sentence, string? Hint, bool ShowDetail) ExplainIdempotencyConflict(ApiProblem? problem)
    {
        switch (problem?.GetExtensionString("reason"))
        {
            case "in_progress":
                return Explain("An earlier attempt of this request is still running on the server.",
                    "Wait a moment, then run the same command again.",
                    false);

            case "different_request":
                return Explain("The idempotency key of this request was already used for a different request.",
                    "Run the command again with a new idempotency key.",
                    false);

            case "one_time_secret":
                string issued = DescribeIssuedCredential(problem);
                return Explain("The credential was already issued by an earlier attempt, and its secret cannot be shown again."
                        + (issued.Length > 0 ? Environment.NewLine + issued : string.Empty),
                    "Revoke that credential and create a new one.",
                    false);

            default:
                return Explain("This request conflicts with an earlier request that used the same idempotency key.",
                    "Wait for the earlier request to finish, or run the command again with a new idempotency key.",
                    false);
        }
    }

    /// <summary>Names the credential an earlier attempt issued, by its public prefix and identifier.</summary>
    /// <param name="problem">The problem document.</param>
    /// <returns>A line such as "Issued credential: prefix AbC123de, id 0193...", or an empty string.</returns>
    private static string DescribeIssuedCredential(ApiProblem? problem)
    {
        string? prefix = problem?.GetExtensionString("issued_prefix");
        string? id = problem?.GetExtensionString("issued_id");
        return (string.IsNullOrWhiteSpace(prefix), string.IsNullOrWhiteSpace(id)) switch
        {
            (false, false) => $"Issued credential: prefix {prefix}, id {id}.",
            (false, true) => $"Issued credential: prefix {prefix}.",
            (true, false) => $"Issued credential: id {id}.",
            _ => string.Empty,
        };
    }

    /// <summary>Explains <see cref="ProblemCodes.ClaimCodeInvalid"/> by its <c>reason</c> member.</summary>
    /// <param name="problem">The problem document.</param>
    /// <returns>The sentence, hint and whether to show the server's detail.</returns>
    private static (string Sentence, string? Hint, bool ShowDetail) ExplainClaimCode(ApiProblem? problem)
    {
        string sentence = problem?.GetExtensionString("reason") switch
        {
            "expired" => "The claim code has expired.",
            "consumed" => "The claim code was already used.",
            "malformed" => "The claim code is malformed.",
            "disabled" => "Claim codes are disabled on this server.",
            "unknown" => "The claim code is unknown.",
            _ => "The claim code is not valid: it is unknown, already used, malformed, disabled or expired.",
        };

        string? hint = problem?.GetExtensionBoolean("can_reissue") == true
            ? "Request a new claim code and try again."
            : null;

        return Explain(sentence, hint, true);
    }

    /// <summary>Explains an answer whose type has no sentence of its own, by its status code.</summary>
    /// <param name="problem">The problem document, if any.</param>
    /// <param name="status">The HTTP status code.</param>
    /// <param name="retryAfter">The <c>Retry-After</c> wait, if any.</param>
    /// <returns>The sentence, hint and whether to show the server's detail.</returns>
    private static (string Sentence, string? Hint, bool ShowDetail) ExplainUnknownType(
        ApiProblem? problem,
        int status,
        TimeSpan? retryAfter)
    {
        // A Kyberware code newer than this CLI: the server's own title is the best summary there is.
        if (problem is { Type: { } type, Title: { } title }
            && type.StartsWith(ProblemCodes.Base, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(title))
        {
            return Explain(title.Trim(), null, true);
        }

        return status switch
        {
            400 => Explain("The server rejected the request as malformed.", null, true),
            404 => Explain("The requested object was not found.", "Check the identifier and the server address.", true),
            405 => Explain("The server does not support this operation. It may run a different Kyberware version.", null, true),
            409 => Explain("The request conflicts with the current state on the server.", null, true),
            413 => Explain("The request is too large for the server.", "Send less data in one request.", true),
            415 => Explain("The server did not accept the format of the request body.", null, true),
            422 => Explain("The server could not process the data in the request.", null, true),
            429 => Explain("The server's rate limit was reached. " + TryAgain(retryAfter, "Try again in a minute."), null, false),
            500 => Explain("The Kyberware server failed while handling the request.", ServerFailureHint, true),
            502 or 504 => Explain("A gateway in front of the Kyberware server could not get an answer from it. "
                    + TryAgain(retryAfter, "Try again shortly."),
                "If the problem persists, contact the server operator.",
                false),
            503 => Explain("The Kyberware server is temporarily unavailable. " + TryAgain(retryAfter, "Try again shortly."),
                "If the problem persists, contact the server operator.",
                true),
            >= 500 => Explain(string.Create(CultureInfo.InvariantCulture, $"The Kyberware server failed with HTTP status {status}."),
                "Try again later. If it keeps failing, contact the server operator.",
                true),
            _ => Explain(string.Create(CultureInfo.InvariantCulture, $"The server refused the request with HTTP status {status}."),
                null,
                true),
        };
    }

    /// <summary>Bundles an explanation.</summary>
    /// <param name="sentence">The first line of the message.</param>
    /// <param name="hint">What the user can do next, or <see langword="null"/>.</param>
    /// <param name="showDetail">Whether the server's <c>detail</c> may follow the sentence.</param>
    /// <returns>The explanation.</returns>
    private static (string Sentence, string? Hint, bool ShowDetail) Explain(string sentence, string? hint, bool showDetail) =>
        (sentence, hint, showDetail);

    /// <summary>The sentence that names the wait from <c>Retry-After</c>.</summary>
    /// <param name="retryAfter">The wait, if the server named one.</param>
    /// <param name="fallback">The sentence to use when it did not.</param>
    /// <returns>For example "Try again in 12 seconds.".</returns>
    private static string TryAgain(TimeSpan? retryAfter, string fallback) => retryAfter switch
    {
        null => fallback,
        { } wait when wait <= TimeSpan.Zero => "Try again now.",
        { } wait => $"Try again in {FormatWait(wait)}.",
    };

    /// <summary>
    /// The server's <c>title</c> when it says more than the HTTP reason phrase of the status, for example
    /// "The request carries no usable credential." rather than a framework document's "Unauthorized".
    /// </summary>
    /// <param name="problem">The problem document, if any.</param>
    /// <param name="status">The HTTP status code.</param>
    /// <returns>The trimmed title, or <see langword="null"/> when there is none worth showing.</returns>
    private static string? InformativeTitle(ApiProblem? problem, int status)
    {
        string? title = problem?.Title?.Trim();
        if (string.IsNullOrEmpty(title))
        {
            return null;
        }

        string? reasonPhrase = Enum.GetName((HttpStatusCode)status);
        return reasonPhrase is not null && SameSentence(title, reasonPhrase) ? null : title;
    }

    /// <summary>
    /// Builds the message: the sentence, then the server's title when given, then the server's detail,
    /// then the field errors. A detail that repeats the sentence or the title, or that equals a field
    /// error or ends with one after a colon, is left out.
    /// </summary>
    /// <param name="sentence">The first line.</param>
    /// <param name="title">The server's title to show after the sentence, or <see langword="null"/>.</param>
    /// <param name="problem">The problem document, if any.</param>
    /// <param name="showDetail">Whether the server's <c>detail</c> may follow the sentence.</param>
    /// <returns>The message.</returns>
    private static string Compose(string sentence, string? title, ApiProblem? problem, bool showDetail)
    {
        if (problem is null)
        {
            return sentence;
        }

        List<string> lines = [sentence];
        if (title is not null && !SameSentence(title, sentence))
        {
            lines.Add(title);
        }

        List<string> errorLines = [];
        List<string> errorMessages = [];
        foreach (KeyValuePair<string, IReadOnlyList<string>> field in problem.Errors)
        {
            foreach (string message in field.Value)
            {
                string text = message.Trim();
                errorMessages.Add(text);
                errorLines.Add(string.IsNullOrWhiteSpace(field.Key) ? text : $"{field.Key}: {text}");
            }
        }

        string? detail = problem.Detail?.Trim();
        if (showDetail
            && !string.IsNullOrEmpty(detail)
            && !SameSentence(detail, sentence)
            && (title is null || !SameSentence(detail, title))
            && !errorMessages.Any(message => RepeatsFieldError(detail, message)))
        {
            lines.Add(detail);
        }

        lines.AddRange(errorLines);
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Whether the problem carries field errors, which the message lists as <c>field: message</c> lines.</summary>
    /// <param name="problem">The problem document, if any.</param>
    /// <returns><see langword="true"/> when at least one field error is listed.</returns>
    private static bool ListsFieldErrors(ApiProblem? problem) =>
        problem is not null && problem.Errors.Values.Any(messages => messages.Count > 0);

    /// <summary>
    /// Whether a detail only restates a field error: it is the message itself, or ends with it after a
    /// colon, as in "The target was refused by the syntax check: The target URL is not an absolute URL.".
    /// </summary>
    /// <param name="detail">The trimmed detail.</param>
    /// <param name="message">The trimmed field error.</param>
    /// <returns><see langword="true"/> when the field error line already says what the detail says.</returns>
    private static bool RepeatsFieldError(string detail, string message) =>
        message.Length > 0
        && (string.Equals(detail, message, StringComparison.Ordinal)
            || detail.EndsWith(": " + message, StringComparison.Ordinal));

    /// <summary>Whether two sentences say the same, ignoring case and a final period.</summary>
    /// <param name="left">The first sentence.</param>
    /// <param name="right">The second sentence.</param>
    /// <returns><see langword="true"/> when they match.</returns>
    private static bool SameSentence(string left, string right) =>
        string.Equals(left.TrimEnd('.'), right.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
}
