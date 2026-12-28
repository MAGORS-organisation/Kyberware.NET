using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.ContractTests.Released;

/// <summary>What the contract says about a setting that a later release changes. The files and the keys here are invented.</summary>
public sealed class SettingsInterfaceTests
{
    private const string Compose =
        """
        services:
          kyberware-edge:
            environment:
              Kyberware__Edge__SupportUrl: ${KYBERWARE_SUPPORT_URL:-}
              Kyberware__Edge__Name: ${KYBERWARE_NAME:?Set KYBERWARE_NAME}
        """;

    private static readonly RenamedSetting HelpUrl = new("Kyberware:Edge:SupportUrl", "Kyberware:Edge:HelpUrl", string.Empty, StillWorks: true);

    [Fact]
    public void ANewNameOfAKey_IsNoNewMeaningOfItsVariable()
    {
        JsonObject was = Of(Compose, "KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n");
        JsonObject now = Of(Compose.Replace("SupportUrl", "HelpUrl", StringComparison.Ordinal), "KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n", HelpUrl);

        List<ContractChange> changes = Changes(was, now);

        Assert.All(changes, change => Assert.False(change.IsBreaking, change.ToString()));
        Assert.Equal(
            ["Kyberware:Edge:SupportUrl it is deprecated.", "Kyberware:Edge:HelpUrl it is new."],
            changes.Select(change => $"{change.Name[(change.Name.IndexOf(' ', StringComparison.Ordinal) + 1)..]} {change.What}"));
    }

    [Theory]
    [InlineData("${KYBERWARE_SUPPORT_URL:-}", "${KYBERWARE_SUPPORT_URL:?Set it}", "KYBERWARE_SUPPORT_URL", "it is required now.")]
    [InlineData("${KYBERWARE_SUPPORT_URL:-}", "${KYBERWARE_SUPPORT_URL?Set it}", "KYBERWARE_SUPPORT_URL", "it is required now.")]
    [InlineData("${KYBERWARE_SUPPORT_URL:-}", "${KYBERWARE_SUPPORT_URL:-}${KYBERWARE_SECOND:?Set it}", "KYBERWARE_SECOND", "it is new and required.")]
    public void AVariableThatIsNecessaryNow_IsABreak(string use, string later, string name, string what)
    {
        const string example = "KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n";
        JsonObject was = Of(Compose, example);
        JsonObject now = Of(Compose.Replace(use, later, StringComparison.Ordinal), later.Contains("SECOND", StringComparison.Ordinal) ? example + "KYBERWARE_SECOND=\n" : example);

        ContractChange change = Assert.Single(Changes(was, now));

        Assert.Equal((true, name, what), (change.IsBreaking, change.Name, change.What));
    }

    [Theory]
    [InlineData("SupportUrl: ${KYBERWARE_HELP_URL:-${KYBERWARE_SUPPORT_URL:-}}", false)]
    [InlineData("HelpUrl: ${KYBERWARE_HELP_URL:-}\n      Kyberware__Edge__SupportUrl: ${KYBERWARE_SUPPORT_URL:-}", true)]
    public void AVariableWithANewName_IsDeprecated(string later, bool hasNewKey)
    {
        JsonObject was = Of(Compose, "KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n");
        JsonObject now = Of(
            Compose.Replace("SupportUrl: ${KYBERWARE_SUPPORT_URL:-}", later, StringComparison.Ordinal),
            "KYBERWARE_HELP_URL=\n# KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n",
            hasNewKey ? [HelpUrl] : []);

        List<ContractChange> changes = Changes(was, now);

        Assert.All(changes, change => Assert.False(change.IsBreaking, change.ToString()));
        Assert.Contains(changes, change => change is { Name: "KYBERWARE_SUPPORT_URL", What: "it is deprecated." });
        Assert.Contains(changes, change => change is { Name: "KYBERWARE_HELP_URL", What: "it is new." });
    }

    [Fact]
    public void AVariableThatIsGone_IsABreak()
    {
        ContractChange change = Assert.Single(
            Changes(Of(Compose, "KYBERWARE_SUPPORT_URL=\nKYBERWARE_NAME=\n"), Of(Compose, "KYBERWARE_NAME=\n")),
            change => change.IsBreaking);

        Assert.Equal("KYBERWARE_SUPPORT_URL", change.Name);
    }

