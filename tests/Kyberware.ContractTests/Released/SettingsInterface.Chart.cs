using System.Text.RegularExpressions;

namespace Kyberware.ContractTests.Released;

/// <content>The Helm chart.</content>
internal static partial class SettingsInterface
{
    private const string Chart = "deploy/helm/kyberware";

    /// <summary>A value of the chart with an old name. The chart knows it only to refuse it, so it is no interface.</summary>
    private static readonly string[] RefusedHelmValues = ["control.config.allowTenantSelfService"];

    /// <summary>The templates without their comments, except the text for the terminal.</summary>
    private static readonly Dictionary<string, string> Templates = Directory
        .EnumerateFiles(Path.Combine(RepositoryLayout.Root, Chart, "templates"))
        .Where(path => !path.EndsWith("NOTES.txt", StringComparison.Ordinal))
        .ToDictionary(path => Path.GetFileName(path), path => WithoutTemplateComments(File.ReadAllText(path)), StringComparer.Ordinal);

    /// <summary>
    /// Each value and each map of the chart, with its default in <c>values.yaml</c> and its rules in <c>values.schema.json</c>. The
    /// members of a value are the keys that it sets.
    /// </summary>
    private static IEnumerable<(string Name, JsonObject Facts)> HelmValues(Dictionary<string, ServiceKeys> services)
    {
        ChartKey[] keys = [.. KeysOfTheChart(Templates["configmap.yaml"], Templates["_helpers.tpl"])];

        foreach (ChartKey key in keys.Where(key => key.Values.Count == 0))
        {
            yield return ($"configmap.yaml {key.Service} {key.Name}", new JsonObject { ["default"] = Shown(key.Text!) });
        }

        ILookup<string, ChartKey> sets = keys.SelectMany(key => key.Values, (key, value) => (key, value)).ToLookup(pair => pair.value, pair => pair.key, StringComparer.Ordinal);
        JsonObject schema = Json($"{Chart}/values.schema.json");
        HashSet<string> found = new(StringComparer.Ordinal);

        foreach ((string value, JsonObject facts) in Walk(YamlFile.Read($"{Chart}/values.yaml"), schema, string.Empty, schema))
        {
            JsonObject members = [];

            foreach (ChartKey key in sets[value])
            {
                foreach ((string name, JsonObject rules) in key.Name == ChartKey.Each ? [(ChartKey.Each, [])] : services[key.Service].Of(key.Name))
                {
                    members[$"{key.Service} {name}"] = rules;
                }
            }

            if (members.Count > 0)
            {
                facts["properties"] = members;
            }

            _ = found.Add(value);
            yield return ("helm " + value, facts);
        }

        if (sets.Select(value => value.Key).Except(found.Concat(RefusedHelmValues), StringComparer.Ordinal).ToArray() is { Length: > 0 } unknown)
        {
            throw new InvalidOperationException($"configmap.yaml uses {string.Join(", ", unknown)}, but values.yaml does not have it.");
        }
    }

    /// <summary>The values that a template asks for. Some of them are only necessary together with a different value.</summary>
    private static IEnumerable<string> NecessaryHelmValues() =>
        Templates.Values.SelectMany(template => DemandedValue().Matches(template)).Select(demand => "helm " + demand.Groups[1].Value).Distinct(StringComparer.Ordinal);

    private static IEnumerable<(string Value, JsonObject Facts)> Walk(JsonNode? value, JsonNode? rules, string path, JsonObject schema)
    {
        JsonObject known = SchemaComparison.Flatten(rules, schema);
        JsonObject? members = known["properties"]?.AsObject();
        JsonObject facts = SchemaComparison.Expand(new JsonObject(known.Where(rule => rule.Key is not ("properties" or "definitions")).Select(rule => KeyValuePair.Create(rule.Key, rule.Value?.DeepClone()))), schema).AsObject();

        // A map without named members, for example labels, is one value.
        if (members is null && !(value is JsonObject { Count: > 0 } && known.Count == 0))
        {
            string? standard = value is null ? null : Shown(value.ToJsonString(ReleasedContract.Unescaped));

            // A template connects the chart with one of its dependencies. Nobody sets it.
            if (standard?.Contains("{{", StringComparison.Ordinal) != true)
            {
                yield return (path, WithDefault(facts, standard is null ? null : JsonNode.Parse(standard)));
            }

            yield break;
        }

        // The map itself can refuse other names, or need one of its members.
        if (known.Count > 0)
        {
            yield return (path.Length == 0 ? "values.yaml" : path, facts);
        }

        foreach (string name in (members ?? []).Concat(value as JsonObject ?? []).Select(member => member.Key).Distinct(StringComparer.Ordinal))
        {
            string member = path.Length == 0 ? name : $"{path}.{name}";

            if (!RefusedHelmValues.Contains(member))
            {
                foreach ((string, JsonObject) found in Walk((value as JsonObject)?[name], members?[name], member, schema))
                {
                    yield return found;
                }
            }
        }
    }

