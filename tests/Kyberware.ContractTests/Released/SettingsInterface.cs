using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.RegularExpressions;

using Kyberware.Analytics.Postgres;
using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Crypto;
using Kyberware.Edge.Configuration;
using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.ContractTests.Released;

/// <summary>
/// The configuration that <c>docs/api-stability.md</c> makes stable, as one object schema with a member for each setting:
/// <c>KYBERWARE_X</c> for a variable of <c>deploy/.env.example</c>, <c>kyberware-edge Kyberware:X</c> for a key of a service,
/// and <c>helm x.y</c> for a value of the chart. A key that <c>docker-compose.yml</c> or <c>configmap.yaml</c> sets to a fixed
/// text is a member too, for example <c>docker-compose.yml kyberware-edge Kyberware:X</c>: the operator gets this text, and not
/// the default of the service.
/// </summary>
internal static partial class SettingsInterface
{
    /// <summary>What a service needs to start. A test starts each service with these settings only, and without each of them.</summary>
    internal static readonly Dictionary<string, string[]> Necessary = new(StringComparer.Ordinal)
    {
        ["kyberware-edge"] = ["ConnectionStrings:Postgres", "Kyberware:Crypto:MasterSecret"],
        ["kyberware-control"] = ["ConnectionStrings:Postgres", "Kyberware:Crypto:MasterSecret"],
        ["migrate"] = ["ConnectionStrings:Postgres"],
    };

