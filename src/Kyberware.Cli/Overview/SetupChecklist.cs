using System.Globalization;

using Kyberware.Cli.Apps;
using Kyberware.Cli.Commands;
using Kyberware.Cli.Domains;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The five setup steps of <c>kyberware status</c> and <c>kyberware setup</c> (part 6 spec §1.21): domain,
/// DNS check, app, first link and SDK key (optional), each a <see cref="StatusItem"/> built from a
/// <see cref="WorkspaceSnapshot"/>. In every step the first matching case wins.
/// </summary>
/// <remarks>
/// <para>
/// Every step that concerns a domain looks at the setup domain <see cref="SetupDomain"/>: the default
/// domain, else the first by host. Apps are named in commands by <see cref="AppDisplay.Reference"/> and
/// in texts by <see cref="AppDisplay.Title"/>; domains by the host the server returns.
/// </para>
/// <para>
/// Data that was not read gives the step <see cref="StatusState.NotVisible"/> or
/// <see cref="StatusState.Unknown"/> (<see cref="StatusItem.NotRead{T}"/>), so the steps can always be
/// built.
/// </para>
/// </remarks>
internal static class SetupChecklist
{
    /// <summary>How many setup steps there are.</summary>
    public const int Total = 5;

    /// <summary>The id of the domain step.</summary>
    public const string DomainId = "domain";

    /// <summary>The id of the DNS check step.</summary>
    public const string DnsCheckId = "dns_check";

    /// <summary>The id of the app step.</summary>
    public const string AppId = "app";

    /// <summary>The id of the first link step.</summary>
    public const string FirstLinkId = "first_link";

    /// <summary>The id of the SDK key step, the optional one.</summary>
    public const string SdkKeyId = "sdk_key";

    /// <summary>The label of the domain step.</summary>
    public const string DomainLabel = "Domain";

    /// <summary>The label of the DNS check step.</summary>
    public const string DnsCheckLabel = "DNS check";

    /// <summary>The label of the app step.</summary>
    public const string AppLabel = "App";

    /// <summary>The label of the first link step.</summary>
    public const string FirstLinkLabel = "First link";

    /// <summary>The label of the SDK key step.</summary>
    public const string SdkKeyLabel = "SDK key";

    /// <summary>The platforms in the order the app step looks at them.</summary>
    private static readonly string[] Platforms = [AppInputs.Ios, AppInputs.Android];

    /// <summary>
    /// The domain the setup steps work on: <see cref="DomainState.DefaultOf"/> (the first default domain,
    /// else the only one), else the first domain by host.
    /// </summary>
    /// <param name="domains">The domains of the workspace.</param>
    /// <returns>The setup domain, or <see langword="null"/> when there is no domain.</returns>
    public static DomainResponse? SetupDomain(IReadOnlyList<DomainResponse> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);

        return DomainState.DefaultOf(domains)
            ?? domains.OrderBy(domain => domain.Host, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>The five setup steps, in order: domain, DNS check, app, first link, SDK key.</summary>
    /// <param name="snapshot">What was read about the workspace (the health readouts are not needed).</param>
    /// <param name="zone">The zone times are shown in, normally <c>CliContext.LocalTimeZone</c>.</param>
    /// <returns>The steps.</returns>
    public static IReadOnlyList<StatusItem> Build(WorkspaceSnapshot snapshot, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zone);

        return [DomainItem(snapshot), DnsCheckItem(snapshot, zone), AppItem(snapshot), FirstLinkItem(snapshot), SdkKeyItem(snapshot)];
    }

    /// <summary>How many steps are done (<see cref="StatusState.Ok"/>).</summary>
    /// <param name="steps">The steps.</param>
    /// <returns>The count.</returns>
    public static int CountDone(IReadOnlyList<StatusItem> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return steps.Count(step => step.State == StatusState.Ok);
    }

    /// <summary>The note of the setup checklist heading: <c>&lt;n&gt; of 5 done</c>.</summary>
    /// <param name="steps">The steps.</param>
    /// <returns>For example <c>2 of 5 done</c>.</returns>
    public static string Progress(IReadOnlyList<StatusItem> steps) =>
        string.Create(CultureInfo.InvariantCulture, $"{CountDone(steps)} of {Total} done");

