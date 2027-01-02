using System.Net;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

/// <summary>
/// The user's browser in a sign-in test: reads the authorization address the CLI opens, and brings the answer to its
/// loopback redirect address with a real <c>GET</c> over a real socket, as a browser would after the sign-in.
/// </summary>
/// <remarks>
/// Used inside <c>FakeBrowser.OnOpen</c>, which runs synchronously inside the CLI's launch: the request runs on the
/// thread pool and the call waits for its answer, so the listener's answer is complete when the launch returns.
/// </remarks>
internal sealed class LoopbackCallback
{
    /// <summary>The code the answer carries; <see cref="OidcFixtures.Code"/> unless a test sets another.</summary>
    public string Code { get; init; } = OidcFixtures.Code;

    /// <summary>
    /// Builds the query of the answer from the state of the sign-in, or <see langword="null"/> for
    /// <c>code=&lt;Code&gt;&amp;state=&lt;state&gt;</c>.
    /// </summary>
    public Func<string, string>? Answer { get; init; }

    /// <summary>The authorization address the CLI opened, once it did.</summary>
    public Uri? Address { get; private set; }

    /// <summary>The parameters of <see cref="Address"/>.</summary>
    public Dictionary<string, string> Parameters { get; } = new(StringComparer.Ordinal);

    /// <summary>The <c>nonce</c> the authorization address carries, or <see langword="null"/>.</summary>
    public string? Nonce => Parameters.GetValueOrDefault("nonce");

    /// <summary>The redirect address the authorization address carries.</summary>
    public Uri RedirectUri => new(Parameters["redirect_uri"], UriKind.Absolute);

    /// <summary>The status of the loopback listener's answer to the browser.</summary>
    public HttpStatusCode? Status { get; private set; }

    /// <summary>The page the loopback listener answered with.</summary>
    public string? Page { get; private set; }

    /// <summary>Reads the authorization address and sends the answer to its redirect address.</summary>
    /// <param name="address">The authorization address the CLI opened.</param>
    public void Open(Uri address)
    {
        Address = address;
        Parameters.Clear();
        foreach (KeyValuePair<string, string> parameter in OidcFixtures.Query(address))
        {
            Parameters.TryAdd(parameter.Key, parameter.Value);
        }

        string state = Parameters["state"];
        string query = Answer?.Invoke(state) ?? "code=" + Uri.EscapeDataString(Code) + "&state=" + Uri.EscapeDataString(state);
        (Status, Page) = Task.Run(() => GetAsync(new Uri(RedirectUri.AbsoluteUri + "?" + query, UriKind.Absolute)))
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>Sends a real <c>GET</c> to an address on 127.0.0.1, without a proxy, and reads the page.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The status and the page.</returns>
    public static async Task<(HttpStatusCode Status, string Page)> GetAsync(Uri address)
    {
        using SocketsHttpHandler handler = new() { UseProxy = false, AllowAutoRedirect = false };
        using HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using HttpResponseMessage response = await client.GetAsync(address);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
