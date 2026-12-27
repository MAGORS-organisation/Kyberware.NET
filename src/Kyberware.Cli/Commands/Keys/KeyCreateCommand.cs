using System.CommandLine;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// <c>kyberware keys create</c>: issues an API key with a name, a role, optional scopes and an optional
/// expiry, and shows its secret once.
/// </summary>
/// <remarks>
/// <para>
/// The secret is printed once: on one unbroken line in the table format, or in the document of the
/// machine formats, where CSV writes it as it is (literal, never neutralized). It never goes to standard
/// error, a <c>--verbose</c> line, <c>config.json</c> or a credential store, and no option stores it:
/// signing in with it is <c>kyberware login</c>.
/// </para>
/// <para>
/// The server's answer carries no scopes. Without <c>--scope</c> the table format reads the key list
/// once more to show the scopes the key got (the role's, or the issuing key's when that one is
/// limited); any failure of that read only changes the sentence.
/// </para>
/// </remarks>
internal sealed class KeyCreateCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Create an API key. Its secret is shown once.";

    /// <summary>The longest key name the server accepts, after trimming.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The sentence after the secret.</summary>
    public const string SignInInfo =
        "Sign in with it: run `kyberware login` and paste the key, or set KYBERWARE_API_KEY for scripts.";

    /// <summary>The warning for a key without an expiry.</summary>
    public const string NeverExpiresWarning = "The key never expires. Next time add --expires-in, for example --expires-in 90d.";

    /// <summary>The scopes sentence when the scopes of the new key are not known.</summary>
    public const string ScopesUnknown = "Scopes: those the role allows, or those of the key in use when it is limited.";

    /// <summary>What the lost-secret message calls the created key.</summary>
    private const string What = "The API key";

    /// <summary>The command that lists the keys, for the hint of a key that may exist.</summary>
    private const string ListCommand = "kyberware keys list";

    /// <summary>The command that revokes a key, without the key.</summary>
    private const string RevokeCommand = "kyberware keys revoke ";

    /// <summary>The placeholder for the prefix in a suggested command when the prefix is not known.</summary>
    private const string PrefixPlaceholder = "<prefix>";

    /// <summary>The shortest <c>--expires-in</c>.</summary>
    private static readonly TimeSpan MinimumLifetime = TimeSpan.FromMinutes(1);

    /// <summary>The longest <c>--expires-in</c>.</summary>
    private static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(3650);

    /// <summary><c>--name &lt;name&gt;</c>.</summary>
    private readonly Option<string?> _name = new("--name")
    {
        Description = "The name of the key, so it can be told apart without its secret, for example laptop. Required.",
        HelpName = "name",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--role owner|admin|editor|viewer</c>.</summary>
    private readonly Option<string?> _role = new("--role")
    {
        Description = "The role of the key: owner, admin, editor or viewer. It cannot be stronger than the role of the key in use."
            + " Required.",
        HelpName = "owner|admin|editor|viewer",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--scope &lt;scope&gt;</c>, repeatable.</summary>
    private readonly Option<string[]> _scope = new("--scope")
    {
        Description = "Limit the key to these scopes. Without --scope the role decides, or the key gets the scopes of the key in use"
            + " when that one is limited. Repeat the option or separate scopes with commas.",
        HelpName = "scope",
        Arity = ArgumentArity.OneOrMore,
        AllowMultipleArgumentsPerToken = false,
    };

    /// <summary><c>--expires-in &lt;duration&gt;</c>.</summary>
    private readonly Option<string?> _expiresIn = new("--expires-in")
    {
        Description = "Let the key expire after this long, for example 90d, 12h or 30m (1 minute to 3650 days). Excludes --expires-at.",
        HelpName = "duration",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary><c>--expires-at &lt;time&gt;</c>.</summary>
    private readonly Option<string?> _expiresAt = new("--expires-at")
    {
        Description = "Let the key expire at this time, in ISO 8601, for example 2027-03-01T12:00 (local time) or 2027-03-01T11:00:00Z."
            + " Excludes --expires-in.",
        HelpName = "time",
        Arity = ArgumentArity.ExactlyOne,
    };

    /// <summary>Builds <c>kyberware keys create</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        KeyCreateCommand create = new();
        Command command = new("create", Description);
        command.Options.Add(create._name);
        command.Options.Add(create._role);
        command.Options.Add(create._scope);
        command.Options.Add(create._expiresIn);
        command.Options.Add(create._expiresAt);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => create.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// Checks the options in the documented order and builds the request body: the trimmed name, the role
    /// in lower case, the distinct scopes in lower case (an empty list, never <see langword="null"/>) and
    /// the expiry.
    /// </summary>
    /// <param name="context">The context of the invocation, for the parsed options and the clock.</param>
    /// <returns>The request.</returns>
    /// <exception cref="CliException">An option is missing or not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private CreateApiKeyRequest BuildRequest(CliContext context)
    {
        ParseResult parse = context.Parse;
        string name = (parse.GetValue(_name) ?? string.Empty).Trim();
        string role = (parse.GetValue(_role) ?? string.Empty).Trim();
        if (name.Length == 0 && role.Length == 0)
        {
            throw new CliException(
                "Name the key and choose its role.",
                ExitCodes.Usage,
                "For example `kyberware keys create --name laptop --role owner --expires-in 90d`.");
        }

        if (name.Length == 0)
        {
            throw new CliException("Name the key with --name, for example --name laptop.", ExitCodes.Usage);
        }

        if (name.Length > MaxNameLength)
        {
            throw new CliException("The key name must be 1 to 200 characters.", ExitCodes.Usage);
        }

        if (role.Length == 0)
        {
            throw new CliException("Choose the role with --role owner, admin, editor or viewer.", ExitCodes.Usage);
        }

        string lowerRole = role.ToLowerInvariant();
        if (lowerRole is not ("owner" or "admin" or "editor" or "viewer"))
        {
            throw new CliException("--role must be owner, admin, editor or viewer.", ExitCodes.Usage);
        }

        List<string> scopes = [];
        foreach (string entry in LinkOptionParsers.SplitList(parse.GetValue(_scope)))
        {
            string scope = entry.ToLowerInvariant();
            if (!KeyScopes.IsKnown(scope))
            {
                throw new CliException(
                    "Unknown scope \"" + TerminalText.Reveal(ApiKeyShape.RedactKeys(entry)) + "\". Scopes: "
                        + string.Join(", ", KeyScopes.All) + ".",
                    ExitCodes.Usage);
            }

            if (!scopes.Contains(scope, StringComparer.Ordinal))
            {
                scopes.Add(scope);
            }
        }

        string? expiresIn = parse.GetValue(_expiresIn);
        string? expiresAt = parse.GetValue(_expiresAt);
        if (expiresIn is not null && expiresAt is not null)
        {
            throw new CliException("Use either --expires-in or --expires-at, not both.", ExitCodes.Usage);
        }

        DateTimeOffset now = context.Now;
        DateTimeOffset? expires = null;
        if (expiresIn is not null)
        {
            expires = now + DurationArgument.Parse(expiresIn, "--expires-in", MinimumLifetime, MaximumLifetime);
        }
        else if (expiresAt is not null)
        {
            DateTimeOffset at = TimeArgument.Parse(expiresAt, context.LocalTimeZone);
            if (at <= now)
            {
                throw new CliException("--expires-at is in the past. Give a time in the future.", ExitCodes.Usage);
            }

            expires = at;
        }

        return new CreateApiKeyRequest
        {
            Name = name,
            Role = lowerRole,
            Scopes = scopes,
            ExpiresAt = expires,
        };
    }

    /// <summary>Creates the key.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        // The options are checked before the profile is read: a usage error needs no server.
        CreateApiKeyRequest request = BuildRequest(context);
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        ApiKeyCreatedResponse created = await SendAsync(api, request, cancellationToken);

        string scopes;
        if (request.Scopes.Count > 0)
        {
            scopes = "Scopes: " + string.Join(", ", request.Scopes) + ".";
        }
        else if (context.IsMachineFormat)
        {
            scopes = ScopesUnknown;
        }
        else
        {
            scopes = await ReadBackScopesAsync(api, created.Id, cancellationToken);
        }

        if (context.IsMachineFormat)
        {
            context.Output.WriteDetails(created, KeyColumns.CreatedRow(created), literal: ["secret"]);
        }

        Write(context, created, scopes);
        return ExitCodes.Success;
    }

    /// <summary>
    /// Sends <c>POST /api/v1/api-keys</c> with a fresh idempotency key, and turns the failures after
    /// which a key may exist without its secret into their messages.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="request">The body.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The created key with its secret.</returns>
    /// <exception cref="CliException">
    /// The key in use may not create keys (<see cref="AccessDenied.CreateKeys"/>, exit code 4); a retry
    /// found the key created by an earlier attempt whose answer was lost (<see cref="OneTimeSecret.Lost"/>,
    /// exit code 1); or the request ended without a readable answer, so a key may exist
    /// (<see cref="OneTimeSecret.MaybeCreated(Exception, string, string)"/>, exit code 1, or 130 when it was cancelled).
    /// </exception>
    /// <exception cref="KyberwareApiException">Any other refusal, for example 400 for a role above the key in use.</exception>
    private static async Task<ApiKeyCreatedResponse> SendAsync(
        KyberwareApiClient api,
        CreateApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await api.SendAsync<CreateApiKeyRequest, ApiKeyCreatedResponse>(
                HttpMethod.Post,
                ApiKeyApi.ApiKeys,
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.CreateKeys(ex);
        }
        catch (KyberwareApiException ex) when (OneTimeSecret.IsLost(ex))
        {
            throw OneTimeSecret.Lost(ex, What, RevokeCommand + (OneTimeSecret.IssuedReference(ex) ?? PrefixPlaceholder));
        }
        catch (CliException ex) when (!ex.IsRedirect)
        {
            // No readable answer: the key may exist without its secret having reached the CLI. A redirect
            // never reached the endpoint, so nothing was created and it is reported as it is.
            throw OneTimeSecret.MaybeCreated(ex, ListCommand, RevokeCommand + PrefixPlaceholder);
        }
        catch (OperationCanceledException ex)
        {
            throw OneTimeSecret.MaybeCreated(ex, ListCommand, RevokeCommand + PrefixPlaceholder);
        }
    }

    /// <summary>
    /// The scopes sentence for a key created without <c>--scope</c>, from the first page of the key list (newest first,
    /// so the new key is on it; a read, so without an idempotency key). Nothing about that read is an error: the key exists and
    /// its secret still has to be shown, so any failure, Ctrl+C included, gives <see cref="ScopesUnknown"/>.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="id">The id of the created key.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The sentence.</returns>
    private static async Task<string> ReadBackScopesAsync(KyberwareApiClient api, Guid id, CancellationToken cancellationToken)
    {
        ApiList<ApiKeyResponse> newest;
        try
        {
            newest = await api.GetListAsync<ApiKeyResponse>(ApiKeyApi.ApiKeys, null, cancellationToken, most: PageLimits.Max);
        }
        catch (KyberwareApiException)
        {
            return ScopesUnknown;
        }
        catch (CliException)
        {
            return ScopesUnknown;
        }
        catch (OperationCanceledException)
        {
            return ScopesUnknown;
        }

        ApiKeyResponse? key = newest.Items.FirstOrDefault(item => item.Id == id);
        return key is null ? ScopesUnknown : "Scopes: " + KeyColumns.Scopes(key.Scopes) + ".";
    }

    /// <summary>
    /// Writes the result for people: the success line, the scopes, the secret line with its copy warning
    /// (table format only), how to sign in with it, and the expiry advice. In the machine formats the
    /// status lines go to standard error and the secret only into the document.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="created">The created key.</param>
    /// <param name="scopes">The scopes sentence.</param>
    private static void Write(CliContext context, ApiKeyCreatedResponse created, string scopes)
    {
        IOutputWriter output = context.Output;
        string expiry = created.ExpiresAt is DateTimeOffset expires
            ? "expires " + DisplayFormat.Timestamp(expires, context.LocalTimeZone)
            : "no expiry";
        output.Success(
            "API key \"" + KeyColumns.DisplayName(created.Name) + "\" created: " + created.Role + ", " + expiry + ".");
        output.Info(scopes);
        OneTimeSecret.Write(output, created.Secret);
        output.Info(SignInInfo);

        if (created.ExpiresAt is not DateTimeOffset expiresAt)
        {
            output.Warning(NeverExpiresWarning);
        }
        else if (string.Equals((created.Role ?? string.Empty).Trim(), KeyState.OwnerRole, StringComparison.OrdinalIgnoreCase))
        {
            output.Info(
                "Create the next owner key before " + DisplayFormat.Timestamp(expiresAt, context.LocalTimeZone)
                    + ": an expired owner key cannot create one, and nothing else restores key management.");
        }
    }
}
