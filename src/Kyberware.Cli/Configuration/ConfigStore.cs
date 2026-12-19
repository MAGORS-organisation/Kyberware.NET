using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Configuration;

/// <summary>
/// Reads and writes <c>config.json</c> in <see cref="CliEnvironment.ConfigDirectory"/>. The file holds
/// profiles and settings only; credentials never go into it.
/// </summary>
internal sealed class ConfigStore
{
    /// <summary>The name of the configuration file.</summary>
    public const string FileName = "config.json";

    private const string CorruptHint =
        "Fix the file or delete it, then sign in again with `kyberware login`.";

    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        PropertyNameCaseInsensitive = false,
        // The file is edited by hand now and then; be forgiving about comments and trailing commas.
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 16,
    };

    /// <summary>The same leniency for <see cref="JsonDocument"/>, used to explain a file the serializer refused.</summary>
    private static readonly JsonDocumentOptions s_documentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 16,
    };

    /// <summary>Creates the store for the configuration directory of an environment.</summary>
    /// <param name="environment">The environment that names the configuration directory.</param>
    public ConfigStore(CliEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        DirectoryPath = environment.ConfigDirectory;
        FilePath = Path.Combine(DirectoryPath, FileName);
    }

    /// <summary>The configuration directory.</summary>
    public string DirectoryPath { get; }

    /// <summary>The full path of <c>config.json</c>.</summary>
    public string FilePath { get; }

    /// <summary>Reads the configuration.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The configuration; an empty one when the file does not exist.</returns>
    /// <exception cref="CliException">
    /// The file cannot be read or is not a valid configuration (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public async Task<CliConfig> LoadAsync(CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(FilePath, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new CliConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(
                $"Cannot read the configuration file {FilePath}: {ex.Message}",
                ExitCodes.Usage,
                "Check that the file is readable by you.",
                ex);
        }

        // An editor may have saved the file with a UTF-8 byte order mark, which the JSON reader refuses.
        ReadOnlyMemory<byte> json = content.AsMemory();
        if (json.Span.StartsWith(Utf8ByteOrderMark))
        {
            json = json[Utf8ByteOrderMark.Length..];
        }

        if (IsBlank(json.Span))
        {
            return new CliConfig();
        }

        CliConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<CliConfig>(json.Span, s_options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // The serializer's own message names internal .NET types; explain in the terms of the file.
            throw Corrupt(DescribeInvalid(json, ex as JsonException), ex);
        }

        if (config is null)
        {
            throw Corrupt("The file holds no JSON object.", null);
        }

        // A name is also a file name and a keyring account, so a name edited in by hand that breaks the
        // rule is reported here, in the terms of the file, rather than by whichever command meets it.
        if (string.IsNullOrWhiteSpace(config.CurrentProfile))
        {
            config.CurrentProfile = null;
        }
        else if (!ProfileNames.IsValid(config.CurrentProfile))
        {
            throw Corrupt($"current_profile names {Quote(config.CurrentProfile)}, which is not a valid profile name. {ProfileNames.Rule}", null);
        }

        foreach (KeyValuePair<string, ProfileSettings> profile in config.Profiles)
        {
            if (!ProfileNames.IsValid(profile.Key))
            {
                throw Corrupt($"The profile name {Quote(profile.Key)} is not valid. {ProfileNames.Rule}", null);
            }

            if (profile.Value is null || string.IsNullOrWhiteSpace(profile.Value.Server))
            {
                throw Corrupt($"The profile {Quote(profile.Key)} has no server.", null);
            }
        }

        return config;
    }

    /// <summary>A name from the file in quotes, unless it looks like an API key pasted into the wrong place.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The quoted name, or a quoted placeholder.</returns>
    private static string Quote(string name) =>
        ApiKeyShape.LooksLikeKey(name) ? "'[redacted]'" : "'" + name + "'";

    /// <summary>
    /// Writes the configuration atomically (a temporary file moved over the old one). On Unix the
    /// file gets mode <c>0600</c> and a newly created directory mode <c>0700</c>.
    /// </summary>
    /// <param name="config">The configuration to write.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the file is in place.</returns>
    /// <exception cref="CliException">The file cannot be written (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public async Task SaveAsync(CliConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(config, s_options);
        byte[] content = new byte[json.Length + 1];
        json.CopyTo(content, 0);
        content[^1] = (byte)'\n';

        try
        {
            PrivateFiles.CreateDirectory(DirectoryPath, restrictExisting: false);
            await PrivateFiles.WriteAtomicAsync(FilePath, content, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(
                $"Cannot write the configuration file {FilePath}: {ex.Message}",
                ExitCodes.Usage,
                "Check that the configuration directory is writable by you, or set KYBERWARE_CONFIG_DIR.",
                ex);
        }
    }

    private static ReadOnlySpan<byte> Utf8ByteOrderMark => [0xEF, 0xBB, 0xBF];

    private static bool IsBlank(ReadOnlySpan<byte> content)
    {
        foreach (byte b in content)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Explains why the file is not a configuration, in the terms of the file: where the JSON is
    /// malformed, which profile lacks its server, or where a value has the wrong type.
    /// </summary>
    /// <param name="json">The content of the file.</param>
    /// <param name="error">The serializer's failure, or <see langword="null"/>; only its position is used.</param>
    /// <returns>A sentence.</returns>
    private static string DescribeInvalid(ReadOnlyMemory<byte> json, JsonException? error)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, s_documentOptions);
            if (FindLayoutProblem(document.RootElement) is { } problem)
            {
                return problem;
            }
        }
        catch (JsonException malformed)
        {
            return "The JSON is malformed" + Position(malformed) + ".";
        }

        string where = error?.Path is { Length: > 0 } path ? " at " + ApiKeyShape.RedactKeys(path) : string.Empty;
        return "A value" + where + " does not have the expected type" + Position(error) + ".";
    }

    /// <summary>Finds a part of the document that does not have the layout of a configuration.</summary>
    /// <param name="root">The document.</param>
    /// <returns>A sentence about the first problem, or <see langword="null"/> when none is found.</returns>
    private static string? FindLayoutProblem(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return "The file holds no JSON object.";
        }

        if (!root.TryGetProperty("profiles", out JsonElement profiles) || profiles.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (profiles.ValueKind != JsonValueKind.Object)
        {
            return "\"profiles\" is not a JSON object.";
        }

        foreach (JsonProperty profile in profiles.EnumerateObject())
        {
            if (profile.Value.ValueKind == JsonValueKind.Null)
            {
                return $"The profile {Quote(profile.Name)} has no server.";
            }

            if (profile.Value.ValueKind != JsonValueKind.Object)
            {
                return $"The profile {Quote(profile.Name)} is not a JSON object.";
            }

            if (!profile.Value.TryGetProperty("server", out JsonElement server)
                || server.ValueKind == JsonValueKind.Null
                || (server.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(server.GetString())))
            {
                return $"The profile {Quote(profile.Name)} has no server.";
            }

            if (server.ValueKind != JsonValueKind.String)
            {
                return $"The server of profile {Quote(profile.Name)} is not a text value.";
            }
        }

        return null;
    }

    /// <summary>" at line L, position P" for a JSON failure that knows where it happened.</summary>
    /// <param name="error">The failure, or <see langword="null"/>.</param>
    /// <returns>The phrase, or an empty string.</returns>
    private static string Position(JsonException? error) =>
        error?.LineNumber is long line
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" at line {line + 1}, position {(error.BytePositionInLine ?? 0) + 1}")
            : string.Empty;

    private CliException Corrupt(string reason, Exception? cause) =>
        new($"The configuration file {FilePath} is not valid: {reason}", ExitCodes.Usage, CorruptHint, cause);
}
