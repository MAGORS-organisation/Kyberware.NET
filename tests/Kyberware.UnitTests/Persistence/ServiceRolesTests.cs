using Kyberware.Persistence.Roles;

using Xunit;

namespace Kyberware.UnitTests.Persistence;

/// <summary>The logins of the services, as the migration bundle reads them before it connects.</summary>
public sealed class ServiceRolesTests
{
    private const string Owner = "Host=postgres;Database=kyberware;Username=kyberware;Password=owner";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Username=;Password=")] // Docker Compose, when the variables have no value
    [InlineData("Username=kyberware_edge;Password=p")]
    [InlineData("Host=pg;Port=5432;Database=kyberware;Username=kyberware_edge;Password=p;SSL Mode=Require")]
    [InlineData("Username=kyberware_edge")] // a certificate, or a proxy that signs in
    public void ALoginOrNone_IsAccepted(string? edge) => _ = new ServiceRoles(Owner, null, edge, TextWriter.Null);

    [Theory]
    [InlineData("Username=;Password=p", "has a password, but no user name")]
    [InlineData("Username=kyberware_edge;Password=", "names the role kyberware_edge, but has no password")]
    [InlineData("Username=kyberware_edge; password = ", "names the role kyberware_edge, but has no password")]
    [InlineData("Username=kyberware_edge;Password=h\u00e1\u010dik", "printable ASCII")]
    [InlineData("kyberware_edge", "is not a connection string")]
    public void AnIncompleteLogin_NamesItsVariable(string edge, string reason)
    {
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(
            () => new ServiceRoles(Owner, null, edge, TextWriter.Null));

        Assert.Contains("ConnectionStrings__PostgresEdge", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }
}
