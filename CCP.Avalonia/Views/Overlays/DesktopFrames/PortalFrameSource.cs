using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using Microsoft.Win32.SafeHandles;
using Serilog;
using Tmds.DBus.Protocol;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// Brain Drain frames on a Wayland session. The app draws through XWayland, and X there holds only X clients, so the
/// desktop is read from the compositor through the xdg-desktop-portal ScreenCast interface (monitors, cursor hidden,
/// persisted: the desktop asks once which screens to share, later sessions restore the grant from a token) and its
/// PipeWire stream. The stream shows every window, our drain host included, so the host is taken back out: the screen
/// showed <c>a * blurred + (1 - a) * desktop</c>, and both the blurred frame (<see cref="Shown"/>) and the opacity
/// <c>a</c> are ours (DesktopFrameRules.Unblend). The share, and the desktop's "sharing your screen" indicator, closes
/// 3 s after the drain stops asking.
/// </summary>
internal sealed class PortalFrameSource : IDesktopFrameSource, IDisposable
{
    private const string Portal = "org.freedesktop.portal.Desktop", DesktopPath = "/org/freedesktop/portal/desktop";
    private const string ScreenCast = "org.freedesktop.portal.ScreenCast";

    /// <summary>False when the portal answered "cancelled": no new dialog until restart, the drain falls back.</summary>
    public bool Usable => !_refused;
    /// <summary>Allow unlimited time for consent. Once the portal hands over the streams, let the
    /// first-frame watchdog report a stalled PipeWire stream after the initial startup grace.</summary>
    public bool Pending
    {
        get
        {
            if (_refused) return false;
            lock (_gate)
                return _session == null ? _starting is { IsCompleted: false }
                    : Environment.TickCount64 - _session.OpenedAt < 6000
                        && _session.Streams.All(s => !s.Stream.Failed && s.Stream.Frames == 0);
        }
    }
    public string Name => "portal";

    private volatile bool _refused;
    private readonly object _gate = new();
    private Task? _starting;
    private Session? _session;
    private long _lastUse;
    // A desktop that answers with an error is asked again after 5 s, doubling to a minute (never a request storm).
    private long _retryAt;
    private int _backoffMs = 5000;
    private readonly Timer _idle;
    private readonly ConcurrentDictionary<PixelRect, byte[]> _shown = new();
    private readonly ConcurrentDictionary<PixelRect, byte[]> _lastDesktop = new();
    private readonly ConcurrentDictionary<PixelRect, long> _lastStreamFrame = new();
    private readonly ConcurrentDictionary<PixelRect, byte> _monitors = new();

    /// <summary>Register the full physical monitor topology so partial portal shares never map one monitor's stream onto another.</summary>
    internal void SetMonitors(IEnumerable<PixelRect> monitors)
    {
        var next = monitors.ToArray();
        if (next.Length == 0) return;
        _monitors.Clear();
        foreach (var m in next) _monitors[m] = 0;
    }

    /// <summary>Where the portal's restore token is kept (the grant, not a picture).</summary>
    internal static Func<string> TokenPath = () => Path.Combine(CorePaths.UserData, "screencast-restore-token");
    /// <summary>The Undertow lens in desktop pixels, or null (tests swap it).</summary>
    internal static Func<(double X, double Y, double R)?> Lens = () =>
    {
        lock (UndertowOverlay.Gate)
        {
            var s = UndertowOverlay.State;
            return UndertowOverlay.On && s.Placed && s.DrawRadius > 0 ? (s.X, s.Y, s.DrawRadius) : null;
        }
    };

    private sealed class Session
    {
        internal DBusConnection Bus = null!;
        internal string Handle = "";
        internal PipeWireStream.Connection? Pw;
        internal long OpenedAt;
        internal readonly List<((int X, int Y, int W, int H) Rect, PipeWireStream Stream)> Streams = new();
    }

