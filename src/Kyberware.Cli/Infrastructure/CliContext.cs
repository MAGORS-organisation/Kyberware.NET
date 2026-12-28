using System.CommandLine;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure.Editing;
using Kyberware.Cli.Output;

using Spectre.Console;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// What one command invocation works with: the parsed command line, the global options, the
/// output writer and consoles, the configuration file, the credential stores and the HTTP client.
/// Created by the command's action from the <see cref="CliServices"/> and the
/// <see cref="ParseResult"/>.
/// </summary>
/// <remarks>
/// <c>CliContext.Tokens.cs</c> creates the token source of a profile that signs in with single sign-on
/// (<see cref="CreateTokenSource"/>).
/// </remarks>
internal sealed partial class CliContext
{
    /// <summary>Style of the <c>--verbose</c> request lines.</summary>
    private static readonly Style VerboseStyle = new(decoration: Decoration.Dim);

    /// <summary>Opens standard output as a byte stream.</summary>
    private readonly Func<Stream> _standardOutputStream;

    /// <summary>Opens standard input as a byte stream.</summary>
    private readonly Func<Stream> _standardInputStream;

    /// <summary>Creates the external editor of an environment.</summary>
    private readonly Func<CliEnvironment, IExternalEditor> _editors;

    /// <summary>Creates the prompt that asks questions on a console.</summary>
    private readonly Func<IAnsiConsole, IUserPrompt> _prompts;

    /// <summary>Creates the token source of a single sign-on profile in tests; <see langword="null"/> in the process.</summary>
    private readonly Func<string, ProfileSettings, Uri, IAccessTokenSource?>? _tokenSources;

    /// <summary>Where the diagnostics of the API clients go instead of the terminal, or <see langword="null"/>.</summary>
    private DiagnosticRoute? _route;

    /// <summary>Creates the context of an invocation.</summary>
    /// <param name="services">The services of the process or the test.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <remarks>
    /// Never throws for a command line with parse errors: an option whose value could not be read
    /// counts as not given, so the parse errors themselves can still be reported through
    /// <see cref="Output"/>.
    /// </remarks>
    public CliContext(CliServices services, ParseResult parse)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(parse);

        Environment = services.Environment;
        Options = services.Options;
        Parse = parse;
        Input = services.Stdin;
        CredentialStores = services.CredentialStores;
        HttpClients = services.HttpClients;
        Clock = services.Clock;
        Delay = services.Delay;
        Interrupts = services.Interrupts;
        CreateTempDirectory = services.CreateTempDirectory;
        _standardOutputStream = services.StandardOutputStream;
        _standardInputStream = services.StandardInputStream;
        _editors = services.Editors;
        _prompts = services.Prompts;
        _tokenSources = services.TokenSources;
        KeyInput = services.KeyInput();
        Browser = services.Browsers(Environment);

        bool noColor = ValueOrDefault(parse, Options.NoColor);
        Stdout = ConsoleFactory.Create(
            services.Stdout,
            ColorPolicy.UseColors(Environment, noColor, Environment.IsOutputRedirected));
        Stderr = new StandardStream(
            ConsoleFactory.Create(services.Stderr, ColorPolicy.UseColors(Environment, noColor, Environment.IsErrorRedirected)),
            static _ => { });

        OutputFormat format = ValueOrDefault(parse, Options.Json)
            ? OutputFormat.Json
            : ValueOrDefault(parse, Options.Output) ?? OutputFormat.Table;
        Output = new OutputWriter(Stdout, Stderr, format, terminalCsv: !Environment.IsOutputRedirected);
        Charts = ChartGlyphs.For(Environment);
        Config = new ConfigStore(Environment);
        Prompt = services.Prompts(Stdout);

