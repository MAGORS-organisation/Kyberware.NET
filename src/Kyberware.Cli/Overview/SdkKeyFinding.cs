using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// The first active SDK key the workspace overview found, and the app it belongs to
/// (<see cref="WorkspaceSnapshot.SdkKey"/>).
/// </summary>
/// <param name="Key">The active SDK key.</param>
/// <param name="App">The app whose key list holds it.</param>
internal sealed record SdkKeyFinding(SdkKeyResponse Key, AppResponse App);
