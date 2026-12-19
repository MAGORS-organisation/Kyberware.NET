using System.Text.Json.Serialization;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// The contents of <c>config.json</c>: the current profile and every named profile. It holds no
/// credential; credentials live in an <see cref="Kyberware.Cli.Credentials.ICredentialStore"/>.
/// </summary>
internal sealed class CliConfig
{
    /// <summary>The profile used when neither <c>--profile</c> nor <c>KYBERWARE_PROFILE</c> names one.</summary>
    [JsonPropertyName("current_profile")]
    public string? CurrentProfile { get; set; }

    /// <summary>The profiles by name, in ordinal order.</summary>
    [JsonPropertyName("profiles")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public SortedDictionary<string, ProfileSettings> Profiles { get; } = new(StringComparer.Ordinal);
}
