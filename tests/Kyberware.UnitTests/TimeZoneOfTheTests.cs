using System.Runtime.CompilerServices;

namespace Kyberware.UnitTests;

/// <summary>
/// The runner of the project has the time zone UTC. A test for a time that the server must read as UTC would pass there
/// also when the server reads it in its own time zone, so these tests run in a different one.
/// </summary>
internal static class TimeZoneOfTheTests
{
    /// <summary>Runs before the first test. On Windows, .NET does not read this variable, and the zone of the computer stays.</summary>
    [ModuleInitializer]
    internal static void Set() => Environment.SetEnvironmentVariable("TZ", "Asia/Kolkata");
}
