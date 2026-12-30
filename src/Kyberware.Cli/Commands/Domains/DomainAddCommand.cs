using System.CommandLine;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Commands.Domains;

/// <summary>
/// <c>kyberware domains add &lt;host&gt;</c>: registers a domain for short links
/// (<c>POST /api/v1/domains</c>) and shows the DNS record to publish when the server asks for one.
/// </summary>
/// <remarks>
/// The CLI keeps one default domain: the first domain of a workspace becomes the default without
/// <c>--default</c>, and a new default clears every other one (<see cref="DomainOperations.AddAsync"/>).
/// A DNS ownership record that is not in the Kyberware form is never shown: the command then fails with
/// exit code 1 after reporting the domain it added. When another workspace has the host, the command shows the record
/// that proves the ownership, if the server names one (<see cref="TakenHost"/>).
/// </remarks>
internal sealed class DomainAddCommand
{
    /// <summary>The help text of the command.</summary>
    public const string Description = "Add a domain for short links. Shows the DNS record to publish when the server asks for one.";

    /// <summary>The <c>&lt;host&gt;</c> argument.</summary>
    private readonly Argument<string?> _host = DomainArgument.Host();

    /// <summary><c>--default</c>.</summary>
    private readonly Option<bool> _default = new("--default")
    {
        Description = "Make it the default domain for new links.",
    };

    /// <summary><c>--consent-mode</c> and the <c>--og-*</c> options.</summary>
    private readonly DomainOptions _options = new(edit: false);

    /// <summary>Builds <c>kyberware domains add</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        DomainAddCommand add = new();
        Command command = new("add", Description);
        command.Arguments.Add(add._host);
        command.Options.Add(add._default);
        add._options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => add.RunAsync(context, token), cancellationToken);
        });
        return command;
    }

    /// <summary>
    /// Reports the default domain after a write that made one: <c>&lt;other&gt; is no longer the default
    /// domain.</c> per cleared domain, <c>&lt;other&gt; is still marked as default too: &lt;message&gt;</c>
    /// per refusal.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="clearing">What happened to the other default domains.</param>
    internal static void WriteClearing(IOutputWriter output, DefaultClearing clearing)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(clearing);

        foreach (string other in clearing.Cleared)
        {
            output.Info(other + " is no longer the default domain.");
        }

        foreach ((string other, string message) in clearing.Failed)
        {
            output.Warning(other + " is still marked as default too: " + message);
        }
    }

    /// <summary>Adds the domain.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private async Task<int> RunAsync(CliContext context, CancellationToken cancellationToken)
    {
        string text = context.Parse.GetValue(_host) ?? string.Empty;
        bool makeDefault = context.Parse.GetValue(_default);

        // Every check before any request.
        string normalized = DomainInputs.ParseHost(text);
        string? consentMode = _options.ReadConsentMode(context.Parse);
        OgMeta? defaultOg = LinkOptionParsers.ApplyOg(null, _options.ReadOg(context.Parse), clear: false);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        DomainResolver domains = new(api, AccessDenied.ChangeDomains);
        DomainAddition addition;
        try
        {
            addition = await DomainOperations.AddAsync(
                api,
                domains,
                text,
                makeDefault,
                consentMode,
                defaultOg,
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (TakenHost.Record(ex, normalized) is { } proof)
        {
            context.Output.WriteCopyable("DNS record", proof.Rows());
            throw TakenHost.Refusal(
                ex,
                normalized,
                proof,
                "run `kyberware domains add " + normalized + "` again",
                recordShown: !context.IsMachineFormat);
        }

        DomainResponse domain = addition.Domain;
        string host = domain.Host;

        DomainColumns.WriteDocument(context.Output, domain);
        context.Output.Success("Domain " + host + " added.");

        string typed = text.Trim();
        if (typed.EndsWith('.'))
        {
            typed = typed[..^1];
        }

        if (!string.Equals(typed, host, StringComparison.OrdinalIgnoreCase))
        {
            context.Output.Info("The server stores the host as " + host + ".");
        }

        if (addition.MadeDefault)
        {
            context.Output.Info("It is the default domain for new links.");
            WriteClearing(context.Output, addition.Clearing);
        }

        if (DomainState.Ownership(domain) != OwnershipState.Pending)
        {
            context.Output.Info("Point " + host + " at your Kyberware edge in DNS, then check it: `kyberware domains verify " + host + "`");
            return ExitCodes.Success;
        }

        DnsRecord record = DnsRecord.For(domain) ?? throw DnsRecord.Untrusted();
        context.Output.Warning(
            host + " stays switched off until you prove that you own it. Publish this DNS record at your DNS provider:");
        context.Output.WriteCopyable("DNS record", record.Rows());
        context.Output.Info(DomainGetCommand.ThenVerify(host));
        context.Output.Info(DomainGetCommand.ClaimNote(domain));
        return ExitCodes.Success;
    }
}
