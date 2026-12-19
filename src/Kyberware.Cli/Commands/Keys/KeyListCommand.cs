using System.CommandLine;
using System.Globalization;

using Kyberware.Cli.ApiKeys;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Keys;

/// <summary>
/// <c>kyberware keys list</c>: the API keys of the workspace, newest first as the server lists them;
/// revoked keys only with <c>--all</c>. Only admin and owner keys with <c>keys:read</c> may list them.
/// </summary>
internal static class KeyListCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "List the API keys, newest first.";

    /// <summary>What the table shows when the list is empty.</summary>
    public const string EmptyMessage = "There are no API keys.";

    /// <summary>
    /// The warning while the bootstrap key is still in place, in every format. It names the bootstrap
    /// key by its constant default name, the one key name a suggested command may hold.
    /// </summary>
    public const string BootstrapWarning =
        "root-bootstrap is an Owner key without expiry. Replace it: `kyberware keys create --name <name> --role owner --expires-in 90d`,"
        + " sign in with the new key, then `kyberware keys revoke " + BootstrapKey.DefaultName + "`."
        + " Create the next owner key before that one expires.";

    /// <summary>Builds the command.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Option<bool> all = new("--all")
        {
            Description = "Include revoked keys.",
            Arity = ArgumentArity.Zero,
        };

        Command list = new("list", Description);
        list.Options.Add(all);
        list.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            bool includeRevoked = parse.GetValue(all);
            return CommandRunner.RunAsync(context, token => RunAsync(context, includeRevoked, token), cancellationToken);
        });
        return list;
    }

    /// <summary>Lists the keys.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="includeRevoked">Whether <c>--all</c> was given.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, bool includeRevoked, CancellationToken cancellationToken)
    {
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);

        Dictionary<string, string?>? query = includeRevoked
            ? new Dictionary<string, string?>(StringComparer.Ordinal) { [ApiKeyApi.IncludeRevoked] = "true" }
            : null;
        PagedResponse<ApiKeyResponse> page;
        try
        {
            page = await api.GetAsync<PagedResponse<ApiKeyResponse>>(ApiKeyApi.ApiKeys, query, cancellationToken);
        }
        catch (KyberwareApiException ex) when (ex.StatusCode == 403)
        {
            throw AccessDenied.ListKeys(ex);
        }

        IReadOnlyList<ApiKeyResponse> keys = page.Items;
        DateTimeOffset now = context.Now;
        IReadOnlyList<Column<ApiKeyResponse>> columns = context.Output.Format == OutputFormat.Csv
            ? KeyColumns.Csv(now)
            : KeyColumns.Table(CredentialKey.PrefixInUse(profile), now, context.LocalTimeZone);
        context.Output.WriteList(keys, columns, EmptyMessage);

        if (keys.Any(key => BootstrapKey.IsRisk(key, now)))
        {
            context.Output.Warning(BootstrapWarning);
        }

        if (context.Output.Format == OutputFormat.Table && keys.Count > 0)
        {
            context.Output.Info(Footer(keys.Count));
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The line under the table: <c>&lt;n&gt; keys · new key: kyberware keys create --name &lt;name&gt;
    /// --role &lt;role&gt; · for scripts: --json</c>.
    /// </summary>
    /// <param name="count">The number of listed keys.</param>
    /// <returns>The line.</returns>
    internal static string Footer(int count)
    {
        string keys = count == 1 ? "1 key" : count.ToString(CultureInfo.InvariantCulture) + " keys";
        return keys + " · new key: kyberware keys create --name <name> --role <role> · for scripts: --json";
    }
}
