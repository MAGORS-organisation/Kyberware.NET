using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// The template options of one command line, and the request they make: a new template for
/// <c>links templates create</c> (<see cref="CreateCampaignRequest"/>), or the changed members of an existing one
/// for <c>links templates edit</c> (<see cref="UpdateCampaignRequest"/>).
/// </summary>
/// <remarks>
/// Combined options apply in the order clear, remove, set (§1.1), through the merge helpers of
/// <see cref="LinkOptionParsers"/> that <c>links edit</c> uses too. A member whose options were not
/// given is not in the request, so the server keeps it, also when somebody else changed it in the meantime.
/// </remarks>
internal sealed class TemplateRequestBuilder
{
    /// <summary>The longest template name the server accepts, after trimming.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The message for a name that is empty or too long.</summary>
    public const string NameMessage = "The template name must be 1 to 200 characters.";

    /// <summary>Open Graph options of which none was given.</summary>
    private static readonly OgChanges NoOgChanges = new(null, null, null, null, null, null);

    /// <summary>The new name, trimmed and checked with <see cref="ReadName"/>, or <see langword="null"/> when not given.</summary>
    public string? Name { get; init; }

    /// <summary><c>--target-url</c>: <see langword="null"/> when not given, blank to remove the target URL.</summary>
    public string? TargetUrl { get; init; }

    /// <summary><c>--deeplink-path</c>: <see langword="null"/> when not given, blank to remove the path.</summary>
    public string? DeeplinkPath { get; init; }

    /// <summary><c>--tags</c>: the tags that replace all others, or <see langword="null"/> when not given.</summary>
    public IReadOnlyList<string>? ReplaceTags { get; init; }

    /// <summary><c>--tag</c> and <c>--add-tag</c>: the tags to add.</summary>
    public IReadOnlyList<string> AddTags { get; init; } = [];

    /// <summary><c>--remove-tag</c>: the tags to remove.</summary>
    public IReadOnlyList<string> RemoveTags { get; init; } = [];

    /// <summary><c>--utm</c> and its shortcuts: the UTM keys to set.</summary>
    public IReadOnlyDictionary<string, string> SetUtm { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary><c>--remove-utm</c>: the UTM keys to remove.</summary>
    public IReadOnlyList<string> RemoveUtm { get; init; } = [];

    /// <summary><c>--clear-utm</c>: start from no UTM parameters.</summary>
    public bool ClearUtm { get; init; }

    /// <summary>The <c>--og-*</c> options.</summary>
    public OgChanges Og { get; init; } = NoOgChanges;

    /// <summary><c>--clear-og</c>: start from no Open Graph metadata.</summary>
    public bool ClearOg { get; init; }

    /// <summary>The rules of <c>--rules-file</c>, or <see langword="null"/> when not given; empty means no rules.</summary>
    public IReadOnlyList<RoutingRule>? Rules { get; init; }

    /// <summary><c>--clear-rules</c>: remove every routing rule.</summary>
    public bool ClearRules { get; init; }

    /// <summary>Whether any option that changes a template was given.</summary>
    public bool HasChanges =>
        Name is not null
        || TargetUrl is not null
        || DeeplinkPath is not null
        || ChangesTags
        || ChangesUtm
        || ChangesOg
        || Rules is not null
        || ClearRules;

    /// <summary>Whether a tag option was given.</summary>
    private bool ChangesTags => ReplaceTags is not null || AddTags.Count > 0 || RemoveTags.Count > 0;

    /// <summary>Whether a UTM option was given.</summary>
    private bool ChangesUtm => SetUtm.Count > 0 || RemoveUtm.Count > 0 || ClearUtm;

    /// <summary>Whether an Open Graph option was given.</summary>
    private bool ChangesOg => Og.Any || ClearOg;

    /// <summary>
    /// Reads <c>--name</c>: trimmed, 1 to 200 characters. The server also refuses control characters, and the CLI shows its
    /// answer then.
    /// </summary>
    /// <param name="value">The value as given.</param>
    /// <returns>The trimmed name.</returns>
    /// <exception cref="CliException">The name is empty or too long (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static string ReadName(string? value)
    {
        string name = value?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength)
        {
            throw new CliException(NameMessage, ExitCodes.Usage);
        }

        return name;
    }