    /// <summary>A Wayland source when libpipewire and the portal's ScreenCast (monitor sources) are here; no dialog yet.</summary>
    internal static IDesktopFrameSource? TryCreate()
    {
        if (!PipeWireStream.LibraryPresent()) { Log.Information("Desktop frames: no libpipewire-0.3 for the ScreenCast portal"); return null; }
        uint types;
        try
        {
            var read = Task.Run(SourceTypesAsync);
            if (!read.Wait(TimeSpan.FromSeconds(2))) { Log.Information("Desktop frames: the ScreenCast portal did not answer"); return null; }
            types = read.Result;
        }
        catch (Exception ex) { Log.Information("Desktop frames: no ScreenCast portal ({Why})", ex.GetBaseException().Message); return null; }
        if ((types & 1) == 0) { Log.Information("Desktop frames: the ScreenCast portal offers no monitors ({Types})", types); return null; }
        return new PortalFrameSource();
    }

    private static async Task<uint> SourceTypesAsync()
    {
        using var bus = new DBusConnection(DBusAddress.Session!);
        await bus.ConnectAsync();
        var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(destination: Portal, path: DesktopPath, @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss");
        w.WriteString(ScreenCast);
        w.WriteString("AvailableSourceTypes");
        return await bus.CallMethodAsync(w.CreateMessage(), (Message m, object? _) =>
        {
            var v = m.GetBodyReader().ReadVariantValue();
            if (v.Type == VariantValueType.Variant) v = v.GetVariantValue();
            return v.GetUInt32();
        }, null);
    }

    private PortalFrameSource() => _idle = new Timer(_ => IdleCheck(), null, 1000, 1000);

    public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale)
    {
        if (_refused) return null;
        _monitors[monitor] = 0;
        Interlocked.Exchange(ref _lastUse, Environment.TickCount64);
        Session? session;
        lock (_gate)
        {
            session = _session;
            if (session == null && (_starting == null || _starting.IsCompleted) && Environment.TickCount64 >= Interlocked.Read(ref _retryAt)) _starting = Task.Run(StartAsync);
        }
        if (session == null) return null;
        var rects = session.Streams.Select(s => s.Rect).ToArray();
        var seen = _monitors.Keys.Select(m => (m.X, m.Y, m.Width, m.Height)).ToArray();
        int i = DesktopFrameRules.MatchStream(rects, (monitor.X, monitor.Y, monitor.Width, monitor.Height), seen);
        if (i < 0) return null;
        var (w, h) = DesktopFrameRules.SmallSize(monitor.Width, monitor.Height, downscale);
        int len = w * h * 4;
        var pool = ArrayPool<byte>.Shared;
        var pixels = pool.Rent(len);
        if (!session.Streams[i].Stream.TakeSmall(pixels, w, h, out long seq)) { pool.Return(pixels); return null; }
        // If no new PipeWire frame arrived since the last tick, keep the last desktop estimate so we never
        // repeatedly unblend a stale capture against a newer overlay frame.
        if (_lastStreamFrame.TryGetValue(monitor, out long prevSeq) && prevSeq == seq
            && _lastDesktop.TryGetValue(monitor, out var cached) && cached.Length == len)
        {
            Buffer.BlockCopy(cached, 0, pixels, 0, len);
            return new BrainDrainCapturePump.Frame(w, h, pixels, pool);
        }
        _lastStreamFrame[monitor] = seq;
        // Take our host back out of the picture using damped unblending so PipeWire lag or fractional
        // scaling cannot trigger positive-feedback RGB oscillation.
        _shown.TryGetValue(monitor, out var shown);
        _lastDesktop.TryGetValue(monitor, out var last);
        (double, double, double)? lens = Lens() is { } l ? ((l.X - monitor.X) / downscale, (l.Y - monitor.Y) / downscale, l.R / downscale) : null;
        var exact = new byte[len];
        Buffer.BlockCopy(pixels, 0, exact, 0, exact.Length);
        if (shown != null && shown.Length == exact.Length
            && !DesktopFrameRules.UnblendDamped(exact, shown, last, BrainDrainOverlay.ShownAlpha, w, h, lens)
            && last != null && last.Length == exact.Length)
            exact = last;   // the host covers the desktop completely (a slam pulse): keep the last desktop we saw
        _lastDesktop[monitor] = exact;
        Buffer.BlockCopy(exact, 0, pixels, 0, exact.Length);
        return new BrainDrainCapturePump.Frame(w, h, pixels, pool);
    }