    /// <summary>
    /// Whether a step that is not optional is still to do or needs attention, the case in which
    /// <c>kyberware status</c> points to <c>kyberware setup</c>.
    /// </summary>
    /// <param name="steps">The steps.</param>
    /// <returns>
    /// <see langword="true"/> when a required step is <see cref="StatusState.Todo"/> or
    /// <see cref="StatusState.Attention"/>.
    /// </returns>
    public static bool HasOpenSteps(IReadOnlyList<StatusItem> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return steps.Any(step => !step.Optional && step.State is StatusState.Todo or StatusState.Attention);
    }

    /// <summary>
    /// The domain step: <c>none yet</c> (todo); <c>&lt;n&gt; domains, none is the default</c> (attention);
    /// <c>&lt;D&gt; is switched off</c> (attention, the setup domain is inactive and not waiting for its DNS
    /// record); else <c>&lt;D&gt;[, default][, and &lt;n−1&gt; more]</c> (ok).
    /// </summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <returns>The step.</returns>
    public static StatusItem DomainItem(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Domains is not { State: ReadoutState.Read, Value: { } domains })
        {
            return StatusItem.NotRead(DomainId, DomainLabel, snapshot.Domains, AuthCommands.NotVisible);
        }

        if (SetupDomain(domains) is not { } setup)
        {
            return new StatusItem
            {
                Id = DomainId,
                Label = DomainLabel,
                State = StatusState.Todo,
                Summary = "none yet",
                Next = "kyberware domains add <host>",
            };
        }

        string host = setup.Host;
        if (domains.Count > 1 && DomainState.DefaultOf(domains) is null)
        {
            return new StatusItem
            {
                Id = DomainId,
                Label = DomainLabel,
                State = StatusState.Attention,
                Summary = string.Create(CultureInfo.InvariantCulture, $"{domains.Count} domains, none is the default"),
                Next = "kyberware domains edit " + host + " --default",
            };
        }

        if (!setup.IsActive && DomainState.Ownership(setup) != OwnershipState.Pending)
        {
            return new StatusItem
            {
                Id = DomainId,
                Label = DomainLabel,
                State = StatusState.Attention,
                Summary = host + " is switched off",
                Next = "kyberware domains edit " + host + " --activate",
            };
        }

