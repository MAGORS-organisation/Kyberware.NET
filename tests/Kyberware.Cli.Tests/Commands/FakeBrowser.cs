using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// A browser launcher that opens nothing: it records every address, answers with
/// <see cref="Available"/> and, while a browser is available, runs <see cref="OnOpen"/> as the user's
/// browser would follow the address, for example to send the sign-in callback.
/// </summary>
internal sealed class FakeBrowser : IBrowserLauncher
{
    /// <summary>Every address the commands asked to open, in order, also those of failed launches.</summary>
    public List<Uri> Opened { get; } = [];

    /// <summary>What <see cref="TryOpen"/> returns after recording the address; <see langword="true"/> by default.</summary>
    public bool Available { get; set; } = true;

    /// <summary>Runs synchronously inside <see cref="TryOpen"/> when <see cref="Available"/> is set.</summary>
    public Action<Uri>? OnOpen { get; set; }

    /// <summary>Records the address and, when a browser is available, runs <see cref="OnOpen"/>.</summary>
    /// <param name="address">The address to open.</param>
    /// <returns><see cref="Available"/>.</returns>
    public bool TryOpen(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);

        Opened.Add(address);
        if (Available)
        {
            OnOpen?.Invoke(address);
        }

        return Available;
    }
}