    [Fact]
    public void TheKeysOfTheChart_HaveTheValuesThatTheyComeFrom()
    {
        const string configMap =
            """
              name: {{ include "kyberware.edge.fullname" . }}
              {{- include "kyberware.sharedEnv" . }}
              {{- include "kyberware.env" (dict "key" "Kyberware:Edge:Name" "value" .Values.edge.name) }}
              {{- range $i, $ip := .Values.edge.proxies }}
              {{- include "kyberware.env" (dict "key" (printf "Kyberware:Edge:Proxies:%d" $i) "value" $ip) }}
              {{- end }}
              {{- include "kyberware.env" (dict "key" "Kyberware:Edge:Path" "value" (include "kyberware.path" .)) }}
              {{- if .Values.update.enabled }}
              {{- include "kyberware.env" (dict "key" "Kyberware:Edge:Update" "value" true) }}
              {{- end }}
            ---
              name: {{ include "kyberware.control.fullname" . }}
              {{- include "kyberware.env" (dict "key" "Kyberware:Edge:Name" "value" "fixed") }}
              {{- include "kyberware.envMap" (dict "map" .Values.control.extra) }}
            """;
        const string helpers =
            """
            {{- define "kyberware.sharedEnv" -}}
            {{- include "kyberware.env" (dict "key" "Kyberware:Url" "value" .Values.shared.url) -}}
            {{- end -}}
            {{- define "kyberware.path" -}}
            {{- $folder := .Values.edge.folder -}}
            {{- printf "%s/%s" $folder.path (required "a file is required" .Values.edge.file) -}}
            {{- end -}}
            """;

        Assert.Equal(
            [
                "kyberware-edge Kyberware:Url: shared.url",
                "kyberware-edge Kyberware:Edge:Name: edge.name",
                "kyberware-edge Kyberware:Edge:Proxies:0: edge.proxies",
                "kyberware-edge Kyberware:Edge:Path: edge.folder.path, edge.file",
                "kyberware-edge Kyberware:Edge:Update: update.enabled",
                "kyberware-control Kyberware:Edge:Name: `fixed`",
                "kyberware-control *: control.extra",
            ],
            SettingsInterface.KeysOfTheChart(configMap.ReplaceLineEndings("\n"), helpers.ReplaceLineEndings("\n"))
                .Select(key => $"{key.Service} {key.Name}: {(key.Text is null ? string.Join(", ", key.Values) : $"`{key.Text}`")}"));
    }

    [Theory]
    [InlineData("""{{- include "kyberware.env" (dict "value" .Values.a "key" "Kyberware:A") }}""")]
    [InlineData("""{{- include "kyberware.env" (dict "key" "Kyberware:A" "value" $unknown) }}""")]
    public void AnUnknownFormOfATemplate_IsAnError(string line) =>
        _ = Assert.Throws<NotSupportedException>(() => SettingsInterface.KeysOfTheChart("""{{ include "kyberware.edge.fullname" . }}""" + "\n" + line, string.Empty).ToList());

    /// <summary>The contract of the variables. The service reads the old key, or both when the key has a new name.</summary>
    private static JsonObject Of(string compose, string example, params RenamedSetting[] renamed)
    {
        Dictionary<string, JsonObject> keys = new(StringComparer.Ordinal)
        {
            ["Kyberware:Edge:Name"] = new JsonObject { ["type"] = "string" },
            ["Kyberware:Edge:SupportUrl"] = new JsonObject { ["type"] = "string" },
        };

        foreach (RenamedSetting setting in renamed)
        {
            keys[setting.New] = new JsonObject { ["type"] = "string" };
            keys[setting.Old]["deprecated"] = true;
        }

        Dictionary<string, SettingsInterface.ServiceKeys> services = new(StringComparer.Ordinal) { ["kyberware-edge"] = new(keys, renamed) };

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(SettingsInterface.Variables(compose, example, services).Select(variable => KeyValuePair.Create<string, JsonNode?>(variable.Name, variable.Facts))),
            ["required"] = new JsonArray([.. SettingsInterface.NecessaryVariables(compose).Select(name => (JsonNode)name)]),
        };
    }

    private static List<ContractChange> Changes(JsonObject was, JsonObject now)
    {
        List<ContractChange> changes = [];
        new SchemaComparison(was, now, changes).Compare("settings", "settings", was, now, Flow.Setting);

        return changes;
    }
}
