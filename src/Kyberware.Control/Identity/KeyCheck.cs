using System.Diagnostics.CodeAnalysis;

namespace Kyberware.Control.Identity;

/// <summary>One check of a key, and the clients that wait for its result.</summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The source has no timer and no link, and a client can leave after the end of the check.")]
public sealed class KeyCheck
{
    private readonly CancellationTokenSource _abandoned = new();
    private int _clients = 1;
    private volatile bool _isAtGate;

    /// <summary>Ends when each client hung up.</summary>
    internal CancellationToken Abandoned => _abandoned.Token;

    /// <summary>
    /// The check needs only its calculation now (<see cref="KyberwareKeyCheckGate"/>). It can wait for a place, but it does not hang.
    /// </summary>
    internal bool IsAtGate
    {
        get => _isAtGate;
        set => _isAtGate = value;
    }

    /// <summary>The row behind the key, <see langword="null"/>, or the sign that nobody checked the key.</summary>
    internal TaskCompletionSource<object?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>One more client waits for the result.</summary>
    internal void Join() => Interlocked.Increment(ref _clients);

    /// <summary>A client does not wait anymore.</summary>
    internal void Leave()
    {
        if (Interlocked.Decrement(ref _clients) == 0)
        {
            _abandoned.Cancel();
        }
    }
}

/// <summary>What the check of a key found.</summary>
/// <typeparam name="TCandidate">Type of the row behind the key.</typeparam>
/// <param name="Candidate">The row behind the key, or <see langword="null"/> for a key that is refused.</param>
/// <param name="IsBusy">Nobody checked the key, because this replica checks too many other keys.</param>
public readonly record struct KeyCheckResult<TCandidate>(TCandidate? Candidate, bool IsBusy = false)
    where TCandidate : class, IKeyCandidate;
