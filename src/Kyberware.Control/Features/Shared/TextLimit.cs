namespace Kyberware.Control.Features.Shared;

/// <summary>
/// The check for a stored text that has no form of its own, for example a title.
/// </summary>
/// <remarks>
/// The edge node reads some of these texts with each visit, and the control plane reads all of them for a list and for the
/// archive of a tenant. Without a limit, one long text could take the memory that all tenants share.
/// </remarks>
internal static class TextLimit
{
    /// <summary>Refuses a text that is too long.</summary>
    /// <param name="value">The text as it would be stored, or <see langword="null"/>.</param>
    /// <param name="most">The most characters that it can have.</param>
    /// <param name="member">The name of the member in the request.</param>
    /// <param name="errors">The errors of the request. A text that is too long adds one.</param>
    internal static void Check(string? value, int most, string member, Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        if (value?.Length > most)
        {
            errors[member] = [string.Create(CultureInfo.InvariantCulture, $"The value can have at most {most:N0} characters.")];
        }
    }
}
