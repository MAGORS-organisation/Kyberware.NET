using System.Reflection;
using System.Text.Encodings.Web;

using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;

namespace Kyberware.ContractTests.Released;

/// <summary>
/// The stable interfaces of <c>docs/api-stability.md</c>: how the last release had them (<c>Contracts/released</c>), and how
/// this source tree has them.
/// </summary>
/// <remarks>
/// <c>version.txt</c> names the release that the folder belongs to. In the tree of <c>1.0.0-b2-dev</c>, it is
/// <c>1.0.0-b1</c>, and nobody changes the folder. The pull request that makes the release <c>1.0.0-b2</c> writes the folder again.
/// </remarks>
internal static class ReleasedContract
{
    /// <summary>Set it to 1 to write the files. The run then fails on purpose, so that nobody leaves it on in CI.</summary>
    internal const string UpdateVariable = "KYBERWARE_UPDATE_CONTRACT_BASELINE";

    private const string SettingsFile = "settings.json";

    private const string VersionFile = "version.txt";

    /// <summary>The folder of this source tree.</summary>
    internal static readonly string Folder = Path.Combine(RepositoryLayout.ContractsDirectory, "released");

    /// <summary>
    /// The folder that the comparison reads. In CI, it is the one from the tag of the last release
    /// (<c>.github/scripts/released-contract.sh</c>), because a pull request can change the other one together with the interfaces.
    /// </summary>
    internal static readonly string Base = Environment.GetEnvironmentVariable("KYBERWARE_RELEASED_CONTRACT") is { Length: > 0 } folder ? folder : Folder;

    /// <summary>The breaks since the last release that correct a vulnerability.</summary>
    internal static readonly string AcceptedBreaks = Path.Combine(RepositoryLayout.ContractsDirectory, "accepted-breaks.json");

    /// <summary>JSON for people: an apostrophe or an accent is not an escape sequence.</summary>
    internal static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonSerializerOptions Readable = new(Unescaped) { WriteIndented = true, NewLine = "\n" };

    /// <summary>Whether this run writes the files.</summary>
    internal static bool IsUpdate => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>The release that <see cref="Folder"/> belongs to.</summary>
    internal static string Version { get; } = VersionOf(Folder);

    /// <summary>The release that <see cref="Base"/> belongs to.</summary>
    internal static string BaseVersion { get; } = VersionOf(Base);

    /// <summary>The version of this source tree, for example <c>1.0.0-b2-dev</c>.</summary>
    internal static string PresentVersion { get; } = typeof(KyberwareControlOptions).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Whether this source tree is in work, or it is the one of a release.</summary>
    internal static bool IsInWork { get; } = PresentVersion.EndsWith("-dev", StringComparison.Ordinal);

    /// <summary>
    /// Whether the folder belongs to the release that this source tree becomes. Then it must have the present interfaces: before
    /// the first stable release, in the tree of <c>1.0.0-b1-dev</c>, and in the pull request that makes a release.
    /// </summary>
    internal static bool IsInPreparation { get; } = Version == PresentVersion.Replace("-dev", string.Empty, StringComparison.Ordinal);

    /// <summary>Whether there is a release to compare with.</summary>
    internal static bool HasBase { get; } = !IsInPreparation || Base != Folder;

    /// <summary>The present interfaces, each as the file that a release keeps.</summary>
    /// <param name="served">The OpenAPI document that the control plane serves.</param>
    internal static SortedDictionary<string, JsonObject> Present(JsonObject served)
    {
        // Before the first stable release, nobody promised a key that a manual does not mention anymore.
        bool isFree = IsInPreparation && IsInWork;
        SortedDictionary<string, JsonObject> files = new(StringComparer.Ordinal)
        {
            ["openapi.json"] = WithoutServers(served),
            ["edge.json"] = EdgeNodeInterface.Build(),
            [SettingsFile] = SettingsInterface.Build(isFree ? [] : Read(Path.Combine(Folder, SettingsFile))["properties"]!.AsObject().Select(setting => setting.Key)),
        };

        foreach (string path in Directory.EnumerateFiles(RepositoryLayout.ContractsDirectory, "*.schema.json"))
        {
            files.Add(Path.GetFileName(path), Read(path));
        }

        return files;
    }

