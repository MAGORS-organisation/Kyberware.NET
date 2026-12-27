using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// The changes <c>kyberware apps edit</c> makes to an app: each member the options name is compared
/// with the app as it is, and only the members that differ go into the <c>PATCH</c>, so an edit that
/// changes nothing sends nothing.
/// </summary>
/// <remarks>
/// <para>
/// Text members are compared the way the server stores them: trimmed, with a blank value meaning none;
/// the custom scheme also ignoring case, because the server stores it in lower case. Fingerprints and
/// domains are compared as sets. The minimum app version and the Play signing fingerprints always count
/// as a change: the API does not return them, so they cannot be compared.
/// </para>
/// <para>
/// A text member is sent as given, trimmed; <c>""</c> clears it. Lists replace the server's list.
/// </para>
/// </remarks>
internal sealed class AppChanges
{
    /// <summary>The name of the team id in <c>Changed:</c>.</summary>
    public const string TeamIdName = "team id";

    /// <summary>The name of the fingerprints in <c>Changed:</c>.</summary>
    public const string FingerprintsName = "fingerprints";

    /// <summary>The name of the Play signing fingerprints in <c>Changed:</c>.</summary>
    public const string PlaySigningName = "Play signing fingerprints";

    /// <summary>The name of the store id in <c>Changed:</c>.</summary>
    public const string StoreIdName = "store id";

    /// <summary>The name of the store URL in <c>Changed:</c>.</summary>
    public const string StoreUrlName = "store URL";

    /// <summary>The name of the custom scheme in <c>Changed:</c>.</summary>
    public const string CustomSchemeName = "custom scheme";

    /// <summary>The name of the minimum app version in <c>Changed:</c>.</summary>
    public const string MinVersionName = "minimum version";

    /// <summary>The name of the App Clip in <c>Changed:</c>.</summary>
    public const string AppClipName = "App Clip";

    /// <summary>The name of the paired domains in <c>Changed:</c>.</summary>
    public const string DomainsName = "domains";

    /// <summary>The app as it is.</summary>
    private readonly AppResponse _current;

    /// <summary>The team id to send, or <see langword="null"/>.</summary>
    private string? _teamId;

    /// <summary>The fingerprints to send, or <see langword="null"/>.</summary>
    private IReadOnlyList<string>? _fingerprints;

    /// <summary>The Play signing fingerprints to send, or <see langword="null"/>.</summary>
    private IReadOnlyList<string>? _playSigningFingerprints;

    /// <summary>The store id to send, or <see langword="null"/>.</summary>
    private string? _storeId;

    /// <summary>The store URL to send, or <see langword="null"/>.</summary>
    private string? _storeUrl;

    /// <summary>The custom scheme to send, or <see langword="null"/>.</summary>
    private string? _customScheme;

    /// <summary>The minimum app version to send, or <see langword="null"/>.</summary>
    private string? _minVersion;

    /// <summary>The App Clip bundle id to send, or <see langword="null"/>.</summary>
    private string? _appClip;

    /// <summary>The domain ids to send, or <see langword="null"/>.</summary>
    private IReadOnlyList<Guid>? _domainIds;

    /// <summary>Starts from an app as it is.</summary>
    /// <param name="current">The app as the server returned it.</param>
    public AppChanges(AppResponse current)
    {
        ArgumentNullException.ThrowIfNull(current);
        _current = current;
    }

