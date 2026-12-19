using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Output;
using Kyberware.Cli.Overview;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Setup;

/// <summary>
/// Step 4 of <c>kyberware setup</c>, the first link: in a workspace without links, offers to create one
/// on the domain, with the target URL and slug asked, and rules that open the workspace's apps when
/// the user wants them (one per platform, then the default web rule to the target URL).
/// </summary>
internal static class SetupLinkStep
{
    /// <summary>
    /// The start of an <c>errors</c> key that names a rule of the request, for example
    /// <c>routing_rules[0].then.store_url</c>.
    /// </summary>
    private const string RuleErrorPrefix = "routing_rules[";

    /// <summary>The platforms in the order the step looks at them.</summary>
    private static readonly string[] Platforms = [AppInputs.Ios, AppInputs.Android];

    /// <summary>Runs the step.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>A task that completes when the step is done.</returns>
    /// <exception cref="CliException">The key may not create links, or the server could not be reached.</exception>
    /// <exception cref="KyberwareApiException">The server refused the link in a way that stops setup.</exception>
    public static async Task RunAsync(SetupWizard wizard, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wizard);

        if (wizard.Snapshot.Links.Value is { Count: > 0 })
        {
            wizard.WriteDone(SetupChecklist.FirstLinkItem(wizard.Current));
            return;
        }

        if (wizard.Domain is not { } domain)
        {
            return;
        }

        if (!await wizard.Prompt.ConfirmAsync(SetupQuestions.CreateLink, true, cancellationToken))
        {
            wizard.Output.Info("Skipped. Create one later: `kyberware links create <url>`");
            return;
        }

        string target = await AskTargetAsync(wizard, cancellationToken);
        string? slug = await AskSlugAsync(wizard, domain, cancellationToken);
        List<(AppResponse App, RoutingRule Rule)>? appRules = await AppRulesAsync(wizard, domain, cancellationToken);

        LinkResponse created;
        while (true)
        {
            CreateLinkRequest request = new()
            {
                DomainId = domain.Id,
                TargetUrl = target,
                Slug = slug,
                RoutingRules = appRules is null ? [] : AppRules.WithDefaultRule(appRules.ConvertAll(app => app.Rule), target),
            };
            try
            {
                created = await CreateAsync(wizard, request, cancellationToken);
                break;
            }
            catch (KyberwareApiException ex)
                when (SetupWizard.IsProblem(ex, ProblemCodes.SlugTaken) || SetupWizard.IsProblem(ex, ProblemCodes.SlugInvalid))
            {
                wizard.WriteRejected(ex);
                slug = await AskSlugAsync(wizard, domain, cancellationToken);
            }
            catch (KyberwareApiException ex)
                when (SetupWizard.IsProblem(ex, ProblemCodes.UnsafeTarget) || SetupWizard.IsProblem(ex, ProblemCodes.ValidationFailed))
            {
                if (!NamesARule(ex))
                {
                    wizard.WriteRejected(ex);
                    target = await AskTargetAsync(wizard, cancellationToken);
                    slug = await AskSlugAsync(wizard, domain, cancellationToken);
                }
                else if (!LeaveOutRefusedAppRules(wizard, ex, appRules))
                {
                    // The refusal names a value setup never asks for (not the target or the slug, and
                    // not one of its app rules), so asking again could not change the answer.
                    throw;
                }
            }
        }

        wizard.Output.Success("Link created: " + LinkDisplay.ShortLink(created));
        string reference = LinkDisplay.HintReference(created, domainGiven: false, wizard.Domains.Count);
        wizard.Output.Info("Try it: `kyberware links test " + reference + "`");

