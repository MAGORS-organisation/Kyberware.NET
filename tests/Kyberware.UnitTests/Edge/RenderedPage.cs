using System.Text;

using Kyberware.Edge.Rendering;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// Executes an <see cref="IResult"/> against a bare <see cref="DefaultHttpContext"/> and captures
/// exactly what a client would receive: the status, the headers and the response bytes. No server,
/// no pipeline — the pages are pure functions of their inputs and are tested as such.
/// </summary>
internal sealed record RenderedPage(int Status, IHeaderDictionary Headers, byte[] Body)
{
    /// <summary>The response body decoded as UTF-8, which is what the pages always write.</summary>
    internal string Html => Encoding.UTF8.GetString(Body);

    /// <summary>The Content-Security-Policy header, or an empty string when there is none.</summary>
    internal string ContentSecurityPolicy => Headers.ContentSecurityPolicy.ToString();

    /// <summary>
    /// The document with every nonce replaced by a placeholder.
    /// </summary>
    /// <remarks>
    /// The nonce is fresh on every response and must be — a reused nonce is the same as no nonce.
    /// It is therefore the one thing that legitimately differs between two responses in one language,
    /// and it is always the same length, so it can be masked before comparing two documents for the
    /// indistinguishability of a missing slug and another tenant's slug.
    /// </remarks>
    internal string HtmlWithoutNonces =>
        System.Text.RegularExpressions.Regex.Replace(
            Html,
            "nonce=\"[A-Za-z0-9_-]+\"",
            "nonce=\"·\"",
            System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromSeconds(1));

    /// <param name="result">The result to execute.</param>
    /// <param name="acceptLanguage">The <c>Accept-Language</c> header, or none.</param>
    /// <param name="options">The settings of the operator, or none for a host that never bound any.</param>
    internal static async Task<RenderedPage> RenderAsync(
        IResult result,
        StringValues acceptLanguage = default,
        InterstitialOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var registrations = new ServiceCollection();

        if (options is not null)
        {
            registrations.AddSingleton(Options.Create(options));
        }

        await using ServiceProvider services = registrations.BuildServiceProvider();

        var context = new DefaultHttpContext { RequestServices = services };

        context.Request.Headers.AcceptLanguage = acceptLanguage;

        using var body = new MemoryStream();
        context.Response.Body = body;

        await result.ExecuteAsync(context);

        return new RenderedPage(context.Response.StatusCode, context.Response.Headers, body.ToArray());
    }
}
