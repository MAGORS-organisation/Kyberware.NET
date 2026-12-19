namespace Kyberware.Cli.Infrastructure;

/// <summary>One suppression of <see cref="InterruptGate"/>; disposing it ends the suppression once.</summary>
internal sealed class InterruptSuppression : IDisposable
{
    /// <summary>The gate, or <see langword="null"/> once released.</summary>
    private InterruptGate? _gate;

    /// <summary>Creates the suppression of a gate that already counted it.</summary>
    /// <param name="gate">The gate.</param>
    public InterruptSuppression(InterruptGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        _gate = gate;
    }

    /// <summary>Ends the suppression; later calls do nothing.</summary>
    public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
}
