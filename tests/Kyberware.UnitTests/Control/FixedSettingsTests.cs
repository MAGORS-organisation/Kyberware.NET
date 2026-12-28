using Kyberware.Control.Configuration;
using Kyberware.Crypto;
using Kyberware.Persistence;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The settings that are not in <c>appsettings.json</c>, because an installation that changes one of them loses its short
/// links or its keys. The file set the same values until <c>1.0.0-a3</c>.
/// </summary>
public sealed class FixedSettingsTests
{
    [Fact]
    public void TheDefaults_AreTheValuesThatEachInstallationUses()
    {
        Assert.Equal("/qr", new KyberwareControlOptions().QrPathSuffix);
        Assert.Equal("default", new KyberwarePersistenceOptions().SlugSequenceName);
        Assert.Equal("kybsdk", new KyberwareIdentityOptions().SdkKeyName);
        Assert.Equal(4, new CryptoOptions().SlugFeistelRounds);
        Assert.Equal("kyberware", new CryptoOptions().ApiKeyPrefix);
    }
}
