namespace Kyberware.Control.Infrastructure;

/// <summary>The place of some work in a <see cref="TenantWorkLimiter"/>. The caller disposes it at the end of the work.</summary>
/// <param name="release">Gives the place back: to the other tenants, to its own tenant, or to both.</param>
internal sealed class WorkPlace(Action<bool, bool> release) : IDisposable
{
    private int _isShared = 1;
    private int _isOpen = 1;

    /// <summary>Gives the place back to the other tenants. The work still counts for its own tenant.</summary>
    internal void EndSharedPart()
    {
        if (Interlocked.Exchange(ref _isShared, 0) == 1)
        {
            release(true, false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isOpen, 0) == 1)
        {
            release(Interlocked.Exchange(ref _isShared, 0) == 1, true);
        }
    }
}
