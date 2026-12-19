using System.Text;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure.Editing;

using Spectre.Console;

namespace Kyberware.Cli.Infrastructure;

/// <summary>
/// Everything the command modules need from the outside world: the process environment, the
/// standard streams, the HTTP client, the credential stores, the prompt and the clock. The program
/// builds one from the real process with <see cref="ForProcess"/>; tests build one with fakes.
/// </summary>
/// <remarks>
/// One instance builds one command tree: it also carries the <see cref="Options"/> that
/// <see cref="CliApplication.CreateRootCommand(CliServices)"/> adds to the root command and that
/// every command reads.
/// </remarks>
internal sealed class CliServices
{
    /// <summary>The process environment: variables, platform, terminals, directories and clock.</summary>
    public required CliEnvironment Environment { get; init; }

    /// <summary>Standard output.</summary>
    public required TextWriter Stdout { get; init; }

    /// <summary>Standard error.</summary>
    public required TextWriter Stderr { get; init; }

    /// <summary>Standard input, read by <c>kyberware login --with-token</c>.</summary>
    public required TextReader Stdin { get; init; }

    /// <summary>
    /// Returns the HTTP client for API requests. The client is shared and owned by whoever built
    /// the services; callers never dispose it.
    /// </summary>
    public required Func<HttpClient> HttpClients { get; init; }

    /// <summary>
    /// Returns the credential store for a profile's <c>credential_store</c> setting
    /// (<see cref="CredentialStoreFactory.KeyringKind"/> or <see cref="CredentialStoreFactory.FileKind"/>).
    /// </summary>
    public required Func<string, ICredentialStore> CredentialStores { get; init; }

    /// <summary>
    /// Creates the prompt that asks questions on a console: standard output's console for
    /// <see cref="CliContext.Prompt"/>, any console for <see cref="CliContext.PromptOn"/>.
    /// </summary>
    public Func<IAnsiConsole, IUserPrompt> Prompts { get; init; } = console => new ConsolePrompt(console);

    /// <summary>
    /// Creates the token source of a profile that signs in with single sign-on (<c>sign_in: oidc</c>), from the
    /// profile name, its settings and the server; <see langword="null"/> in the process, where
    /// <see cref="CliContext"/> creates the real one. Tests set it to hand out fake tokens.
    /// </summary>
    public Func<string, ProfileSettings, Uri, IAccessTokenSource?>? TokenSources { get; init; }

    /// <summary>Creates the launcher that opens an address in the browser, for single sign-on.</summary>
    public Func<CliEnvironment, IBrowserLauncher> Browsers { get; init; } = environment => new SystemBrowserLauncher(environment);

    /// <summary>Creates the reader of single key presses, for a command that reacts to keys while it runs.</summary>
    public Func<IKeyInput> KeyInput { get; init; } = () => new ConsoleKeyInput();

    /// <summary>
    /// Opens standard output as a byte stream, for binary output such as <c>kyberware links qr -o -</c> and for the feed
    /// of <c>kyberware watch</c> into a pipe or a file; never written through <see cref="Stdout"/>, whose encoding would
    /// change the bytes. Unlike <see cref="Console.Out"/>, a write after the reader of a pipe went away throws
    /// <see cref="IOException"/> (<see cref="StandardOutputPipe"/>).
    /// </summary>
    public Func<Stream> StandardOutputStream { get; init; } = StandardOutputPipe.Open;

    /// <summary>
    /// Opens standard input as a byte stream, for a <c>-</c> file argument, which is read as raw bytes
    /// and decoded by <see cref="LocalFiles"/>.
    /// </summary>
    public Func<Stream> StandardInputStream { get; init; } = Console.OpenStandardInput;

    /// <summary>Creates the external editor of an environment (<c>KYBERWARE_EDITOR</c>, <c>VISUAL</c>, <c>EDITOR</c>).</summary>
    public Func<CliEnvironment, IExternalEditor> Editors { get; init; } = environment => new ProcessEditor(environment);

    /// <summary>Waits, for example between two attempts of a request; tests pass one that returns at once.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } =
        (wait, cancellationToken) => Task.Delay(wait, cancellationToken);

