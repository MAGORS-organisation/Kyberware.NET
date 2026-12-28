using System.Net.Http.Headers;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>Compares each answer that a test gets from the edge node with the metadata of its route.</summary>
/// <remarks>
/// The edge node serves no OpenAPI document. The contract tests write <c>edge.json</c> from this metadata, and only a real answer
/// shows that it is true.
/// </remarks>
internal sealed class DescribedAnswers : DelegatingHandler
{
    private const string Header = "x-test-unknown-answer";

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);

        if (response.Headers.TryGetValues(Header, out IEnumerable<string>? answers))
        {
            Assert.Fail($"The route has no metadata for the answer {answers.Single()}. Correct the answer, or add the .Produces() that is missing.");
        }

        return response;
    }

    /// <summary>Says in the answer of the edge node that its route has no metadata for it.</summary>
    internal sealed class Filter : IStartupFilter
    {
        /// <inheritdoc />
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(static (context, run) =>
            {
                context.Response.OnStarting(() =>
                {
                    HttpResponse response = context.Response;
                    IReadOnlyList<IProducesResponseTypeMetadata> described =
                        context.GetEndpoint()?.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>() ?? [];
                    string? media = response.ContentType is { } type ? MediaTypeHeaderValue.Parse(type).MediaType : null;

                    // The probes and the metrics have no metadata, because no stable interface has them.
                    if (described.Count > 0 && !described.Any(answer =>
                            answer.StatusCode == response.StatusCode && (media is null ? !answer.ContentTypes.Any() : answer.ContentTypes.Contains(media))))
                    {
                        response.Headers[Header] = $"{response.StatusCode} {media ?? "without a body"} of {context.Request.Method} {context.Request.Path}";
                    }

                    return Task.CompletedTask;
                });

                return run();
            });
            next(app);
        };
    }
}
