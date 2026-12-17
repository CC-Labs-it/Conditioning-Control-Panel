using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The panic key's global listener on X11 / XWayland: the twin of WPF's WH_KEYBOARD_LL hook
/// (ConditioningControlPanel/Services/Input/GlobalKeyboardHook.cs).
///
/// <para><b>XInput2 raw key events, not XGrabKey.</b> The WPF hook is modifier-blind and does NOT
/// consume the keystroke (PanicPolicy.HookBoundBaseKeys). XGrabKey would swallow the key from every
/// other X client, so with the default Escape nothing else could see Escape while CCP runs.
/// <c>XI_RawKeyPress</c> selected on the root window is delivered to us AND the focused client,
/// regardless of modifiers - exactly the hook's semantics. Reach is the same as a grab: while any
/// X11 client (XWayland) has focus. Native Wayland windows are the portal's job.</para>
///
/// <para>Own display connection, used only by the listener thread, so no Xlib call ever races
/// the overlay shim's display. The configured key is re-resolved on that thread whenever the
/// setting changes, so a rebind needs no restart.</para>
/// </summary>
internal static class X11PanicKey
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXi = "libXi.so.6";
    // Values and offsets from the compiler against X11/extensions/XInput2.h on x86_64.
    private const int MappingNotify = 34, GenericEvent = 35, XI_RawKeyPress = 13, XI_RawKeyRelease = 14, XI_RawButtonPress = 15, XIAllMasterDevices = 1;
    private const int XEventSize = 192, CookieExtension = 32, CookieEvType = 36, CookieData = 48, RawDetail = 56;

    [StructLayout(LayoutKind.Sequential)]
    private struct XIEventMask { public int DeviceId; public int MaskLen; public IntPtr Mask; }

    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)] private static extern bool XQueryExtension(IntPtr display, string name, out int opcode, out int evBase, out int errBase);
    [DllImport(LibX11)] private static extern int XNextEvent(IntPtr display, IntPtr ev);
    [DllImport(LibX11)] private static extern bool XGetEventData(IntPtr display, IntPtr cookie);
    [DllImport(LibX11)] private static extern void XFreeEventData(IntPtr display, IntPtr cookie);
    [DllImport(LibX11)] private static extern int XFlush(IntPtr display);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern int XRefreshKeyboardMapping(IntPtr mappingEvent);
    [DllImport(LibX11)] internal static extern ulong XStringToKeysym(string name);
    [DllImport(LibX11)] private static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);
    [DllImport(LibXi)] private static extern int XIQueryVersion(IntPtr display, ref int major, ref int minor);
    [DllImport(LibXi)] private static extern int XISelectEvents(IntPtr display, IntPtr window, ref XIEventMask mask, int count);

    // Countdown handlers post to the UI thread and never consume input.
    internal static event Action? CountdownPress;
    internal static void RouteCountdownPress(int eventType, int detail)
    {
        if (eventType == XI_RawKeyPress || eventType == XI_RawButtonPress && detail is 1 or 3)
            CountdownPress?.Invoke();
    }

    [DllImport(LibX11)] private static extern IntPtr XkbGetMap(IntPtr display, uint which, uint device);
    [DllImport(LibX11)] private static extern int XkbGetNames(IntPtr display, uint which, IntPtr keyboard);
    [DllImport(LibX11)] private static extern void XkbFreeKeyboard(IntPtr keyboard, uint which, bool freeAll);

    // XKBstr.h XkbDescRec. Keep native pointer alignment on both 32 and 64 bit.
    [StructLayout(LayoutKind.Sequential)]
    private struct XkbDesc
    {
        public IntPtr Display;
        public ushort Flags, Device;
        public byte MinKeycode, MaxKeycode;
        public IntPtr Controls, Server, Map, Indicators, Names, Compat, Geometry;
    }

    private static bool IsOem102(string? name) =>
        string.Equals(name?.Trim(), "OemBackslash", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name?.Trim(), "Oem102", StringComparison.OrdinalIgnoreCase);

    /// <summary>WPF GlobalKeyboardHook.cs:115 uses VK_OEM_102, not the symbol it produces.
    /// Resolve that key by its active XKB name, LSGT; on UK layouts "less" belongs to comma.</summary>
    internal static int KeycodeOf(IntPtr display, string? name)
    {
        if (!IsOem102(name))
        {
            var sym = KeysymOf(name);
            return sym == 0 ? 0 : XKeysymToKeycode(display, sym);
        }
        var keyboard = XkbGetMap(display, 0, 0x0100); // XkbUseCoreKbd, descriptor only
        if (keyboard == IntPtr.Zero) return 0;
        try
        {
            if (XkbGetNames(display, 1u << 9, keyboard) != 0) return 0; // XkbKeyNamesMask
            var desc = Marshal.PtrToStructure<XkbDesc>(keyboard);
            if (desc.Names == IntPtr.Zero) return 0;
            // XkbNamesRec: 5 atoms, 16 virtual modifiers, 32 indicators, 4 groups, then keys.
            var keys = Marshal.ReadIntPtr(desc.Names, 57 * IntPtr.Size);
            if (keys == IntPtr.Zero) return 0;
            for (int code = desc.MinKeycode; code <= desc.MaxKeycode; code++)
                if (Marshal.PtrToStringAnsi(IntPtr.Add(keys, code * 4), 4) == "LSGT") return code;
            return 0; // No ISO key: never arm a different key as a fallback.
        }
        finally { XkbFreeKeyboard(keyboard, 0, true); }
    }

    private static int _started;

    /// <summary>True once the listener is up: a panic press can actually arrive (LockCardWindow's
    /// strict-mode exit question, WPF PanicHook.IsInstalled).</summary>
    internal static bool IsListening => Volatile.Read(ref _started) == 1;

    private static volatile int _boundCode;

    /// <summary>The X keycode the configured key resolved to on the listener thread; 0 = the key
    /// cannot fire. Re-resolved on the next key event after a rebind or a keyboard layout change.</summary>
    internal static int BoundKeycode => _boundCode;

    /// <summary>Push-to-talk: the key name (read per press) and what a press does (listener thread).</summary>
    internal static volatile Func<string?>? PushToTalkKey;
    internal static volatile Action? PushToTalk;

    /// <summary>Chaos toy keybinds (WPF ChaosModeService's GlobalKeyboardHook): the bound key names
    /// (read per press) and what a press of one does (listener thread; post, never work). Raised
    /// AFTER the panic press so panic always goes first; ChaosToyRules.Match drops the panic key.
    /// Win32PanicKey reads the same pair.</summary>
    internal static volatile Func<string[]>? ToyKeys;
    internal static volatile Action<string>? ToyKey;

    /// <summary>The panic key came up (listener thread). The leash's hold-to-cut ends its hold here
    /// (WPF GlobalKeyboardHook.KeyReleased -> OnLeashKeyReleased). Handlers must post, never work.</summary>
    internal static volatile Action? PanicReleased;

    /// <summary>One raw key of the bound panic key: a press runs <paramref name="onPress"/> exactly as
    /// before; a release only tells <see cref="PanicReleased"/>. False for any other key.</summary>
    internal static bool Route(bool press, int keycode, Action onPress)
    {
        if (_boundCode == 0 || keycode != _boundCode) return false;
        if (press) onPress();
        else PanicReleased?.Invoke();
        return true;
    }

    // Keyword input must never prevent panic or the remaining listener handlers from running.
    // The callback is installed by the keyword source when that source is available.
    internal static volatile Action<IntPtr, int>? KeywordPress;

    internal static void RoutePress(int keycode, Action onPress, Action<int>? keyword)
    {
        Route(true, keycode, onPress);
        RouteKeyword(keycode, keyword);
    }

    // After the panic (or the video Escape) has had the press: keyword input never blocks either.
    internal static void RouteKeyword(int keycode, Action<int>? keyword)
    {
        try { keyword?.Invoke(keycode); }
        catch (Exception ex) { Log.Warning(ex, "Keyword input failed"); }
    }

    [DllImport(LibX11)] private static extern int XQueryKeymap(IntPtr display, byte[] keys);
    private static IntPtr _queryDisplay;
    private static readonly object QueryGate = new();

    /// <summary>Is the panic key physically down right now (XQueryKeymap on its own connection, never
    /// the listener's)? Null = unknown (listener not up, no X). XWayland releases its keys when focus
    /// leaves for a native Wayland window, so a lost key-up reads as up here.</summary>
    internal static bool? IsPanicKeyDown()
    {
        var code = _boundCode;
        if (!IsListening || code is <= 0 or > 255) return null;
        lock (QueryGate)
        {
            try
            {
                if (_queryDisplay == IntPtr.Zero) _queryDisplay = XOpenDisplay(IntPtr.Zero);
                if (_queryDisplay == IntPtr.Zero) return null;
                var keys = new byte[32];
                XQueryKeymap(_queryDisplay, keys);
                return (keys[code >> 3] & (1 << (code & 7))) != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
        }
    }

    /// <summary>Test seam: the keycode a test routes as the panic key.</summary>
    internal static void BindKeycodeForTest(int code) => _boundCode = code;

    /// <summary>Starts the listener once. <paramref name="onPress"/> runs on the listener thread for
    /// every press of <paramref name="currentKey"/>() (read per event, so rebinds apply live).
    /// False when there is no X display or no XInput 2.2 - the caller logs and relies on the tray.</summary>
    internal static bool Start(Func<string?> currentKey, Action onPress)
    {
        if (!OperatingSystem.IsLinux() || Interlocked.Exchange(ref _started, 1) == 1) return false;
        IntPtr display = IntPtr.Zero;
        int opcode;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero || !XQueryExtension(display, "XInputExtension", out opcode, out _, out _))
                return Fail("no X display or no XInputExtension");
            int major = 2, minor = 2;
            if (XIQueryVersion(display, ref major, ref minor) != 0) return Fail("XInput 2.2 unavailable");

            var bits = Marshal.AllocHGlobal(4);   // bit 13 (XI_RawKeyPress) lives in the first 4 mask bytes
            Marshal.WriteInt32(bits, (1 << XI_RawKeyPress) | (1 << XI_RawKeyRelease) | (1 << XI_RawButtonPress));
            var mask = new XIEventMask { DeviceId = XIAllMasterDevices, MaskLen = 4, Mask = bits };
            XISelectEvents(display, XDefaultRootWindow(display), ref mask, 1);
            XFlush(display);
            Marshal.FreeHGlobal(bits);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Fail(ex.Message);
        }

        new Thread(() => Listen(display, opcode, currentKey, onPress)) { IsBackground = true, Name = "panic-key-x11" }.Start();
        Log.Information("Panic key: listening for XInput2 raw key presses (X11/XWayland focus)");
        return true;

        bool Fail(string why)
        {
            if (display != IntPtr.Zero) XCloseDisplay(display);
            _started = 0;
            Log.Warning("Panic key: X11 listener unavailable ({Why}); the tray's Stop everything is the panic control", why);
            return false;
        }
    }

    private static void Listen(IntPtr display, int opcode, Func<string?> currentKey, Action onPress)
    {
        var ev = Marshal.AllocHGlobal(XEventSize);
        string? boundName = null, pauseName = null;
        int pauseCode = 0, escapeCode = 0, tabCode = 0, leftAltCode = 0, rightAltCode = 0;
        bool escapeDown = false, pauseDown = false;
        void ResolveFixedKeys()
        {
            escapeCode = XKeysymToKeycode(display, KeysymOf("Escape"));
            tabCode = XKeysymToKeycode(display, KeysymOf("Tab"));
            leftAltCode = XKeysymToKeycode(display, KeysymOf("LeftAlt"));
            rightAltCode = XKeysymToKeycode(display, KeysymOf("RightAlt"));
        }
        ResolveFixedKeys();
        string? lastTried = null, failLoggedFor = null;   // row C59: a failing lookup is logged once per binding
        void Resolve()
        {
            var name = currentKey();
            if (name != boundName)
            {
                lastTried = name;
                _boundCode = ResolveKeycode(name, n => KeycodeOf(display, n));
                boundName = name;   // after the lookup: one that threw is tried again at the next event
            }
            var pause = CoreSettings.Current.PauseKey;
            if (pause != pauseName)
            {
                pauseName = pause;
                pauseCode = KeycodeOf(display, pause);
                pauseDown = false;
            }
        }
        Resolve();
        while (true)
        {
            try
            {
                XNextEvent(display, ev);
                if (Marshal.ReadInt32(ev) == MappingNotify)
                {
                    // Layout/keymap change: refresh Xlib's cache and re-resolve the keycode.
                    XRefreshKeyboardMapping(ev);
                    ResolveFixedKeys();
                    boundName = null;
                    pauseName = null;
                    Resolve();
                    continue;
                }
                if (Marshal.ReadInt32(ev) != GenericEvent || Marshal.ReadInt32(ev, CookieExtension) != opcode) continue;
                if (!XGetEventData(display, ev)) continue;
                int keycode = -1;
                ulong eventTime = 0;
                var evType = Marshal.ReadInt32(ev, CookieEvType);
                if (evType is XI_RawKeyPress or XI_RawKeyRelease or XI_RawButtonPress)
                {
                    var data = Marshal.ReadIntPtr(ev, CookieData);
                    keycode = Marshal.ReadInt32(data, RawDetail);
                    if (evType is XI_RawKeyPress or XI_RawKeyRelease)
                        eventTime = (ulong)Marshal.ReadInt64(data, 40); // XIRawEvent.time
                }
                XFreeEventData(display, ev);
                if (keycode < 0) continue;
                if (evType == XI_RawButtonPress) { RouteCountdownPress(evType, keycode); continue; }

                // Row C38: a failed key lookup keeps the last binding and never drops this event.
                try { Resolve(); failLoggedFor = null; }
                catch (Exception ex)
                {
                    // Row C59: the lookup is still tried at every event, but logged once per binding, not with its
                    // stack on every key the member presses.
                    var key = lastTried ?? "";
                    if (key != failLoggedFor)
                    {
                        failLoggedFor = key;
                        Log.Warning(ex, "Panic key: reading the bound key failed; the last one stays");
                    }
                }
                var videoTook = false;
                RouteRawKeys(evType == XI_RawKeyPress, keycode, escapeCode, ref escapeDown,
                    () => videoTook = QueueVideoEscape(eventTime), onPress, pauseCode, _boundCode, ref pauseDown, Win32Input.QueuePause);
                if (evType == XI_RawKeyRelease) continue;
                // WPF MainWindow.xaml.cs:928-964: the Settings capture takes the next key in any (X11) client,
                // unless the unfocused video took this Esc (:891-907 returns first).
                if (!videoTook && KeyCapture.AnyArmed)
                    KeyCapture.Offer(CaptureNameOf(keycode, n => KeycodeOf(display, n)), KeyCapture.Route.Listener);
                RouteAltTab(keycode, tabCode, () => IsAltKeyDown(display, leftAltCode, rightAltCode));
                var keyword = KeywordPress;
                RouteKeyword(keycode, keyword == null ? null : code => keyword(display, code));
                // Preserve the base safety order: panic posts before countdown completion.
                RouteCountdownPress(evType, keycode);
                // She's Listening push-to-talk rides the same XI2 listener (WPF GlobalKeyboardHook).
                if (PushToTalk is { } ptt && KeycodeOf(display, PushToTalkKey?.Invoke()) is var pc and not 0
                    && keycode == pc) ptt();
                if (ToyKey is { } toy && ToyKeys?.Invoke() is { } toyKeys)
                    foreach (var k in toyKeys)
                        if (KeycodeOf(display, k) is var tc and not 0 && keycode == tc) { toy(k); break; }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Panic key: listener event failed");
            }
        }
    }

    /// <summary>The stored key name (WPF <c>Key.ToString()</c>) for a raw keycode, for the Settings capture: the first
    /// Windows key name whose keysym sits on that key in the active layout (the inverse of the panic key's own
    /// lookup, so the captured name arms this same key). "Print" is passed over: X's Print keysym is the Print
    /// Screen key, which Windows names Snapshot. Null for a key no Windows key name reaches on this layout.</summary>
    internal static string? CaptureNameOf(int keycode, Func<string, int> keycodeOf)
    {
        if (keycode <= 0) return null;
        foreach (var name in ConditioningControlPanel.Input.VirtualKeys.CanonicalNames)
            if (name != "Print" && keycodeOf(name) == keycode) return name;
        return null;
    }

    internal static void RouteRawKeys(bool press, int code, int escapeCode, ref bool escapeDown,
        Func<bool> video, Action panic, int pauseCode, int panicCode, ref bool pauseDown, Action pause)
    {
        RouteRawKey(press, code, escapeCode, ref escapeDown, video, panic);
        RoutePauseKey(press, code, pauseCode, panicCode, ref pauseDown, pause);
    }

    // WPF MainWindow.xaml.cs:934-947: Alt+Tab while the engine runs clears Gamer Girl eligibility, never under Lockdown.
    internal static void RouteAltTab(int code, int tabCode, Func<bool> isAltDown)
    {
        if (tabCode == 0 || code != tabCode) return;
        if (!CoreEngine.IsRunning || Views.Windows.MainShellWindow.LockdownActive) return;
        if (!isAltDown()) return;
        App.Achievements?.TrackAltTab();
        Log.Debug("Alt+Tab detected during session");
    }

    private static bool IsAltKeyDown(IntPtr display, int leftAltCode, int rightAltCode)
    {
        if (display == IntPtr.Zero || (leftAltCode == 0 && rightAltCode == 0)) return false;
        var keys = new byte[32];
        XQueryKeymap(display, keys);
        return IsAnyKeyDownInKeymap(keys, leftAltCode, rightAltCode);
    }

    internal static bool IsAnyKeyDownInKeymap(byte[] keys, int leftAltCode, int rightAltCode) =>
        IsKeymapBitSet(keys, leftAltCode) || IsKeymapBitSet(keys, rightAltCode);

    internal static bool IsKeymapBitSet(byte[] keys, int code) =>
        code is > 0 and <= 255 && keys.Length > (code >> 3) && (keys[code >> 3] & (1 << (code & 7))) != 0;

    internal static void RoutePauseKey(bool press, int code, int pauseCode, int panicCode, ref bool down, Action queue)
    {
        if (pauseCode == 0 || code != pauseCode) return;
        if (!press) { down = false; return; }
        if (down) return;
        down = true;
        var s = CoreSettings.Current;
        if (Services.Safety.PanicPolicy.PauseKeyIsShadowedByPanicKey(s.PanicKey, s.PanicKeyEnabled, s.PauseKey)
            || (pauseCode == panicCode && (s.PanicKeyEnabled || Leashed()))
            || Views.Windows.MainShellWindow.CapturingPanicKey || Views.Windows.MainShellWindow.LockdownActive
            || Views.Controls.AppSettings.DevicesSettingsSection.CapturingPauseKey) return;
        queue();
    }

    internal static void RouteRawKey(bool press, int code, int escapeCode, ref bool down, Func<bool> queue, Action onPress)
    {
        // Row C38: the panic route FIRST, as on Windows (row B79), then the video's Escape door, each in its own try,
        // so a throw in the door never swallows the press (on a leash with the panic key off and Escape bound, the
        // hold-to-cut press). The old "the video owns the press, unless leashed" gate is gone: the panic route only
        // queues the handler, which refuses a press with the panic key off or under a Lockdown (the only cases in which
        // the door takes an Escape that is also the panic key) and still runs the leash part when leashed.
        try { Route(press, code, onPress); }
        catch (Exception ex) { Log.Warning(ex, "Panic key: the panic route failed"); }
        try { RouteVideoEscape(press, code, escapeCode, ref down, () => queue()); }
        catch (Exception ex) { Log.Warning(ex, "Panic key: the video Escape door failed"); }
    }

    /// <summary>Is this account on a leash right now (listener thread; tests swap it)?</summary>
    internal static Func<bool> Leashed = () =>
    {
        try { return LeashHead.Service?.Snapshot.Me != null; } catch { return false; }
    };

    // XI2 raw events reach the listener even when another X11 client has focus. WPF gives
    // a non-strict video Escape when panic is disabled or Lockdown prevents it from running.
    internal static void RouteVideoEscape(bool press, int code, int escapeCode, ref bool down, Action queue)
    {
        if (escapeCode == 0 || code != escapeCode) return;
        if (!press) { down = false; return; }
        if (down) return;
        down = true;
        var s = CoreSettings.Current;
        if (Services.Safety.PanicPolicy.EscapeDismissesVideo(true, false, false,
                s.PanicKeyEnabled, s.PanicKey, Views.Windows.MainShellWindow.LockdownActive)) queue();
    }

    internal static bool QueueVideoEscape(ulong? timestamp = null)
    {
        var video = Views.Overlays.MandatoryVideoOverlay.Instance;
        var generation = video.EscapeGeneration;
        var s = CoreSettings.Current;
        if (generation != video.EscapeGeneration || EscapeClaim.SurfaceOwnsEscape(timestamp)
            || !Services.Safety.PanicPolicy.EscapeDismissesVideo(video.WantsGlobalEscape,
                Views.Windows.LockCardWindow.IsAnyOpen(), Views.Windows.SettingsPaletteWindow.IsOpen,
                s.PanicKeyEnabled, s.PanicKey, Views.Windows.MainShellWindow.LockdownActive)
            || generation != video.EscapeGeneration) return false;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (generation == video.EscapeGeneration && !EscapeClaim.SurfaceOwnsEscape(timestamp))
                Win32Input.EscapeDoor();
        });
        return true;
    }

    // WPF/Avalonia Key names (the setting stores Key.ToString()) whose X keysym name differs.
    // Other names pass through to Xlib; an unknown one logs a warning.
    private static readonly Dictionary<string, string> XNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = "space", ["Back"] = "BackSpace", ["Enter"] = "Return", ["PageUp"] = "Prior", ["PageDown"] = "Next",
        ["Scroll"] = "Scroll_Lock", ["Capital"] = "Caps_Lock", ["CapsLock"] = "Caps_Lock", ["NumLock"] = "Num_Lock",
        ["Snapshot"] = "Print", ["PrintScreen"] = "Print", ["Multiply"] = "KP_Multiply", ["Add"] = "KP_Add",
        ["Subtract"] = "KP_Subtract", ["Divide"] = "KP_Divide", ["Decimal"] = "KP_Decimal",
        ["OemTilde"] = "grave", ["Oem3"] = "grave", ["OemMinus"] = "minus", ["OemPlus"] = "equal", ["OemComma"] = "comma",
        ["OemPeriod"] = "period", ["OemQuestion"] = "slash", ["Oem2"] = "slash", ["OemSemicolon"] = "semicolon",
        ["Oem1"] = "semicolon", ["OemQuotes"] = "apostrophe", ["Oem7"] = "apostrophe", ["OemOpenBrackets"] = "bracketleft",
        ["Oem4"] = "bracketleft", ["OemCloseBrackets"] = "bracketright", ["Oem6"] = "bracketright",
        ["OemPipe"] = "backslash", ["Oem5"] = "backslash", ["LeftCtrl"] = "Control_L", ["RightCtrl"] = "Control_R",
        ["LeftShift"] = "Shift_L", ["RightShift"] = "Shift_R", ["LeftAlt"] = "Alt_L", ["RightAlt"] = "Alt_R",
        ["Apps"] = "Menu", ["LWin"] = "Super_L", ["RWin"] = "Super_R",
        ["Cancel"] = "Break", ["Separator"] = "KP_Separator", ["Oem8"] = "grave",
        ["VolumeMute"] = "XF86AudioMute", ["VolumeDown"] = "XF86AudioLowerVolume", ["VolumeUp"] = "XF86AudioRaiseVolume",
        ["MediaNextTrack"] = "XF86AudioNext", ["MediaPreviousTrack"] = "XF86AudioPrev", ["MediaStop"] = "XF86AudioStop",
        ["MediaPlayPause"] = "XF86AudioPlay", ["Sleep"] = "XF86Sleep",
        ["BrowserBack"] = "XF86Back", ["BrowserForward"] = "XF86Forward", ["BrowserRefresh"] = "XF86Refresh",
        ["BrowserStop"] = "XF86Stop", ["BrowserSearch"] = "XF86Search", ["BrowserFavorites"] = "XF86Favorites",
        ["BrowserHome"] = "XF86HomePage", ["LaunchMail"] = "XF86Mail", ["SelectMedia"] = "XF86AudioMedia",
        ["LaunchApplication1"] = "XF86MyComputer", ["LaunchApplication2"] = "XF86Calculator",
    };

    /// <summary>The bound key cannot fire on this desktop (no keysym, or none on this layout): the key name,
    /// raised on the listener thread once per key name (start, rebind; a keymap change that leaves it dead does
    /// not repeat it). WPF's hook hears any bound key (GlobalKeyboardHook.cs:165), so a dead key here is news the
    /// user must see, not only a log line. Handlers post, never work.</summary>
    internal static volatile Action<string?>? Unhearable;

    /// <summary>The keycode for <paramref name="name"/> via <paramref name="keycodeOf"/>; 0 = cannot fire,
    /// which is logged AND raised on <see cref="Unhearable"/>, so a dead panic key is never silent.</summary>
    internal static int ResolveKeycode(string? name, Func<string?, int> keycodeOf)
    {
        var code = keycodeOf(name);
        if (code != 0) { _unhearableName = null; _unhearableSent = false; return code; }
        Log.Warning("Panic key: '{Key}' has no X keycode; only the tray can panic", name);
        if (!_unhearableSent || name != _unhearableName)
        {
            try { Unhearable?.Invoke(name); }
            catch (Exception ex) { Log.Warning(ex, "Panic key: unhearable notice failed"); }   // never into the listener loop
        }
        _unhearableName = name;
        _unhearableSent = true;
        return 0;
    }

    private static string? _unhearableName;
    private static bool _unhearableSent;

    /// <summary>The X keysym for a stored key name ("Escape", "F8", "A", "D1", "NumPad0", "OemTilde"); 0 when unknown.</summary>
    internal static ulong KeysymOf(string? name) => string.IsNullOrWhiteSpace(name) ? 0 : XStringToKeysym(XKeyName(name));

    /// <summary>The XKB keysym NAME for a stored key name - also the GlobalShortcuts portal's trigger syntax.</summary>
    internal static string XKeyName(string name)
    {
        name = name.Trim();
        // No portable keysym for OEM102. The portal must ask the user to choose its trigger.
        if (IsOem102(name)) return "";
        if (XNames.TryGetValue(name, out var x)) return x;
        if (name.Length == 1 && char.IsLetter(name[0])) return name.ToLowerInvariant();
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1])) return name[1..];
        if (name.StartsWith("NumPad", StringComparison.Ordinal) && name.Length == 7) return "KP_" + name[6];
        return name;
    }
}