    /// <summary>The values that the code has in a list, and not in a validation attribute.</summary>
    private static readonly Dictionary<string, IEnumerable<string>> Lists = new(StringComparer.Ordinal)
    {
        ["Kyberware:Analytics:Provider"] = AnalyticsProviderNames.All,
        ["Kyberware:Attribution:Strategies:0"] = AttributionStrategyNames.All,
        ["Kyberware:Crypto:AcceptedAlgorithms:0"] = SigningKeyFactory.SupportedAlgorithms,
        ["Kyberware:Crypto:Keys:0:Algorithm"] = SigningKeyFactory.SupportedAlgorithms,
        ["Kyberware:Crypto:Keys:0:Purpose"] = SigningKeyPurposes.All,
        ["Kyberware:Crypto:SigningAlgorithm"] = SigningKeyFactory.SupportedAlgorithms,
    };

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
        + Regex.Escape(Variable().Matches(RepositoryLayout.Read(Example)).Single(line => line.Groups["name"].Value == "KYBERWARE_VERSION").Groups["value"].Value)
        + "(?![0-9.-])",
        RegexOptions.CultureInvariant);

    /// <summary>Builds the schema.</summary>
    /// <param name="promised">
    /// The settings of the last release. A key stays stable when the manual does not mention it anymore, so it is in the
    /// result as long as a service reads it.
    /// </param>
    internal static JsonObject Build(IEnumerable<string> promised)
    {
        Dictionary<string, ServiceKeys> services = new(StringComparer.Ordinal)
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
                JsonObject facts = services[service].FactsOf(key) ?? throw new InvalidOperationException($"{key} is in the appsettings.json of {project}, but this service does not read it.");
                settings.Add($"{service} {key}", WithDefault(facts, value?.DeepClone()));
            }
        }

        foreach (string key in KeysInTheManuals())
        {
            string[] readers = [.. services.Keys.Where(service => services[service].FactsOf(key) is not null)];

            if (readers.Length == 0 && !services.Values.Any(known => known.Facts.Keys.Any(other => other.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))))
            {
                throw new InvalidOperationException($"README.md or docs/cli.md names {key}, but no service reads it.");
            }

            foreach (string service in readers)
            {
                _ = settings.TryAdd($"{service} {key}", services[service].FactsOf(key)!);
            }
        }

        foreach ((string service, string[] names) in Necessary)
        {
            foreach (string key in names)
            {
                _ = settings.TryAdd($"{service} {key}", services[service].FactsOf(key)!);
            }
        }

        string compose = RepositoryLayout.Read(Compose);

        foreach ((string name, JsonObject facts) in Variables(compose, RepositoryLayout.Read(Example), services)
            .Concat(FixedKeys(compose, services))
            .Concat(HelmValues(services)))
        {
            settings.Add(name, facts);
        }

        foreach (string setting in promised.Where(setting => !settings.ContainsKey(setting)))
        {
            // `kyberware-edge Kyberware:X`, or `docker-compose.yml kyberware-edge Kyberware:X` for a key that is not fixed anymore.
            string[] parts = setting.Split(' ');

            if (parts.Length > 1 && services.GetValueOrDefault(parts[^2])?.FactsOf(parts[^1]) is { } facts)
            {
                settings.Add(setting, parts.Length == 2 ? facts : []);
            }
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(settings.Select(setting => KeyValuePair.Create<string, JsonNode?>(setting.Key, setting.Value))),
            ["required"] = new JsonArray([.. Necessary.SelectMany(service => service.Value.Select(key => $"{service.Key} {key}"))
                .Concat(NecessaryVariables(compose))
                .Concat(NecessaryHelmValues())
                .Order(StringComparer.Ordinal)
                .Select(name => (JsonNode)name)]),
        };
    }

    // ---- the keys of the services ----------------------------------------------------------------------------------

    /// <summary>The keys of ASP.NET Core are not ours to promise.</summary>
    private static bool IsOurs(string key) => key.StartsWith("Kyberware:", StringComparison.Ordinal) || key.StartsWith("ConnectionStrings:", StringComparison.Ordinal);

    /// <summary>
    /// Each key that a service reads with its facts: from the option classes of the service and of the modules that it uses, and
    /// the old names that still work.
    /// </summary>
    private static ServiceKeys KeysOf(string service, Assembly? host, IReadOnlyList<RenamedSetting> renamed)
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

        return new ServiceKeys(facts, renamed);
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

                if (item.IsClass && item != typeof(string))
                {
                    _ = facts.TryAdd(key, new JsonObject { ["type"] = "array" });
                    Describe(key + ":0", item, Activator.CreateInstance(item), facts);
                }
                else
                {
                    JsonObject itself = WithList(key + ":0", TypeOf(item));
                    _ = facts.TryAdd(key, new JsonObject { ["type"] = "array", ["items"] = itself.DeepClone() });
                    _ = facts.TryAdd(key + ":0", itself);
                }
            }
            else if (value.IsClass && value != typeof(string))
            {
                // An object of a library, for example the options of a cache entry, is made from the settings. It is none itself.
                if (value.Namespace!.StartsWith("Kyberware.", StringComparison.Ordinal))
                {
                    Describe(key, value, standard, facts);
                }
            }
            else if (property.SetMethod is not null)
            {
                _ = facts.TryAdd(key, WithList(key, Rules(property, value, standard)));
            }
        }
    }

    private static JsonObject TypeOf(Type type) => type switch
    {
        _ when type == typeof(bool) => new JsonObject { ["type"] = "boolean" },
        _ when type == typeof(int) || type == typeof(long) => new JsonObject { ["type"] = "integer" },
        _ when type == typeof(double) || type == typeof(decimal) => new JsonObject { ["type"] = "number" },
        _ when type == typeof(Guid) => new JsonObject { ["type"] = "string", ["format"] = "uuid" },
        _ when type == typeof(DateTimeOffset) => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
        _ when type == typeof(string) || type.IsEnum => new JsonObject { ["type"] = "string" },
        _ => throw new NotSupportedException($"No rule says what a setting of the type {type.Name} is. Add it to {nameof(SettingsInterface)}."),
    };

    private static JsonObject Rules(PropertyInfo property, Type type, object? standard)
    {
        JsonObject facts = TypeOf(type);

        if (type.IsEnum)
        {
            facts["enum"] = new JsonArray([.. Enum.GetNames(type).Select(name => (JsonNode)name)]);
        }

        foreach (Attribute rule in property.GetCustomAttributes())
        {
            switch (rule)
            {
                case RangeAttribute range:
                    facts[range.MinimumIsExclusive ? "exclusiveMinimum" : "minimum"] = Convert.ToDecimal(range.Minimum, CultureInfo.InvariantCulture);
                    facts[range.MaximumIsExclusive ? "exclusiveMaximum" : "maximum"] = Convert.ToDecimal(range.Maximum, CultureInfo.InvariantCulture);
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
                case RequiredAttribute when type == typeof(string):
                    // The service has a default for most of these settings. An empty text is refused.
                    facts["minLength"] = Math.Max(1, (int?)facts["minLength"] ?? 0);
                    break;
                case ValidationAttribute unknown:
                    throw new NotSupportedException($"{property.DeclaringType!.Name}.{property.Name} has {unknown.GetType().Name}, and the contract of the settings has no rule for it. Add the rule to {nameof(SettingsInterface)}.");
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

    private static JsonObject WithList(string key, JsonObject facts)
    {
        if (Lists.TryGetValue(key, out IEnumerable<string>? values))
        {
            facts["enum"] = new JsonArray([.. values.Select(value => (JsonNode)value)]);
        }

        return facts;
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

    /// <summary>A pattern that is a list of values, for example <c>^(none|full)$</c>.</summary>
    [GeneratedRegex(@"^\^\(([A-Za-z0-9_]+(?:\|[A-Za-z0-9_]+)+)\)\$$", RegexOptions.CultureInvariant)]
    private static partial Regex Alternatives();

    [GeneratedRegex(@"\b(?:Kyberware|ConnectionStrings)(?:(?:__|:)[A-Za-z0-9]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex KeyInAText();

    [GeneratedRegex(@":[0-9]+(?=:|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Index();

    [GeneratedRegex("sha256:[0-9a-f]{64}", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    /// <summary>The keys that a service reads.</summary>
    /// <param name="Facts">Each key with its facts. An index of a list is always 0.</param>
    /// <param name="Renamed">The keys that have a new name.</param>
    internal sealed record ServiceKeys(Dictionary<string, JsonObject> Facts, IReadOnlyList<RenamedSetting> Renamed)
    {
        /// <summary>A copy of the facts of a key, or <see langword="null"/> for one that the service does not read.</summary>
        internal JsonObject? FactsOf(string key) => Facts.GetValueOrDefault(Index().Replace(key, ":0"))?.DeepClone().AsObject();

        /// <summary>
        /// What a variable or a value of the chart sets, when a file gives it to this key: the key, and its old name as long as that
        /// one works. So a new name of the key does not look like a new meaning of the variable.
        /// </summary>
        internal IEnumerable<(string Key, JsonObject Facts)> Of(string key) =>
            Renamed.Where(setting => setting.StillWorks && setting.New == key).Select(setting => setting.Old).Prepend(key)
                .Select(name => (name, WithDefault(FactsOf(name) ?? throw new InvalidOperationException($"docker-compose.yml or the chart sets {name}, but the service does not read it."), null)));
    }
}
