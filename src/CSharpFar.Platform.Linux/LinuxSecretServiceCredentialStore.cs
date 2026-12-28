using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CSharpFar.Core.Abstractions;
using CSharpFar.FileSystem;

namespace CSharpFar.Platform.Linux;

/// <summary>Stores user passwords in the desktop's D-Bus Secret Service through libsecret.</summary>
public sealed class LinuxSecretServiceCredentialStore : ICredentialStore
{
    private readonly MigratingCredentialStore _store;

    public LinuxSecretServiceCredentialStore(string configDirectory) =>
        _store = new(new SecretServiceVault(MigratingCredentialStore.NamespaceFor(configDirectory)),
            new FileCredentialStore(configDirectory));

    public void SavePassword(string credentialId, string password) => _store.SavePassword(credentialId, password);
    public string? TryReadPassword(string credentialId) => _store.TryReadPassword(credentialId);
    public void DeletePassword(string credentialId) => _store.DeletePassword(credentialId);

    private sealed class SecretServiceVault(string scope) : ICredentialStore
    {
        private const string Unavailable = "Linux Secret Service is unavailable. Install libsecret, start or unlock your desktop keyring, or use a temporary connection without saving the password.";

        public void SavePassword(string credentialId, string password) =>
            Invoke("save", credentialId, (service, attributes, cancellation) =>
            {
                byte[] bytes = Encoding.UTF8.GetBytes(password);
                IntPtr value = IntPtr.Zero;
                try
                {
                    // Explicit length preserves Unicode, NULs and newlines
                    // without any custom password encoding on disk.
                    value = Native.secret_value_new(bytes.Length == 0 ? new byte[1] : bytes, bytes.Length, "text/plain");
                    if (value == IntPtr.Zero) throw new IOException("Cannot create Secret Service password value.");
                    int success = Native.secret_service_store_sync(service, IntPtr.Zero,
                        attributes, null, "CSharpFar password", value, cancellation, out IntPtr error);
                    CheckError(error, "save");
                    if (success == 0) throw new IOException("Secret Service did not save the password.");
                    return true;
                }
                finally
                {
                    if (value != IntPtr.Zero) Native.secret_value_unref(value);
                    CryptographicOperations.ZeroMemory(bytes);
                }
            });

        public string? TryReadPassword(string credentialId) =>
            Invoke("read", credentialId, (service, attributes, cancellation) =>
            {
                IntPtr value = Native.secret_service_lookup_sync(service, IntPtr.Zero, attributes, cancellation, out IntPtr error);
                try
                {
                    CheckError(error, "read");
                    if (value == IntPtr.Zero)
                    {
                        // Lookup may return null when a matching locked item
                        // could not be unlocked. Do not treat that as absence.
                        if (HasMatchingItems(service, attributes, cancellation))
                            throw new IOException("The credential exists but is locked or unavailable.");
                        return null;
                    }
                    IntPtr data = Native.secret_value_get(value, out nuint length);
                    byte[] bytes = new byte[checked((int)length)];
                    try
                    {
                        if (bytes.Length != 0) Marshal.Copy(data, bytes, 0, bytes.Length);
                        return Encoding.UTF8.GetString(bytes);
                    }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }
                finally { if (value != IntPtr.Zero) Native.secret_value_unref(value); }
            });

        public void DeletePassword(string credentialId) =>
            Invoke("delete", credentialId, (service, attributes, cancellation) =>
            {
                // false with no error means no unlocked item matched.
                _ = Native.secret_service_clear_sync(service, IntPtr.Zero, attributes, cancellation, out IntPtr error);
                CheckError(error, "delete");
                if (HasMatchingItems(service, attributes, cancellation))
                    throw new IOException("The credential could not be deleted; unlock the keyring and retry.");
                return true;
            });

        private T Invoke<T>(string operation, string id, Func<IntPtr, IntPtr, IntPtr, T> action)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Secret Service requires Linux.");
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            if (id.Contains('\0')) throw new ArgumentException("Credential IDs cannot contain NUL.", nameof(id));
            try
            {
                using var attributes = new Attributes(scope, id);
                IntPtr cancellation = Native.g_cancellable_new();
                try
                {
                    // libsecret operations may otherwise block indefinitely on
                    // an unavailable service or a keyring unlock prompt.
                    using var timeout = new Timer(_ => Native.g_cancellable_cancel(cancellation), null,
                        TimeSpan.FromSeconds(45), Timeout.InfiniteTimeSpan);
                    IntPtr service = IntPtr.Zero;
                    try
                    {
                        // Open the named D-Bus service, rather than the generic
                        // libsecret password API's environment-selectable backend.
                        service = Native.secret_service_open_sync(Native.secret_service_get_type(),
                            "org.freedesktop.secrets", 2 /* OPEN_SESSION */, cancellation, out IntPtr error);
                        CheckError(error, operation);
                        if (service == IntPtr.Zero) throw new IOException("Secret Service did not open a session.");
                        return action(service, attributes.Handle, cancellation);
                    }
                    finally
                    {
                        timeout.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        if (service != IntPtr.Zero) Native.g_object_unref(service);
                    }
                }
                finally { Native.g_object_unref(cancellation); }
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new IOException(Unavailable, error);
            }
            catch (IOException error)
            {
                throw new IOException($"Could not {operation} credential. {Unavailable}", error);
            }
        }

