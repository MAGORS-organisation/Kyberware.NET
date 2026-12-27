using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Bootstrap;
using Kyberware.Control.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Verifies bootstrap configuration and hosted service behavior.
/// </summary>
public sealed class BootstrapServiceTests
{
    /// <summary>The default <c>Kyberware:Crypto:ApiKeyPrefix</c>, the name field a key must carry.</summary>
    private const string KeyName = "kyberware";

    /// <summary>"kyberware_", 8 base62 characters, "_", 43 characters.</summary>
    private const string WellFormedKey = "kyberware_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG";

    [Fact]
    public void BootstrapOptions_DefaultValues_AreSensible()
    {
        BootstrapOptions options = new();

        Assert.True(options.Enabled);
        Assert.Equal("default", options.DefaultTenantSlug);
        Assert.Equal("Default Tenant", options.DefaultTenantName);
        Assert.Equal("root-bootstrap", options.InitialKeyName);
        Assert.Null(options.InitialApiKey);
        Assert.Null(options.ExportKeyPath);
        Assert.False(options.AllowConsoleSecretOutput);
    }

    [Fact]
    public void FirstKeySource_WithNothingConfigured_IsNone()
    {
        Assert.Equal(FirstKeySource.None, ControlBootstrapService.ResolveFirstKeySource(new BootstrapOptions(), KeyName));
        Assert.Equal(
            FirstKeySource.None,
            ControlBootstrapService.ResolveFirstKeySource(new BootstrapOptions { InitialApiKey = "   " }, KeyName));
    }

    [Fact]
    public void FirstKeySource_WithAWellFormedKey_IsTheOperatorsKey_WhateverElseIsConfigured()
    {
        BootstrapOptions plain = new() { InitialApiKey = " " + WellFormedKey + "\n" };
        BootstrapOptions withOtherRoutes = new()
        {
            InitialApiKey = WellFormedKey,
            ExportKeyPath = "/tmp/kyberware-owner.key",
            AllowConsoleSecretOutput = true,
        };

        Assert.Equal(FirstKeySource.Operator, ControlBootstrapService.ResolveFirstKeySource(plain, KeyName));
        Assert.Equal(FirstKeySource.Operator, ControlBootstrapService.ResolveFirstKeySource(withOtherRoutes, KeyName));
    }

    [Theory]
    [InlineData("not-a-key")]
    [InlineData("kyberware_Ab3dEf7h_tooShort")]
    [InlineData("kyberware_Ab3d+f7h_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG")]
    [InlineData("kyberware_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG_extra")]
    [InlineData("abc_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG")]
    [InlineData("kyberware_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDE+/")]
    [InlineData("kyberware_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDEF\u00E9")]
    [InlineData("kyberware_Ab3dEf7h_0123456789abcdefghijklmnopqrstuvwxyzABCDE F")]
    public void FirstKeySource_WithAMalformedKey_IsMalformed_EvenWhenAGeneratedKeyCouldBeHandedOut(string key)
    {
        // A key the operator meant to supply must never be replaced silently by one they do not hold.
        BootstrapOptions options = new()
        {
            InitialApiKey = key,
            ExportKeyPath = "/tmp/kyberware-owner.key",
            AllowConsoleSecretOutput = true,
        };

        Assert.Equal(FirstKeySource.Malformed, ControlBootstrapService.ResolveFirstKeySource(options, KeyName));
    }

    [Fact]
    public void FirstKeySource_WithoutAKey_IsGenerated_OnlyWhenTheKeyHasAWayOut()
    {
        BootstrapOptions exported = new() { ExportKeyPath = "/tmp/kyberware-owner.key" };
        BootstrapOptions printed = new() { AllowConsoleSecretOutput = true };

        Assert.Equal(FirstKeySource.Generated, ControlBootstrapService.ResolveFirstKeySource(exported, KeyName));
        Assert.Equal(FirstKeySource.Generated, ControlBootstrapService.ResolveFirstKeySource(printed, KeyName));
    }

    [Fact]
    public async Task WhenBootstrapDisabled_StartAsyncReturnsEarlyWithoutError()
    {
        ServiceCollection services = new();
        ServiceProvider provider = services.BuildServiceProvider();

        BootstrapOptions options = new() { Enabled = false };
        TestOptionsMonitor<KyberwareControlOptions> control = new(new KyberwareControlOptions());
        using StringWriter console = new();

        using ControlBootstrapService service = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new TestOptionsMonitor<BootstrapOptions>(options),
            control,
            new KyberwareInstanceOperator(control),
            TimeProvider.System,
            NullLogger<ControlBootstrapService>.Instance,
            console);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(string.Empty, console.ToString());
    }

    [Fact]
    public void KeyBlock_CarriesTheDocumentedMarkerAndTheKey()
    {
        using StringWriter console = new();
        Guid tenant = Guid.NewGuid();

        ControlBootstrapService.WriteKeyBlock(console, "default", tenant, "kyberware_abcdefgh_secret");

        string text = console.ToString();
        Assert.Contains("KYBERWARE BOOTSTRAP OWNER KEY", text, StringComparison.Ordinal);
        Assert.Contains("kyberware_abcdefgh_secret", text, StringComparison.Ordinal);
        Assert.Contains(tenant.ToString(), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportKey_WritesTheKeyAndOnUnixOnlyForTheOwner()
    {
        string directory = Path.Combine(Path.GetTempPath(), "kyberware-bootstrap-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "nested", "owner.key");

        try
        {
            await ControlBootstrapService.ExportKeyAsync(path, "kyberware_abcdefgh_secret", CancellationToken.None);

            Assert.Equal("kyberware_abcdefgh_secret", (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Trim());

            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InstanceOperator_ConfiguredValueWinsOverDiscovery()
    {
        Guid configured = Guid.NewGuid();
        Guid discovered = Guid.NewGuid();
        KyberwareInstanceOperator instance = new(new TestOptionsMonitor<KyberwareControlOptions>(
            new KyberwareControlOptions { InstanceTenantId = configured }));

        instance.Discovered(discovered);

        Assert.True(instance.IsConfigured);
        Assert.Equal(configured, instance.TenantId);
        Assert.True(instance.IsOperator(configured));
        Assert.False(instance.IsOperator(discovered));
    }

    [Fact]
    public void InstanceOperator_WithoutConfiguration_UsesTheDiscoveredTenant()
    {
        Guid discovered = Guid.NewGuid();
        KyberwareInstanceOperator instance = new(new TestOptionsMonitor<KyberwareControlOptions>(new KyberwareControlOptions()));

        Assert.Null(instance.TenantId);
        Assert.False(instance.IsOperator(discovered));

        instance.Discovered(discovered);

        Assert.False(instance.IsConfigured);
        Assert.True(instance.IsOperator(discovered));
    }

    private sealed class TestOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public TestOptionsMonitor(T currentValue) => CurrentValue = currentValue;

        public T CurrentValue { get; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
