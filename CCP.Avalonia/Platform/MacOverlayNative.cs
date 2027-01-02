using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Platform;

// arm64 AppKit ABI. Selectors are stable but window and view pointers are borrowed
// from Avalonia for a single call. Never retain one across a dispatcher callback.
internal static class MacOverlayNative
{
    static MacOverlayNative() { } // Never resolve selectors on a non-Mac host.
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(Graphics)] private static extern int CGWindowLevelForKey(int key);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern nint Get(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte Is(nint obj, nint sel, nint type);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte ReadBool(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetBool(nint obj, nint sel, byte value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Set(nint obj, nint sel, nint value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetDouble(nint obj, nint sel, double value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Order(nint obj, nint sel, nint mode, nint other);

    private static readonly nint IsKind = sel_registerName("isKindOfClass:");
    private static readonly nint Window = sel_registerName("window");
    private static readonly nint Ignores = sel_registerName("ignoresMouseEvents");
    private static readonly nint SetIgnores = sel_registerName("setIgnoresMouseEvents:");
    private static readonly nint Shadow = sel_registerName("setHasShadow:");
    private static readonly nint Behavior = sel_registerName("collectionBehavior");
    private static readonly nint SetBehavior = sel_registerName("setCollectionBehavior:");
    private static readonly nint Level = sel_registerName("level");
    private static readonly nint SetLevel = sel_registerName("setLevel:");
    private static readonly nint Alpha = sel_registerName("setAlphaValue:");
    private static readonly nint Front = sel_registerName("orderFront:");
    private static readonly nint Number = sel_registerName("windowNumber");
    private static readonly nint Relative = sel_registerName("orderWindow:relativeTo:");
    private static readonly nint Key = sel_registerName("isKeyWindow");
    private static readonly nint Opaque = sel_registerName("isOpaque");
    internal static readonly nint ContentView = sel_registerName("contentView");
    internal static readonly nint MouseLocation = sel_registerName("mouseLocationOutsideOfEventStream");
    internal static readonly nint ConvertFromWindow = sel_registerName("convertPoint:fromView:");
    internal static readonly nint Flipped = sel_registerName("isFlipped");

    internal static bool Flag(nint obj, nint sel) => ReadBool(obj, sel) != 0;
    internal static bool Loaded => objc_getClass("NSWindow") != 0;

    internal static nint Resolve(TopLevel window)
    {
        var handle = window.TryGetPlatformHandle();
        if (!MacOverlay.Supports(handle)) return 0;
        var obj = handle!.Handle;
        if (Is(obj, IsKind, objc_getClass("NSView")) != 0) obj = Get(obj, Window);
        return obj != 0 && Is(obj, IsKind, objc_getClass("NSWindow")) != 0 ? obj : 0;
    }

    internal static bool Ignore(nint w, bool value)
    {
        if (Flag(w, Ignores) == value) return true;
        SetBool(w, SetIgnores, value ? (byte)1 : (byte)0);
        return Flag(w, Ignores) == value;
    }

    internal static bool Passive(nint w) => Flag(w, Ignores) && !Flag(w, Key) && !Flag(w, Opaque);

    // kCGNormalWindowLevelKey and kCGFloatingWindowLevelKey. No system or screen-saver levels.
    internal static bool Stack(nint w, bool pinned)
    {
        int level = CGWindowLevelForKey(pinned ? 5 : 4);
        if (Get(w, Level) != level) Set(w, SetLevel, level);
        return Get(w, Level) == level;
    }

    internal static bool Configure(nint w, bool pinned)
    {
        SetBool(w, Shadow, 0);
        if (Get(w, Behavior) != MacOverlay.Spaces) Set(w, SetBehavior, MacOverlay.Spaces);
        return Stack(w, pinned) && (Get(w, Behavior) & MacOverlay.Spaces) == MacOverlay.Spaces;
    }

    internal static void Opacity(nint w, double alpha) => SetDouble(w, Alpha, Math.Clamp(alpha, 0, 1));
    internal static void Raise(nint w) => Set(w, Front, 0);

    internal static bool Restack(nint w, nint anchor, bool above)
    {
        var number = Get(anchor, Number);
        if (number <= 0 || w == anchor || Get(w, Level) != Get(anchor, Level)) return false;
        Order(w, Relative, above ? 1 : -1, number);
        return true;
    }
}
