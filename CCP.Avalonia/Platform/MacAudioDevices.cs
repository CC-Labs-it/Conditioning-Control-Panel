using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services.Speech;

namespace ConditioningControlPanel.Avalonia.Platform;

// Enumerate Core Audio endpoints without starting a stream or requesting microphone access.
internal static class MacAudioDevices
{
    internal const string Audio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string AV = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const uint Global = 0x676c6f62, Input = 0x696e7074, Output = 0x6f757470; // glob, inpt, outp
    private const uint Devices = 0x64657623, Streams = 0x73746d23, Name = 0x6c6e616d, Uid = 0x75696420;

    [StructLayout(LayoutKind.Sequential)]
    private struct Address(uint key, uint scope)
    {
        internal uint Selector = key, Scope = scope, Element = 0;
    }

    [DllImport(Audio)]
    private static extern int AudioObjectGetPropertyDataSize(uint id, ref Address property, uint size,
        nint qualifier, out uint dataSize);
    [DllImport(Audio)]
    private static extern int AudioObjectGetPropertyData(uint id, ref Address property, uint size,
        nint qualifier, ref uint dataSize, out nint value);
    [DllImport(Audio, EntryPoint = "AudioObjectGetPropertyData")]
    private static extern int ReadIds(uint id, ref Address property, uint size, nint qualifier,
        ref uint dataSize, [Out] uint[] ids);

    [DllImport(CF)] internal static extern void CFRelease(nint value);
    [DllImport(CF)] private static extern byte CFStringGetCString(nint value, [Out] byte[] bytes, nint length, uint encoding);

    internal static IReadOnlyList<SpeechInputDevice> List(bool input)
    {
        var list = new List<SpeechInputDevice> { new(-1, "System default") };
        if (!OperatingSystem.IsMacOSVersionAtLeast(15)) return list;
        var devices = new Address(Devices, Global);
        if (AudioObjectGetPropertyDataSize(1, ref devices, 0, 0, out var size) != 0 ||
            size == 0 || size % 4 != 0 || size > 65536) return list;
        var ids = new uint[size / 4];
        if (ReadIds(1, ref devices, 0, 0, ref size, ids) != 0) return list;
        var streams = new Address(Streams, input ? Input : Output);
        for (int i = 0; i < ids.Length && i < size / 4; i++)
        {
            uint id = ids[i];
            if (id == 0 || id > int.MaxValue ||
                AudioObjectGetPropertyDataSize(id, ref streams, 0, 0, out var length) != 0 || length < 4)
                continue;
            nint value = ReadString(id, Name);
            if (value == 0) continue;
            try
            {
                var bytes = new byte[4096];
                if (CFStringGetCString(value, bytes, bytes.Length, 0x08000100) == 0) continue;
                int end = Array.IndexOf(bytes, (byte)0);
                if (end > 0) list.Add(new((int)id, System.Text.Encoding.UTF8.GetString(bytes, 0, end)));
            }
            finally { CFRelease(value); }
        }
        return list;
    }

    // AudioQueue wants the stable UID as a CFString, not the ephemeral AudioObjectID.
    internal static nint CopyUid(int id) => ReadString(checked((uint)id), Uid);

    private static nint ReadString(uint id, uint key)
    {
        var address = new Address(key, Global);
        uint size = (uint)IntPtr.Size;
        return AudioObjectGetPropertyData(id, ref address, 0, 0, ref size, out var value) == 0
            && size == IntPtr.Size ? value : 0;
    }

    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Status(nint cls, nint selector, nint type);

    internal static int Authorization(bool camera)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || !NativeLibrary.TryLoad(AV, out var framework)) return -1;
        try
        {
            nint cls = objc_getClass("AVCaptureDevice");
            if (cls == 0 || !NativeLibrary.TryGetExport(framework, camera ? "AVMediaTypeVideo" : "AVMediaTypeAudio", out var symbol))
                return -1;
            nint type = Marshal.ReadIntPtr(symbol);
            return type == 0 ? -1 : (int)Status(cls, sel_registerName("authorizationStatusForMediaType:"), type);
        }
        finally { NativeLibrary.Free(framework); }
    }
}
