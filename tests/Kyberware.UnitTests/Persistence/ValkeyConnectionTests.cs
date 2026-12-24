using System.Net;
using System.Net.Sockets;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;

using StackExchange.Redis;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>
/// What a Valkey server can do to the process that connects to it.
/// </summary>
public sealed class ValkeyConnectionTests
{
    [Theory]
    [InlineData("shared")]
    [InlineData("cache")]
    public async Task AReplyThatClaimsToBeHuge_EndsTheConnection(string connection)
    {
        // A compromised server, or somebody between the two, announces 3 MB, more than any cache entry. For an array
        // of small elements the client needs about 30 times the size of the reply, and a node has 384 MB.
        using TcpListener server = new(IPAddress.Loopback, port: 0);
        server.Start();
        ServiceCollection services = new();
        services.AddKyberwareValkey($"{server.LocalEndpoint},connectTimeout=60000,syncTimeout=60000,asyncTimeout=60000");
        await using ServiceProvider provider = services.BuildServiceProvider();
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        _ = Task.Run<object?>(
            async () => connection == "shared"
                ? provider.GetRequiredService<IConnectionMultiplexer>()
                : await provider.GetRequiredService<IDistributedCache>().GetAsync("key", cancellation),
            cancellation);
        using TcpClient client = await server.AcceptTcpClientAsync(cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(20), cancellation);
        await using NetworkStream stream = client.GetStream();
        await stream.WriteAsync("$3000000\r\n"u8.ToArray(), cancellation);

        // The client hangs up by itself. One that waits for the rest does so only after its time limit.
        await HungUpAsync(stream, cancellation).WaitAsync(TimeSpan.FromSeconds(20), cancellation);
    }

    private static async Task HungUpAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        try
        {
            await stream.CopyToAsync(Stream.Null, cancellationToken);
        }
        catch (IOException)
        {
            // A reset is also the end of the connection.
        }
    }
}
