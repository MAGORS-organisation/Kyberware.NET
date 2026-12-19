using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Verifies the public auth and OIDC configuration endpoint response models.
/// </summary>
public sealed class AuthConfigTests
{
    [Fact]
    public void WhenOidcNotConfigured_ReturnsOidcDisabled()
    {
        KyberwareIdentityOptions identity = new();
        identity.Oidc.Authority = null;

        IOptions<KyberwareIdentityOptions> options = Options.Create(identity);
        KyberwareOidcOptions oidc = options.Value.Oidc;

        AuthConfigResponse response = new()
        {
            OidcEnabled = oidc.IsConfigured,
            Authority = oidc.IsConfigured ? oidc.Authority : null,
            ClientId = oidc.IsConfigured ? oidc.ClientId : null,
            Audience = oidc.IsConfigured ? oidc.Audience : null,
            Scopes = oidc.IsConfigured ? [.. oidc.Scopes] : [],
        };

        Assert.False(response.OidcEnabled);
        Assert.Null(response.Authority);
        Assert.Null(response.ClientId);
        Assert.Empty(response.Scopes);
    }

    [Fact]
    public void WhenOidcConfigured_ReturnsConfigDetails()
    {
        KyberwareIdentityOptions identity = new();
        identity.Oidc.Authority = "https://auth.example.com/realms/kyberware";
        identity.Oidc.ClientId = "kyberware-admin";
        identity.Oidc.Audience = "kyberware-control";

        IOptions<KyberwareIdentityOptions> options = Options.Create(identity);
        KyberwareOidcOptions oidc = options.Value.Oidc;

        AuthConfigResponse response = new()
        {
            OidcEnabled = oidc.IsConfigured,
            Authority = oidc.IsConfigured ? oidc.Authority : null,
            ClientId = oidc.IsConfigured ? oidc.ClientId : null,
            Audience = oidc.IsConfigured ? oidc.Audience : null,
            Scopes = oidc.IsConfigured ? [.. oidc.Scopes] : [],
        };

        Assert.True(response.OidcEnabled);
        Assert.Equal("https://auth.example.com/realms/kyberware", response.Authority);
        Assert.Equal("kyberware-admin", response.ClientId);
        Assert.Equal("kyberware-control", response.Audience);
        Assert.Contains("openid", response.Scopes);
    }
}