        string summary = host
            + (setup.IsDefault ? ", default" : string.Empty)
            + (domains.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $", and {domains.Count - 1} more") : string.Empty);
        return new StatusItem { Id = DomainId, Label = DomainLabel, State = StatusState.Ok, Summary = summary };
    }

    /// <summary>
    /// The DNS check step of the setup domain: <c>after the domain</c> (todo, no domain); the DNS
    /// ownership record when it is pending (attention with the record, or unknown when the server sent a
    /// record not in the Kyberware form); <c>after &lt;D&gt; is switched on</c> (todo); the HTTPS check
    /// failed (failed), not run yet (todo) or passed (ok).
    /// </summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <param name="zone">The zone the time of the last check is shown in.</param>
    /// <returns>The step.</returns>
    public static StatusItem DnsCheckItem(WorkspaceSnapshot snapshot, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zone);

        if (snapshot.Domains is not { State: ReadoutState.Read, Value: { } domains })
        {
            return StatusItem.NotRead(DnsCheckId, DnsCheckLabel, snapshot.Domains, AuthCommands.NotVisible);
        }

        if (SetupDomain(domains) is not { } setup)
        {
            return new StatusItem { Id = DnsCheckId, Label = DnsCheckLabel, State = StatusState.Todo, Summary = "after the domain" };
        }

        string host = setup.Host;
        string verify = "kyberware domains verify " + host;
        if (DomainState.Ownership(setup) == OwnershipState.Pending)
        {
            if (DnsRecord.For(setup) is not { } record)
            {
                return new StatusItem
                {
                    Id = DnsCheckId,
                    Label = DnsCheckLabel,
                    State = StatusState.Unknown,
                    Summary = StatusItem.CouldNotBeReadPrefix + DnsRecord.UntrustedMessage,
                    Next = "kyberware whoami",
                };
            }

            return new StatusItem
            {
                Id = DnsCheckId,
                Label = DnsCheckLabel,
                State = StatusState.Attention,
                Summary = "waiting for the TXT record",
                Then = [verify],
                DnsRecord = record,
            };
        }

        if (!setup.IsActive)
        {
            return new StatusItem
            {
                Id = DnsCheckId,
                Label = DnsCheckLabel,
                State = StatusState.Todo,
                Summary = "after " + host + " is switched on",
            };
        }

        string? checkedAt = DisplayFormat.Timestamp(setup.LastVerifiedAt, zone);
        string tls = DomainState.Normalize(setup.TlsStatus ?? string.Empty);
        if (string.Equals(tls, DomainState.Failed, StringComparison.Ordinal))
        {
            return new StatusItem
            {
                Id = DnsCheckId,
                Label = DnsCheckLabel,
                State = StatusState.Failed,
                Summary = "https://" + host + " did not answer at the last check" + (checkedAt is null ? string.Empty : ", " + checkedAt),
                Next = verify,
                Then = ["kyberware domains history " + host],
            };
        }

        if (string.Equals(tls, DomainState.Pending, StringComparison.Ordinal))
        {
            return new StatusItem
            {
                Id = DnsCheckId,
                Label = DnsCheckLabel,
                State = StatusState.Todo,
                Summary = host + " not checked yet",
                Next = verify,
            };
        }

        return new StatusItem
        {
            Id = DnsCheckId,
            Label = DnsCheckLabel,
            State = StatusState.Ok,
            Summary = "https://" + host + " answers · checked " + (checkedAt ?? "never"),
        };
    }

    /// <summary>
    /// The app step: <c>none yet · needed to open links in your app</c> (todo); the first platform, iOS
    /// first, that has apps but none paired with the setup domain (attention); the first iOS app without
    /// a store page (attention); the first app with a server warning (attention); else the first app
    /// (ok).
    /// </summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <returns>The step.</returns>
    public static StatusItem AppItem(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Apps is not { State: ReadoutState.Read, Value: { } apps })
        {
            return StatusItem.NotRead(AppId, AppLabel, snapshot.Apps, AuthCommands.NotVisible);
        }

        if (apps.Count == 0)
        {
            return new StatusItem
            {
                Id = AppId,
                Label = AppLabel,
                State = StatusState.Todo,
                Summary = "none yet · needed to open links in your app",
                Next = "kyberware apps add ios <bundle-id> --team-id <team-id>",
                Or = "kyberware apps add android <package-name> --fingerprint <sha256>",
            };
        }

        DomainResponse? setup = snapshot.Domains is { State: ReadoutState.Read, Value: { } domains } ? SetupDomain(domains) : null;
        if (setup is not null && UnpairedApp(apps, setup) is { } unpaired)
        {
            return new StatusItem
            {
                Id = AppId,
                Label = AppLabel,
                State = StatusState.Attention,
                Summary = AppDisplay.Title(unpaired) + " is not paired with " + setup.Host,
                Next = "kyberware apps edit " + AppDisplay.Reference(unpaired, apps) + " --add-domain " + setup.Host,
            };
        }

        AppResponse? storeless = apps.FirstOrDefault(app => IsPlatform(app, AppInputs.Ios)
            && string.Equals(AppDisplay.StoreText(app), AppDisplay.Missing, StringComparison.Ordinal));
        if (storeless is not null)
        {
            return new StatusItem
            {
                Id = AppId,
                Label = AppLabel,
                State = StatusState.Attention,
                Summary = AppDisplay.Title(storeless)
                    + ": links cannot send iPhone users to the App Store (no store URL or App Store id)",
                Next = "kyberware apps edit " + AppDisplay.Reference(storeless, apps) + " --store-url <url>",
            };
        }

        foreach (AppResponse app in apps)
        {
            string? warning = (app.Warnings ?? []).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
            if (warning is not null)
            {
                return new StatusItem
                {
                    Id = AppId,
                    Label = AppLabel,
                    State = StatusState.Attention,
                    Summary = AppDisplay.Title(app) + ": " + warning.Trim(),
                    Next = "kyberware apps get " + AppDisplay.Reference(app, apps),
                };
            }
        }

        string summary = AppDisplay.Title(apps[0])
            + (apps.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $", and {apps.Count - 1} more") : string.Empty);
        return new StatusItem { Id = AppId, Label = AppLabel, State = StatusState.Ok, Summary = summary };
    }

    /// <summary>
    /// The first link step: <c>after the domain</c> (todo, the domain list was read and is empty);
    /// <c>none yet</c> (todo); else the newest link without its scheme, with <c>, and more</c> when there
    /// is another one (ok).
    /// </summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <returns>The step.</returns>
    public static StatusItem FirstLinkItem(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Links is not { State: ReadoutState.Read, Value: { } links })
        {
            return StatusItem.NotRead(FirstLinkId, FirstLinkLabel, snapshot.Links, AuthCommands.NotVisible);
        }

        if (snapshot.Domains is { State: ReadoutState.Read, Value.Count: 0 })
        {
            return new StatusItem { Id = FirstLinkId, Label = FirstLinkLabel, State = StatusState.Todo, Summary = "after the domain" };
        }

        if (links.Count == 0)
        {
            return new StatusItem
            {
                Id = FirstLinkId,
                Label = FirstLinkLabel,
                State = StatusState.Todo,
                Summary = "none yet",
                Next = "kyberware links create <url>",
            };
        }

        string summary = LinkDisplay.ShortLink(links[0]) + (links.Count > 1 ? ", and more" : string.Empty);
        return new StatusItem { Id = FirstLinkId, Label = FirstLinkLabel, State = StatusState.Ok, Summary = summary };
    }

    /// <summary>
    /// The SDK key step, optional: not visible when the apps or the SDK keys are not;
    /// <c>optional · after the app</c> (todo, no app); <c>optional · needed by the Kyberware SDK in your
    /// app</c> (todo, no active key found); else <c>&lt;prefix&gt; for &lt;Title&gt;</c> (ok).
    /// </summary>
    /// <param name="snapshot">What was read about the workspace.</param>
    /// <returns>The step.</returns>
    public static StatusItem SdkKeyItem(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!snapshot.SdkKey.IsRead)
        {
            return StatusItem.NotRead(SdkKeyId, SdkKeyLabel, snapshot.SdkKey, AuthCommands.NotVisible, optional: true);
        }

        if (snapshot.Apps.Value is not { Count: > 0 } apps)
        {
            return new StatusItem
            {
                Id = SdkKeyId,
                Label = SdkKeyLabel,
                State = StatusState.Todo,
                Summary = StatusItem.OptionalPrefix + "after the app",
                Optional = true,
            };
        }

        if (snapshot.SdkKey.Value is not { } found)
        {
            return new StatusItem
            {
                Id = SdkKeyId,
                Label = SdkKeyLabel,
                State = StatusState.Todo,
                Summary = StatusItem.OptionalPrefix + "needed by the Kyberware SDK in your app",
                Next = "kyberware apps sdk-keys create " + AppDisplay.Reference(apps[0], apps),
                Optional = true,
            };
        }

        return new StatusItem
        {
            Id = SdkKeyId,
            Label = SdkKeyLabel,
            State = StatusState.Ok,
            Summary = found.Key.Prefix + " for " + AppDisplay.Title(found.App),
            Optional = true,
        };
    }

    /// <summary>
    /// The first app of the first platform, iOS first, that has apps but none of them paired with a
    /// domain.
    /// </summary>
    /// <param name="apps">The apps, in list order.</param>
    /// <param name="domain">The domain.</param>
    /// <returns>
    /// The app, or <see langword="null"/> when every platform with apps has one paired with the domain.
    /// </returns>
    private static AppResponse? UnpairedApp(IReadOnlyList<AppResponse> apps, DomainResponse domain)
    {
        foreach (string platform in Platforms)
        {
            AppResponse? first = null;
            bool paired = false;
            foreach (AppResponse app in apps)
            {
                if (!IsPlatform(app, platform))
                {
                    continue;
                }

                first ??= app;
                paired |= (app.DomainIds ?? []).Contains(domain.Id);
            }

            if (first is not null && !paired)
            {
                return first;
            }
        }

        return null;
    }

    /// <summary>Whether an app is of a platform, ignoring case and surrounding spaces.</summary>
    /// <param name="app">The app.</param>
    /// <param name="platform">The platform, <see cref="AppInputs.Ios"/> or <see cref="AppInputs.Android"/>.</param>
    /// <returns><see langword="true"/> for an app of the platform.</returns>
    private static bool IsPlatform(AppResponse app, string platform) =>
        string.Equals((app.Platform ?? string.Empty).Trim(), platform, StringComparison.OrdinalIgnoreCase);
}
