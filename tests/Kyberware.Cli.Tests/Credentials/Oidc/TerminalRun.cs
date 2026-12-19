using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Configuration;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

/// <summary>
/// Runs one command line with each standard stream a terminal or redirected as the test says, which
/// <see cref="CliHarness"/> cannot express (it makes standard output and error terminals together): for the terminal
/// rules of single sign-on, whose steps go to standard error in JSON, YAML and CSV.
/// </summary>
internal sealed class TerminalRun : IDisposable
{
    private readonly ScratchDirectory _scratch = new();
    private readonly StringWriter _stdout = new(CultureInfo.InvariantCulture);
    private readonly StringWriter _stderr = new(CultureInfo.InvariantCulture);
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);
    private readonly FakeHttpMessageHandler _handler;
    private readonly HttpClient _http;
    private readonly bool _inputRedirected;
    private readonly bool _outputRedirected;
    private readonly bool _errorRedirected;

    /// <summary>Creates a run with the given streams redirected; the others are terminals.</summary>
    public TerminalRun(bool inputRedirected, bool outputRedirected, bool errorRedirected)
    {
        _inputRedirected = inputRedirected;
        _outputRedirected = outputRedirected;
        _errorRedirected = errorRedirected;
        _handler = new FakeHttpMessageHandler(Respond);
        _http = new HttpClient(_handler, disposeHandler: false);
    }

    /// <summary>Answers the questions; records on which stream each was asked.</summary>
    public ScriptedPrompt Prompt { get; } = new();

    /// <summary>The browser the run opens addresses in.</summary>
    public FakeBrowser Browser { get; } = new();

    /// <summary>The store of every <c>credential_store</c> kind.</summary>
    public InMemoryCredentialStore Store { get; } = new();

    /// <summary>The requests the fake server and identity provider received.</summary>
    public List<CapturedRequest> Requests => _handler.Requests;

    /// <summary>Everything written to standard output.</summary>
    public string Stdout => _stdout.ToString();

    /// <summary>Everything written to standard error.</summary>
    public string Stderr => _stderr.ToString();

    /// <summary>Answers a path, whatever the method and host.</summary>
    public void Answer(string path, Func<HttpRequestMessage, HttpResponseMessage> respond) => _routes[path] = respond;

    /// <summary>Runs one command line and returns its exit code.</summary>
    public async Task<int> RunAsync(params string[] args)
    {
        using StringReader stdin = new(string.Empty);
        Dictionary<string, string?> variables = new(StringComparer.Ordinal)
        {
            [CliEnvironment.ConfigDirectoryVariable] = _scratch.ConfigDirectory,
            [CliEnvironment.NoColorVariable] = "1",
        };
        CliServices services = new()
        {
            Environment = new CliEnvironment(
                variables,
                OSPlatform.Create("TEST"),
                _inputRedirected,
                _outputRedirected,
                _errorRedirected,
                _scratch.FullPath,
                new FixedTimeProvider()),
            Stdout = _stdout,
            Stderr = _stderr,
            Stdin = stdin,
            HttpClients = () => _http,
            CredentialStores = _ => Store,
            Prompts = console => Prompt.On(
                ReferenceEquals(console.Profile.Out.Writer, _stderr) ? ScriptedPrompt.StandardError
                : ReferenceEquals(console.Profile.Out.Writer, _stdout) ? ScriptedPrompt.StandardOutput
                : ScriptedPrompt.OtherStream),
            Delay = (_, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            Browsers = _ => Browser,
        };

        return await CliApplication.RunAsync(args, services, TestContext.Current.CancellationToken);
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
        _stdout.Dispose();
        _stderr.Dispose();
        _scratch.Dispose();
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        if (_routes.TryGetValue(request.RequestUri!.AbsolutePath, out Func<HttpRequestMessage, HttpResponseMessage>? respond))
        {
            return respond(request);
        }

        return CliHarness.JsonResponse(HttpStatusCode.NotFound, """{"title":"Not found","status":404}""", "application/problem+json");
    }
}
