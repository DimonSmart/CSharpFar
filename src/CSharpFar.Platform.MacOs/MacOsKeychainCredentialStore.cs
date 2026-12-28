using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CSharpFar.Core.Abstractions;
using CSharpFar.FileSystem;

namespace CSharpFar.Platform.MacOs;

/// <summary>Stores passwords in the macOS user's default Keychain via Security.framework.</summary>
public sealed class MacOsKeychainCredentialStore : ICredentialStore
{
    private readonly MigratingCredentialStore _store;

    public MacOsKeychainCredentialStore(string configDirectory) =>
        _store = new(new KeychainVault(MigratingCredentialStore.NamespaceFor(configDirectory)),
            new FileCredentialStore(configDirectory));

    public void SavePassword(string credentialId, string password) => _store.SavePassword(credentialId, password);
    public string? TryReadPassword(string credentialId) => _store.TryReadPassword(credentialId);
    public void DeletePassword(string credentialId) => _store.DeletePassword(credentialId);

    private sealed class KeychainVault(string scope) : ICredentialStore
    {
        private const int Success = 0;
        private const int Duplicate = -25299;
        private const int ItemNotFound = -25300;

        public void SavePassword(string credentialId, string password) =>
            Invoke(() =>
            {
                using var query = CreateQuery(credentialId);
                using var attributes = new CfDictionary();
                attributes.SetData("kSecValueData", password);
                int status = Native.SecItemUpdate(query.Handle, attributes.Handle);
                if (status == ItemNotFound)
                {
                    query.SetData("kSecValueData", password);
                    status = Native.SecItemAdd(query.Handle, IntPtr.Zero);
                    // A competing creation may have occurred. Update only the
                    // exact scoped item; never delete/recreate a broader match.
                    if (status == Duplicate)
                    {
                        using var retryQuery = CreateQuery(credentialId);
                        status = Native.SecItemUpdate(retryQuery.Handle, attributes.Handle);
                    }
                }
                CheckStatus(status, "save");
                return true;
            });

        public string? TryReadPassword(string credentialId) =>
            Invoke(() =>
            {
                using var query = CreateQuery(credentialId);
                query.Set("kSecReturnData", Native.BooleanTrue);
                int status = Native.SecItemCopyMatching(query.Handle, out IntPtr result);
                try
                {
                    if (status == ItemNotFound) return null;
                    CheckStatus(status, "read");
                    if (result == IntPtr.Zero || Native.CFGetTypeID(result) != Native.CFDataGetTypeID())
                        throw new IOException("Keychain returned an invalid password value.");
                    int length = checked((int)Native.CFDataGetLength(result));
                    byte[] bytes = new byte[length];
                    try
                    {
                        if (length != 0) Marshal.Copy(Native.CFDataGetBytePtr(result), bytes, 0, length);
                        return Encoding.UTF8.GetString(bytes);
                    }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
                finally { if (result != IntPtr.Zero) Native.CFRelease(result); }
            });

        public void DeletePassword(string credentialId) =>
            Invoke(() =>
            {
                using var query = CreateQuery(credentialId);
                int status = Native.SecItemDelete(query.Handle);
                if (status != ItemNotFound) CheckStatus(status, "delete");
                return true;
            });

        private CfDictionary CreateQuery(string id)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            if (id.Contains('\0')) throw new ArgumentException("Credential IDs cannot contain NUL.", nameof(id));
            var query = new CfDictionary();
            try
            {
                query.Set("kSecClass", Native.SecurityConstant("kSecClassGenericPassword"));
                query.SetString("kSecAttrService", scope);
                query.SetString("kSecAttrAccount", id);
                // The ordinary login Keychain works for an unsigned terminal
                // tool, without requiring an app entitlement or access group.
                return query;
            }
            catch { query.Dispose(); throw; }
        }

