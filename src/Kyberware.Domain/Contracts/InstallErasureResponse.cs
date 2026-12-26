namespace Kyberware.Domain.Contracts;

/// <summary>
/// Response payload returned by <c>DELETE /api/v1/privacy/installs/{install_id}</c>.
/// </summary>
public sealed record InstallErasureResponse
{
    /// <summary>Number of <c>installs</c> rows removed.</summary>
    public required int ErasedInstalls { get; init; }

    /// <summary>Number of <c>attributions</c> rows removed.</summary>
    public required int ErasedAttributions { get; init; }

    /// <summary>Number of <c>sdk_events</c> rows removed.</summary>
    public required int ErasedSdkEvents { get; init; }
}
