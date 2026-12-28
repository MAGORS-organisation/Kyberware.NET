using Kyberware.Control.Configuration;
using Kyberware.Crypto;
using Kyberware.Domain.Crypto;
using Kyberware.Edge.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Kyberware.ContractTests.Released;

/// <summary>The contract of the settings has the rules that the services have. The services themselves say what they accept.</summary>
/// <remarks>
/// The contract reads the validation attributes. But a check can also be code, and an attribute that no validator reads does
/// nothing. After a release, each rule that was missing in the contract is a break.
/// </remarks>
public sealed class SettingRulesTests
{
    private const string Edge = "kyberware-edge";

    private const string Control = "kyberware-control";

    /// <summary>The texts with a form that no fact of the contract says. README.md says it.</summary>
    private static readonly string[] HaveAForm = ["ConnectionStrings:", "Kyberware:Crypto:Keys:0:", "Kyberware:Telemetry:OtlpEndpoint"];

    private static readonly Dictionary<string, string?> Quiet = new(StringComparer.Ordinal)
    {
        ["Kyberware:Bootstrap:Enabled"] = "false",
        ["Kyberware:Workers:Enabled"] = "false",
        ["Logging:LogLevel:Default"] = "None",
    };

    /// <summary>What a setting needs so that the service looks at its value.</summary>
    private static readonly Dictionary<string, Dictionary<string, string?>> Context = new(StringComparer.Ordinal)
    {
        ["Kyberware:Crypto:Keys:0:"] = KeyFor(SignatureAlgorithms.Ed25519),
        ["Kyberware:Workers:GeoIpUpdate:"] = new(StringComparer.Ordinal)
        {
            ["Kyberware:Workers:Enabled"] = "true",
            ["Kyberware:Workers:GeoIpUpdate:Enabled"] = "true",
            ["Kyberware:Workers:GeoIpUpdate:DownloadUrl"] = "https://example.com/geoip.mmdb",
            ["Kyberware:Workers:GeoIpUpdate:DatabasePath"] = Path.Combine(AppContext.BaseDirectory, "geoip.mmdb"),
        },
    };

    private static readonly JsonObject Contract = SettingsInterface.Build([]);

