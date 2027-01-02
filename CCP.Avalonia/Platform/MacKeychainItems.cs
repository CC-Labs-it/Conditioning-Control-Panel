using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ConditioningControlPanel.Avalonia.Platform;

// Generic passwords in the local login keychain. Every query includes class, service
// and account, including deletes. Never put secret data in command arguments or files.
internal sealed class MacKeychainItems : IMacKeychainItems
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public (int Status, string? Value) Read(string service, string slot)
    {
        using var query = Query(service, slot);
        query.Set("kSecReturnData", Symbols.True);
        var status = SecItemCopyMatching(query.Handle, out var data);
        if (status != 0) return (status, null);
        Require(data);
        try
        {
            if (CFGetTypeID(data) != CFDataGetTypeID()) return (status, null);
            var length = checked((int)CFDataGetLength(data));
            if (length <= 0) return (status, null);
            var bytes = new byte[length];
            try
            {
                Marshal.Copy(Require(CFDataGetBytePtr(data)), bytes, 0, bytes.Length);
                return (status, Utf8.GetString(bytes));
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { CFRelease(data); }
    }

    public int Update(string service, string slot, string value)
    {
        using var query = Query(service, slot);
        using var changes = new Attributes();
        changes.SetData(value);
        return SecItemUpdate(query.Handle, changes.Handle);
    }

    public int Add(string service, string slot, string value)
    {
        using var attributes = Query(service, slot);
        attributes.SetData(value);
        return SecItemAdd(attributes.Handle, IntPtr.Zero);
    }

    public int Delete(string service, string slot)
    {
        using var query = Query(service, slot);
        return SecItemDelete(query.Handle);
    }

    private static Attributes Query(string service, string slot)
    {
        if (!MacKeychain.Allowed || string.IsNullOrEmpty(service) || string.IsNullOrEmpty(slot))
            throw new InvalidOperationException();
        var query = new Attributes();
        try
        {
            query.Set("kSecClass", Symbols.Key("kSecClassGenericPassword"));
            query.Set("kSecAttrSynchronizable", Symbols.False);
            query.SetText("kSecAttrService", service);
            query.SetText("kSecAttrAccount", slot);
            return query;
        }
        catch
        {
            query.Dispose();
            throw;
        }
    }

    private static IntPtr Require(IntPtr value) =>
        value != IntPtr.Zero ? value : throw new InvalidOperationException();

    // CFType callbacks retain keys and values. Balance our create references immediately
    // after insertion and release the dictionary once the synchronous call returns.
    private sealed class Attributes : IDisposable
    {
        internal IntPtr Handle { get; } = Require(CFDictionaryCreateMutable(IntPtr.Zero, 0,
            Symbols.KeyCallbacks, Symbols.ValueCallbacks));

        internal void Set(string key, IntPtr value) => CFDictionarySetValue(Handle, Symbols.Key(key), Require(value));

        internal void SetText(string key, string text)
        {
            var value = Require(CFStringCreateWithCharacters(IntPtr.Zero, text, text.Length));
            try { Set(key, value); }
            finally { CFRelease(value); }
        }

        internal void SetData(string text)
        {
            var bytes = Utf8.GetBytes(text);
            try
            {
                var value = Require(CFDataCreate(IntPtr.Zero, bytes, bytes.Length));
                try { Set("kSecValueData", value); }
                finally { CFRelease(value); }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        public void Dispose() => CFRelease(Handle);
    }

    private static class Symbols
    {
        // The frameworks stay loaded while their constant objects are in use. The callback
        // tables are exported structures, while CFBooleanRef and CFStringRef are pointers.
        private static readonly IntPtr Foundation = NativeLibrary.Load(Core);
        private static readonly IntPtr SecurityLibrary = NativeLibrary.Load(Security);
        internal static readonly IntPtr KeyCallbacks = NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryKeyCallBacks");
        internal static readonly IntPtr ValueCallbacks = NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryValueCallBacks");
        internal static readonly IntPtr True = Constant(Foundation, "kCFBooleanTrue");
        internal static readonly IntPtr False = Constant(Foundation, "kCFBooleanFalse");
        internal static IntPtr Key(string name) => Constant(SecurityLibrary, name);
        private static IntPtr Constant(IntPtr library, string name) =>
            Require(Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name)));
    }

    [DllImport(Security)] private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(Security)] private static extern int SecItemUpdate(IntPtr query, IntPtr changes);
    [DllImport(Security)] private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
    [DllImport(Security)] private static extern int SecItemDelete(IntPtr query);

    [DllImport(Core)] private static extern IntPtr CFDictionaryCreateMutable(
        IntPtr allocator, nint capacity, IntPtr keyCallbacks, IntPtr valueCallbacks);
    [DllImport(Core)] private static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
    [DllImport(Core)] private static extern IntPtr CFStringCreateWithCharacters(
        IntPtr allocator, [MarshalAs(UnmanagedType.LPWStr)] string text, nint length);
    [DllImport(Core)] private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);
    [DllImport(Core)] private static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(Core)] private static extern nint CFDataGetLength(IntPtr data);
    [DllImport(Core)] private static extern nuint CFDataGetTypeID();
    [DllImport(Core)] private static extern nuint CFGetTypeID(IntPtr value);
    [DllImport(Core)] private static extern void CFRelease(IntPtr value);
}
