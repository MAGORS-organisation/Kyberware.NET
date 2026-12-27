using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The JSON options and the problem documents of the control plane, registered by the same method as in its host. It
/// needs no database.
/// </summary>
internal static class ControlCore
{
    internal static IServiceProvider Services { get; } = new ServiceCollection()
        .AddLogging()
        .AddKyberwareControlCore(new ConfigurationBuilder().Build())
        .BuildServiceProvider();

    /// <summary>What the control plane reads the body of a management request with.</summary>
    internal static JsonSerializerOptions Json { get; } =
        Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

    /// <summary>A request whose answer can be read with <see cref="AnswerOf"/>.</summary>
    internal static DefaultHttpContext Request(string method, string path)
    {
        DefaultHttpContext http = new() { RequestServices = Services };
        http.Request.Method = method;
        http.Request.Path = path;
        http.Response.Body = new MemoryStream();

        return http;
    }

    /// <summary>The body of the answer.</summary>
    internal static JsonElement AnswerOf(HttpContext http)
    {
        http.Response.Body.Position = 0;

        return JsonSerializer.Deserialize<JsonElement>(http.Response.Body);
    }
}
