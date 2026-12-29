using Kyberware.Control.Infrastructure;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The limit that the server gets for a body. <c>RealServerHttpTests</c> sends such bodies to each route of the management API.
/// </summary>
public sealed class BodyLimitMiddlewareTests
{
    /// <summary>The limit of the server when nobody sets another one.</summary>
    private const long OfTheServer = 30_000_000;

    private const long OfTheManagementApi = 1024 * 1024;

    [Theory]
    [InlineData("/api/v1/links", OfTheServer, OfTheManagementApi)]
    [InlineData("/API/V1/links", OfTheServer, OfTheManagementApi)]
    [InlineData("/api/v1/links", null, OfTheManagementApi)]
    [InlineData("/api/v1/links", 1000L, 1000L)] // The operator permits less.
    [InlineData("/v1/events", OfTheServer, OfTheServer)] // An SDK route has a setting of its own.
    [InlineData("/abuse-reports", OfTheServer, OfTheServer)]
    public async Task ARouteWithoutALimitOfItsOwn_GetsTheOneOfTheManagementApi(string path, long? before, long? expected) =>
        Assert.Equal(expected, await LimitAsync(path, before));

    /// <summary>The routing has set these limits already.</summary>
    [Theory]
    [InlineData(32 * 1024L)]
    [InlineData(5_000_000L)]
    [InlineData(null)]
    public async Task ARouteWithALimitOfItsOwn_KeepsIt(long? own)
    {
        object metadata = own is { } bytes ? new RequestSizeLimitAttribute(bytes) : new DisableRequestSizeLimitAttribute();

        Assert.Equal(own, await LimitAsync("/api/v1/links/bulk", own, metadata));
    }

    [Fact]
    public async Task ABodyThatSomebodyReadsAlready_DoesNotEndTheRequest() =>
        Assert.Equal(OfTheServer, await LimitAsync("/api/v1/links", OfTheServer, isReadOnly: true));

    private static async Task<long?> LimitAsync(string path, long? before, object? metadata = null, bool isReadOnly = false)
    {
        SizeOfTheServer size = new(isReadOnly) { Limit = before };
        DefaultHttpContext http = new();
        http.Request.Path = path;
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(size);
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata is null ? [] : [metadata]), displayName: null));
        bool passedOn = false;

        await new BodyLimitMiddleware(_ =>
        {
            passedOn = true;
            return Task.CompletedTask;
        }).InvokeAsync(http);

        Assert.True(passedOn);

        return size.Limit;
    }

    private sealed class SizeOfTheServer(bool isReadOnly) : IHttpMaxRequestBodySizeFeature
    {
        internal long? Limit { get; set; }

        public bool IsReadOnly => isReadOnly;

        public long? MaxRequestBodySize
        {
            get => Limit;
            set => Limit = isReadOnly ? throw new InvalidOperationException("The body is open.") : value;
        }
    }
}
