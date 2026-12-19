using System.Reflection;

using Kyberware.Control.Features.Webhooks;

using Microsoft.Extensions.Configuration;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Keeps the coded webhook defaults equal to what the shipped control plane configures.
/// </summary>
/// <remarks>
/// A value that only <c>appsettings.json</c> sets makes a host without that file (a test host, an
/// embedded host, a trimmed deployment) retry on a different schedule from production, and nobody
/// notices until deliveries are dead lettered earlier than the documentation says.
/// </remarks>
public sealed class WebhookOptionsTests
{
    [Fact]
    public void CodedDefaults_MatchTheShippedAppsettings()
    {
        IConfiguration shipped = new ConfigurationBuilder()
            .AddJsonFile(ControlAppsettingsPath(), optional: false, reloadOnChange: false)
            .Build();

        WebhookOptions coded = new();
        WebhookOptions configured = new();
        shipped.GetSection(WebhookOptions.SectionName).Bind(configured);

        foreach (PropertyInfo property in typeof(WebhookOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            object? codedValue = property.GetValue(coded);
            object? configuredValue = property.GetValue(configured);

            Assert.True(
                Equals(codedValue, configuredValue),
                $"WebhookOptions.{property.Name} defaults to {codedValue}, but appsettings.json sets {configuredValue}.");
        }
    }

    private static string ControlAppsettingsPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return Path.Combine(directory.FullName, "src", "Kyberware.Control", "appsettings.json");
    }
}