    public void Shown(PixelRect monitor, BrainDrainCapturePump.Frame blurred)
    {
        int n = blurred.Width * blurred.Height * 4;
        var copy = _shown.TryGetValue(monitor, out var old) && old.Length == n ? old : new byte[n];
        Buffer.BlockCopy(blurred.Pixels, 0, copy, 0, n);
        _shown[monitor] = copy;
    }

    private async Task StartAsync()
    {
        var s = new Session { Bus = new DBusConnection(DBusAddress.Session!) };
        try
        {
            await s.Bus.ConnectAsync();
            await PortalPanicShortcut.RegisterAsync(s.Bus);   // the dialog names this app, not the terminal
            var (code, results) = await Request(s.Bus, "CreateSession", "a{sv}", (ref MessageWriter w, string token) =>
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token, ["session_handle_token"] = "ccp" + Guid.NewGuid().ToString("N") }));
            if (code != 0 || Str(results, "session_handle") is not { Length: > 0 } handle) { Fail(code, "CreateSession"); await CloseSession(s); return; }
            s.Handle = handle;

            var restore = ReadToken();
            (code, _) = await Request(s.Bus, "SelectSources", "oa{sv}", (ref MessageWriter w, string token) =>
            {
                w.WriteObjectPath(handle);
                var o = new Dictionary<string, VariantValue>
                {
                    ["handle_token"] = token,
                    ["types"] = 1u,          // MONITOR
                    ["multiple"] = true,     // every screen the drain covers
                    ["cursor_mode"] = 1u,    // Hidden: the real cursor stays crisp over the blur
                    ["persist_mode"] = 2u,   // until revoked: the dialog comes once
                };
                if (restore != null) o["restore_token"] = restore;
                w.WriteDictionary(o);
            });
            if (code != 0) { Fail(code, "SelectSources"); await CloseSession(s); return; }