    /// <summary>The address of the server is a fact of the installation.</summary>
    internal static JsonObject WithoutServers(JsonObject document)
    {
        JsonObject copy = document.DeepClone().AsObject();
        _ = copy.Remove("servers");

        return copy;
    }

    /// <summary>The files of a release.</summary>
    /// <param name="folder"><see cref="Folder"/> or <see cref="Base"/>.</param>
    internal static SortedDictionary<string, JsonObject> Released(string folder) =>
        new(Directory.EnumerateFiles(folder, "*.json").ToDictionary(path => Path.GetFileName(path), Read), StringComparer.Ordinal);

    /// <summary>Each difference between the last release and this source tree.</summary>
    internal static IReadOnlyList<ContractChange> Changes(SortedDictionary<string, JsonObject> released, SortedDictionary<string, JsonObject> present)
    {
        List<ContractChange> changes = [];

        foreach ((string file, JsonObject was) in released)
        {
            if (!present.TryGetValue(file, out JsonObject? now))
            {
                changes.Add(new ContractChange(true, file, "it is removed.", NameOf(file)));
                continue;
            }

            changes.AddRange(file switch
            {
                "openapi.json" => OpenApiComparison.Compare(was, now, KyberwareRoles.All),
                "edge.json" => OpenApiComparison.Compare(was, now, []).Select(change => change with { Where = "edge node " + change.Where }),
                SettingsFile => Schemas(file, was, now, Flow.Setting).Select(OfASetting),
                "routing-rules.schema.json" => Schemas(file, was, now, Flow.Request),
                _ => Schemas(file, was, now, Flow.Answer),
            });
        }

        changes.AddRange(present.Keys.Except(released.Keys, StringComparer.Ordinal).Select(file => new ContractChange(false, file, "it is new.", NameOf(file))));

        return changes;
    }

    /// <summary>Writes the folder of the release that this source tree becomes.</summary>
    /// <param name="present">The present interfaces.</param>
    internal static void Write(SortedDictionary<string, JsonObject> present)
    {
        foreach (string path in Directory.EnumerateFiles(Folder, "*.json"))
        {
            File.Delete(path);
        }

        foreach ((string file, JsonObject content) in present)
        {
            File.WriteAllText(Path.Combine(Folder, file), Text(content));
        }

        File.WriteAllText(Path.Combine(Folder, VersionFile), PresentVersion.Replace("-dev", string.Empty, StringComparison.Ordinal) + "\n");
    }

    /// <summary>A document as it is committed.</summary>
    /// <param name="content">The document.</param>
    internal static string Text(JsonObject content) => content.ToJsonString(Readable) + "\n";

    private static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private static string VersionOf(string folder) => File.ReadAllText(Path.Combine(folder, VersionFile)).Trim();

    /// <summary>The event type of a webhook schema, for example <c>link.created</c>.</summary>
    private static string NameOf(string file) => file.Replace(".schema.json", string.Empty, StringComparison.Ordinal).Replace("webhook.", string.Empty, StringComparison.Ordinal);

    /// <summary>The place is the setting, for example <c>helm ingress.host</c>. A person who reads the changelog knows only its name.</summary>
    private static ContractChange OfASetting(ContractChange change) =>
        change with { Where = change.Where.Replace(SettingsFile + ".", string.Empty, StringComparison.Ordinal), Name = change.Name[(change.Name.LastIndexOf(' ') + 1)..] };

    private static List<ContractChange> Schemas(string file, JsonObject was, JsonObject now, Flow flow)
    {
        List<ContractChange> changes = [];
        new SchemaComparison(was, now, changes).Compare(file, NameOf(file), was, now, flow);

        return changes;
    }
}
