using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.RegularExpressions;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;
using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.ContractTests.Released;

/// <summary>
/// The configuration that <c>docs/api-stability.md</c> makes stable, as one object schema with a member for each setting:
/// <c>KYBERWARE_X</c> for a variable of <c>deploy/.env.example</c>, <c>kyberware-edge Kyberware:X</c> for a key of a service,
/// and <c>helm x.y</c> for a value of the chart.
/// </summary>
internal static partial class SettingsInterface
{
    /// <summary>A value of the chart with an old name. The chart knows it only to refuse it, so it is no interface.</summary>
    private static readonly string[] RefusedHelmValues = ["control.config.allowTenantSelfService"];

    /// <summary>The connection strings that each service reads. No option class has them.</summary>
    private static readonly Dictionary<string, string[]> ConnectionStrings = new(StringComparer.Ordinal)
    {
        ["kyberware-edge"] = ["Postgres", "PostgresRead", "Valkey"],
        ["kyberware-control"] = ["Postgres", "Valkey", "ClickHouse"],
        ["migrate"] = ["Postgres", "PostgresControl", "PostgresEdge"],
    };

    /// <summary>The release that the files download.</summary>
    private static readonly Regex DownloadedRelease = new(
        "(?<![0-9.])"
        + Regex.Escape(Variable().Matches(RepositoryLayout.Read("deploy/.env.example")).Single(line => line.Groups["name"].Value == "KYBERWARE_VERSION").Groups["value"].Value)
        + "(?![0-9.-])",
        RegexOptions.CultureInvariant);

    /// <summary>Builds the schema.</summary>
    /// <param name="promised">
    /// The settings of the last release. A key stays stable when the manual does not mention it anymore, so it is in the
    /// result as long as a service reads it.
    /// </param>
    internal static JsonObject Build(IEnumerable<string> promised)
    {
        Dictionary<string, Dictionary<string, JsonObject>> keys = new(StringComparer.Ordinal)
        {
            ["kyberware-edge"] = KeysOf("kyberware-edge", typeof(EdgeOptions).Assembly, RenamedEdgeSettings.All),
            ["kyberware-control"] = KeysOf("kyberware-control", typeof(KyberwareControlOptions).Assembly, RenamedControlSettings.All),
            ["migrate"] = KeysOf("migrate", null, []),
        };
        SortedDictionary<string, JsonObject> settings = new(StringComparer.Ordinal);

        foreach ((string service, string project) in (ReadOnlySpan<(string, string)>)[("kyberware-edge", "Kyberware.Edge"), ("kyberware-control", "Kyberware.Control")])
        {
            foreach ((string key, JsonNode? value) in Leaves(Json($"src/{project}/appsettings.json"), string.Empty).Where(leaf => IsOurs(leaf.Key)))
            {
                JsonObject facts = FactsOf(keys[service], key) ?? throw new InvalidOperationException($"{key} is in the appsettings.json of {project}, but this service does not read it.");
                settings.Add($"{service} {key}", WithDefault(facts, value?.DeepClone()));
            }
        }

        foreach (string key in KeysInTheManuals())
        {
            string[] services = [.. keys.Keys.Where(service => FactsOf(keys[service], key) is not null)];

            if (services.Length == 0 && !keys.Values.Any(known => known.Keys.Any(other => other.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))))
            {
                throw new InvalidOperationException($"README.md or docs/cli.md names {key}, but no service reads it.");
            }

            foreach (string service in services)
            {
                _ = settings.TryAdd($"{service} {key}", FactsOf(keys[service], key)!);
            }
        }

        foreach (string[] setting in promised.Select(setting => setting.Split(' ')).Where(setting => keys.ContainsKey(setting[0])))
        {
            if (FactsOf(keys[setting[0]], setting[1]) is { } facts)
            {
                _ = settings.TryAdd(string.Join(' ', setting), facts);
            }
        }

        foreach ((string variable, JsonObject facts) in Variables(keys))
        {
            settings.Add(variable, facts);
        }

