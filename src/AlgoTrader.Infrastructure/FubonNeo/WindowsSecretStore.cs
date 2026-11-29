using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using AlgoTrader.Application.Abstractions;

namespace AlgoTrader.Infrastructure.FubonNeo;

/// <summary>
/// Windows secret store. Credential Manager is preferred. If that write fails, the secret is
/// DPAPI-protected under LocalAppData and is not placed in appsettings, logs, or SQLite.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecretStore : ISecretStore
{
    public bool IsPersistent => true;

    public void Save(string key, string secret)
    {
        if (!TryCredWrite(key, secret))
        {
            var path = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, protectedBytes);
        }
    }

    public string? TryRead(string key)
    {
        var fromCredential = TryCredRead(key);
        if (fromCredential is not null)
        {
            return fromCredential;
        }

        var path = PathFor(key);
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    public void Delete(string key)
    {
        TryCredDelete(key);
        var path = PathFor(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string PathFor(string key)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlgoTrader", "secrets");
        var safe = Convert.ToHexString(Encoding.UTF8.GetBytes(key));
        return Path.Combine(root, safe + ".bin");
    }

    private static bool TryCredWrite(string key, string secret)
    {
        var blob = Encoding.Unicode.GetBytes(secret);
        var credential = new NativeCredential
        {
            Type = 1,
            TargetName = "AlgoTrader/" + key,
            CredentialBlobSize = blob.Length,
            CredentialBlob = Marshal.AllocCoTaskMem(blob.Length),
            Persist = 2,
            UserName = "AlgoTrader",
        };
        try
        {
            Marshal.Copy(blob, 0, credential.CredentialBlob, blob.Length);
            return CredWrite(ref credential, 0);
        }
        finally
        {
            Marshal.FreeCoTaskMem(credential.CredentialBlob);
        }
    }

    private static string? TryCredRead(string key)
    {
        if (!CredRead("AlgoTrader/" + key, 1, 0, out var pointer))
        {
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    private static void TryCredDelete(string key) => CredDelete("AlgoTrader/" + key, 1, 0);

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr credential);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }
}