    /// <summary>
    /// The names of the members that change, in the order team id, fingerprints, Play signing
    /// fingerprints, store id, store URL, custom scheme, minimum version, App Clip, domains.
    /// </summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            List<string> names = [];
            AddName(names, _teamId is not null, TeamIdName);
            AddName(names, _fingerprints is not null, FingerprintsName);
            AddName(names, _playSigningFingerprints is not null, PlaySigningName);
            AddName(names, _storeId is not null, StoreIdName);
            AddName(names, _storeUrl is not null, StoreUrlName);
            AddName(names, _customScheme is not null, CustomSchemeName);
            AddName(names, _minVersion is not null, MinVersionName);
            AddName(names, _appClip is not null, AppClipName);
            AddName(names, _domainIds is not null, DomainsName);
            return names;
        }
    }

    /// <summary>Whether any member changes.</summary>
    public bool HasChanges => Names.Count > 0;

    /// <summary>Whether the fingerprints change.</summary>
    public bool ChangesFingerprints => _fingerprints is not null;

    /// <summary>The domain ids that are sent, or <see langword="null"/> when the pairing does not change.</summary>
    public IReadOnlyList<Guid>? DomainIds => _domainIds;

    /// <summary>Sets the team id, when it differs from the current one (compared exactly).</summary>
    /// <param name="teamId">The team id, as <c>AppInputs.ParseTeamId</c> read it.</param>
    public void SetTeamId(string teamId)
    {
        ArgumentNullException.ThrowIfNull(teamId);
        if (!SameText(teamId, _current.TeamId, ignoreCase: false))
        {
            _teamId = teamId.Trim();
        }
    }

    /// <summary>Sets the fingerprints, when they differ from the current ones as a set.</summary>
    /// <param name="fingerprints">Every fingerprint the app should have, in the stored form.</param>
    public void SetFingerprints(IReadOnlyList<string> fingerprints)
    {
        ArgumentNullException.ThrowIfNull(fingerprints);
        if (!SameFingerprints(fingerprints, AppColumns.Fingerprints(_current)))
        {
            _fingerprints = fingerprints;
        }
    }

    /// <summary>Sets the Play signing fingerprints; always a change, because the server does not return them.</summary>
    /// <param name="fingerprints">The fingerprints, in the stored form; empty clears them.</param>
    public void SetPlaySigningFingerprints(IReadOnlyList<string> fingerprints)
    {
        ArgumentNullException.ThrowIfNull(fingerprints);
        _playSigningFingerprints = fingerprints;
    }

    /// <summary>Sets the store id, when it differs from the current one.</summary>
    /// <param name="storeId">The store id; <c>""</c> clears it.</param>
    public void SetStoreId(string storeId) => _storeId = Changed(storeId, _current.StoreId, ignoreCase: false);

    /// <summary>Sets the store URL, when it differs from the current one.</summary>
    /// <param name="storeUrl">The store URL; <c>""</c> clears it.</param>
    public void SetStoreUrl(string storeUrl) => _storeUrl = Changed(storeUrl, _current.StoreUrl, ignoreCase: false);

    /// <summary>Sets the custom scheme, when it differs from the current one ignoring case.</summary>
    /// <param name="customScheme">The custom scheme; <c>""</c> clears it.</param>
    public void SetCustomScheme(string customScheme) => _customScheme = Changed(customScheme, _current.CustomScheme, ignoreCase: true);

    /// <summary>Sets the minimum app version; always a change, because the server does not return it.</summary>
    /// <param name="minVersion">The version; <c>""</c> clears it.</param>
    public void SetMinVersion(string minVersion)
    {
        ArgumentNullException.ThrowIfNull(minVersion);
        _minVersion = minVersion.Trim();
    }

    /// <summary>Sets the App Clip bundle id, when it differs from the current one.</summary>
    /// <param name="appClip">The App Clip bundle id; <c>""</c> clears it.</param>
    public void SetAppClip(string appClip) => _appClip = Changed(appClip, _current.AppClipBundleId, ignoreCase: false);

    /// <summary>Sets the paired domains, when they differ from the current ones as a set.</summary>
    /// <param name="domainIds">Every domain id the app should be paired with; empty unpairs it from every domain.</param>
    public void SetDomainIds(IReadOnlyList<Guid> domainIds)
    {
        ArgumentNullException.ThrowIfNull(domainIds);

        HashSet<Guid> next = [.. domainIds];
        if (!next.SetEquals(AppColumns.DomainIds(_current)))
        {
            _domainIds = [.. domainIds.Distinct()];
        }
    }

    /// <summary>The body of the <c>PATCH</c>: only the members that change.</summary>
    /// <returns>The request.</returns>
    public UpdateAppRequest ToRequest() =>
        new()
        {
            TeamId = Change.IfNotNull(_teamId),
            CertFingerprints = Change.IfNotNull(_fingerprints),
            PlaySigningFingerprints = Change.IfNotNull(_playSigningFingerprints),
            StoreId = Change.IfNotNull(_storeId),
            StoreUrl = Change.IfNotNull(_storeUrl),
            CustomScheme = Change.IfNotNull(_customScheme),
            MinAppVersion = Change.IfNotNull(_minVersion),
            AppClipBundleId = Change.IfNotNull(_appClip),
            DomainIds = Change.IfNotNull(_domainIds),
        };

    /// <summary>
    /// A fingerprint compared the way the server stores it: without colons and spaces, trimmed, in
    /// upper case.
    /// </summary>
    /// <param name="fingerprint">The fingerprint in any form.</param>
    /// <returns>The hexadecimal digits in upper case.</returns>
    internal static string Canonical(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);

        return fingerprint
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
    }

    /// <summary>Whether two lists hold the same fingerprints, ignoring order, form and repeats.</summary>
    /// <param name="left">One list.</param>
    /// <param name="right">The other list.</param>
    /// <returns><see langword="true"/> for the same set.</returns>
    internal static bool SameFingerprints(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        HashSet<string> set = new(left.Select(Canonical), StringComparer.Ordinal);
        return set.SetEquals(right.Select(Canonical));
    }

    /// <summary>The value to send for a text member: the trimmed value when it differs from the current one, else <see langword="null"/>.</summary>
    /// <param name="value">The value given; blank clears the member.</param>
    /// <param name="current">The current value.</param>
    /// <param name="ignoreCase">Whether the values are compared ignoring case.</param>
    /// <returns>The value to send, or <see langword="null"/> when it is unchanged.</returns>
    private static string? Changed(string value, string? current, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(value);
        return SameText(value, current, ignoreCase) ? null : value.Trim();
    }

    /// <summary>Whether two text values are the same once stored: trimmed, blank meaning none.</summary>
    /// <param name="value">The value given.</param>
    /// <param name="current">The current value.</param>
    /// <param name="ignoreCase">Whether case is ignored.</param>
    /// <returns><see langword="true"/> when the server would store the same value.</returns>
    private static bool SameText(string value, string? current, bool ignoreCase) =>
        string.Equals(
            Stored(value),
            Stored(current),
            ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>A text value as the server stores it: trimmed, <see langword="null"/> when blank.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The stored value.</returns>
    private static string? Stored(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Adds a name when its member changes.</summary>
    /// <param name="names">The names so far.</param>
    /// <param name="changes">Whether the member changes.</param>
    /// <param name="name">The name.</param>
    private static void AddName(List<string> names, bool changes, string name)
    {
        if (changes)
        {
            names.Add(name);
        }
    }
}
