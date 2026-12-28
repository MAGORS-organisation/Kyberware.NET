using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.Control.Configuration;

/// <summary>The settings of the control plane that have a new name.</summary>
internal static class RenamedControlSettings
{
    /// <summary>One entry for each old name.</summary>
    internal static IReadOnlyList<RenamedSetting> All { get; } =
    [
        new(
            "Kyberware:Control:AllowTenantSelfService",
            "Kyberware:Control:SingleTenant",
            "false",
            Hint: "In deploy/.env, use KYBERWARE_SINGLE_TENANT for KYBERWARE_ALLOW_TENANT_SELF_SERVICE. In the Helm values, use control.config.singleTenant for control.config.allowTenantSelfService."),
    ];
}
