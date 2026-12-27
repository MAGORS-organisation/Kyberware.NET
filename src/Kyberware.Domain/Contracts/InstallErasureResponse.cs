namespace Kyberware.Domain.Contracts;

/// <summary>How much data the control plane deleted.</summary>
public sealed record InstallErasureResponse
{
    /// <summary>The number of the deleted installations.</summary>
    public required int ErasedInstalls { get; init; }

    /// <summary>The number of the deleted attributions.</summary>
    public required int ErasedAttributions { get; init; }

    /// <summary>The number of the deleted events.</summary>
    public required int ErasedSdkEvents { get; init; }
}
