using System.Text.RegularExpressions;

namespace Kyberware.ContractTests.Released;

/// <summary>From <c>1.0.0-b1</c>, a stable interface changes only by the rules of <c>docs/api-stability.md</c>.</summary>
[Collection(ControlApiTests.Name)]
public sealed partial class ReleasedContractTests(OpenApiDocumentFixture api)
{
    private const string Update =
        $"Run {ReleasedContract.UpdateVariable}=1 dotnet run --project tests/Kyberware.ContractTests -c Release, and look at the difference.";

    private static readonly string Document = Path.Combine(RepositoryLayout.Root, "src", "Kyberware.Control", "openapi", "kyberware-control.json");

    private static readonly string NothingToCompare = $"{ReleasedContract.Version} is not released, so its contract can still change.";

    /// <summary>The members of these keywords are names, and not keywords.</summary>
    private static readonly string[] Maps = ["paths", "schemas", "properties", "responses", "content", "headers", "$defs", "definitions"];

    private static SortedDictionary<string, JsonObject>? _present;

    /// <summary>The present interfaces. They start an edge node, so one copy is for all tests, and nobody changes it.</summary>
    private SortedDictionary<string, JsonObject> Present => _present ??= ReleasedContract.Present(api.Document);

    [Fact]
    public void TheCommittedDocument_IsTheServedOne()
    {
        string served = ReleasedContract.Text(ReleasedContract.WithoutServers(api.Document));

        if (ReleasedContract.IsUpdate)
        {
            File.WriteAllText(Document, served);
            Assert.Fail($"{Document} is written. Run the tests again without {ReleasedContract.UpdateVariable}.");
        }

        Assert.True(
            served == File.ReadAllText(Document).ReplaceLineEndings("\n"),
            $"The control plane serves a different OpenAPI document than openapi/kyberware-control.json has. {Update}");
    }

    [Fact]
    public void AContractInPreparation_IsThePresentOne()
    {
        if (ReleasedContract.IsUpdate && (ReleasedContract.IsInPreparation || !ReleasedContract.IsInWork))
        {
            if (!ReleasedContract.IsInPreparation)
            {
                // The folder still has the release before, so this is the last comparison with it on this computer.
                AssertNoBreak();
                AssertNamed();
            }

            ReleasedContract.Write(Present);
            Assert.Fail($"{ReleasedContract.Folder} is written. Run the tests again without {ReleasedContract.UpdateVariable}.");
        }

        Assert.SkipUnless(ReleasedContract.IsInPreparation, $"{ReleasedContract.Version} is released, so its contract is fixed.");

        SortedDictionary<string, JsonObject> prepared = ReleasedContract.Released(ReleasedContract.Folder);
        string[] different = [.. Present.Keys.Union(prepared.Keys).Where(file => !JsonNode.DeepEquals(Present.GetValueOrDefault(file), prepared.GetValueOrDefault(file)))];

        Assert.True(
            different.Length == 0,
            $"""
             Contracts/released is the contract of {ReleasedContract.Version}, but this source tree has other interfaces ({string.Join(", ", different)}).
             {Update}

             {string.Join(Environment.NewLine, ReleasedContract.Changes(prepared, Present))}
             """);
    }

    [Fact]
    public void NoChange_BreaksTheReleasedContract()
    {
        Assert.SkipUnless(ReleasedContract.HasBase, NothingToCompare);
        AssertNoBreak();
    }

    [Fact]
    public void EachCompatibleChange_IsNamedInTheChangelog()
    {
        Assert.SkipUnless(ReleasedContract.HasBase, NothingToCompare);
        AssertNamed();
    }

