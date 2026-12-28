using System.Text.RegularExpressions;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Kyberware.ContractTests.Released;

/// <summary>The files that an operator edits agree with each other, and none of them has an old name of a setting.</summary>
public sealed partial class ShippedNamesTests
{
    private static readonly RenamedSetting[] OldNames = [.. RenamedControlSettings.All, .. RenamedEdgeSettings.All];

    /// <summary>
    /// The variables whose value in the example file is not the default of Docker Compose: a new installation gives each service
    /// a database role of its own, and an old <c>.env</c> without these variables continues with one role.
    /// </summary>
    private static readonly string[] OnlyForANewInstallation = ["KYBERWARE_CONTROL_DB_USER", "KYBERWARE_EDGE_DB_USER"];

    [Fact]
    public void EachVariableOfDockerCompose_IsInTheExampleFile_WithTheSameDefault()
    {
        Dictionary<string, string> example = Example().Matches(RepositoryLayout.Read("deploy/.env.example"))
            .ToDictionary(line => line.Groups[1].Value, line => line.Groups[2].Value, StringComparer.Ordinal);

        string[] problems =
        [
            .. from Match line in Line().Matches(RepositoryLayout.Read("deploy/docker-compose.yml"))
               // The old name of a setting only reaches the service so that the service can refuse it.
               where !OldNames.Any(setting => line.Value.Contains(AsVariable(setting.Old), StringComparison.Ordinal))
               from Match use in Use().Matches(line.Value)
               let name = use.Groups["name"].Value
               where !example.TryGetValue(name, out string? value)
                   || (use.Groups["default"] is { Success: true } standard && standard.Value != value && !OnlyForANewInstallation.Contains(name))
               select $"{name}: {line.Value.Trim()}",
        ];

        Assert.Empty(problems);
    }

    /// <summary>
    /// The chart has each limit of the key that a value sets. Then <c>helm upgrade</c> refuses a wrong value, and not the pod. After
    /// a release, a limit that the chart does not have yet is a break.
    /// </summary>
    [Fact]
    public void AValueOfTheChart_HasTheLimitsOfTheKeyThatItSets()
    {
        string[] problems =
        [
            .. from value in SettingsInterface.Build([])["properties"]!.AsObject()
               where value.Key.StartsWith("helm ", StringComparison.Ordinal)
               from key in value.Value!["properties"]?.AsObject() ?? []
               from limit in (string[])["minimum", "maximum", "maxLength"]
               let service = Number(key.Value![limit])
               let chart = Number(value.Value![limit])
               where service is not null && (chart is null || (limit == "minimum" ? chart < service : chart > service))
               select $"{value.Key}: `{limit}` is {chart?.ToString(CultureInfo.InvariantCulture) ?? "absent"}, and {key.Key} has {service}.",
        ];

        Assert.Empty(problems);

        static decimal? Number(JsonNode? limit) => limit is null ? null : decimal.Parse(limit.ToString(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public void NoShippedFile_UsesAnOldName()
    {
        string[] files =
        [
            "src/Kyberware.Control/appsettings.json", "src/Kyberware.Control/appsettings.Development.json",
            "src/Kyberware.Edge/appsettings.json", "src/Kyberware.Edge/appsettings.Development.json",
            "deploy/.env.example", "deploy/docker-compose.dev.yml", "deploy/helm/kyberware/values.yaml",
            "deploy/helm/kyberware/values-production.yaml", "README.md", "docs/cli.md",
        ];
        string[] names =
        [
            .. OldNames.SelectMany(setting => (string[])[setting.Old, AsVariable(setting.Old), $"\"{setting.Old.Split(':')[^1]}\""]),
            "KYBERWARE_ALLOW_TENANT_SELF_SERVICE", "allowTenantSelfService",
        ];

        Assert.Empty(
            from file in files
            let text = RepositoryLayout.Read(file)
            from name in names
            where text.Contains(name, StringComparison.Ordinal)
            select $"{file}: {name}");
    }

    [Fact]
    public void AServiceWithAnOldName_DoesNotStart_AndNamesTheNewOne()
    {
        AssertRefused<KyberwareControlOptions>(RenamedControlSettings.All);
        AssertRefused<EdgeOptions>(RenamedEdgeSettings.All);
    }

    private static void AssertRefused<TService>(IReadOnlyList<RenamedSetting> settings)
        where TService : class
    {
        foreach (RenamedSetting setting in settings.Where(setting => !setting.StillWorks))
        {
            using WebApplicationFactory<TService> shipped = new();
            using WebApplicationFactory<TService> service = shipped.WithWebHostBuilder(host =>
                host.UseContentRoot(AppContext.BaseDirectory).UseSetting(setting.Old, "not the default"));

            InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => service.Services);

            Assert.StartsWith($"{setting.Old} has a new name since 1.0.0-b1: {setting.New}.", refusal.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The key as the name of an environment variable.</summary>
    private static string AsVariable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    [GeneratedRegex("^(?:# )?([A-Z][A-Z0-9_]+)=(.*)$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Example();

    /// <summary>A line that is not a comment and uses a variable.</summary>
    [GeneratedRegex("^(?! *#).*[$][{].*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Line();

    [GeneratedRegex("[$][{](?<name>[A-Z][A-Z0-9_]+)(?::-(?<default>[^{}$]*)[}])?", RegexOptions.CultureInvariant)]
    private static partial Regex Use();
}
