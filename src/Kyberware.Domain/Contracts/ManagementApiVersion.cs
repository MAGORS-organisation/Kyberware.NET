namespace Kyberware.Domain.Contracts;

/// <summary>How the management API says which API it is.</summary>
public static class ManagementApiVersion
{
    /// <summary>The header of each answer of <c>/api/v1/*</c>.</summary>
    public const string Header = "Kyberware-Api-Version";

    /// <summary>The major version of the API.</summary>
    public const string Value = "1";
}