        private static bool HasMatchingItems(IntPtr service, IntPtr attributes, IntPtr cancellation)
        {
            IntPtr items = Native.secret_service_search_sync(service, IntPtr.Zero,
                attributes, 2 /* SEARCH_ALL */, cancellation, out IntPtr error);
            try
            {
                CheckError(error, "search");
                return items != IntPtr.Zero;
            }
            finally
            {
                for (IntPtr item = items; item != IntPtr.Zero; item = Marshal.ReadIntPtr(item, IntPtr.Size))
                    Native.g_object_unref(Marshal.ReadIntPtr(item));
                if (items != IntPtr.Zero) Native.g_list_free(items);
            }
        }

        private static void CheckError(IntPtr error, string operation)
        {
            if (error == IntPtr.Zero) return;
            try
            {
                // Native error messages may contain backend details; do not
                // surface arbitrary strings from secret providers in logs/UI.
                int code = Marshal.ReadInt32(error, sizeof(uint));
                throw new IOException($"Secret Service {operation} failed (native error {code}).");
            }
            finally { Native.g_error_free(error); }
        }
    }

    private sealed class Attributes : IDisposable
    {
        private readonly IntPtr _glib;
        private readonly List<IntPtr> _strings = [];
        public IntPtr Handle { get; }

        public Attributes(string scope, string id)
        {
            _glib = NativeLibrary.Load(Native.Glib);
            try
            {
                Handle = Native.g_hash_table_new(NativeLibrary.GetExport(_glib, "g_str_hash"),
                    NativeLibrary.GetExport(_glib, "g_str_equal"));
                Add("application", scope);
                Add("credential-id", id);
            }
            catch { Dispose(); throw; }
        }

        private void Add(string key, string value)
        {
            IntPtr keyPointer = Marshal.StringToCoTaskMemUTF8(key);
            _strings.Add(keyPointer);
            IntPtr valuePointer = Marshal.StringToCoTaskMemUTF8(value);
            _strings.Add(valuePointer);
            _ = Native.g_hash_table_insert(Handle, keyPointer, valuePointer);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) Native.g_hash_table_unref(Handle);
            foreach (IntPtr pointer in _strings) Marshal.FreeCoTaskMem(pointer);
            if (_glib != IntPtr.Zero) NativeLibrary.Free(_glib);
        }
    }

    private static class Native
    {
        internal const string Glib = "libglib-2.0.so.0";
        private const string Gio = "libgio-2.0.so.0";
        private const string GObject = "libgobject-2.0.so.0";
        private const string Secret = "libsecret-1.so.0";

        [DllImport(Glib)] internal static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);
        [DllImport(Glib)] internal static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);
        [DllImport(Glib)] internal static extern void g_hash_table_unref(IntPtr table);
        [DllImport(Glib)] internal static extern void g_error_free(IntPtr error);
        [DllImport(Glib)] internal static extern void g_list_free(IntPtr list);
        [DllImport(Gio)] internal static extern IntPtr g_cancellable_new();
        [DllImport(Gio)] internal static extern void g_cancellable_cancel(IntPtr cancellation);
        [DllImport(GObject)] internal static extern void g_object_unref(IntPtr instance);

        [DllImport(Secret)] internal static extern nuint secret_service_get_type();
        [DllImport(Secret)] internal static extern IntPtr secret_service_open_sync(nuint serviceType,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceBusName, int flags, IntPtr cancellation, out IntPtr error);
        [DllImport(Secret)] internal static extern int secret_service_store_sync(IntPtr service, IntPtr schema,
            IntPtr attributes, [MarshalAs(UnmanagedType.LPUTF8Str)] string? collection,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string label,
            IntPtr password, IntPtr cancellation, out IntPtr error);
        [DllImport(Secret)] internal static extern IntPtr secret_service_lookup_sync(IntPtr service, IntPtr schema,
            IntPtr attributes, IntPtr cancellation, out IntPtr error);
        [DllImport(Secret)] internal static extern int secret_service_clear_sync(IntPtr service, IntPtr schema,
            IntPtr attributes, IntPtr cancellation, out IntPtr error);
        [DllImport(Secret)] internal static extern IntPtr secret_service_search_sync(IntPtr service, IntPtr schema,
            IntPtr attributes, int flags, IntPtr cancellation, out IntPtr error);
        [DllImport(Secret)] internal static extern IntPtr secret_value_new(byte[] value, nint length,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string contentType);
        [DllImport(Secret)] internal static extern IntPtr secret_value_get(IntPtr value, out nuint length);
        [DllImport(Secret)] internal static extern void secret_value_unref(IntPtr value);
    }
}
