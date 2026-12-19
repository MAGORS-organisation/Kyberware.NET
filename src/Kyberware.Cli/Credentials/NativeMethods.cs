using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kyberware.Cli.Credentials;

/// <summary>The advapi32 credential functions behind <see cref="WindowsCredentialStore"/>.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class NativeMethods
{
    /// <summary><c>CRED_TYPE_GENERIC</c>: a credential only the application that wrote it interprets.</summary>
    public const uint CredTypeGeneric = 1;

    /// <summary><c>CRED_PERSIST_LOCAL_MACHINE</c>: kept across logon sessions on this computer, not roamed.</summary>
    public const uint CredPersistLocalMachine = 2;

    /// <summary><c>CRED_MAX_CREDENTIAL_BLOB_SIZE</c>: the largest secret, in bytes.</summary>
    public const int CredMaxCredentialBlobSize = 5 * 512;

    /// <summary><c>ERROR_NOT_FOUND</c>: no credential with that target and type exists.</summary>
    public const int ErrorNotFound = 1168;

    private const string Advapi32 = "advapi32.dll";

    /// <summary>Creates or replaces a credential (<c>CredWriteW</c>).</summary>
    /// <param name="credential">The credential to write; the caller keeps every pointer in it pinned.</param>
    /// <param name="flags">Zero.</param>
    /// <returns><see langword="true"/> on success; otherwise read <see cref="Marshal.GetLastPInvokeError"/>.</returns>
    [LibraryImport(Advapi32, EntryPoint = "CredWriteW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CredWrite(NativeCredential* credential, uint flags);

    /// <summary>Reads a credential (<c>CredReadW</c>). A successful read must be released with <see cref="CredFree"/>.</summary>
    /// <param name="targetName">The target name.</param>
    /// <param name="type">The credential type.</param>
    /// <param name="reservedFlag">Zero.</param>
    /// <param name="credential">Receives a pointer to a <see cref="NativeCredential"/> owned by the system.</param>
    /// <returns><see langword="true"/> on success; otherwise read <see cref="Marshal.GetLastPInvokeError"/>.</returns>
    [LibraryImport(Advapi32, EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CredRead(string targetName, uint type, uint reservedFlag, out nint credential);

    /// <summary>Deletes a credential (<c>CredDeleteW</c>).</summary>
    /// <param name="targetName">The target name.</param>
    /// <param name="type">The credential type.</param>
    /// <param name="flags">Zero.</param>
    /// <returns><see langword="true"/> on success; otherwise read <see cref="Marshal.GetLastPInvokeError"/>.</returns>
    [LibraryImport(Advapi32, EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CredDelete(string targetName, uint type, uint flags);

    /// <summary>Releases a buffer returned by <see cref="CredRead"/> (<c>CredFree</c>).</summary>
    /// <param name="buffer">The buffer.</param>
    [LibraryImport(Advapi32, EntryPoint = "CredFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial void CredFree(nint buffer);
}
