using System.CommandLine;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains edit &lt;domain&gt;</c>: changes the members the options name and nothing else
/// (<c>PATCH /api/v1/domains/{id}</c>).
/// </summary>
/// <remarks>
/// <para>
/// A member is sent only when it differs from the domain's current value; a request with nothing left
/// to send is not made. <c>is_active</c> in particular is sent only when it changes: while the server
/// requires DNS ownership it refuses <c>is_active: true</c> for every unverified domain, active ones too.
/// </para>
/// <para>
/// <c>--default</c> also clears every other default domain, after the new default is written; on a
/// domain that is already the default only the clearing runs. The default Open Graph values cannot be
/// read back, so <c>--og-*</c> and <c>--clear-og</c> always replace all six. Only <c>--og-*</c> without
/// <c>--clear-og</c> is warned about, since it could be taken for a merge; <c>--clear-og</c> asks for
/// the values it does not name to be empty.
/// </para>
/// </remarks>
internal sealed class DomainEditCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Change a domain. Only the options you give change.";

    /// <summary>The name of the default member in the <c>Changed:</c> line.</summary>
    private const string DefaultChange = "default";

    /// <summary>The name of the active member in the <c>Changed:</c> line.</summary>
    private const string ActiveChange = "active";

    /// <summary>The name of the consent mode member in the <c>Changed:</c> line.</summary>
    private const string ConsentChange = "consent mode";

    /// <summary>The name of the default Open Graph member in the <c>Changed:</c> line.</summary>
    private const string OgChange = "Open Graph defaults";

    /// <summary>The <c>&lt;domain&gt;</c> argument.</summary>
    private readonly Argument<string?> _domain = DomainArgument.Create();

    /// <summary><c>--default</c>.</summary>
    private readonly Option<bool> _default = new("--default")
    {
        Description = "Make it the default domain for new links; every other domain stops being the default. Excludes --no-default.",
    };

    /// <summary><c>--no-default</c>.</summary>
    private readonly Option<bool> _noDefault = new("--no-default")
    {
        Description = "Stop it being the default domain for new links. Excludes --default.",
    };

    /// <summary><c>--activate</c>.</summary>
    private readonly Option<bool> _activate = new("--activate")
    {
        Description = "Switch the domain on, so the edge answers its links. Excludes --deactivate.",
    };

    /// <summary><c>--deactivate</c>.</summary>
    private readonly Option<bool> _deactivate = new("--deactivate")
    {
        Description = "Switch the domain off: its links answer 404. Asks first unless --yes is given. Excludes --activate.",
    };

    /// <summary><c>--consent-mode</c>, the <c>--og-*</c> options and <c>--clear-og</c>.</summary>
    private readonly DomainOptions _options = new(edit: true);

    /// <summary>Builds <c>kyberware domains edit</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainEditCommand edit = new();
        Command command = new("edit", Description);
        command.Arguments.Add(edit._domain);
        command.Options.Add(edit._default);
        command.Options.Add(edit._noDefault);
        command.Options.Add(edit._activate);
        command.Options.Add(edit._deactivate);
        edit._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => edit.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// The hint for a domain that cannot be switched on before its DNS ownership is verified: publish the
    /// record, then verify, which switches the domain on.
    /// </summary>
    /// <param name="host">The host.</param>
    /// <returns>The hint.</returns>
    internal static string NotVerifiedHint(string host) =>
        "Publish the TXT record that `kyberware domains get " + host + "` shows, then run `kyberware domains verify " + host
            + "`, which switches the domain on.";

    /// <summary>Changes the domain.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string reference = context.Parse.GetValue(_domain) ?? string.Empty;
        bool makeDefault = context.Parse.GetValue(_default);
        bool noDefault = context.Parse.GetValue(_noDefault);
        bool activate = context.Parse.GetValue(_activate);
        bool deactivate = context.Parse.GetValue(_deactivate);
        OgChanges og = _options.ReadOg(context.Parse);
        bool clearOg = _options.ReadClearOg(context.Parse);

        // Every check before any request.
        if (makeDefault && noDefault)
        {
            throw new CliException("Use either --default or --no-default, not both.", ExitCodes.Usage);
        }

        if (activate && deactivate)
        {
            throw new CliException("Use either --activate or --deactivate, not both.", ExitCodes.Usage);
        }

        string? consentMode = _options.ReadConsentMode(context.Parse);
        bool ogGiven = og.Any || clearOg;
        if (!makeDefault && !noDefault && !activate && !deactivate && consentMode is null && !ogGiven)
        {
            throw new CliException("Nothing to change. Name at least one option, for example --default.", ExitCodes.Usage);
        }

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver resolver = new(api, AccessDenied.ChangeDomains);
        DomainResponse domain = await resolver.ResolveAsync(reference, cancellationToken);
        IReadOnlyList<DomainResponse> all = await resolver.ListAsync(cancellationToken);
        string host = domain.Host;
        bool pending = DomainState.Ownership(domain) == OwnershipState.Pending;

        if (activate && !domain.IsActive && pending)
        {
            throw new CliException(
                host + " cannot be switched on before its DNS ownership is verified.",
                ExitCodes.InvalidData,
                NotVerifiedHint(host));
        }

        bool otherDefaults = all.Any(other => other.Id != domain.Id && other.IsDefault);
        bool? isDefault = null;
        if (makeDefault && !domain.IsDefault)
        {
            isDefault = true;
        }
        else if (noDefault && domain.IsDefault)
        {
            isDefault = false;
        }

        bool? isActive = null;
        if (activate && !domain.IsActive)
        {
            isActive = true;
        }
        else if (deactivate && domain.IsActive)
        {
            isActive = false;
        }

        string currentConsent = (domain.ConsentModeOverride ?? string.Empty).Trim().ToLowerInvariant();
        string? consent = consentMode is not null && !string.Equals(consentMode, currentConsent, StringComparison.Ordinal)
            ? consentMode
            : null;
        OgMeta? defaultOg = ogGiven ? LinkOptionParsers.ApplyOg(null, og, clearOg) : null;
        bool clearOthers = makeDefault && otherDefaults;
        UpdateDomainRequest request = new()
        {
            IsDefault = isDefault,
            IsActive = isActive,
            ConsentModeOverride = consent,
            DefaultOg = defaultOg,
        };
        bool send = isDefault is not null || isActive is not null || consent is not null || defaultOg is not null;

        if (!send && !clearOthers)
        {
            context.Output.Info("Domain " + host + " already has these values, so nothing was saved.");
            DomainColumns.WriteDocument(context.Output, domain);
            return ExitCodes.Success;
        }

        if (isActive == false && !await ConfirmSwitchOffAsync(context, domain, pending, cancellationToken))
        {
            context.Output.Info("Domain " + host + " was not changed.");
            DomainColumns.WriteDocument(context.Output, domain);
            return ExitCodes.Success;
        }

        DomainResponse after = domain;
        if (send)
        {
            after = await PatchAsync(api, domain, request, cancellationToken);
        }

        DefaultClearing clearing = makeDefault
            ? await DomainOperations.ClearOtherDefaultsAsync(api, all, domain.Id, cancellationToken)
            : DefaultClearing.None;

        DomainColumns.WriteDocument(context.Output, after);
        if (send)
        {
            context.Output.Success("Domain " + after.Host + " updated.");
            context.Output.Info("Changed: " + string.Join(", ", ChangedNames(request)) + ".");
        }
        else
        {
            context.Output.Success("Domain " + after.Host + " is the default domain for new links.");
        }

        DomainAddCommand.WriteClearing(context.Output, clearing);
        if (og.Any && !clearOg)
        {
            context.Output.Warning("The default Open Graph values were replaced; values you did not name are now empty.");
        }

        if (isActive == false)
        {
            context.Output.Warning(pending
                ? "Links on " + host + " now answer 404 until `kyberware domains verify " + host + "` succeeds."
                : "Links on " + host + " now answer 404. Switch the domain on again with `kyberware domains edit " + host
                    + " --activate`.");
        }

        if (isDefault == false && all.Count >= 2 && !otherDefaults)
        {
            context.Output.Warning("No domain is the default now, so `kyberware links create` needs --domain.");
        }

        return ExitCodes.Success;
    }

    /// <summary>Asks before a domain is switched off.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="domain">The active domain.</param>
    /// <param name="pending">Whether its DNS ownership is not verified yet, so it could not be switched on again.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns><see langword="true"/> when <c>--yes</c> was given or the user answered yes.</returns>
    /// <exception cref="CliException">There is no terminal to ask in and <c>--yes</c> was not given.</exception>
    private static Task<bool> ConfirmSwitchOffAsync(
        CliContext context,
        DomainResponse domain,
        bool pending,
        CancellationToken cancellationToken)
    {
        string host = domain.Host;
        string question = pending
            ? "Switch off " + host + "? Its links answer 404, and it cannot be switched on again until its DNS TXT record is "
                + "verified. Until then, another workspace can take the host with a DNS record of its own, or without one while the "
                + "domain has no links and no apps, and no visitor used it."
            : "Switch off " + host + "? Its links answer 404 until it is switched on again.";
        return Confirmation.ConfirmAsync(context, question, "Switching off domain " + host, "deactivate", cancellationToken);
    }

    /// <summary>Sends the change with a new <c>Idempotency-Key</c>.</summary>
    /// <param name="api">The API client.</param>
    /// <param name="domain">The domain.</param>
    /// <param name="request">The members to change.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The domain as the server answered.</returns>
    /// <exception cref="CliException">
    /// The key may not change domains (<see cref="AccessDenied.ChangeDomains"/>), or the server refused to
    /// switch on an unverified domain (<c>domain-not-verified</c>, with the hint for this host).
    /// </exception>
    private static async Task<DomainResponse> PatchAsync(
        KyberwareApiClient api,
        DomainResponse domain,
        UpdateDomainRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await api.SendAsync<UpdateDomainRequest, DomainResponse>(
                HttpMethod.Patch,
                DomainApi.Domain(domain.Id),
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ChangeDomains(ex);
        }
        catch (KyberwareApiException ex) when (string.Equals(ex.Problem?.Type, ProblemCodes.DomainNotVerified, StringComparison.Ordinal))
        {
            throw ProblemTranslator.WithHint(ex, NotVerifiedHint(domain.Host));
        }
    }

    /// <summary>The names of the members a request sends, in the order default, active, consent mode, Open Graph defaults.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The names.</returns>
    private static List<string> ChangedNames(UpdateDomainRequest request)
    {
        List<string> names = [];
        if (request.IsDefault is not null)
        {
            names.Add(DefaultChange);
        }

        if (request.IsActive is not null)
        {
            names.Add(ActiveChange);
        }

        if (request.ConsentModeOverride is not null)
        {
            names.Add(ConsentChange);
        }

        if (request.DefaultOg is not null)
        {
            names.Add(OgChange);
        }

        return names;
    }
}