    [Fact]
    public void EachAcceptedBreak_CorrectsAVulnerability_AndIsNecessary()
    {
        Assert.SkipUnless(ReleasedContract.HasBase, NothingToCompare);

        // The tag of a release has the breaks since the release before. Its own contract already has them.
        Assert.SkipWhen(
            ReleasedContract.BaseVersion == ReleasedContract.PresentVersion,
            $"This is the release {ReleasedContract.PresentVersion} itself. Its pull request compared it with the release before.");

        string news = NewsSinceTheRelease();
        HashSet<string> breaks = [.. Changes().Where(change => change.IsBreaking).Select(change => change.ToString())];

        Assert.All(Accepted(), entry =>
        {
            Assert.True(breaks.Contains(entry.Change), $"Remove this entry of Contracts/accepted-breaks.json. {ReleasedContract.BaseVersion} has the same interface: {entry.Change}");
            Assert.Matches(Advisory(), entry.Advisory);
            Assert.Contains(entry.Advisory, news, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason));
        });
    }

    [Fact]
    public void TheFolderOfARelease_IsTheOneOfItsTag()
    {
        Assert.SkipWhen(ReleasedContract.Base == ReleasedContract.Folder, "Only CI has the folder of the tag.");
        Assert.SkipWhen(
            ReleasedContract.IsInPreparation && ReleasedContract.Version != ReleasedContract.BaseVersion,
            $"This source tree makes the release {ReleasedContract.Version}, so the folder is a new one.");

        SortedDictionary<string, JsonObject> tag = ReleasedContract.Released(ReleasedContract.Base);
        SortedDictionary<string, JsonObject> folder = ReleasedContract.Released(ReleasedContract.Folder);

        Assert.True(
            ReleasedContract.Version == ReleasedContract.BaseVersion && tag.Keys.SequenceEqual(folder.Keys) && tag.All(file => JsonNode.DeepEquals(file.Value, folder[file.Key])),
            $"""
             Contracts/released must be the contract of {ReleasedContract.BaseVersion}, the last release. Only the pull request of the next release changes it.
             Put it back with: git checkout v{ReleasedContract.BaseVersion} -- tests/Kyberware.ContractTests/Contracts/released
             """);
    }

    /// <summary>One change of each interface, on a copy: the start of what the comparison says about it, and the name for the changelog.</summary>
    [Theory]
    [InlineData("openapi.json", "components schemas LinkResponse properties short_url", null, true, "LinkResponse (answer).short_url: it is removed, or it has a new name.", "short_url")]
    [InlineData("openapi.json", "components schemas CreateLinkRequest properties color", """{"type":"string"}""", false, "CreateLinkRequest (request).color: it is new.", "color")]
    [InlineData("openapi.json", "components schemas CreateLinkRequest required", """["domain_id","slug"]""", true, "CreateLinkRequest (request).slug: it is required now.", "slug")]
    [InlineData("openapi.json", "paths /api/v1/links get x-minimum-role", "\"owner\"", true, "GET /api/v1/links: the necessary role is `owner`, before ", "GET /api/v1/links")]
    [InlineData("edge.json", "paths /{slug} get responses 410", null, true, "edge node GET /{slug} 410: the document does not have this answer anymore.", "410")]
    [InlineData("edge.json", "paths /{slug} get responses 302 headers Location schema properties dl_cid", null, true, "edge node GET /{slug} 302 Location.dl_cid: it is removed, or it has a new name.", "dl_cid")]
    [InlineData("webhook.link.created.schema.json", "properties data properties slug", null, true, "webhook.link.created.schema.json.data.slug: it is removed, or it has a new name.", "slug")]
    [InlineData("routing-rules.schema.json", "maxItems", "3", true, "routing-rules.schema.json: `maxItems` is 3, before ", "routing-rules")]
    [InlineData("settings.json", "properties|helm ingress.host", null, true, "helm ingress.host: it is removed, or it has a new name.", "ingress.host")]
    [InlineData("settings.json", "properties|KYBERWARE_KEY_ROTATION_DAYS|default", "\"never\"", false, "KYBERWARE_KEY_ROTATION_DAYS: the default is \"never\", before ", "KYBERWARE_KEY_ROTATION_DAYS")]
    [InlineData("settings.json", "properties|kyberware-edge Kyberware:Edge:Cache:L1Seconds", null, true, "kyberware-edge Kyberware:Edge:Cache:L1Seconds: it is removed, or it has a new name.", "Kyberware:Edge:Cache:L1Seconds")]
    public void AChangeOfEachInterface_IsFound(string file, string path, string? value, bool isBreaking, string message, string name)
    {
        SortedDictionary<string, JsonObject> changed = new(Present, StringComparer.Ordinal) { [file] = Present[file].DeepClone().AsObject() };
        string[] keys = path.Split(path.Contains('|', StringComparison.Ordinal) ? '|' : ' ');
        JsonObject parent = keys[..^1].Aggregate((JsonNode)changed[file], (node, key) => node[key]!).AsObject();

        if (value is null)
        {
            Assert.True(parent.Remove(keys[^1]));
        }
        else
        {
            parent[keys[^1]] = JsonNode.Parse(value);
        }

        ContractChange change = Assert.Single(ReleasedContract.Changes(Present, changed), change => change.ToString().StartsWith(message, StringComparison.Ordinal));

        Assert.Equal((isBreaking, name), (change.IsBreaking, change.Name));
    }

    [Theory]
    [InlineData("The new problem type is `remark-missing`.", "https://kyberware.net/problems/remark-missing", true)]
    [InlineData("The default of `Kyberware__RateLimits__ReadPerMinute` is `900`.", "Kyberware:RateLimits:ReadPerMinute", true)]
    [InlineData("The default of `Kyberware:RateLimits:ReadPerMinute` is `900`.", "Kyberware:RateLimits:ReadPerMinute", true)]
    [InlineData("`KYBERWARE_EDGE_REPLICAS=3` is the default now.", "KYBERWARE_EDGE_REPLICAS", true)]
    [InlineData("`KYBERWARE_EDGE_REPLICAS_MAX` is new.", "KYBERWARE_EDGE_REPLICAS", false)]
    [InlineData("A list of links is faster.", "GET /api/v1/links", false)]
    [InlineData("`links` is new.", "GET /api/v1/links", false)]
    [InlineData("KYBERWARE_EDGE_REPLICAS is new.", "KYBERWARE_EDGE_REPLICAS", false)]
    public void TheChangelog_CanWriteANameInSeveralForms(string news, string name, bool isNamed) => Assert.Equal(isNamed, IsNamed(news, name));

    /// <summary>
    /// Removes one part of the present contract at a time, one of each kind, and expects that the comparison sees it, in both
    /// directions. Without this test, a new kind of fact would have no guard.
    /// </summary>
    [Fact]
    public void EachKindOfFact_IsWatched()
    {
        List<string> missed = [];
        int kinds = 0;

        foreach ((string file, JsonObject content) in Present)
        {
            foreach (string[] path in Facts(content, []).GroupBy(KindOf).Select(kind => kind.First()))
            {
                JsonObject changed = content.DeepClone().AsObject();
                JsonNode parent = path[..^1].Aggregate((JsonNode)changed, (node, key) => node is JsonArray list ? list[int.Parse(key, CultureInfo.InvariantCulture)]! : node[key]!);

                if (parent is JsonArray array)
                {
                    array.RemoveAt(int.Parse(path[^1], CultureInfo.InvariantCulture));
                }
                else
                {
                    _ = parent.AsObject().Remove(path[^1]);
                }

                kinds++;

                if (!Sees(file, content, changed) || !Sees(file, changed, content))
                {
                    missed.Add($"{file} /{string.Join('/', path)}");
                }
            }
        }

        Assert.True(missed.Count == 0, "The comparison does not see these parts of the contract:" + Environment.NewLine + string.Join(Environment.NewLine, missed));
        Assert.True(kinds > 100, $"Only {kinds} kinds of facts were found.");
    }

    private static bool Sees(string file, JsonObject was, JsonObject now)
    {
        try
        {
            return ReleasedContract.Changes(new(StringComparer.Ordinal) { [file] = was }, new(StringComparer.Ordinal) { [file] = now }).Count > 0;
        }
        catch (Exception problem) when (problem is InvalidOperationException or NullReferenceException or KeyNotFoundException)
        {
            // Without this part, the document is not a document anymore, for example without the schema that a reference names.
            return true;
        }
    }

    /// <summary>The place of each fact.</summary>
    /// <param name="node">A part of a file.</param>
    /// <param name="path">Its place.</param>
    /// <param name="isMap">Whether its members are names. A name can be the same as a keyword for prose, for example a member <c>description</c>.</param>
    private static IEnumerable<string[]> Facts(JsonNode? node, string[] path, bool isMap = false) => node switch
    {
        JsonObject { Count: > 0 } members =>
            from member in members
            where isMap || !SchemaComparison.Prose.Contains(member.Key)
            where path.Length > 0 || member.Key is not ("info" or "openapi")
            from fact in Facts(member.Value, [.. path, member.Key], !isMap && Maps.Contains(member.Key))
            select fact,

        // An empty list, for example of credentials, says the same as no list.
        JsonArray items => items.SelectMany((item, index) => Facts(item, [.. path, index.ToString(CultureInfo.InvariantCulture)])),
        _ => [path],
    };

    /// <summary>The place without the names and the numbers: two places with the same keywords have the same kind of fact.</summary>
    private static string KindOf(string[] path)
    {
        List<string> kind = [];
        bool isName = false;

        foreach (string key in path)
        {
            bool isNameOrNumber = isName || int.TryParse(key, CultureInfo.InvariantCulture, out _);
            kind.Add(isNameOrNumber ? "*" : key);
            isName = !isNameOrNumber && Maps.Contains(key);
        }

        return string.Join('/', kind);
    }

    private void AssertNoBreak()
    {
        HashSet<string> accepted = [.. Accepted().Select(entry => entry.Change)];
        string[] breaks = [.. Changes().Where(change => change.IsBreaking).Select(change => change.ToString()).Where(change => !accepted.Contains(change))];

        Assert.True(
            breaks.Length == 0,
            $"""
             {breaks.Length} change(s) break the contract of {ReleasedContract.BaseVersion}. Keep the old interface and mark it as deprecated:
             docs/api-stability.md has the rules, and the section Contracts of CONTRIBUTING.md says how. Only the correction of a
             vulnerability can be in Contracts/accepted-breaks.json.

             {string.Join(Environment.NewLine, breaks)}
             """);
    }

    private void AssertNamed()
    {
        string news = NewsSinceTheRelease();
        string[] silent =
        [
            .. from change in Changes()
               where !change.IsBreaking && !IsNamed(news, change.Name)
               select $"`{change.Name}`  {change}",
        ];

        Assert.True(
            silent.Length == 0,
            $"""
             CHANGELOG.md does not name {silent.Length} change(s) since {ReleasedContract.BaseVersion}. Name each one in backticks:

             {string.Join(Environment.NewLine, silent)}
             """);
    }

    /// <summary>
    /// Whether the changelog has a name in backticks. It also writes a key as a variable of the environment
    /// (<c>Kyberware__X__Y</c>), a variable with its value (<c>KYBERWARE_X=1</c>), and only the last part of a problem type.
    /// </summary>
    private static bool IsNamed(string news, string name) =>
        ((string[])[name, name.Replace(":", "__", StringComparison.Ordinal), name.Replace(ProblemCodes.Base, string.Empty, StringComparison.Ordinal)])
            .Any(form => news.Contains($"`{form}`", StringComparison.Ordinal) || news.Contains($"`{form}=", StringComparison.Ordinal));

    private IReadOnlyList<ContractChange> Changes() =>
        ReleasedContract.Changes(ReleasedContract.Released(ReleasedContract.Base), Present);

    /// <summary>The sections of the changelog above the one of the release, on one line, because a name can be next to a line break.</summary>
    private static string NewsSinceTheRelease()
    {
        string changelog = RepositoryLayout.Read("CHANGELOG.md");
        int start = changelog.IndexOf("\n## [", StringComparison.Ordinal);
        int end = changelog.IndexOf($"\n## [{ReleasedContract.BaseVersion}]", StringComparison.Ordinal);

        Assert.True(
            end >= 0,
            $"""
             CHANGELOG.md has no section of {ReleasedContract.BaseVersion}, the release that Contracts/released/version.txt names.
             If this version was never released, write the version of the next release into the file.
             """);

        return WhiteSpace().Replace(changelog[start..end], " ");
    }

    private static List<AcceptedBreak> Accepted() =>
        JsonSerializer.Deserialize<List<AcceptedBreak>>(File.ReadAllText(ReleasedContract.AcceptedBreaks), JsonSerializerOptions.Web)!;

    [GeneratedRegex("^(GHSA(-[23456789cfghjmpqrvwx]{4}){3}|CVE-[0-9]{4}-[0-9]{4,})$", RegexOptions.CultureInvariant)]
    private static partial Regex Advisory();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteSpace();

    /// <summary>A break that corrects a vulnerability.</summary>
    /// <param name="Change">The text of the change in the message of the test.</param>
    /// <param name="Advisory">The number of the advisory, <c>GHSA-…</c> or <c>CVE-…</c>.</param>
    /// <param name="Reason">Why no compatible correction is possible.</param>
    private sealed record AcceptedBreak(string Change, string Advisory, string Reason);
}