    [Theory]
    [InlineData(Edge)]
    [InlineData(Control)]
    public void AService_StartsWithItsNecessarySettings_AndNotWithoutOne(string service)
    {
        Assert.Null(RefusalOf(service, []));

        foreach (string key in SettingsInterface.Necessary[service])
        {
            string? refusal = RefusalOf(service, new(StringComparer.Ordinal) { [key] = string.Empty });

            Assert.NotNull(refusal);
            Assert.Contains(key.Split(':')[^1], refusal, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(Edge)]
    [InlineData(Control)]
    public void AService_AcceptsWhatTheContractPermits(string service)
    {
        Dictionary<string, JsonObject> settings = SettingsOf(service);

        // One start for all settings, because a limit can depend on a different one: the smallest pool is not larger than the
        // largest one.
        Assert.Null(RefusalOf(service, Extremes(settings, "minimum", "exclusiveMinimum", "minLength")));
        Assert.Null(RefusalOf(service, Extremes(settings, "maximum", "exclusiveMaximum", "maxLength")));

        // A text without a rule can be each text.
        Assert.Null(RefusalOf(service, settings
            .Where(setting => (string)setting.Value["type"]! == "string" && !Has(setting.Value, "enum", "pattern", "format", "maxLength"))
            .Where(setting => !HaveAForm.Any(prefix => setting.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .ToDictionary(setting => setting.Key, _ => (string?)"a text of forty characters without a form", StringComparer.Ordinal)));

        // The first value of each list, then the second one of each, and so on.
        Dictionary<string, string[]> lists = settings.Where(setting => Has(setting.Value, "enum") || Has(setting.Value["items"], "enum"))
            .ToDictionary(
                setting => setting.Value["items"] is null ? setting.Key : setting.Key + ":0",
                setting => (setting.Value["enum"] ?? setting.Value["items"]!["enum"])!.AsArray().Select(value => (string)value!).ToArray(),
                StringComparer.Ordinal);

        for (int i = 0; i < lists.Values.Max(values => values.Length); i++)
        {
            Dictionary<string, string?> chosen = lists.Where(list => i < list.Value.Length).ToDictionary(list => list.Key, list => (string?)list.Value[i], StringComparer.Ordinal);
            Dictionary<string, string?> key = KeyFor(chosen.GetValueOrDefault("Kyberware:Crypto:Keys:0:Algorithm") ?? SignatureAlgorithms.Ed25519);

            // A post-quantum algorithm is off by default, and ClickHouse needs its connection string.
            key["Kyberware:Crypto:HybridPqEnabled"] = "true";
            key["ConnectionStrings:ClickHouse"] = "Host=127.0.0.1";

            Assert.Null(RefusalOf(service, Merge(key, chosen)));
        }
    }

    [Theory]
    [InlineData(Edge)]
    [InlineData(Control)]
    public void AService_RefusesWhatTheContractForbids(string service)
    {
        List<string> problems = [];

        foreach ((string key, JsonObject facts) in SettingsOf(service))
        {
            foreach (string value in Forbidden(facts))
            {
                Dictionary<string, string?> context = Context.Where(context => key.StartsWith(context.Key, StringComparison.Ordinal)).Select(context => context.Value).SingleOrDefault() ?? [];
                string? refusal = RefusalOf(service, Merge(context, new(StringComparer.Ordinal) { [key] = value }));

                if (refusal?.Contains(key.Split(':')[^1], StringComparison.OrdinalIgnoreCase) != true)
                {
                    problems.Add($"{service} {key} = '{value}': {refusal ?? "the service starts"}");
                }
            }

            if ((string)facts["type"]! is "integer" or "number" && !(Has(facts, "minimum", "exclusiveMinimum") && Has(facts, "maximum", "exclusiveMaximum")))
            {
                problems.Add($"{service} {key} is a number without a range. Give it one now: after a release, a range is a break.");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>The settings of a service in the contract, with their facts.</summary>
    private static Dictionary<string, JsonObject> SettingsOf(string service) => Contract["properties"]!.AsObject()
        .Where(setting => setting.Key.StartsWith(service + " ", StringComparison.Ordinal))
        .ToDictionary(setting => setting.Key[(service.Length + 1)..], setting => setting.Value!.AsObject(), StringComparer.Ordinal);

    private static bool Has(JsonNode? facts, params ReadOnlySpan<string> rules)
    {
        foreach (string rule in rules)
        {
            if (facts?[rule] is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Each setting that has one of these limits, with the value at the limit.</summary>
    private static Dictionary<string, string?> Extremes(Dictionary<string, JsonObject> settings, string limit, string outside, string length)
    {
        Dictionary<string, string?> values = new(StringComparer.Ordinal);

        foreach ((string key, JsonObject facts) in settings)
        {
            if (facts[outside] is { } excluded)
            {
                values.Add(key, Text((decimal)excluded + (outside == "exclusiveMinimum" ? Step(facts) : -Step(facts))));
            }
            else if (facts[limit] is { } value)
            {
                values.Add(key, Text((decimal)value));
            }
            else if (facts[length] is { } characters && !Has(facts, "pattern", "enum") && !HaveAForm.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                values.Add(key, new string('x', (int)characters));
            }
        }

        return values;
    }

    /// <summary>A value behind each limit.</summary>
    private static IEnumerable<string> Forbidden(JsonObject facts)
    {
        foreach ((string limit, int side) in (IEnumerable<(string, int)>)[("minimum", -1), ("maximum", 1), ("exclusiveMinimum", 0), ("exclusiveMaximum", 0)])
        {
            if (facts[limit] is { } value)
            {
                yield return Text((decimal)value + (side * Step(facts)));
            }
        }

        if ((int?)facts["minLength"] is { } least and > 0)
        {
            yield return new string('x', least - 1);
        }

        if ((int?)facts["maxLength"] is { } most)
        {
            yield return new string('x', most + 1);
        }

        if (Has(facts, "enum", "pattern", "format"))
        {
            yield return "not a value!";
        }
    }

    private static decimal Step(JsonObject facts) => (string)facts["type"]! == "integer" ? 1 : 0.01m;

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, string?> KeyFor(string algorithm) => new(StringComparer.Ordinal)
    {
        ["Kyberware:Crypto:Keys:0:Kid"] = "own",
        ["Kyberware:Crypto:Keys:0:Algorithm"] = algorithm,
        ["Kyberware:Crypto:Keys:0:Purpose"] = SigningKeyPurposes.Token,
        ["Kyberware:Crypto:Keys:0:PrivateKey"] = Convert.ToBase64String(SigningKeyFactory.Generate(algorithm, SigningKeyPurposes.Token, DateTimeOffset.UnixEpoch, null).PrivateKey),
    };

    private static Dictionary<string, string?> Merge(Dictionary<string, string?> one, Dictionary<string, string?> stronger) =>
        new(one.Where(setting => !stronger.ContainsKey(setting.Key)).Concat(stronger), StringComparer.Ordinal);

    /// <summary>Starts a service as it is shipped, with its necessary settings and with these ones.</summary>
    /// <returns>Why it does not start, or <see langword="null"/>.</returns>
    private static string? RefusalOf(string service, Dictionary<string, string?> settings)
    {
        Dictionary<string, string?> all = Merge(
            Merge(Quiet, SettingsInterface.Necessary[service].ToDictionary(key => key, key => ControlApiFactory.Settings[key], StringComparer.Ordinal)),
            settings);

        return service == Edge ? RefusalOf<EdgeOptions>(all) : RefusalOf<KyberwareControlOptions>(all);
    }

    private static string? RefusalOf<TService>(Dictionary<string, string?> settings)
        where TService : class
    {
        // The service runs on a thread of its own. A service that refuses a setting disposes its services, and the test host reads
        // one of them at the same moment. When the service is faster, the test hears only that this object is disposed, and not
        // the reason. With few processors, this is one start in ten, so the service then starts again.
        for (int attempt = 1; ; attempt++)
        {
            Exception? refusal = Start();

            if (refusal is not ObjectDisposedException || attempt == 20)
            {
                return refusal?.Message;
            }
        }

        Exception? Start()
        {
            using WebApplicationFactory<TService> shipped = new();
            using WebApplicationFactory<TService> service = shipped.WithWebHostBuilder(host =>
            {
                // Its own appsettings.json, and not the one for a developer.
                _ = host.UseContentRoot(RepositoryLayout.FolderOf<TService>()).UseEnvironment(Environments.Production);

                foreach ((string key, string? value) in settings.Where(setting => setting.Value is not null))
                {
                    _ = host.UseSetting(key, value);
                }
            });

            // A service checks its settings before it has a logger, or when it starts. Each refusal is one of these exceptions.
            return Record.Exception(() => service.Services);
        }
    }
}
