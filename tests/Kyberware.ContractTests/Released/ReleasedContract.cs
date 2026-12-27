using System.Text.Encodings.Web;

namespace Kyberware.ContractTests.Released;

/// <summary>The files with the stable interfaces of <c>docs/api-stability.md</c>.</summary>
internal static class ReleasedContract
{
    /// <summary>Set it to 1 to write the files. The run then fails on purpose, so that nobody leaves it on in CI.</summary>
    internal const string UpdateVariable = "KYBERWARE_UPDATE_CONTRACT_BASELINE";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether this run writes the files.</summary>
    internal static bool IsUpdate => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>The address of the server is a fact of the installation.</summary>
    internal static JsonObject WithoutServers(JsonObject document)
    {
        JsonObject copy = document.DeepClone().AsObject();
        _ = copy.Remove("servers");

        return copy;
    }

    /// <summary>A document as it is committed.</summary>
    internal static string Text(JsonObject content) => content.ToJsonString(Readable) + "\n";
}
