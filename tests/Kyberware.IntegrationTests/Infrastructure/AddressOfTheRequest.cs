using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// Gives a request the client address that its header names. The test server has no connection, so a request without this
/// header has no address.
/// </summary>
public sealed class AddressOfTheRequest : IStartupFilter
{
    /// <summary>The header with the client address.</summary>
    public const string Header = "X-Test-Client-Address";

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        _ = app.Use(static (context, following) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var address))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
            }

            return following(context);
        });
        next(app);
    };
}
