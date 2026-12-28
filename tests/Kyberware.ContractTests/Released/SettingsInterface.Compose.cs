using System.Text.RegularExpressions;

namespace Kyberware.ContractTests.Released;

/// <content><c>deploy/.env.example</c> and <c>deploy/docker-compose.yml</c>.</content>
internal static partial class SettingsInterface
{
    private const string Compose = "deploy/docker-compose.yml";

    private const string Example = "deploy/.env.example";

    /// <summary>
    /// The variables with their defaults. The members of a variable say what Docker Compose does with it: it sets a key of one of
    /// our services, or a part of a container, for example <c>caddy image</c>. So a different meaning of a variable is a changed or
    /// removed member.
    /// </summary>
    /// <remarks>
    /// A variable is deprecated when it only gives the default of its new name (<c>${NEW:-${OLD:-x}}</c>), and when it only sets
    /// keys that are deprecated.
    /// </remarks>
    /// <param name="compose">The text of <c>docker-compose.yml</c>.</param>
    /// <param name="example">The text of <c>.env.example</c>.</param>
    /// <param name="services">The keys of the services.</param>
    internal static IEnumerable<(string Name, JsonObject Facts)> Variables(string compose, string example, IReadOnlyDictionary<string, ServiceKeys> services)
    {
        (string Service, string Path, string Text)[] texts = [.. Texts(compose)];

        foreach (Match line in Variable().Matches(example))
        {
            string name = line.Groups["name"].Value;
            JsonObject sets = [];
            bool isOnlyADefault = true;

            // `$${X}` is a variable of the container, and not one of Docker Compose.
            foreach ((string service, string path, string text) in texts)
            {
                MatchCollection uses = Regex.Matches(text, @"(?<!\$)(?<outer>\$\{[A-Z][A-Z0-9_]*:-)?\$\{" + name + @"\b", RegexOptions.CultureInvariant);

                if (uses.Count == 0)
                {
                    continue;
                }

                isOnlyADefault &= uses.All(use => use.Groups["outer"].Success);

                if (KeyOf(path) is { } key)
                {
                    // The default of the variable is the one that counts.
                    foreach ((string known, JsonObject facts) in services[service].Of(key))
                    {
                        sets[$"{service} {known}"] = facts;
                    }
                }
                else
                {
                    sets[$"{service} {path.Split(':')[0]}"] = new JsonObject();
                }
            }

            if (sets.Count == 0)
            {
                throw new InvalidOperationException($"{Compose} does not use {name} of {Example}.");
            }

            JsonObject itself = new() { ["default"] = Shown(line.Groups["value"].Value), ["properties"] = sets };

            if (isOnlyADefault || sets.All(set => set.Value!["deprecated"] is not null))
            {
                itself["deprecated"] = true;
            }

            yield return (name, itself);
        }
    }

    /// <summary>The keys that Docker Compose sets to a text without a variable.</summary>
    private static IEnumerable<(string Name, JsonObject Facts)> FixedKeys(string compose, Dictionary<string, ServiceKeys> services) =>
        from text in Texts(compose)
        let key = KeyOf(text.Path)
        where key is not null && !text.Text.Contains("${", StringComparison.Ordinal)
        select services[text.Service].FactsOf(key) is null
            ? throw new InvalidOperationException($"{Compose} sets {key}, but {text.Service} does not read it.")
            : ($"docker-compose.yml {text.Service} {key}", new JsonObject { ["default"] = Shown(text.Text) });

    /// <summary>The variables without which Docker Compose stops: <c>${NAME:?message}</c>.</summary>
    internal static IEnumerable<string> NecessaryVariables(string compose) =>
        Texts(compose).SelectMany(text => Demand().Matches(text.Text)).Select(demand => demand.Groups[1].Value).Distinct(StringComparer.Ordinal);

    /// <summary>Each text of the services in <c>docker-compose.yml</c> with its place, for example <c>environment:Kyberware__X</c>.</summary>
    private static IEnumerable<(string Service, string Path, string Text)> Texts(string compose) =>
        from service in YamlFile.Parse(compose)["services"]!.AsObject()
        from leaf in Leaves(service.Value, string.Empty)
        from text in leaf.Value is JsonArray list ? list.Select(item => item!.ToString()) : [leaf.Value!.ToString()]
        select (service.Key, leaf.Key, text);

    /// <summary>The key of a service that this place sets, or <see langword="null"/>.</summary>
    private static string? KeyOf(string path)
    {
        const string environment = "environment:";
        string key = path.Replace(environment, string.Empty, StringComparison.Ordinal).Replace("__", ":", StringComparison.Ordinal);

        return path.StartsWith(environment, StringComparison.Ordinal) && IsOurs(key) ? key : null;
    }

    [GeneratedRegex(@"^(?:# )?(?<name>[A-Z][A-Z0-9_]+)=(?<value>.*)$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Variable();

    [GeneratedRegex(@"(?<!\$)\$\{([A-Z][A-Z0-9_]*):?\?", RegexOptions.CultureInvariant)]
    private static partial Regex Demand();
}
