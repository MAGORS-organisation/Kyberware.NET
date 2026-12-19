namespace Kyberware.Cli.Commands.Links.Templates;

/// <summary>
/// What <c>kyberware links templates delete</c> prints in the JSON, YAML and CSV formats:
/// <c>{"id": …, "name": …, "deleted": true}</c>, or <c>"deleted": false</c> when the confirmation
/// was declined and nothing changed.
/// </summary>
internal sealed record TemplateDeleteResult
{
    /// <summary>The template id.</summary>
    public required Guid Id { get; init; }

    /// <summary>The template name.</summary>
    public required string Name { get; init; }

    /// <summary>Whether the template was deleted.</summary>
    public required bool Deleted { get; init; }
}