        Verbose = ValueOrDefault(parse, Options.Verbose);
        AssumeYes = ValueOrDefault(parse, Options.Yes);
        ProfileOverride = NullIfBlank(ValueOrDefault(parse, Options.Profile));
        ServerOverride = NullIfBlank(ValueOrDefault(parse, Options.Server));
    }

    /// <summary>The process environment.</summary>
    public CliEnvironment Environment { get; }

    /// <summary>Reads and writes <c>config.json</c>.</summary>
    public ConfigStore Config { get; }

    /// <summary>Writes data and status lines in the format chosen with <c>--output</c>.</summary>
    public IOutputWriter Output { get; }

    /// <summary>The console over standard output.</summary>
    public IAnsiConsole Stdout { get; }

    /// <summary>The characters the charts on standard output are drawn with (<see cref="ChartGlyphs.For"/>).</summary>
    public ChartGlyphs Charts { get; }

    /// <summary>
    /// The console over standard error. It leaves out a message that it cannot write, for example because the disk is full: the
    /// exit code still says how the command ended.
    /// </summary>
    public IAnsiConsole Stderr { get; }

    /// <summary>Standard input.</summary>
    public TextReader Input { get; }

    /// <summary>Asks the user questions; only used when <see cref="CliEnvironment.IsInteractive"/> is set.</summary>
    public IUserPrompt Prompt { get; }

    /// <summary>Reads single key presses without echo, for a command that reacts to keys while it runs.</summary>
    public IKeyInput KeyInput { get; }

    /// <summary>Opens an address in the user's browser, for single sign-on.</summary>
    public IBrowserLauncher Browser { get; }

    /// <summary>
    /// The kind of credential the last <see cref="ResolveProfileAsync"/> resolved;
    /// <see cref="Credentials.CredentialKind.None"/> before that.
    /// </summary>
    public CredentialKind CredentialKind { get; private set; }

    /// <summary>Returns the credential store for a profile's <c>credential_store</c> setting.</summary>
    public Func<string, ICredentialStore> CredentialStores { get; }

    /// <summary>Returns the shared HTTP client; never disposed by the caller.</summary>
    public Func<HttpClient> HttpClients { get; }

    /// <summary>The clock.</summary>
    public TimeProvider Clock { get; }

    /// <summary>The current instant, from <see cref="Clock"/>.</summary>
    public DateTimeOffset Now => Clock.GetUtcNow();

    /// <summary>The local time zone of <see cref="Clock"/>, used to show times and to read times without an offset.</summary>
    public TimeZoneInfo LocalTimeZone => Clock.LocalTimeZone;

    /// <summary>Waits, for example between two attempts of a request.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; }

    /// <summary>Decides what Ctrl+C does; held around an external editor run.</summary>
    public InterruptGate Interrupts { get; }

    /// <summary>Creates a new private temporary directory whose name starts with the given prefix and returns its path.</summary>
    public Func<string, string> CreateTempDirectory { get; }

    /// <summary>The parsed command line.</summary>
    public ParseResult Parse { get; }

    /// <summary>The global options of the command tree.</summary>
    public GlobalOptions Options { get; }

    /// <summary>Whether <c>--verbose</c> was given.</summary>
    public bool Verbose { get; }

    /// <summary>Whether <c>--yes</c> was given.</summary>
    public bool AssumeYes { get; }

    /// <summary>The value of <c>--profile</c>, or <see langword="null"/> when it was not given.</summary>
    public string? ProfileOverride { get; }

    /// <summary>The value of <c>--server</c>, or <see langword="null"/> when it was not given.</summary>
    public string? ServerOverride { get; }

    /// <summary>Whether the output is for a script (JSON, YAML or CSV) rather than a table for people.</summary>
    public bool IsMachineFormat => Output.Format != OutputFormat.Table;

    /// <summary>
    /// Opens standard output as a byte stream, for binary output and for a feed into a pipe or a file; the caller
    /// disposes it. A write after the reader of a pipe went away throws <see cref="IOException"/>.
    /// </summary>
    /// <returns>The stream.</returns>
    public Stream OpenStandardOutput() => _standardOutputStream();

    /// <summary>Opens standard input as a byte stream, for a <c>-</c> file argument; the caller disposes it.</summary>
    /// <returns>The stream.</returns>
    public Stream OpenStandardInput() => _standardInputStream();

    /// <summary>Creates the external editor configured by <c>KYBERWARE_EDITOR</c>, <c>VISUAL</c> or <c>EDITOR</c>.</summary>
    /// <returns>The editor.</returns>
    public IExternalEditor CreateEditor() => _editors(Environment);

    /// <summary>
    /// A prompt that asks its questions on another console than <see cref="Prompt"/>, such as <see cref="Stderr"/>,
    /// so standard output keeps only the document of a machine format.
    /// </summary>
    /// <param name="console">The console that shows the questions and reads the answers.</param>
    /// <returns>The prompt.</returns>
    public IUserPrompt PromptOn(IAnsiConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        return _prompts(console);
    }

    /// <summary>
    /// The profile name a command uses: <c>--profile</c>, then <c>KYBERWARE_PROFILE</c>, then the
    /// current profile of the configuration, then <see cref="ProfileNames.Default"/>.
    /// </summary>
    /// <param name="config">The loaded configuration.</param>
    /// <returns>A valid profile name.</returns>
    /// <exception cref="CliException">The name is not valid (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public string SelectProfileName(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        string name = ProfileOverride
            ?? Environment.Get(CliEnvironment.ProfileVariable)
            ?? config.CurrentProfile
            ?? ProfileNames.Default;
        ProfileNames.EnsureValid(name);
        return name;
    }

    /// <summary>
    /// Resolves the profile, server and credential of the command. The server comes from
    /// <c>--server</c>, then <c>KYBERWARE_SERVER</c>, then the profile; the credential from
    /// <c>KYBERWARE_API_KEY</c> (used as it is, never stored), then the profile: the key in its credential
    /// store, or for a profile that signs in with single sign-on (<c>sign_in: oidc</c>) a token source, which
    /// <see cref="CliServices.TokenSources"/> or <see cref="CreateTokenSource"/> creates. Sets
    /// <see cref="CredentialKind"/>.
    /// </summary>
    /// <param name="requireCredential">Whether the command cannot run without a credential.</param>
    /// <param name="cancellationToken">Cancels reading the configuration and the store.</param>
    /// <returns>The resolved profile.</returns>
    /// <exception cref="CliException">
    /// No server is known, or a credential is required and there is none, the stored one is not the
    /// key the profile recorded, or it is in an operating system keyring this session cannot reach
    /// (exit code <see cref="ExitCodes.Unauthorized"/>), or the profile's stored key or sign-in
    /// belongs to a different server than the one asked for (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    /// <remarks>
    /// A stored key or sign-in is only ever sent to the server it was stored for, so <c>--server</c> cannot
    /// send it somewhere else by accident. A key must also carry the prefix the profile recorded at sign-in:
    /// a key left in the store by an interrupted or different sign-in is never sent. A token source reads the
    /// store only when the first request asks it for a token, and words its own failures.
    /// </remarks>
    public async Task<ResolvedProfile> ResolveProfileAsync(bool requireCredential, CancellationToken cancellationToken)
    {
        CliConfig config = await Config.LoadAsync(cancellationToken);
        string name = SelectProfileName(config);
        _ = config.Profiles.TryGetValue(name, out ProfileSettings? settings);

        string? serverText = ServerOverride ?? Environment.Get(CliEnvironment.ServerVariable) ?? settings?.Server;
        if (serverText is null)
        {
            throw new CliException(
                "You are not signed in" + ForProfile(name) + ".",
                ExitCodes.Unauthorized,
                "Sign in with `kyberware login --server <url>" + ProfileFlag(name) + "`.");
        }

        Uri server = ServerAddress.Parse(serverText);
        string? credential = null;
        IAccessTokenSource? tokens = null;
        string source = ResolvedProfile.NoCredential;

        string? environmentKey = Environment.Get(CliEnvironment.ApiKeyVariable)?.Trim();
        if (!string.IsNullOrEmpty(environmentKey))
        {
            credential = environmentKey;
            source = ResolvedProfile.EnvironmentSource;
        }
        else if (settings is not null && string.Equals(settings.SignIn, ProfileSettings.OidcSignIn, StringComparison.Ordinal))
        {
            // Single sign-on: the token source reads the store on the first request and words its own failures.
            if (ServerAddress.Same(settings.Server, server))
            {
                tokens = TokenSourceFor(name, settings, server);
                if (tokens is not null)
                {
                    source = CredentialStores(settings.CredentialStore).Name;
                }
            }
            else if (requireCredential)
            {
                string address = ServerAddress.Format(server);
                throw new CliException(
                    "The stored sign-in of profile " + name + " belongs to " + settings.Server
                        + ", so it is not sent to " + address + ".",
                    ExitCodes.Usage,
                    "Sign in to that server with `kyberware login --server " + address
                        + " --profile <name>`, or set KYBERWARE_API_KEY.");
            }
        }
        else if (settings is not null)
        {
            if (ServerAddress.Same(settings.Server, server))
            {
                ICredentialStore store = CredentialStores(settings.CredentialStore);
                credential = await store.ReadAsync(name, cancellationToken);
                if (credential is not null && !IsRecordedKey(credential, settings))
                {
                    // The store holds a key the profile did not record for this server, for example
                    // one left behind by a sign-in elsewhere: it is never sent.
                    if (requireCredential)
                    {
                        throw new CliException(
                            "The stored key of profile " + name + " is not the key recorded for " + settings.Server
                                + ", so it is not sent.",
                            ExitCodes.Unauthorized,
                            "Sign in again with `kyberware login" + ProfileFlag(name) + "`.");
                    }

                    credential = null;
                }

                if (credential is not null)
                {
                    source = store.Name;
                }
                else if (requireCredential && AuthCommands.IsUnreachableKeyring(settings, store))
                {
                    // Saying there is no stored key would be false: it is in a keyring this session
                    // cannot reach.
                    throw new CliException(
                        "The key of profile " + name + " is in the operating system keyring, which is not available in this session.",
                        ExitCodes.Unauthorized,
                        "Run the command where the keyring is available, for example in a desktop session, or set KYBERWARE_API_KEY.");
                }
            }
            else if (requireCredential)
            {
                string address = ServerAddress.Format(server);
                throw new CliException(
                    "The stored key of profile " + name + " belongs to " + settings.Server
                        + ", so it is not sent to " + address + ".",
                    ExitCodes.Usage,
                    "Sign in to that server with `kyberware login --server " + address
                        + " --profile <name>`, or set KYBERWARE_API_KEY.");
            }
        }

        if (requireCredential && credential is null && tokens is null)
        {
            throw new CliException(
                "You are not signed in" + ForProfile(name) + ": there is no stored API key.",
                ExitCodes.Unauthorized,
                "Sign in with `kyberware login" + ProfileFlag(name) + "`, or set KYBERWARE_API_KEY.");
        }

        ResolvedProfile profile = new(name, server, credential, source, settings) { Tokens = tokens };
        CredentialKind = profile.Kind;
        return profile;
    }

    /// <summary>Creates an API client for a resolved profile.</summary>
    /// <param name="profile">The profile with its server and credential.</param>
    /// <param name="noticesToStandardError">
    /// Whether a long wait is announced on standard error in every format, for a command whose standard
    /// output carries data that a status line would spoil, such as <c>links qr -o -</c>. Otherwise the
    /// notice goes where <see cref="IOutputWriter.Info(string)"/> puts it: standard output in a table.
    /// </param>
    /// <returns>
    /// The client; with <c>--verbose</c> it reports every request on standard error. It waits between
    /// retries with <see cref="Delay"/> and announces a long wait as an information line. In a token session
    /// it sends the tokens of <see cref="ResolvedProfile.Tokens"/>. While <see cref="RouteDiagnostics"/> is
    /// in effect, its verbose lines and notices, the token source's included, go to the route instead.
    /// </returns>
    /// <exception cref="CliException">
    /// <c>KYBERWARE_API_KEY</c> holds characters that cannot be sent in a header (exit code
    /// <see cref="ExitCodes.Unauthorized"/>).
    /// </exception>
    public KyberwareApiClient CreateApiClient(ResolvedProfile profile, bool noticesToStandardError = false)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // Name the variable: signing in again cannot fix a value that wins over every stored key.
        if (profile.CredentialFromEnvironment
            && profile.Credential is { } key
            && !string.IsNullOrWhiteSpace(key)
            && !KyberwareApiClient.IsHeaderSafe(key))
        {
            throw new CliException(
                "KYBERWARE_API_KEY contains characters that cannot be sent to the server, such as spaces or letters outside ASCII.",
                ExitCodes.Unauthorized,
                "Set KYBERWARE_API_KEY to the key alone, without a 'Bearer ' prefix, or unset it to use the stored key.");
        }

        // A table writer whose "standard output" is standard error: the same information line, on stderr.
        Action<string> direct = noticesToStandardError
            ? new OutputWriter(Stderr, Stderr, OutputFormat.Table).Info
            : Output.Info;

        // The delegates look for a route at every call, so a route opened after the client was built, or
        // while a background request runs, still catches the client's lines and those of its token source.
        Action<string> directVerbose = WriteVerbose;
        Action<string> notice = line => (Volatile.Read(ref _route)?.Notice ?? direct)(line);
        Action<string>? verbose = Verbose ? line => (Volatile.Read(ref _route)?.Verbose ?? directVerbose)(line) : null;
        return new KyberwareApiClient(
            HttpClients(),
            profile.Server,
            profile.Credential,
            verbose,
            Delay,
            notice,
            profile.Tokens);
    }

    /// <summary>
    /// Sends the <c>--verbose</c> lines (still only with <c>--verbose</c>) and the notices of every client
    /// <see cref="CreateApiClient"/> built, before or after this call, to a route instead of the terminal, until
    /// the returned scope is disposed: for a command whose panel owns the terminal. The lines of the token source
    /// travel through the same client callbacks (<see cref="TokenSourceLog"/>), so they are routed too.
    /// </summary>
    /// <param name="route">Where the lines go; called from the threads of background requests.</param>
    /// <returns>The scope; disposing it sends the lines to the terminal again.</returns>
    /// <exception cref="InvalidOperationException">Another route is in effect.</exception>
    /// <remarks>
    /// <see cref="WriteVerbose"/> and <see cref="Output"/> themselves are never routed, so the route's owner can write
    /// the lines it queued with them. Thread-safe.
    /// </remarks>
    public IDisposable RouteDiagnostics(DiagnosticRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);

        if (Interlocked.CompareExchange(ref _route, route, null) is not null)
        {
            throw new InvalidOperationException("Another diagnostics route is in effect.");
        }

        return new DiagnosticRouteScope(this, route);
    }

    /// <summary>Writes a <c>--verbose</c> line to standard error, dimmed. Never pass a credential.</summary>
    /// <param name="line">The line, plain text.</param>
    public void WriteVerbose(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        Stderr.WriteLine(TerminalText.Sanitize(line), VerboseStyle);
    }

    /// <summary>
    /// The token source of a single sign-on profile: from <see cref="CliServices.TokenSources"/> when the services
    /// set it, else from <see cref="CreateTokenSource"/>.
    /// </summary>
    /// <param name="name">The profile name.</param>
    /// <param name="settings">The profile.</param>
    /// <param name="server">The server the profile signed in to.</param>
    /// <returns>The source, or <see langword="null"/> when there is none.</returns>
    private IAccessTokenSource? TokenSourceFor(string name, ProfileSettings settings, Uri server)
    {
        if (_tokenSources is not null)
        {
            return _tokenSources(name, settings, server);
        }

        IAccessTokenSource? tokens = null;
        CreateTokenSource(name, settings, server, ref tokens);
        return tokens;
    }

    /// <summary>
    /// Creates the token source of a profile that signs in with single sign-on; implemented in
    /// <c>CliContext.Tokens.cs</c>. Without an implementation there is no source.
    /// </summary>
    /// <param name="profileName">The profile name.</param>
    /// <param name="settings">The profile, whose <see cref="ProfileSettings.SignIn"/> is <see cref="ProfileSettings.OidcSignIn"/>.</param>
    /// <param name="server">The server the profile signed in to, the one the command talks to.</param>
    /// <param name="tokens">The source; <see langword="null"/> on entry.</param>
    partial void CreateTokenSource(string profileName, ProfileSettings settings, Uri server, ref IAccessTokenSource? tokens);

    /// <summary>Whether a stored key is the one the profile recorded at sign-in, by its public prefix.</summary>
    /// <param name="credential">The key read from the profile's store.</param>
    /// <param name="settings">The profile.</param>
    /// <returns><see langword="true"/> when the key has the shape of an API key and the recorded prefix.</returns>
    private static bool IsRecordedKey(string credential, ProfileSettings settings) =>
        ApiKeyShape.TryGetPrefix(credential, out string? prefix)
        && string.Equals(prefix, settings.KeyPrefix, StringComparison.Ordinal);

    /// <summary>" with profile &lt;name&gt;" for every profile but the default one.</summary>
    /// <param name="name">The profile name.</param>
    /// <returns>The phrase, or an empty string for the default profile.</returns>
    internal static string ForProfile(string name) =>
        string.Equals(name, ProfileNames.Default, StringComparison.Ordinal) ? string.Empty : " with profile " + name;

    /// <summary>" --profile &lt;name&gt;" for every profile but the default one, for hints.</summary>
    /// <param name="name">The profile name.</param>
    /// <returns>The flag, or an empty string for the default profile.</returns>
    internal static string ProfileFlag(string name) =>
        string.Equals(name, ProfileNames.Default, StringComparison.Ordinal) ? string.Empty : " --profile " + name;

    /// <summary>Reads an option, treating a value that could not be parsed as not given.</summary>
    /// <typeparam name="T">The value type of the option.</typeparam>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="option">The option.</param>
    /// <returns>The value, or the default of <typeparamref name="T"/>.</returns>
    private static T? ValueOrDefault<T>(ParseResult parse, Option<T> option)
    {
        try
        {
            return parse.GetValue(option);
        }
        catch (InvalidOperationException)
        {
            // The command line has an error on this option; ParseErrorAction reports it.
            return default;
        }
    }

    /// <summary>Turns an empty or blank value into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Ends a route of <see cref="RouteDiagnostics"/>.</summary>
    /// <param name="context">The context whose route it is.</param>
    /// <param name="route">The route.</param>
    private sealed class DiagnosticRouteScope(CliContext context, DiagnosticRoute route) : IDisposable
    {
        /// <summary>Sends the lines to the terminal again; a second call does nothing.</summary>
        public void Dispose() => _ = Interlocked.CompareExchange(ref context._route, null, route);
    }
}
