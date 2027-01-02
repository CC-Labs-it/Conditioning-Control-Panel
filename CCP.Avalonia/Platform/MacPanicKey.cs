using System;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One fixed shortcut on the application's event target. This does not observe
/// arbitrary keys and cannot certify that the user's configured panic key is available.</summary>
internal sealed class MacPanicKey : IDisposable
{
    internal const uint Keyboard = 0x6B657962;  // kEventClassKeyboard, 'keyb'
    internal const uint Pressed = 5, Released = 6;
    internal const uint Signature = 0x43435070; // 'CCPp'
    private const int Unhandled = -9874;        // eventNotHandledErr

    // The target and its callbacks belong to the AppKit thread. A detached native handler
    // must never invoke an old shell, even when removing it failed during shutdown.
    private static MacPanicKey? _current;
    private static uint _serial;
    private readonly uint _id;
    private readonly IRegistration _api;
    private readonly Action _panic, _down, _up;
    private readonly LeashHoldToCut _repeats = new();
    private nint _shortcut, _handler;
    private bool _disposed;

    internal static MacPanicKey? Start(Action panic, Action down, Action up)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
            || SandboxNet.Active || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"))
            || !Dispatcher.UIThread.CheckAccess() || _current != null) return null;

        var key = new MacPanicKey(new Carbon(), ++_serial, panic, down, up);
        _current = key;
        return key.Connect() ? key : null;
    }

    internal interface IRegistration
    {
        int Install(uint id, out nint handler);
        int Register(uint id, out nint shortcut);
        int Unregister(nint shortcut);
        int Remove(nint handler);
    }

    internal MacPanicKey(IRegistration api, uint id, Action panic, Action down, Action up)
    {
        _api = api;
        _id = id;
        _panic = panic;
        _down = down;
        _up = up;
    }

    internal bool Connect()
    {
        if (_disposed || _handler != 0) return false;
        try
        {
            int status = _api.Install(_id, out var handler);
            if (status == 0 && handler != 0)
            {
                _handler = handler;
                status = _api.Register(_id, out var shortcut);
                if (status == 0 && shortcut != 0)
                {
                    _shortcut = shortcut;
                    return true;
                }
            }
            Log.Warning("Mac panic shortcut unavailable (OSStatus {Status})", status);
        }
        catch (Exception ex) { Log.Warning("Mac panic shortcut setup failed ({Type})", ex.GetType().Name); }
        Dispose();
        return false;
    }

    // Only the first down enters the ordinary panic path. A stale down cannot indefinitely
    // swallow the next press if macOS lost a release. The shell owns the actual hold policy.
    internal bool Route(uint eventClass, uint kind, uint signature, uint id, DateTime when)
    {
        if (_disposed || _shortcut == 0 || eventClass != Keyboard || signature != Signature || id != _id)
            return false;
        if (kind == Released)
        {
            if (_repeats.Held)
            {
                _repeats.Up();
                _up();
            }
            return true;
        }
        if (kind != Pressed) return false;

        bool held = _repeats.Held;
        if (!_repeats.Down(when, leashed: false).Repeat)
        {
            if (held) _up();
            _panic();
        }
        _down();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_current, this)) _current = null;
        _repeats.Up();
        if (_shortcut != 0) Close(_api.Unregister, _shortcut, "unregister");
        if (_handler != 0) Close(_api.Remove, _handler, "remove");
    }

    private static void Close(Func<nint, int> close, nint handle, string step)
    {
        try
        {
            var code = close(handle);
            if (code != 0) Log.Warning("Mac panic shortcut {Step} failed (OSStatus {Status})", step, code);
        }
        catch (Exception ex) { Log.Warning("Mac panic shortcut {Step} failed ({Type})", step, ex.GetType().Name); }
    }

    internal const string Framework = "/System/Library/Frameworks/Carbon.framework/Carbon";

    private sealed class Carbon : IRegistration
    {
        private const uint Escape = 0x35, ControlCommand = (1u << 12) | (1u << 8);
        private const uint DirectObject = 0x2D2D2D2D, HotKeyId = 0x686B6964; // '----', 'hkid'

        // EventTypeSpec and EventHotKeyID each contain exactly two UInt32 fields.
        [StructLayout(LayoutKind.Sequential)]
        private struct Pair
        {
            public uint First, Second;
            public Pair(uint first, uint second) { First = first; Second = second; }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int EventProc(nint next, nint evt, nint context);
        private static readonly EventProc Callback = OnEvent;
        private nint _target;

        public int Install(uint id, out nint handler)
        {
            handler = 0;
            _target = GetApplicationEventTarget();
            if (_target == 0) return -50;
            Pair[] kinds = { new(Keyboard, Pressed), new(Keyboard, Released) };
            return InstallEventHandler(_target, Callback, (uint)kinds.Length, kinds, (nint)id, out handler);
        }

        public int Register(uint id, out nint shortcut) =>
            RegisterEventHotKey(Escape, ControlCommand, new Pair(Signature, id), _target, 0, out shortcut);
        public int Unregister(nint shortcut) => UnregisterEventHotKey(shortcut);
        public int Remove(nint handler) => RemoveEventHandler(handler);

        private static int OnEvent(nint next, nint evt, nint context)
        {
            try
            {
                if (_current is not { } key || context != (nint)key._id || evt == 0) return Unhandled;
                nuint size = 0;
                if (GetEventParameter(evt, DirectObject, HotKeyId, out uint type, 8, ref size, out var pair) != 0
                    || size != 8 || type != HotKeyId) return Unhandled;
                return key.Route(GetEventClass(evt), GetEventKind(evt), pair.First, pair.Second,
                    DateTime.UnixEpoch.AddSeconds(GetEventTime(evt))) ? 0 : Unhandled;
            }
            catch (Exception ex)
            {
                // A managed exception must never unwind through the native event loop.
                Log.Error("Mac panic event failed ({Type})", ex.GetType().Name);
                return Unhandled;
            }
        }

        [DllImport(Framework)] private static extern nint GetApplicationEventTarget();
        [DllImport(Framework)] private static extern int InstallEventHandler(nint target, EventProc callback,
            uint count, [In] Pair[] kinds, nint context, out nint handler);
        [DllImport(Framework)] private static extern int RegisterEventHotKey(uint keyCode, uint modifiers,
            Pair hotKey, nint target, uint options, out nint shortcut);
        [DllImport(Framework)] private static extern int UnregisterEventHotKey(nint shortcut);
        [DllImport(Framework)] private static extern int RemoveEventHandler(nint handler);
        [DllImport(Framework)] private static extern uint GetEventClass(nint evt);
        [DllImport(Framework)] private static extern uint GetEventKind(nint evt);
        [DllImport(Framework)] private static extern double GetEventTime(nint evt);
        [DllImport(Framework)] private static extern int GetEventParameter(nint evt, uint name, uint desired,
            out uint actual, nuint capacity, ref nuint size, out Pair value);
    }
}
