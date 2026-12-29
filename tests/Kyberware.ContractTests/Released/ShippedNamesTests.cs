using System.Text.RegularExpressions;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;
using Kyberware.Persistence.Fast.Configuration;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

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

    /// <summary>
    /// The development stack builds its images. With the name of a release, Docker would take them for this release when the same
    /// computer gets an installation.
    /// </summary>
    [Fact]
    public void TheDevelopmentStack_GivesEachImageThatItBuildsANameOfItsOwn()
    {
        Assert.Equal(
            [
                "kyberware-edge KYBERWARE_EDGE_IMAGE kyberware-edge:dev",
                "kyberware-control KYBERWARE_CONTROL_IMAGE kyberware-control:dev",
                "migrate KYBERWARE_CONTROL_IMAGE kyberware-control:dev",
            ],
            Images("deploy/docker-compose.dev.yml").Select(image => $"{image.Service} {image.Variable} {image.Default}"));
        Assert.Equal(
            Images("deploy/docker-compose.yml").Select(image => (image.Service, image.Variable)),
            Images("deploy/docker-compose.dev.yml").Select(image => (image.Service, image.Variable)));

        static IEnumerable<(string Service, string Variable, string Default)> Images(string file) =>
            from Match image in Image().Matches(RepositoryLayout.Read(file))
            select (image.Groups["service"].Value, image.Groups["variable"].Value, image.Groups["default"].Value);
    }

    /// <summary>
    /// A busy or slow server can need more than a minute for the start of a service. Without this time, Docker Compose does not
    /// start Caddy, and Kubernetes starts the container again and again.
    /// </summary>
    [Fact]
    public void AServiceHasTwoMinutesForItsStart_WithDockerComposeAndWithHelm()
    {
        JsonObject settings = SettingsInterface.Build([])["properties"]!.AsObject();
        Dictionary<string, int> compose = StartPeriod().Matches(RepositoryLayout.Read("deploy/docker-compose.yml"))
            .ToDictionary(service => service.Groups["service"].Value, service => Number(service.Groups["seconds"].Value), StringComparer.Ordinal);

        foreach (string service in (string[])["edge", "control"])
        {
            Assert.Equal(120, compose[service]);
            Assert.Equal(120, Startup(service, "failureThreshold") * Startup(service, "periodSeconds"));
        }

        int Startup(string service, string value) => Number(settings[$"helm {service}.probes.startup.{value}"]!["default"]!.ToString());

        static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The schema of the chart permits each of these values. A value that no template reads has no effect, and nobody notices: the
    /// start-up probe then waited only one second for an answer, the default of Kubernetes.
    /// </summary>
    [Fact]
    public void EachTimeOfAProbe_ReachesThePod()
    {
        string[] unused =
        [
            .. from setting in SettingsInterface.Build([])["properties"]!.AsObject()
               let time = ProbeTime().Match(setting.Key)
               where time.Success
                   && !RepositoryLayout.Read($"deploy/helm/kyberware/templates/{time.Groups["service"].Value}-deployment.yaml")
                       .Contains($"{{{{ .Values.{time.Groups["value"].Value} }}}}", StringComparison.Ordinal)
               select setting.Key,
        ];

        Assert.Empty(unused);
    }

    /// <summary>
    /// Caddy writes a request into its log when a service does not answer: the address of the visitor, the query string, and each
    /// header, also one with a key. The workflow <c>security.yml</c> looks into the log of a real Caddy.
    /// </summary>
    [Fact]
    public void NoLogOfTheProxy_HasAKeyOrAnAddressOfAVisitor()
    {
        string[] lines =
        [
            "request>remote_ip delete",
            "request>client_ip delete",
            "request>uri regexp \"\\?.*\" \"\"",
            "request>headers delete",
        ];
        string[][] filters =
        [
            .. LogFilter().Matches(RepositoryLayout.Read("deploy/Caddyfile"))
                .Select(filter => filter.Value.Split('\n', StringSplitOptions.TrimEntries)),
        ];

        // The log of Caddy itself, and the access log that a comment shows.
        Assert.Equal(2, filters.Length);
        Assert.All([.. lines, "error regexp \"->\\S+\" \"->hidden:\""], line => Assert.Contains(line, filters[0]));
        Assert.All(lines, line => Assert.Contains($"#\t\t\t{line}", filters[1]));
    }

    /// <summary>
    /// The script tells the reader to run <c>./setup-dev.sh</c>. A file from Windows does not have the mode for this, so set it in
    /// the index: <c>git update-index --chmod=+x</c>. The umask of a clone can remove the right of the group and of all others.
    /// </summary>
    [Fact]
    public void TheSetupScript_CanStartDirectlyAfterAClone()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no mode of a file.");
        }
        else
        {
            UnixFileMode mode = File.GetUnixFileMode(Path.Combine(RepositoryLayout.Root, "deploy/setup-dev.sh"));
            Assert.True(mode.HasFlag(UnixFileMode.UserExecute), mode.ToString());
        }
    }

    [Fact]
    public void AServiceWithAnOldName_DoesNotStart_AndNamesTheNewOne()
    {
        AssertRefused<KyberwareControlOptions>(RenamedControlSettings.All);
        AssertRefused<EdgeOptions>(RenamedEdgeSettings.All);
    }

    /// <summary>
    /// With its default, an old name changes nothing, so the table must have the real default. With a wrong one, the value of an
    /// operator gets lost without a word, or a file with the default stops the service.
    /// </summary>
    [Fact]
    public void AnOldNameWithTheDefault_ChangesNothing()
    {
        JsonObject settings = SettingsInterface.Build([])["properties"]!.AsObject();

        AssertStarts<KyberwareControlOptions>("kyberware-control", RenamedControlSettings.All);
        AssertStarts<EdgeOptions>("kyberware-edge", RenamedEdgeSettings.All);

        void AssertStarts<TService>(string service, IReadOnlyList<RenamedSetting> table)
            where TService : class
        {
            foreach (RenamedSetting setting in table)
            {
                Assert.Equal(settings[$"{service} {setting.New}"]!["default"]!.ToString(), setting.Default);

                using WebApplicationFactory<TService> shipped = new();
                using WebApplicationFactory<TService> started = With(shipped, setting.Old, setting.Default);

                Assert.NotNull(started.Services);
            }
        }
    }

    /// <summary>No old name still works now. The first one that does needs this line, or nobody hears that it is deprecated.</summary>
    [Theory]
    [InlineData("src/Kyberware.Control/Program.cs")]
    [InlineData("src/Kyberware.Edge/Program.cs")]
    public void AService_WritesAWarningForEachOldNameInUse(string program)
    {
        string text = RepositoryLayout.Read(program);
        int read = text.IndexOf("oldNames = RenamedSettings.Apply(builder.Configuration, ", StringComparison.Ordinal);
        int written = text.IndexOf("RenamedSettings.Log(app.Logger, oldNames);", StringComparison.Ordinal);

        Assert.True(read > 0 && written > read);
    }

    private static void AssertRefused<TService>(IReadOnlyList<RenamedSetting> settings)
        where TService : class
    {
        foreach (RenamedSetting setting in settings.Where(setting => !setting.StillWorks))
        {
            using WebApplicationFactory<TService> shipped = new();
            using WebApplicationFactory<TService> service = With(shipped, setting.Old, "not the default");

            InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => service.Services);

            Assert.StartsWith($"{setting.Old} has a new name since 1.0.0-b1: {setting.New}.", refusal.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The service with one setting, and with what it needs to start.</summary>
    private static WebApplicationFactory<TService> With<TService>(WebApplicationFactory<TService> shipped, string key, string value)
        where TService : class =>
        shipped.WithWebHostBuilder(host =>
        {
            _ = host.UseContentRoot(RepositoryLayout.FolderOf<TService>()).UseEnvironment(Environments.Production);

            foreach ((string name, string? text) in ControlApiFactory.Settings)
            {
                _ = host.UseSetting(name, text);
            }

            _ = host.UseSetting(key, value);
        });

    /// <summary>The key as the name of an environment variable.</summary>
    private static string AsVariable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    [GeneratedRegex("^(?:# )?([A-Z][A-Z0-9_]+)=(.*)$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Example();

    /// <summary>A line that is not a comment and uses a variable.</summary>
    [GeneratedRegex("^(?! *#).*[$][{].*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Line();

    /// <summary>A service of a Compose file, and the variable that names its image, with its default.</summary>
    [GeneratedRegex(
        "^  (?<service>[a-z-]+):\n(?:(?!  [a-z]).*\n)*?    image: [$][{](?<variable>KYBERWARE_[A-Z]+_IMAGE):-(?<default>.+)[}]$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Image();

    /// <summary>A service of Kyberware in a Compose file, and the time in which a failed health check does not count.</summary>
    [GeneratedRegex(
        "^  kyberware-(?<service>[a-z]+):\n(?:(?!  [a-z]).*\n)*?      start_period: (?<seconds>[0-9]+)s$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex StartPeriod();

    /// <summary>The filter of a log in the Caddyfile.</summary>
    [GeneratedRegex("format filter {[^}]*}", RegexOptions.CultureInvariant)]
    private static partial Regex LogFilter();

    [GeneratedRegex("^helm (?<value>(?<service>edge|control)[.]probes[.][a-z]+[.][A-Za-z]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ProbeTime();

    [GeneratedRegex("[$][{](?<name>[A-Z][A-Z0-9_]+)(?::-(?<default>[^{}$]*)[}])?", RegexOptions.CultureInvariant)]
    private static partial Regex Use();
}