    /// <summary>The body of <c>POST /api/v1/campaigns</c>.</summary>
    /// <returns>The request; every member is sent, the empty ones as <c>{}</c> or <c>[]</c>.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Name"/> is not set.</exception>
    public CreateCampaignRequest BuildNew()
    {
        if (Name is null)
        {
            throw new InvalidOperationException("A new template needs a name.");
        }

        return new CreateCampaignRequest
        {
            Name = Name,
            Utm = LinkOptionParsers.ApplyUtm(new Dictionary<string, string>(StringComparer.Ordinal), SetUtm, RemoveUtm, ClearUtm),
            RoutingRules = ClearRules ? [] : Rules ?? [],
            TargetUrl = Text(TargetUrl),
            DeeplinkPath = Text(DeeplinkPath),
            Og = SetFields(LinkOptionParsers.ApplyOg(null, Og, ClearOg)),
            Tags = LinkOptionParsers.ApplyTags([], ReplaceTags, AddTags, RemoveTags),
        };
    }

    /// <summary>
    /// The body of <c>PATCH /api/v1/campaigns/{id}</c>: the members whose options were given. An empty text and an empty
    /// list or map clear their member. Open Graph metadata without a field is cleared with <c>null</c>.
    /// </summary>
    /// <param name="current">The template as the server returned it, for the values that the options change in part.</param>
    /// <returns>The request.</returns>
    public UpdateCampaignRequest Apply(CampaignResponse current)
    {
        ArgumentNullException.ThrowIfNull(current);

        return new UpdateCampaignRequest
        {
            Name = Name is null ? default : Change.To(Name),
            Utm = Change.IfNotNull(ChangesUtm ? LinkOptionParsers.ApplyUtm(current.Utm, SetUtm, RemoveUtm, ClearUtm) : null),
            RoutingRules = Change.IfNotNull(ClearRules ? [] : Rules),
            TargetUrl = Change.IfNotNull(TargetUrl?.Trim()),
            DeeplinkPath = Change.IfNotNull(DeeplinkPath?.Trim()),
            Og = ChangesOg ? Change.To(SetFields(LinkOptionParsers.ApplyOg(current.Og, Og, ClearOg))) : default,
            Tags = Change.IfNotNull(ChangesTags ? LinkOptionParsers.ApplyTags(StoredTags(current), ReplaceTags, AddTags, RemoveTags) : null),
        };
    }

    /// <summary>
    /// The tags of a template without <c>null</c> or blank entries, which another client can store
    /// because the server does not check template tags.
    /// </summary>
    /// <param name="current">The template as the server returned it.</param>
    /// <returns>The tags to merge the options into.</returns>
    private static string[] StoredTags(CampaignResponse current) =>
        current.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).ToArray();

    /// <summary>A text option as the template stores it: trimmed, <see langword="null"/> when blank.</summary>
    /// <param name="value">The value as given, or <see langword="null"/>.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    private static string? Text(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>Open Graph metadata, or <see langword="null"/> when none of its members is set.</summary>
    /// <param name="og">The metadata after the options.</param>
    /// <returns>The metadata, or <see langword="null"/> so that the template carries none.</returns>
    private static OgMeta? SetFields(OgMeta? og)
    {
        if (og is null)
        {
            return null;
        }

        bool any = !string.IsNullOrWhiteSpace(og.Title)
            || !string.IsNullOrWhiteSpace(og.Description)
            || !string.IsNullOrWhiteSpace(og.ImageUrl)
            || !string.IsNullOrWhiteSpace(og.SiteName)
            || !string.IsNullOrWhiteSpace(og.Type)
            || !string.IsNullOrWhiteSpace(og.TwitterCard);
        return any ? og : null;
    }
}
