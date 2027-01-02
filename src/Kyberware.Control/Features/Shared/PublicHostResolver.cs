using System.Net;
using System.Net.Sockets;

using Kyberware.Domain.Abuse;

using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kyberware.Control.Features.Shared;

/// <summary>Asks DNS for the addresses of a host. A test network has no DNS, so a test replaces it.</summary>
public interface IHostAddressResolver
{
    /// <summary>Resolves a host with the resolver of the operating system.</summary>
    /// <param name="host">The host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The addresses.</returns>
    /// <exception cref="SocketException">The host does not resolve.</exception>
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>The resolver of the operating system.</summary>
public sealed class SystemHostAddressResolver : IHostAddressResolver
{
    /// <inheritdoc />
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);
}

/// <summary>
/// Resolves a host that a tenant named, and judges its addresses with <see cref="TargetUrlPolicy"/>.
/// </summary>
/// <remarks>
/// The control plane can see names that exist only in the network of the operator. So a tenant gets one answer,
/// <see cref="Refusal"/>, for a host that does not resolve and for a host with an address that is not public. Only the log of
/// the operator has the reason.
/// </remarks>
public sealed partial class PublicHostResolver
{
    /// <summary>The one answer for each host that has no permitted address.</summary>
    public const string Refusal = "The host does not resolve, or not all of its addresses are public.";

    private readonly IHostAddressResolver _dns;
    private readonly ILogger<PublicHostResolver> _logger;

    /// <summary>Creates the resolver.</summary>
    /// <param name="dns">Asks DNS.</param>
    /// <param name="logger">The log of the operator.</param>
    public PublicHostResolver(IHostAddressResolver dns, ILogger<PublicHostResolver> logger)
    {
        ArgumentNullException.ThrowIfNull(dns);
        ArgumentNullException.ThrowIfNull(logger);

        _dns = dns;
        _logger = logger;
    }

    /// <summary>Whether a host resolves, and each of its addresses is public.</summary>
    /// <param name="host">The host or the address that a tenant named.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the host is a permitted destination.</returns>
    /// <remarks>
    /// Not only the first address: DNS can give the address that is not public at the time of the connection.
    /// </remarks>
    public async Task<bool> IsPublicAsync(string host, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await ResolveAsync(host, cancellationToken);

        if (addresses.Length == 0)
        {
            return false;
        }

        if (Array.Exists(addresses, TargetUrlPolicy.IsForbiddenAddress))
        {
            LogAddresses(host, addresses);
            return false;
        }

        return true;
    }

    /// <summary>Finds the public addresses of a host.</summary>
    /// <param name="host">The host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The addresses that a connection can use. The list is empty when there is none.</returns>
    public async Task<IReadOnlyList<IPAddress>> FindPublicAddressesAsync(string host, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await ResolveAsync(host, cancellationToken);
        IPAddress[] permitted = Array.FindAll(addresses, static address => !TargetUrlPolicy.IsForbiddenAddress(address));

        if (permitted.Length == 0 && addresses.Length > 0)
        {
            LogAddresses(host, addresses);
        }

        return permitted;
    }

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal))
        {
            return [literal];
        }

        try
        {
            IPAddress[] addresses = await _dns.ResolveAsync(host, cancellationToken);

            if (addresses.Length == 0)
            {
                LogUnresolved(_logger, host, SocketError.NoData);
            }

            return addresses;
        }
        catch (SocketException exception)
        {
            LogUnresolved(_logger, host, exception.SocketErrorCode);
        }
        catch (ArgumentException exception)
        {
            LogUnusable(_logger, host, exception);
        }

        return [];
    }

    private void LogAddresses(string host, IPAddress[] addresses)
    {
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string found = string.Join(", ", (object[])addresses);
            LogNotPublic(_logger, host, found);
        }
    }

    [LoggerMessage(
        EventId = 5920,
        Level = LogLevel.Information,
        Message = "The host {Host} is not a permitted destination: it resolves to {Addresses}, and not all of these addresses "
            + "are public.")]
    private static partial void LogNotPublic(ILogger logger, string host, string addresses);

    [LoggerMessage(
        EventId = 5921,
        Level = LogLevel.Information,
        Message = "The host {Host} is not a permitted destination: it does not resolve ({Error}).")]
    private static partial void LogUnresolved(ILogger logger, string host, SocketError error);

    [LoggerMessage(
        EventId = 5922,
        Level = LogLevel.Information,
        Message = "The host {Host} is not a permitted destination: DNS cannot have this name.")]
    private static partial void LogUnusable(ILogger logger, string host, Exception exception);
}

/// <summary>Registers <see cref="PublicHostResolver"/>.</summary>
internal static class PublicHostResolverServiceCollectionExtensions
{
    /// <summary>Registers the resolver for each part of the control plane that sends a request to a host of a tenant.</summary>
    internal static void AddPublicHostResolver(this IServiceCollection services)
    {
        services.TryAddSingleton<IHostAddressResolver, SystemHostAddressResolver>();
        services.TryAddSingleton<PublicHostResolver>();
    }
}