    /// <summary>The keys that the ConfigMaps of the two services have.</summary>
    /// <remarks>It knows the forms that these templates use, and refuses each other one, as <see cref="YamlFile"/> does.</remarks>
    /// <param name="configMaps">The text of <c>configmap.yaml</c>.</param>
    /// <param name="helpers">The text of <c>_helpers.tpl</c>.</param>
    internal static IEnumerable<ChartKey> KeysOfTheChart(string configMaps, string helpers)
    {
        foreach (string document in configMaps.Split("\n---\n"))
        {
            string service = "kyberware-" + NameOfAService().Match(document).Groups[1].Value;
            string text = IncludedLines().Replace(document, include => Definition(include.Groups[1].Value, helpers));
            Stack<string[]> conditions = [];
            Dictionary<string, string> items = new(StringComparer.Ordinal);

            foreach (string code in Action().Matches(text).Select(action => action.Groups[1].Value))
            {
                if (Loop().Match(code) is { Success: true } loop)
                {
                    items[loop.Groups[1].Value] = loop.Groups[2].Value;
                    conditions.Push([]);
                }
                else if (Block().IsMatch(code))
                {
                    conditions.Push([.. ValuesIn(code, helpers)]);
                }
                else if (code == "end")
                {
                    _ = conditions.Pop();
                }
                else if (Entry().Match(code) is { Success: true } entry)
                {
                    string value = entry.Groups["value"].Value;
                    string[] values =
                    [
                        .. items.TryGetValue(value, out string? list) ? [list] : ValuesIn(value, helpers),
                        .. conditions.SelectMany(condition => condition),
                    ];

                    if (values.Length == 0 && !Constant().IsMatch(value))
                    {
                        throw Unknown(code);
                    }

                    yield return new ChartKey(
                        service,
                        entry.Groups["key"] is { Success: true } key ? key.Value.Replace("%d", "0", StringComparison.Ordinal) : ChartKey.Each,
                        [.. values.Distinct(StringComparer.Ordinal)],
                        values.Length == 0 ? value.Trim('"') : null);
                }
                else if (code.Contains("kyberware.env", StringComparison.Ordinal))
                {
                    throw Unknown(code);
                }
            }
        }

        static NotSupportedException Unknown(string code) =>
            new($"{nameof(SettingsInterface)} does not know this form of a template: `{code}`. Write it as the other lines of configmap.yaml, or add the form.");
    }

    /// <summary>The values that a part of a template uses, also by a variable and by a definition that it includes.</summary>
    private static IEnumerable<string> ValuesIn(string code, string helpers)
    {
        foreach (Match alias in Alias().Matches(code))
        {
            code = code.Replace(alias.Value, string.Empty, StringComparison.Ordinal).Replace($"${alias.Groups[1].Value}.", $".Values.{alias.Groups[2].Value}.", StringComparison.Ordinal);
        }

        return UsedValue().Matches(code).Select(use => use.Groups[1].Value)
            .Concat(Included().Matches(code).SelectMany(include => ValuesIn(Definition(include.Groups[1].Value, helpers), helpers)))
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>The text of a definition, up to the next one.</summary>
    private static string Definition(string name, string helpers)
    {
        string head = $"define \"{name}\"";
        int start = helpers.IndexOf(head, StringComparison.Ordinal);

        if (start < 0)
        {
            throw new InvalidOperationException($"_helpers.tpl does not define {name}.");
        }

        start = helpers.IndexOf("}}", start, StringComparison.Ordinal) + 2;
        int end = helpers.IndexOf("define \"", start, StringComparison.Ordinal);

        // Without the `end` of the definition itself.
        string body = helpers[start..(end < 0 ? helpers.Length : helpers.LastIndexOf("{{", end, StringComparison.Ordinal))];

        return body[..body.LastIndexOf("{{", StringComparison.Ordinal)];
    }

    internal static string WithoutTemplateComments(string template) => TemplateComment().Replace(template.ReplaceLineEndings("\n"), string.Empty);

    [GeneratedRegex(@"\{\{-?\s*/\*.*?\*/\s*-?\}\}", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex TemplateComment();

    [GeneratedRegex(@"include ""kyberware\.(edge|control)\.fullname""", RegexOptions.CultureInvariant)]
    private static partial Regex NameOfAService();

    /// <summary>A line with nothing but a definition, for example the keys that both services have.</summary>
    [GeneratedRegex(@"\{\{- include ""([\w.]+)"" \. \}\}", RegexOptions.CultureInvariant)]
    private static partial Regex IncludedLines();

    [GeneratedRegex(@"\{\{-?\s*(.+?)\s*-?\}\}", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Action();

    /// <summary>A loop over a list: its variable and the value.</summary>
    [GeneratedRegex(@"^range \$\w+, (\$\w+) := \.Values\.([\w.]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Loop();

    [GeneratedRegex(@"^(?:if|with)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Block();

    [GeneratedRegex(@"^include ""kyberware\.env(?:"" \(dict ""key"" (?:""(?<key>[^""%]+)""|\(printf ""(?<key>[^""]+:%d)"" \$\w+\)) ""value"" (?<value>.+)|Map"" \(dict ""map"" (?<value>\.Values\.[\w.]+))\)$", RegexOptions.CultureInvariant)]
    private static partial Regex Entry();

    [GeneratedRegex(@"^(?:true|false|[0-9]+|""[^""]*"")$", RegexOptions.CultureInvariant)]
    private static partial Regex Constant();

    [GeneratedRegex(@"\$(\w+) := \.Values\.([\w.]+)(?=\s*-?\}\})", RegexOptions.CultureInvariant)]
    private static partial Regex Alias();

    [GeneratedRegex(@"\.Values\.(\w+(?:\.\w+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex UsedValue();

    [GeneratedRegex(@"include ""([\w.]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex Included();

    [GeneratedRegex(@"required ""[^""]*"" \.Values\.(\w+(?:\.\w+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex DemandedValue();

    /// <summary>A key that the chart sets.</summary>
    /// <param name="Service">The service.</param>
    /// <param name="Name">The key, or <see cref="Each"/> for a value that names the keys itself.</param>
    /// <param name="Values">The values that it depends on: in its own text, and in the conditions around it.</param>
    /// <param name="Text">The fixed text when it depends on no value.</param>
    internal sealed record ChartKey(string Service, string Name, IReadOnlyList<string> Values, string? Text)
    {
        internal const string Each = "*";
    }
}