        DomainResponse current = wizard.Domain ?? domain;
        if (DomainState.IsWaitingForDns(current))
        {
            wizard.Output.Warning(
                current.Host + " is waiting for its DNS TXT record, so the link answers 404 until `kyberware domains verify "
                    + current.Host + "` succeeds.");
        }
        else if (!current.IsActive)
        {
            wizard.Output.Warning(
                current.Host + " is switched off, so the link answers 404 until the domain is switched on: `kyberware domains edit "
                    + current.Host + " --activate`.");
        }
    }

    /// <summary>Asks for the target URL of the link; the server checks it.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The target URL, trimmed.</returns>
    private static async Task<string> AskTargetAsync(SetupWizard wizard, CancellationToken cancellationToken) =>
        (await wizard.Prompt.AskAsync(SetupQuestions.TargetUrl, cancellationToken)).Trim();

    /// <summary>Asks for the slug of the link, which may be left empty for a generated one.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain of the link.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The slug, trimmed, or <see langword="null"/> for a generated one.</returns>
    private static async Task<string?> AskSlugAsync(SetupWizard wizard, DomainResponse domain, CancellationToken cancellationToken)
    {
        string answer = (await wizard.Prompt.AskOptionalAsync(SetupQuestions.Slug(domain.Host), string.Empty, cancellationToken)).Trim();
        return answer.Length == 0 ? null : answer;
    }

    /// <summary>
    /// When the workspace has apps, asks whether the link opens them; on yes builds one rule per
    /// platform for its first app paired with the domain, else its first app. An app whose rule cannot
    /// be built (an iOS app without a store page) is left out with a warning, because the other
    /// platform's app may still get its rule.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="domain">The domain of the link.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>
    /// The app rules with their apps, possibly none, to put before the default rule; <see langword="null"/>
    /// when there is no app or the link should not open them, so the link gets no rules of its own.
    /// </returns>
    private static async Task<List<(AppResponse App, RoutingRule Rule)>?> AppRulesAsync(
        SetupWizard wizard,
        DomainResponse domain,
        CancellationToken cancellationToken)
    {
        if (wizard.Apps.Count == 0 || !await wizard.Prompt.ConfirmAsync(SetupQuestions.OpenApp, true, cancellationToken))
        {
            return null;
        }

        List<(AppResponse App, RoutingRule Rule)> rules = [];
        foreach (string platform in Platforms)
        {
            List<AppResponse> apps = wizard.AppsOf(platform);
            if (apps.Count == 0)
            {
                continue;
            }

            AppResponse app = apps.Find(candidate => SetupWizard.IsPaired(candidate, domain)) ?? apps[0];
            try
            {
                rules.Add((app, AppRules.Build(app)));
            }
            catch (CliException ex)
            {
                wizard.Output.Warning(
                    TerminalText.Reveal(ex.Message) + " " + AppDisplay.PlatformName(platform) + " visitors go to the target URL for now.");
            }
        }

        return rules;
    }

    /// <summary>
    /// Whether a refusal names a rule of the request (an <c>errors</c> key that starts with
    /// <c>routing_rules</c>) rather than the target URL or the slug: the server checks the store URL of
    /// every app rule as strictly as the target, while an app's store URL was only checked for its
    /// form when the app was registered.
    /// </summary>
    /// <param name="exception">The refusal.</param>
    /// <returns><see langword="true"/> when a key names a rule.</returns>
    private static bool NamesARule(KyberwareApiException exception) =>
        exception.Problem is { } problem
        && problem.Errors.Keys.Any(key => key.StartsWith("routing_rules", StringComparison.Ordinal));

    /// <summary>
    /// Leaves out the app rules a refusal names, as when a rule cannot be built: one Warning per app,
    /// <c>The server refused the store URL of the &lt;Platform&gt; app &lt;bundle id&gt;: &lt;reason&gt;
    /// &lt;Platform&gt; visitors go to the target URL for now.</c> The link is then sent again without
    /// them, because setup never asks for a store URL.
    /// </summary>
    /// <param name="wizard">The run.</param>
    /// <param name="exception">The refusal, whose <c>errors</c> name at least one rule.</param>
    /// <param name="appRules">The app rules of the request, in its order; the named ones are removed.</param>
    /// <returns>
    /// <see langword="true"/> when every <c>errors</c> key names one of the app rules and they were left
    /// out; <see langword="false"/> when a key names anything else (the default rule, or a rule while
    /// no app rule was sent), and nothing was changed.
    /// </returns>
    private static bool LeaveOutRefusedAppRules(
        SetupWizard wizard,
        KyberwareApiException exception,
        List<(AppResponse App, RoutingRule Rule)>? appRules)
    {
        if (appRules is null || exception.Problem is not { } problem)
        {
            return false;
        }

        SortedDictionary<int, List<string>> refused = new();
        foreach (KeyValuePair<string, IReadOnlyList<string>> error in problem.Errors)
        {
            if (RuleIndex(error.Key) is not int index || index >= appRules.Count)
            {
                return false;
            }

            if (!refused.TryGetValue(index, out List<string>? reasons))
            {
                reasons = [];
                refused.Add(index, reasons);
            }

            reasons.AddRange(error.Value.Where(reason => !string.IsNullOrWhiteSpace(reason)).Select(reason => reason.Trim()));
        }

        foreach (KeyValuePair<int, List<string>> rule in refused)
        {
            AppResponse app = appRules[rule.Key].App;
            string platform = AppDisplay.PlatformName(app.Platform ?? string.Empty);
            string reason = rule.Value.Count == 0 ? "." : ": " + Sentence(string.Join(' ', rule.Value));
            wizard.Output.Warning(TerminalText.Reveal(
                "The server refused the store URL of the " + platform + " app " + app.BundleId + reason + " " + platform
                    + " visitors go to the target URL for now."));
        }

        foreach (int index in refused.Keys.Reverse())
        {
            appRules.RemoveAt(index);
        }

        return true;
    }

    /// <summary>The position of the rule an <c>errors</c> key names, such as 1 in <c>routing_rules[1].then.store_url</c>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The position from 0, or <see langword="null"/> when the key names no rule by its position.</returns>
    private static int? RuleIndex(string key)
    {
        if (!key.StartsWith(RuleErrorPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        int end = key.IndexOf(']', RuleErrorPrefix.Length);
        return end > RuleErrorPrefix.Length
            && int.TryParse(
                key.AsSpan(RuleErrorPrefix.Length, end - RuleErrorPrefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int index)
            ? index
            : null;
    }

    /// <summary>A text from the server as a sentence: with a full stop added unless it already ends one.</summary>
    /// <param name="text">The text, trimmed.</param>
    /// <returns>The sentence.</returns>
    private static string Sentence(string text) =>
        text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".";

    /// <summary>Creates the link: <c>POST /api/v1/links</c> with a new <c>Idempotency-Key</c>.</summary>
    /// <param name="wizard">The run.</param>
    /// <param name="request">The link.</param>
    /// <param name="cancellationToken">Cancelled by Ctrl+C.</param>
    /// <returns>The created link.</returns>
    /// <exception cref="CliException">The key may not create links (<see cref="AccessDenied.CreateLinks"/>).</exception>
    private static async Task<LinkResponse> CreateAsync(SetupWizard wizard, CreateLinkRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await wizard.Api.SendAsync<CreateLinkRequest, LinkResponse>(
                HttpMethod.Post,
                LinkApi.Links,
                request,
                IdempotencyKeys.New(),
                cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.CreateLinks(ex);
        }
    }
}