    /// <summary>
    /// Creates a new private temporary directory whose name starts with the given prefix and returns
    /// its full path.
    /// </summary>
    public Func<string, string> CreateTempDirectory { get; init; } = PrivateTempDirectory.CreateUnderSystemTemp;

    /// <summary>Decides what Ctrl+C and termination signals do; <c>Program.Main</c> routes every signal through it.</summary>
    public InterruptGate Interrupts { get; init; } = new();

    /// <summary>The clock.</summary>
    public TimeProvider Clock => Environment.Clock;

    /// <summary>The global options of the command tree built from these services.</summary>
    public GlobalOptions Options { get; } = new();

    /// <summary>The services of the running process.</summary>
    /// <param name="http">The HTTP client every request goes through; the caller owns and disposes it.</param>
    /// <returns>The services.</returns>
    public static CliServices ForProcess(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);

        CliEnvironment environment = CliEnvironment.FromProcess();
        return new CliServices
        {
            Environment = environment,
            Stdout = Console.Out,
            Stderr = Console.Error,
            Stdin = OpenStandardInput(Console.OpenStandardInput()),
            HttpClients = () => http,
            CredentialStores = kind => CredentialStoreFactory.Create(environment, kind),
            StandardOutputStream = StandardOutputPipe.Open,
            StandardInputStream = Console.OpenStandardInput,
            Editors = processEnvironment => new ProcessEditor(processEnvironment),
            Delay = (wait, cancellationToken) => Task.Delay(wait, cancellationToken),
            CreateTempDirectory = PrivateTempDirectory.CreateUnderSystemTemp,
            Interrupts = new InterruptGate(),
            Browsers = processEnvironment => new SystemBrowserLauncher(processEnvironment),
            KeyInput = () => new ConsoleKeyInput(),
        };
    }

    /// <summary>
    /// Reads standard input as text whatever tool wrote it: UTF-8 unless a byte order mark names
    /// UTF-8, UTF-16 or UTF-32, and the mark itself is skipped.
    /// </summary>
    /// <param name="input">The bytes of standard input; the reader owns the stream.</param>
    /// <returns>The reader.</returns>
    /// <remarks>
    /// <see cref="Console.In"/> decodes with the console's input code page and keeps a byte order mark
    /// as text, so a key file saved by Windows PowerShell (UTF-8 with a mark, or UTF-16) would not read
    /// as a key.
    /// </remarks>
    internal static TextReader OpenStandardInput(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new StreamReader(
            input,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: false);
    }

    /// <summary>Creates the HTTP client of the running process.</summary>
    /// <returns>
    /// A client with a timeout of 100 seconds per request that does not follow redirects; the caller
    /// disposes it.
    /// </returns>
    /// <remarks>
    /// A followed redirect would drop the <c>Authorization</c> header (and turn a <c>POST</c> into a
    /// <c>GET</c> on 301 and 302), so a valid key would look refused. <see cref="Http.KyberwareApiClient"/>
    /// reports a redirect instead.
    /// </remarks>
    public static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler? handler = CreateHandler();
        try
        {
            HttpClient client = new(handler, disposeHandler: true);
            handler = null; // The client owns the handler now and disposes it.
            client.Timeout = TimeSpan.FromSeconds(100);
            return client;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    /// <summary>Creates the handler of <see cref="CreateHttpClient"/>.</summary>
    /// <returns>
    /// A handler that does not follow redirects and closes the connection of an answer disposed before its end; the
    /// client that receives it disposes it.
    /// </returns>
    /// <remarks>
    /// By default disposing an unfinished body drains it for up to 2 seconds to reuse the connection. An event stream of
    /// <c>kyberware watch</c> never ends, so its connection would stay open, and the server would count it against the
    /// workspace's limit of streams, while the command already connects again: after a clock calibration, or after an
    /// unreadable event. An answer read to its end keeps its connection for the next request as before.
    /// </remarks>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        ResponseDrainTimeout = TimeSpan.Zero,
    };
}