        foreach ((string value, JsonObject facts) in HelmValues())
        {
            settings.Add("helm " + value, facts);
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(settings.Select(setting => KeyValuePair.Create<string, JsonNode?>(setting.Key, setting.Value))),
        };
    }

    // ---- the keys of the services ----------------------------------------------------------------------------------

    /// <summary>The keys of ASP.NET Core are not ours to promise.</summary>
    private static bool IsOurs(string key) => key.StartsWith("Kyberware:", StringComparison.Ordinal) || key.StartsWith("ConnectionStrings:", StringComparison.Ordinal);

    private static JsonObject? FactsOf(Dictionary<string, JsonObject> keys, string key) => keys.GetValueOrDefault(Index().Replace(key, ":0"))?.DeepClone().AsObject();

    /// <summary>
    /// Each key that a service reads with its facts: from the option classes of the service and of the modules that it uses, and
    /// the old names that still work.
    /// </summary>
    private static Dictionary<string, JsonObject> KeysOf(string service, Assembly? host, IReadOnlyList<RenamedSetting> renamed)
    {
        Dictionary<string, JsonObject> facts = new(StringComparer.OrdinalIgnoreCase);

        foreach (string name in ConnectionStrings[service])
        {
            facts.Add("ConnectionStrings:" + name, new JsonObject { ["type"] = "string" });
        }

        HashSet<string> modules = new(StringComparer.Ordinal);
        Queue<Assembly> open = new(host is null ? [] : [host]);

        while (open.TryDequeue(out Assembly? module))
        {
            if (!modules.Add(module.GetName().Name!))
            {
                continue;
            }

            foreach (Type options in module.GetTypes())
            {
                if (options.GetField("SectionName", BindingFlags.Public | BindingFlags.Static) is { IsLiteral: true } section)
                {
                    Describe((string)section.GetRawConstantValue()!, options, Activator.CreateInstance(options), facts);
                }
            }

            foreach (AssemblyName used in module.GetReferencedAssemblies().Where(used => used.Name!.StartsWith("Kyberware.", StringComparison.Ordinal)))
            {
                open.Enqueue(Assembly.Load(used));
            }
        }

        foreach (RenamedSetting setting in renamed.Where(setting => setting.StillWorks))
        {
            JsonObject old = facts[setting.New].DeepClone().AsObject();
            old["deprecated"] = true;
            facts.Add(setting.Old, old);
        }

        return facts;
    }

    /// <param name="section">The key of the options.</param>
    /// <param name="type">The class of the options.</param>
    /// <param name="options">Options without a configuration. Their values are the defaults.</param>
    /// <param name="facts">Receives the keys.</param>
    private static void Describe(string section, Type type, object? options, Dictionary<string, JsonObject> facts)
    {
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0))
        {
            string key = $"{section}:{property.Name}";
            Type value = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object? standard = options is null ? null : property.GetValue(options);

            if (value != typeof(string) && typeof(IEnumerable).IsAssignableFrom(value))
            {
                Type item = value.IsArray ? value.GetElementType()! : value.GetGenericArguments().Single();
                _ = facts.TryAdd(key, new JsonObject { ["type"] = "array" });

                if (item.IsClass && item != typeof(string))
                {
                    Describe(key + ":0", item, Activator.CreateInstance(item), facts);
                }
                else
                {
                    _ = facts.TryAdd(key + ":0", new JsonObject { ["type"] = TypeOf(item) });
                }
            }
            else if (value.IsClass && value != typeof(string) && value != typeof(Uri))
            {
                Describe(key, value, standard, facts);
            }
            else
            {
                _ = facts.TryAdd(key, Rules(property, value, standard));
            }
        }
    }

    private static string TypeOf(Type type) =>
        type == typeof(bool) ? "boolean"
        : type == typeof(int) || type == typeof(long) ? "integer"
        : type == typeof(double) || type == typeof(decimal) ? "number"
        : "string";

    private static JsonObject Rules(PropertyInfo property, Type type, object? standard)
    {
        JsonObject facts = new() { ["type"] = TypeOf(type) };

        if (type.IsEnum)
        {
            facts["enum"] = new JsonArray([.. Enum.GetNames(type).Select(name => (JsonNode)name)]);
        }

        foreach (Attribute rule in property.GetCustomAttributes())
        {
            switch (rule)
            {
                case RangeAttribute range:
                    facts["minimum"] = Convert.ToDecimal(range.Minimum, CultureInfo.InvariantCulture);
                    facts["maximum"] = Convert.ToDecimal(range.Maximum, CultureInfo.InvariantCulture);
                    break;
                case RegularExpressionAttribute pattern when Alternatives().Match(pattern.Pattern) is { Success: true } list:
                    facts["enum"] = new JsonArray([.. list.Groups[1].Value.Split('|').Select(value => (JsonNode)value)]);
                    break;
                case RegularExpressionAttribute pattern:
                    facts["pattern"] = pattern.Pattern;
                    break;
                case StringLengthAttribute length:
                    facts["minLength"] = length.MinimumLength;
                    facts["maxLength"] = length.MaximumLength;
                    break;
                case MinLengthAttribute least:
                    facts["minLength"] = least.Length;
                    break;
                default:
                    break;
            }
        }

        return WithDefault(facts, standard switch
        {
            null => null,
            bool flag => flag,
            int or long or double or decimal => Convert.ToDecimal(standard, CultureInfo.InvariantCulture),
            _ => Convert.ToString(standard, CultureInfo.InvariantCulture),
        });
    }

    private static JsonObject WithDefault(JsonObject facts, JsonNode? value)
    {
        _ = facts.Remove("default");

        if (value is not null)
        {
            facts["default"] = value;
        }

        return facts;
    }

    /// <summary>The keys that the manuals tell an operator to set. An index of a list is always 0 here.</summary>
    private static IEnumerable<string> KeysInTheManuals() =>
        (from manual in (string[])["README.md", "docs/cli.md"]
         from Match match in KeyInAText().Matches(RepositoryLayout.Read(manual))
         select Index().Replace(match.Value.Replace("__", ":", StringComparison.Ordinal), ":0")).Distinct(StringComparer.Ordinal);

    // ---- deploy/.env.example and deploy/docker-compose.yml ----------------------------------------------------------

    /// <summary>
    /// The variables with their defaults. The members of a variable say what Docker Compose does with it: it sets a key of one of
    /// our services, or a part of a container, for example <c>caddy image</c>. So a different meaning of a variable is a changed or
    /// removed member.
    /// </summary>
    private static IEnumerable<(string Variable, JsonObject Facts)> Variables(Dictionary<string, Dictionary<string, JsonObject>> keys)
    {
        (string Service, string Path, string Text)[] texts =
        [
            .. from service in YamlFile.Read("deploy/docker-compose.yml")["services"]!.AsObject()
               from leaf in Leaves(service.Value, string.Empty)
               from text in leaf.Value is JsonArray list ? list.Select(item => item!.ToString()) : [leaf.Value!.ToString()]
               select (service.Key, leaf.Key, text),
        ];

        foreach (Match line in Variable().Matches(RepositoryLayout.Read("deploy/.env.example")))
        {
            string name = line.Groups["name"].Value;
            JsonObject sets = [];

            // `$${X}` is a variable of the container, and not one of Docker Compose.
            foreach ((string service, string path, _) in texts.Where(text => Regex.IsMatch(text.Text, @"(?<!\$)\$\{" + name + @"\b", RegexOptions.CultureInvariant)))
            {
                string key = path.Replace("environment:", string.Empty, StringComparison.Ordinal).Replace("__", ":", StringComparison.Ordinal);

                if (path.StartsWith("environment:", StringComparison.Ordinal) && IsOurs(key))
                {
                    JsonObject facts = FactsOf(keys[service], key) ?? throw new InvalidOperationException($"deploy/docker-compose.yml sets {key}, but {service} does not read it.");

                    // The default of the variable is the one that counts.
                    sets[$"{service} {key}"] = WithDefault(facts, null);
                }
                else
                {
                    sets[$"{service} {path.Split(':')[0]}"] = new JsonObject();
                }
            }

            if (sets.Count == 0)
            {
                throw new InvalidOperationException($"deploy/docker-compose.yml does not use {name} of deploy/.env.example.");
            }

            yield return (name, new JsonObject { ["default"] = Shown(line.Groups["value"].Value), ["properties"] = sets });
        }
    }

    // ---- Helm ------------------------------------------------------------------------------------------------------

    /// <summary>Each value and each map of the chart, with its default in <c>values.yaml</c> and its rules in <c>values.schema.json</c>.</summary>
    private static IEnumerable<(string Value, JsonObject Facts)> HelmValues()
    {
        JsonObject schema = Json("deploy/helm/kyberware/values.schema.json");

        return Walk(YamlFile.Read("deploy/helm/kyberware/values.yaml"), schema, string.Empty, schema);
    }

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

    // ---- texts and files -------------------------------------------------------------------------------------------

    /// <summary>A value without the release and without the digest of an image: they change with each update, so they are no facts of a setting.</summary>
    private static string Shown(string value) => Digest().Replace(DownloadedRelease.Replace(value, "<release>"), "<digest>");

    /// <summary>A JSON file of the repository. It can have comments.</summary>
    internal static JsonObject Json(string path) => JsonNode.Parse(
        RepositoryLayout.Read(path),
        documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!.AsObject();

    /// <summary>The values of a configuration with their keys. A list is one value.</summary>
    private static IEnumerable<(string Key, JsonNode? Value)> Leaves(JsonNode? node, string path) =>
        node is JsonObject members
            ? members.SelectMany(member => Leaves(member.Value, path.Length == 0 ? member.Key : $"{path}:{member.Key}"))
            : [(path, node)];

    [GeneratedRegex(@"^(?:# )?(?<name>[A-Z][A-Z0-9_]+)=(?<value>.*)$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Variable();

    /// <summary>A pattern that is a list of values, for example <c>^(none|full)$</c>.</summary>
    [GeneratedRegex(@"^\^\(([A-Za-z0-9_]+(?:\|[A-Za-z0-9_]+)+)\)\$$", RegexOptions.CultureInvariant)]
    private static partial Regex Alternatives();

    [GeneratedRegex(@"\b(?:Kyberware|ConnectionStrings)(?:(?:__|:)[A-Za-z0-9]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex KeyInAText();

    [GeneratedRegex(@":[0-9]+(?=:|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Index();

    [GeneratedRegex("sha256:[0-9a-f]{64}", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();
}
