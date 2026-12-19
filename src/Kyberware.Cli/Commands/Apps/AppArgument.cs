using System.CommandLine;

using Kyberware.Cli.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Apps;

/// <summary>
/// The <c>&lt;app&gt;</c> argument of the app commands and the lookup behind it: an app id, a bundle
/// id or package name, or one of them with an <c>ios:</c> or <c>android:</c> prefix
/// (<see cref="AppResolver.ResolveOneAsync"/>).
/// </summary>
internal static class AppArgument
{
    /// <summary>The help text of every <c>&lt;app&gt;</c> argument.</summary>
    public const string ArgumentDescription =
        "The app: its bundle id or package name (com.example.shop), ios:<bundle-id>, android:<package-name>, or its id.";

    /// <summary>Creates the <c>&lt;app&gt;</c> argument.</summary>
    /// <returns>The argument; exactly one value.</returns>
    public static Argument<string?> Create() =>
        new("app")
        {
            Description = ArgumentDescription,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>
    /// Finds the app an argument names, and the app list when the lookup read it. A bundle id is looked
    /// up in the list, which the resolver then keeps, so the list costs no further request; an id is read
    /// on its own and the list stays unknown.
    /// </summary>
    /// <param name="apps">The resolver, built with the forbidden factory of the command.</param>
    /// <param name="reference">The argument as typed.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>
    /// The app, and every app of the workspace for <c>AppDisplay.Reference</c>, or <see langword="null"/>
    /// when the list was not read.
    /// </returns>
    /// <exception cref="CliException">
    /// The reference is empty or ambiguous, there is no such app, or the key may not read apps (the
    /// failure of the resolver's forbidden factory).
    /// </exception>
    public static async Task<(AppResponse App, IReadOnlyList<AppResponse>? All)> ResolveAsync(
        AppResolver apps,
        string reference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(reference);

        AppResponse app = await apps.ResolveOneAsync(reference, cancellationToken);
        IReadOnlyList<AppResponse>? all = Guid.TryParse(reference.Trim(), out _)
            ? null
            : await apps.TryListAsync(cancellationToken);
        return (app, all);
    }
}
