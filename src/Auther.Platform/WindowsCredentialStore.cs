using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Auther.Contracts;

namespace Auther.Platform;

/// <summary>Stores API keys and OAuth tokens in Windows Credential Manager (advapi32).</summary>
public sealed class WindowsCredentialStore : ISecretStore
{
    private const string TargetPrefix = "Auther:";
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    public unsafe void SaveSecret(string keyId, string secretValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        var bytes = Encoding.UTF8.GetBytes(secretValue ?? string.Empty);
        var blobPtr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            if (bytes.Length > 0) Marshal.Copy(bytes, 0, blobPtr, bytes.Length);
            var cred = new CREDENTIAL
            {
                Type = CredTypeGeneric,
                TargetName = TargetPrefix + keyId,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName
            };
            if (!CredWriteW(ref cred, 0))
            {
                throw new InvalidOperationException(
                    $"Windows Credential Manager write failed for '{keyId}' (Win32 error {Marshal.GetLastWin32Error()}).");
            }
        }
        finally
        {
            // Wipe both copies of the plaintext (unmanaged blob, then managed buffer) before releasing them.
            if (bytes.Length > 0) NativeMemory.Clear((void*)blobPtr, (nuint)bytes.Length);
            CryptographicOperations.ZeroMemory(bytes);
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    public unsafe string? ReadSecret(string keyId)
    {
        if (string.IsNullOrWhiteSpace(keyId)) return null;
        if (!CredReadW(TargetPrefix + keyId, CredTypeGeneric, 0, out var credPtr))
            return null;

        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(credPtr);
            if (cred.CredentialBlob == nint.Zero || cred.CredentialBlobSize == 0)
                return string.Empty;
            var bytes = new byte[cred.CredentialBlobSize];
            try
            {
                Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                // Scrub the plaintext Credential Manager handed us before returning it to advapi32.
                NativeMemory.Clear((void*)cred.CredentialBlob, cred.CredentialBlobSize);
            }
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public void DeleteSecret(string keyId)
    {
        if (string.IsNullOrWhiteSpace(keyId)) return;
        CredDeleteW(TargetPrefix + keyId, CredTypeGeneric, 0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref CREDENTIAL userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out nint credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(nint buffer);
}
