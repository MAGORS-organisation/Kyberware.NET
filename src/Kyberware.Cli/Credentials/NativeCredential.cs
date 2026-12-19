using System.Runtime.InteropServices;

namespace Kyberware.Cli.Credentials;

/// <summary>
/// The Win32 <c>CREDENTIALW</c> structure (wincred.h), blittable so it can cross the
/// <see cref="LibraryImportAttribute"/> boundary by pointer without marshalling.
/// </summary>
/// <remarks>
/// Layout: <c>DWORD Flags; DWORD Type; LPWSTR TargetName; LPWSTR Comment; FILETIME LastWritten;
/// DWORD CredentialBlobSize; LPBYTE CredentialBlob; DWORD Persist; DWORD AttributeCount;
/// PCREDENTIAL_ATTRIBUTEW Attributes; LPWSTR TargetAlias; LPWSTR UserName</c>. <c>FILETIME</c> is two
/// <c>DWORD</c>s with 4-byte alignment, so it is declared as two <see cref="uint"/> fields here.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeCredential
{
    /// <summary><c>Flags</c>: zero for a new credential.</summary>
    public uint Flags;

    /// <summary><c>Type</c>: <c>CRED_TYPE_GENERIC</c> (1) for the CLI.</summary>
    public uint Type;

    /// <summary><c>TargetName</c>: a null-terminated UTF-16 string.</summary>
    public char* TargetName;

    /// <summary><c>Comment</c>: optional, null-terminated UTF-16.</summary>
    public char* Comment;

    /// <summary><c>LastWritten.dwLowDateTime</c>; ignored when writing.</summary>
    public uint LastWrittenLow;

    /// <summary><c>LastWritten.dwHighDateTime</c>; ignored when writing.</summary>
    public uint LastWrittenHigh;

    /// <summary><c>CredentialBlobSize</c>: the size of <see cref="CredentialBlob"/> in bytes.</summary>
    public uint CredentialBlobSize;

    /// <summary><c>CredentialBlob</c>: the secret bytes.</summary>
    public byte* CredentialBlob;

    /// <summary><c>Persist</c>: <c>CRED_PERSIST_LOCAL_MACHINE</c> (2) for the CLI.</summary>
    public uint Persist;

    /// <summary><c>AttributeCount</c>: zero for the CLI.</summary>
    public uint AttributeCount;

    /// <summary><c>Attributes</c>: none for the CLI.</summary>
    public nint Attributes;

    /// <summary><c>TargetAlias</c>: optional, null-terminated UTF-16.</summary>
    public char* TargetAlias;

    /// <summary><c>UserName</c>: a null-terminated UTF-16 string.</summary>
    public char* UserName;
}