        private static T Invoke<T>(Func<T> action)
        {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Keychain requires macOS.");
            try { return action(); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
            {
                throw new IOException("macOS Keychain is unavailable. Unlock the login Keychain or use a temporary connection without saving the password.", error);
            }
        }

        private static void CheckStatus(int status, string operation)
        {
            if (status != Success)
                throw new IOException($"macOS Keychain could not {operation} the credential (OSStatus {status}). Unlock or allow Keychain access, or use a temporary connection without saving the password.");
        }
    }

    private sealed class CfDictionary : IDisposable
    {
        private readonly List<IntPtr> _ownedValues = [];
        public IntPtr Handle { get; } = Native.CFDictionaryCreateMutable(IntPtr.Zero, 0, Native.CfKeyCallbacks, Native.CfValueCallbacks);

        public void Set(string key, IntPtr value)
        {
            if (Handle == IntPtr.Zero || value == IntPtr.Zero)
                throw new IOException("Cannot create Keychain query.");
            Native.CFDictionarySetValue(Handle, Native.SecurityConstant(key), value);
        }

        public void SetString(string key, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            OwnAndSet(key, Native.CFStringCreateWithBytes(IntPtr.Zero, bytes, bytes.Length, 0x08000100, 0));
        }

        public void SetData(string key, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            try { OwnAndSet(key, Native.CFDataCreate(IntPtr.Zero, bytes, bytes.Length)); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        private void OwnAndSet(string key, IntPtr value)
        {
            if (value == IntPtr.Zero) throw new IOException("Cannot create Keychain value.");
            _ownedValues.Add(value);
            Set(key, value);
        }

        public void Dispose()
        {
            // Release the dictionary's retained references, then our own.
            if (Handle != IntPtr.Zero) Native.CFRelease(Handle);
            foreach (IntPtr value in _ownedValues) Native.CFRelease(value);
        }
    }

    private static class Native
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        // Retain framework handles for process lifetime; exported constant
        // objects are owned by the frameworks and must not be released.
        private static readonly Lazy<IntPtr> SecurityHandle = new(() => NativeLibrary.Load(Security));
        private static readonly Lazy<IntPtr> CfHandle = new(() => NativeLibrary.Load(CoreFoundation));
        public static IntPtr SecurityConstant(string symbol) =>
            Marshal.ReadIntPtr(NativeLibrary.GetExport(SecurityHandle.Value, symbol));
        public static IntPtr BooleanTrue =>
            Marshal.ReadIntPtr(NativeLibrary.GetExport(CfHandle.Value, "kCFBooleanTrue"));
        public static IntPtr CfKeyCallbacks =>
            NativeLibrary.GetExport(CfHandle.Value, "kCFTypeDictionaryKeyCallBacks");
        public static IntPtr CfValueCallbacks =>
            NativeLibrary.GetExport(CfHandle.Value, "kCFTypeDictionaryValueCallBacks");

        [DllImport(Security)] internal static extern int SecItemAdd(IntPtr attributes, IntPtr result);
        [DllImport(Security)] internal static extern int SecItemUpdate(IntPtr query, IntPtr attributes);
        [DllImport(Security)] internal static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
        [DllImport(Security)] internal static extern int SecItemDelete(IntPtr query);

        [DllImport(CoreFoundation)] internal static extern IntPtr CFDictionaryCreateMutable(
            IntPtr allocator, nint capacity, IntPtr keyCallbacks, IntPtr valueCallbacks);
        [DllImport(CoreFoundation)] internal static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
        [DllImport(CoreFoundation)] internal static extern IntPtr CFStringCreateWithBytes(
            IntPtr allocator, byte[] bytes, nint length, uint encoding, byte isExternalRepresentation);
        [DllImport(CoreFoundation)] internal static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
        [DllImport(CoreFoundation)] internal static extern nuint CFGetTypeID(IntPtr value);
        [DllImport(CoreFoundation)] internal static extern nuint CFDataGetTypeID();
        [DllImport(CoreFoundation)] internal static extern nint CFDataGetLength(IntPtr data);
        [DllImport(CoreFoundation)] internal static extern IntPtr CFDataGetBytePtr(IntPtr data);
        [DllImport(CoreFoundation)] internal static extern void CFRelease(IntPtr value);
    }
}