            (code, results) = await Request(s.Bus, "Start", "osa{sv}", (ref MessageWriter w, string token) =>
            {
                w.WriteObjectPath(handle);
                w.WriteString("");
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token });
            });
            if (code != 0) { Fail(code, "Start"); await CloseSession(s); return; }
            if (Str(results, "restore_token") is { Length: > 0 } next) WriteToken(next);
            var streams = Streams(results);
            if (streams.Count == 0) { Log.Information("Desktop frames: the ScreenCast portal shared no monitor"); Backoff(); await CloseSession(s); return; }

            var fd = await OpenRemote(s.Bus, handle);
            int raw = (int)fd.DangerousGetHandle();
            fd.SetHandleAsInvalid();   // PipeWire owns it now
            s.Pw = new PipeWireStream.Connection(raw);
            foreach (var (node, rect) in streams) s.Streams.Add((rect, s.Pw.Open(node)));
            Log.Information("Desktop frames: ScreenCast portal sharing {Count} monitor(s) [{Rects}]", s.Streams.Count,
                string.Join(", ", s.Streams.Select(st => $"{st.Rect.X},{st.Rect.Y} {st.Rect.W}x{st.Rect.H}")));
            _backoffMs = 5000;
            s.OpenedAt = Environment.TickCount64;
            lock (_gate) _session = s;
        }
        catch (Exception ex)
        {
            Log.Information("Desktop frames: the ScreenCast portal failed ({Why})", ex.GetBaseException().Message);
            Backoff();
            await CloseSession(s);
        }
    }

    private void Backoff()
    {
        Interlocked.Exchange(ref _retryAt, Environment.TickCount64 + _backoffMs);
        _backoffMs = Math.Min(_backoffMs * 2, 60_000);
    }

    private void Fail(uint code, string step)
    {
        if (code == 1)
        {
            _refused = true;
            Log.Warning("Desktop frames: the screen share was cancelled at {Step}; Brain Drain falls back until restart", step);
        }
        else { Log.Information("Desktop frames: ScreenCast {Step} answered {Code}", step, code); Backoff(); }
    }

    private void IdleCheck()
    {
        Session? s;
        lock (_gate)
        {
            if (_session == null || Environment.TickCount64 - Interlocked.Read(ref _lastUse) < 3000) return;
            s = _session; _session = null;
        }
        _shown.Clear(); _lastDesktop.Clear(); _lastStreamFrame.Clear();
        _ = CloseSession(s);
    }

    private static async Task CloseSession(Session s)
    {
        try { s.Pw?.Dispose(); } catch (Exception ex) { Log.Debug(ex, "Desktop frames: PipeWire teardown"); }
        try
        {
            if (s.Handle.Length > 0)
            {
                var w = s.Bus.GetMessageWriter();
                w.WriteMethodCallHeader(destination: Portal, path: s.Handle, @interface: "org.freedesktop.portal.Session", member: "Close");
                await s.Bus.CallMethodAsync(w.CreateMessage()).WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
        catch { }
        s.Bus.Dispose();
    }

    public void Dispose()
    {
        _idle.Dispose();
        Session? s;
        lock (_gate) { s = _session; _session = null; }
        if (s != null) CloseSession(s).Wait(TimeSpan.FromSeconds(2));
    }

    // ---- portal plumbing ----

    private static Task<(uint Code, Dictionary<string, VariantValue> Results)> Request(DBusConnection bus, string member, string signature,
        PortalPanicShortcut.BodyWriter body)
        => PortalPanicShortcut.RequestAsync(bus, member, signature, body, CancellationToken.None, ScreenCast, untilAnswered: true);

    private static async Task<SafeFileHandle> OpenRemote(DBusConnection bus, string handle)
    {
        var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(destination: Portal, path: DesktopPath, @interface: ScreenCast, member: "OpenPipeWireRemote", signature: "oa{sv}");
        w.WriteObjectPath(handle);
        w.WriteDictionary(new Dictionary<string, VariantValue>());
        return await bus.CallMethodAsync(w.CreateMessage(), (Message m, object? _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!, null);
    }

    private static VariantValue Unwrap(VariantValue v) => v.Type == VariantValueType.Variant ? v.GetVariantValue() : v;

    private static string? Str(Dictionary<string, VariantValue> results, string key)
    {
        if (!results.TryGetValue(key, out var raw)) return null;
        var v = Unwrap(raw);
        return v.Type switch
        {
            VariantValueType.String => v.GetString(),
            VariantValueType.ObjectPath => v.GetObjectPathAsString(),
            _ => null,
        };
    }

    /// <summary>The Start result's <c>streams</c> (a(ua{sv})): node id, position and size per monitor.</summary>
    internal static List<(uint Node, (int X, int Y, int W, int H) Rect)> Streams(Dictionary<string, VariantValue> results)
    {
        var list = new List<(uint, (int, int, int, int))>();
        if (!results.TryGetValue("streams", out var raw)) return list;
        var streams = Unwrap(raw);
        for (int i = 0; i < streams.Count; i++)
        {
            var item = streams.GetItem(i);
            uint node = item.GetItem(0).GetUInt32();
            var props = item.GetItem(1);
            int x = 0, y = 0, w = 0, h = 0;
            for (int j = 0; j < props.Count; j++)
            {
                var e = props.GetDictionaryEntry(j);
                var v = Unwrap(e.Value);
                switch (e.Key.GetString())
                {
                    case "position": x = v.GetItem(0).GetInt32(); y = v.GetItem(1).GetInt32(); break;
                    case "size": w = v.GetItem(0).GetInt32(); h = v.GetItem(1).GetInt32(); break;
                }
            }
            list.Add((node, (x, y, w, h)));
        }
        return list;
    }

    private static string? ReadToken()
    {
        try { var t = File.ReadAllText(TokenPath()).Trim(); return t.Length > 0 ? t : null; }
        catch { return null; }
    }

    private static void WriteToken(string token)
    {
        try { File.WriteAllText(TokenPath(), token); }
        catch (Exception ex) { Log.Debug(ex, "Desktop frames: the restore token was not kept"); }
    }
}
