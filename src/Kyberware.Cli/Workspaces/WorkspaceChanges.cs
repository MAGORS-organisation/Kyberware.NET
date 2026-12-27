using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Workspaces;

/// <summary>
/// The members of a workspace a command changes: only those that differ from the workspace as it is,
/// so a <c>PATCH</c> carries nothing else and an edit to the same values sends nothing.
/// </summary>
/// <param name="Name">The new display name, or <see langword="null"/> when it stays.</param>
/// <param name="ConsentMode">The new consent mode, in lower case, or <see langword="null"/> when it stays.</param>
/// <param name="Status">The new status (<c>active</c> or <c>suspended</c>), or <see langword="null"/> when it stays.</param>
internal sealed record WorkspaceChanges(string? Name, string? ConsentMode, string? Status)
{
    /// <summary>Whether any member changes.</summary>
    public bool Any => Name is not null || ConsentMode is not null || Status is not null;

    /// <summary>
    /// The names of the changed members for the <c>Changed:</c> line: <c>name</c>, <c>consent mode</c>,
    /// <c>status</c>, in that order.
    /// </summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            List<string> names = [];
            if (Name is not null)
            {
                names.Add("name");
            }

            if (ConsentMode is not null)
            {
                names.Add("consent mode");
            }

            if (Status is not null)
            {
                names.Add("status");
            }

            return names;
        }
    }

    /// <summary>
    /// The changes of the values a command was given against the workspace as it is: the name compared
    /// ordinally, the consent mode and the status ignoring case.
    /// </summary>
    /// <param name="current">The workspace as the server returned it.</param>
    /// <param name="name">The new name, trimmed, or <see langword="null"/> when not given.</param>
    /// <param name="consentMode">The new consent mode, or <see langword="null"/> when not given.</param>
    /// <param name="status">The new status, or <see langword="null"/> when not given.</param>
    /// <returns>The members that differ.</returns>
    public static WorkspaceChanges Compare(TenantResponse current, string? name, string? consentMode, string? status)
    {
        ArgumentNullException.ThrowIfNull(current);

        return new WorkspaceChanges(
            name is not null && !string.Equals(name, current.Name, StringComparison.Ordinal) ? name : null,
            consentMode is not null && !string.Equals(consentMode, current.ConsentMode, StringComparison.OrdinalIgnoreCase)
                ? consentMode
                : null,
            status is not null && !string.Equals(status, current.Status, StringComparison.OrdinalIgnoreCase) ? status : null);
    }

    /// <summary>The body of <c>PATCH /api/v1/tenants/{id}</c>; members that stay are left out of the JSON.</summary>
    /// <returns>The request.</returns>
    public UpdateTenantRequest ToRequest() =>
        new() { Name = Given(Name), ConsentMode = Given(ConsentMode), Status = Given(Status) };

    /// <summary>
    /// The body of <c>PATCH /api/v1/tenants/me</c>; members that stay are left out of the JSON. It has no status, which
    /// only the instance operator can change.
    /// </summary>
    /// <returns>The request.</returns>
    public UpdateOwnTenantRequest ToOwnRequest() => new() { Name = Given(Name), ConsentMode = Given(ConsentMode) };

    /// <summary>A member of the request: the new value, or absent when the member stays.</summary>
    /// <param name="value">The new value, or <see langword="null"/>.</param>
    /// <returns>The member.</returns>
    private static Change<string> Given(string? value) => value is null ? default : Change.To(value);
}
