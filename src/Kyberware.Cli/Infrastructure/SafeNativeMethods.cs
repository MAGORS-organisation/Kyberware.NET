using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kyberware.Cli.Infrastructure;

/// <summary>The kernel32 function behind <see cref="StandardOutputPipe"/> on Windows.</summary>
[SupportedOSPlatform("windows")]
internal static partial class SafeNativeMethods
{
    /// <summary><c>STD_OUTPUT_HANDLE</c>: the standard output of the process.</summary>
    public const int StdOutputHandle = -11;

    private const string Kernel32 = "kernel32.dll";

    /// <summary>Returns a standard handle of the process (<c>GetStdHandle</c>); the process keeps owning it.</summary>
    /// <param name="standardHandle">Which handle, for example <see cref="StdOutputHandle"/>.</param>
    /// <returns>The handle; zero when the process has none, -1 on failure.</returns>
    [LibraryImport(Kernel32, EntryPoint = "GetStdHandle")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint GetStdHandle(int standardHandle);
}
