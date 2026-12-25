using System.Collections;
using System.Reflection;

using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;

using Microsoft.Extensions.Configuration;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Keeps the shipped <c>appsettings.json</c> files free of keys that have no option.
/// </summary>
/// <remarks>
/// The configuration binder ignores a key without an option and says nothing. Such a key looks like a setting and has
/// no effect, for example when its option was removed and the file was forgotten.
/// </remarks>
public sealed class ShippedSettingsTests
{
    [Theory]
    [InlineData("Kyberware.Control", typeof(KyberwareControlOptions))]
    [InlineData("Kyberware.Edge", typeof(EdgeOptions))]
    public void EveryKyberwareKeyOfAppsettings_HasAnOption(string project, Type hostOptions)
    {
        IConfiguration shipped = new ConfigurationBuilder()
            .AddJsonFile(PathOf(project), optional: false, reloadOnChange: false)
            .Build();
        List<(string Section, Type Options)> options = [.. OptionsOf(hostOptions.Assembly)];

        string[] unknown =
        [
            .. shipped.GetSection("Kyberware").AsEnumerable()
                .Select(static setting => setting.Key)
                .Where(key => !options.Exists(option => Holds(option.Section, option.Options, key))),
        ];

        Assert.True(unknown.Length == 0, $"No option of {project} reads these keys: {string.Join(", ", unknown)}.");
    }

    /// <summary>The <c>appsettings.json</c> file that a service ships.</summary>
    internal static string PathOf(string project)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return Path.Combine(directory.FullName, "src", project, "appsettings.json");
    }

    /// <summary>The option classes of a service and of the modules that it uses, with their sections.</summary>
    private static IEnumerable<(string Section, Type Options)> OptionsOf(Assembly host)
    {
        Dictionary<string, Assembly> modules = new(StringComparer.Ordinal);
        Queue<Assembly> open = new([host]);

        while (open.TryDequeue(out Assembly? module))
        {
            if (!modules.TryAdd(module.GetName().Name!, module))
            {
                continue;
            }

            foreach (AssemblyName used in module.GetReferencedAssemblies())
            {
                if (used.Name!.StartsWith("Kyberware.", StringComparison.Ordinal))
                {
                    open.Enqueue(Assembly.Load(used));
                }
            }
        }

        return
            from type in modules.Values.SelectMany(static module => module.GetTypes())
            let section = type.GetField("SectionName", BindingFlags.Public | BindingFlags.Static)
            where section is { IsLiteral: true }
            select ((string)section.GetRawConstantValue()!, type);
    }

    /// <summary>Whether a key leads to a section, or to a property of its option class.</summary>
    private static bool Holds(string section, Type options, string key)
    {
        if ((section + ":").StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!key.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Type type = options;

        foreach (string name in key[(section.Length + 1)..].Split(':'))
        {
            // The entries of a list or a map have no property of their own.
            if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                return true;
            }

            PropertyInfo? property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

            if (property is null)
            {
                return false;
            }

            type = property.PropertyType;
        }

        return true;
    }
}
