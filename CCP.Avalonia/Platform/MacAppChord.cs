using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;

namespace ConditioningControlPanel.Avalonia.Platform;

// Bind only named application commands. No event tap, unmodified keys or keyboard polling.
// A failed binding leaves the existing local command and its visibility checks intact.
internal static class MacAppChord
{
    internal static bool Translate(ChordMods mods, string key, out uint code, out uint flags)
    {
        code = 0;
        flags = 0;
        if (key == null || mods == ChordMods.None || ((int)mods & ~15) != 0) return false;
        // Carbon virtual key codes identify physical ANSI positions. Keep the two
        // emergency keys and OS navigation shortcuts outside this set.
        if (mods == ChordMods.Shift || (mods & ChordMods.Win) != 0) return false;
        if ((mods & ChordMods.Ctrl) != 0) flags |= 1u << 12;
        if ((mods & ChordMods.Alt) != 0) flags |= 1u << 11;
        if ((mods & ChordMods.Shift) != 0) flags |= 1u << 9;
        var name = key.ToUpperInvariant();
        if (name.Length == 2 && name[0] == 'D' && char.IsAsciiDigit(name[1])) name = name[1..];
        if (name.Length == 1)
        {
            const string ansi = "ASDFHGZXCV?BQWERYT123465=97-80]OU[IP?LJ'K;\\,/NM.";
            int index = ansi.IndexOf(name[0]);
            if (index >= 0 && char.IsAsciiLetterOrDigit(name[0])) { code = (uint)index; return true; }
        }
        code = name switch
        {
            "SPACE" => 49, "F1" => 122, "F2" => 120, "F3" => 99, "F4" => 118,
            "F5" => 96, "F6" => 97, "F7" => 98, "F8" => 100, "F9" => 101,
            "F10" => 109, "F11" => 103, "F12" => 111, _ => uint.MaxValue
        };
        return code != uint.MaxValue;
    }

    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint Domain = 0x43434170; // CCAp
    private const uint Keyboard = 0x6b657962;
    private const int Pass = -9874;
    private static readonly Dictionary<string, Binding> Active = new(StringComparer.Ordinal);
    private static readonly Handler Callback = Dispatch;
    private static uint _serial;
    private static nint _target, _handler;

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair(uint first, uint second)
    {
        internal uint First = first, Second = second;
    }
    private sealed class Binding(uint serial, nint handle, Action callback)
    {
        internal readonly uint Serial = serial;
        internal readonly nint Handle = handle;
        internal readonly Action Invoke = callback;
        internal bool Down;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Handler(nint next, nint evt, nint context);
    [DllImport(Carbon)] private static extern nint GetApplicationEventTarget();
    [DllImport(Carbon)] private static extern int InstallEventHandler(nint target, Handler callback, uint count,
        [In] Pair[] events, nint context, out nint handler);
    [DllImport(Carbon)] private static extern int RemoveEventHandler(nint handler);
    [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint key, uint modifiers, Pair id,
        nint target, uint options, out nint hotkey);
    [DllImport(Carbon)] private static extern int UnregisterEventHotKey(nint key);
    [DllImport(Carbon)] private static extern uint GetEventKind(nint evt);
    [DllImport(Carbon)] private static extern int GetEventParameter(nint evt, uint name, uint type, out uint actual,
        nuint capacity, out nuint size, out Pair value);

    internal static bool Arm(string id, ChordMods mods, string key, Action invoke)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || SandboxNet.Active ||
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") != null ||
            Environment.GetEnvironmentVariable("CI") != null || !Dispatcher.UIThread.CheckAccess() ||
            id is not ("quick-recal" or "emi" or "camera")) return false;
        Disarm(id);
        if (!Translate(mods, key, out uint code, out uint flags)) return false;
        try
        {
            if (_handler == 0)
            {
                _target = GetApplicationEventTarget();
                Pair[] spec = { new(Keyboard, 5), new(Keyboard, 6) };
                if (_target == 0 || InstallEventHandler(_target, Callback, 2, spec, 0, out var handler) != 0 ||
                    handler == 0) return false;
                _handler = handler;
                Dispatcher.UIThread.ShutdownStarted += Shutdown;
            }
            uint serial = ++_serial;
            if (RegisterEventHotKey(code, flags, new(Domain, serial), _target, 0, out var handle) != 0 ||
                handle == 0) return false;
            Active.Add(id, new(serial, handle, invoke));
            return true;
        }
        catch { return false; }
        finally { ReleaseWhenEmpty(); }
    }

    internal static void Disarm(string id)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Disarm(id));
            return;
        }
        if (!Active.Remove(id, out var item)) return;
        try { UnregisterEventHotKey(item.Handle); }
        catch { }
        ReleaseWhenEmpty();
    }

    private static void Shutdown(object? sender, EventArgs e)
    {
        foreach (var id in new List<string>(Active.Keys)) Disarm(id);
    }

    private static void ReleaseWhenEmpty()
    {
        if (_handler == 0 || Active.Count != 0) return;
        Dispatcher.UIThread.ShutdownStarted -= Shutdown;
        try { RemoveEventHandler(_handler); }
        catch { }
        _handler = _target = 0;
    }

    private static int Dispatch(nint next, nint evt, nint context)
    {
        try
        {
            const uint direct = 0x2d2d2d2d, hotKeyId = 0x686b6964;
            if (evt == 0 || GetEventParameter(evt, direct, hotKeyId, out uint actual, 8, out nuint size,
                    out var id) != 0 || size != 8 || actual != hotKeyId || id.First != Domain) return Pass;
            uint kind = GetEventKind(evt);
            if (kind is not (5 or 6)) return Pass;
            foreach (var pair in Active)
            {
                var item = pair.Value;
                if (item.Serial != id.Second) continue;
                if (kind == 6) item.Down = false;
                else if (!item.Down)
                {
                    item.Down = true;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Active.TryGetValue(pair.Key, out var current) && ReferenceEquals(item, current)) item.Invoke();
                    });
                }
                return 0;
            }
        }
        catch { }
        return Pass;
    }
}
