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
                return _session == null ? _starting is { IsCompleted: false } || _closing is { IsCompleted: false }
                    : _session.Streams.All(s => !s.Stream.Failed && Interlocked.Read(ref s.Stream.Frames) == 0)
                        && (Environment.TickCount64 - _session.OpenedAt < 6000
                            || _session.Streams.Any(s => s.Stream.FormatReady));
        }
    }
    public string Name => "portal";

    private volatile bool _refused;
    private readonly object _gate = new();
    private Task? _starting, _closing;
    private CancellationTokenSource? _startup;
    private bool _captureEnabled;
    private Session? _session;
    private long _lastUse;
    private bool _chooseScreens;
    private volatile bool _startFailed;
    private readonly Timer _idle;
    private volatile PixelRect[] _monitors = [];

    /// <summary>Register the full physical monitor topology so partial portal shares never map one monitor's stream onto another.</summary>
    internal bool SetMonitors(IEnumerable<PixelRect> monitors)
    {
        lock (_gate) _captureEnabled = true;
        var next = monitors.OrderBy(m => m.X).ThenBy(m => m.Y).ToArray();
        if (_monitors.SequenceEqual(next)) return false;
        // Never reinterpret a stream from a disconnected screen as the only remaining screen.
        _monitors = next;
        return true;
    }

    private int Match(Session session, PixelRect monitor) => ReferenceEquals(session.Monitors, _monitors)
        ? session.Mapping.GetValueOrDefault(monitor, -1) : -1;

    public FrameStart Startup(PixelRect monitor)
    {
        lock (_gate)
        {
            if (_session is not { } session) return Pending ? FrameStart.Waiting : FrameStart.Failed;
            int i = Match(session, monitor);
            if (i < 0) return FrameStart.Unshared;
            var stream = session.Streams[i].Stream;
            if (stream.Failed) return FrameStart.Failed;
            // A raw PipeWire frame can arrive just before the tick. Give the worker its full startup
            // grace to publish the first processed frame, even when another monitor is already showing.
            if (Environment.TickCount64 - session.OpenedAt < 6000) return FrameStart.Waiting;
            if (Interlocked.Read(ref stream.Frames) > 0) return FrameStart.Granted;
            // Wayland ScreenCast is damage-driven: an idle desktop with a negotiated format keeps waiting.
            return stream.FormatReady ? FrameStart.Waiting : FrameStart.Failed;
        }
    }

    internal void SetSessionForTest(long openedAt, params (PixelRect Monitor, PipeWireStream Stream)[] streams)
    {
        lock (_gate)
        {
            var monitors = streams.Select(x => x.Monitor).OrderBy(m => m.X).ThenBy(m => m.Y).ToArray();
            _monitors = monitors;
            var s = new Session { Monitors = monitors, OpenedAt = openedAt };
            for (int i = 0; i < streams.Length; i++)
            {
                var m = streams[i].Monitor;
                s.Streams.Add(((m.X, m.Y, m.Width, m.Height), streams[i].Stream));
                s.Mapping[m] = i;
            }
            _session = s;
        }
    }

    public void RetryCapture(bool chooseScreens)
    {
        lock (_gate)
        {
            _refused = false;
            _startFailed = false;
            _chooseScreens |= chooseScreens;
            if (_starting is { IsCompleted: false }) return;
            // A toggle can come well before the idle timeout. Finish closing the old grant before
            // letting the first new pump start a single session for all the requested monitors.
            if (_session is not { } old) return;
            _session = null;
            _closing = Task.Run(() => CloseSession(old));
        }
    }

    public void StopCapture()
    {
        lock (_gate)
        {
            // A closing pump can make one last call. Keep it from opening another dialog.
            _captureEnabled = false;
            _startup?.Cancel();
            if (_session is not { } old) return;
            _session = null;
            _closing = Task.Run(() => CloseSession(old));
        }
    }

    /// <summary>Where the portal's restore token is kept (the grant, not a picture).</summary>
    internal static Func<string> TokenPath = () => Path.Combine(CorePaths.UserData, "screencast-restore-token");
    private readonly RestoreGrant _restore = new(() => TokenPath());
    /// <summary>The Undertow lens in desktop pixels, or null (tests swap it).</summary>
    internal static Func<(double X, double Y, double R)?> Lens = () =>
    {
        lock (UndertowOverlay.Gate)
        {
            var s = UndertowOverlay.State;
            return UndertowOverlay.On && s.Placed && s.DrawRadius > 0 ? (s.X, s.Y, s.DrawRadius) : null;
        }
    };

    /// <summary>True when a fullscreen mandatory video covers <paramref name="monitor"/> above the drain host
    /// (so ScreenCast sees video pixels, not our blended drain: unblending there would invert the video).</summary>
    internal static Func<PixelRect, bool> OccludedByVideo = BrainDrainOverlay.IsCoveredByFullscreenVideo;

    private sealed class Session
    {
        internal DBusConnection Bus = null!;
        internal string Handle = "";
        internal PipeWireStream.Connection? Pw;
        internal long OpenedAt;
        internal readonly List<((int X, int Y, int W, int H) Rect, PipeWireStream Stream)> Streams = new();
        internal PixelRect[] Monitors = [];
        internal readonly Dictionary<PixelRect, int> Mapping = new();
        // Frame numbers restart at one after a new grant. No cached pixels cross that boundary.
        internal readonly ConcurrentDictionary<PixelRect, byte[]> Shown = new(), LastDesktop = new();
        internal readonly ConcurrentDictionary<PixelRect, long> LastStreamFrame = new();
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

    internal PortalFrameSource() => _idle = new Timer(_ => IdleCheck(), null, 1000, 1000);

    public BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale)
    {
        if (_refused) return null;
        Interlocked.Exchange(ref _lastUse, Environment.TickCount64);
        Session? session;
        lock (_gate)
        {
            if (!_captureEnabled) return null;
            session = _session;
            if (session == null && !_refused && !_startFailed && _starting is not { IsCompleted: false }
                && _closing is not { IsCompleted: false })
            {
                bool chooseScreens = _chooseScreens;
                var monitors = _monitors;
                _chooseScreens = false;
                var startup = _startup = new CancellationTokenSource();
                _starting = Task.Run(() => StartAsync(chooseScreens, monitors, startup));
            }
        }
        if (session == null) return null;
        // Skip ScreenCast unblending while a fullscreen mandatory video sits over the drain host:
        // ScreenCast sees the video (not our overlay), so subtracting our overlay would corrupt colors
        // and waste capture/blur CPU behind an occluded host.
        if (OccludedByVideo(monitor)) return null;
        int i = Match(session, monitor);
        if (i < 0 || session.Streams[i].Stream.Failed) return null;
        var (w, h) = DesktopFrameRules.SmallSize(monitor.Width, monitor.Height, downscale);
        int len = w * h * 4;
        var pool = ArrayPool<byte>.Shared;
        var pixels = pool.Rent(len);
        if (!session.Streams[i].Stream.TakeSmall(pixels, w, h, out long seq)) { pool.Return(pixels); return null; }
        // If no new PipeWire frame arrived since the last tick, keep the last desktop estimate so we never
        // repeatedly unblend a stale capture against a newer overlay frame.
        if (session.LastStreamFrame.TryGetValue(monitor, out long prevSeq) && prevSeq == seq
            && session.LastDesktop.TryGetValue(monitor, out var cached) && cached.Length == len)
        {
            Buffer.BlockCopy(cached, 0, pixels, 0, len);
            return new BrainDrainCapturePump.Frame(w, h, pixels, pool);
        }
        session.LastStreamFrame[monitor] = seq;
        // Take our host back out of the picture using HDR- and Melt-safe damped unblending so PipeWire lag,
        // HDR linear-light compositing, or melt displacement cannot trigger RGB-only feedback oscillation.
        session.Shown.TryGetValue(monitor, out var shown);
        session.LastDesktop.TryGetValue(monitor, out var last);
        (double, double, double)? lens = Lens() is { } l ? ((l.X - monitor.X) / downscale, (l.Y - monitor.Y) / downscale, l.R / downscale) : null;
        bool hdr = HdrDisplayProbe.IsMonitorHdr(monitor);
        bool melting = BrainDrainOverlay.RunMelt == true;
        if (shown != null && shown.Length == len
            && !DesktopFrameRules.UnblendDamped(pixels, shown, last, BrainDrainOverlay.ShownAlpha, w, h, lens, hdr, melting)
            && last != null && last.Length == len)
        {
            // The host covers the desktop completely (a slam pulse): keep the last desktop we saw.
            Buffer.BlockCopy(last, 0, pixels, 0, len);
        }
        else
        {
            // Reuse the per-monitor LastDesktop buffer instead of allocating a new byte[] every frame.
            if (last == null || last.Length != len)
            {
                last = new byte[len];
                session.LastDesktop[monitor] = last;
            }
            Buffer.BlockCopy(pixels, 0, last, 0, len);
        }
        return new BrainDrainCapturePump.Frame(w, h, pixels, pool);
    }

    public void Shown(PixelRect monitor, BrainDrainCapturePump.Frame blurred)
    {
        Session? session;
        lock (_gate) session = _session;
        if (session == null) return;
        int n = blurred.Width * blurred.Height * 4;
        var copy = session.Shown.TryGetValue(monitor, out var old) && old.Length == n ? old : new byte[n];
        Buffer.BlockCopy(blurred.Pixels, 0, copy, 0, n);
        session.Shown[monitor] = copy;
    }

    private async Task StartAsync(bool chooseScreens, PixelRect[] monitors, CancellationTokenSource startup)
    {
        var cancellation = startup.Token;
        var s = new Session { Monitors = monitors };
        bool restoreAttempted = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            s.Bus = new DBusConnection(DBusAddress.Session!);
            await s.Bus.ConnectAsync();
            cancellation.ThrowIfCancellationRequested();
            await PortalPanicShortcut.RegisterAsync(s.Bus);   // the dialog names this app, not the terminal
            var (code, results) = await Request(s.Bus, cancellation, "CreateSession", "a{sv}", (ref MessageWriter w, string token) =>
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token, ["session_handle_token"] = "ccp" + Guid.NewGuid().ToString("N") }));
            if (code != 0 || Str(results, "session_handle") is not { Length: > 0 } handle) { Fail(code, "CreateSession"); await CloseSession(s); return; }
            s.Handle = handle;

            var restore = _restore.Read(chooseScreens);
            restoreAttempted = restore != null;
            (code, _) = await Request(s.Bus, cancellation, "SelectSources", "oa{sv}", (ref MessageWriter w, string token) =>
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

            (code, results) = await Request(s.Bus, cancellation, "Start", "osa{sv}", (ref MessageWriter w, string token) =>
            {
                w.WriteObjectPath(handle);
                w.WriteString("");
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["handle_token"] = token });
            });
            if (code != 0) { Fail(code, "Start"); await CloseSession(s); return; }
            var streams = Streams(results);
            if (streams.Count == 0) { Log.Information("Desktop frames: the ScreenCast portal shared no monitor"); _startFailed = true; _restore.Clear(); await CloseSession(s); return; }

            lock (_gate) _restore.Accept(Str(results, "restore_token"), cancellation);
            using var fd = await OpenRemote(s.Bus, handle);
            cancellation.ThrowIfCancellationRequested();
            int raw = (int)fd.DangerousGetHandle();
            fd.SetHandleAsInvalid();   // PipeWire owns it now
            s.Pw = new PipeWireStream.Connection(raw);
            foreach (var (node, rect) in streams)
            {
                cancellation.ThrowIfCancellationRequested();
                s.Streams.Add((rect, s.Pw.Open(node)));
            }
            Log.Information("Desktop frames: ScreenCast portal sharing {Count} monitor(s) [{Rects}]", s.Streams.Count,
                string.Join(", ", s.Streams.Select(st => $"{st.Rect.X},{st.Rect.Y} {st.Rect.W}x{st.Rect.H}")));
            var rects = streams.Select(st => st.Rect).ToArray();
            var displays = monitors.Select(m => (m.X, m.Y, m.Width, m.Height)).ToArray();
            for (int i = 0; i < monitors.Length; i++)
                s.Mapping[monitors[i]] = DesktopFrameRules.MatchStream(rects, displays[i], displays);
            s.OpenedAt = Environment.TickCount64;
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                _session = s;
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            await CloseSession(s);
        }
        catch (Exception ex)
        {
            Log.Information("Desktop frames: the ScreenCast portal failed ({Why})", ex.GetBaseException().Message);
            _startFailed = true;
            if (restoreAttempted) _restore.Clear();
            await CloseSession(s);
        }
        finally
        {
            lock (_gate) _startup = null;
            startup.Dispose();
        }
    }

    internal void Fail(uint code, string step)
    {
        if (code == 1)
        {
            _refused = true;
            Log.Warning("Desktop frames: the screen share was cancelled at {Step}; Brain Drain falls back until restart", step);
        }
        else
        {
            Log.Information("Desktop frames: ScreenCast {Step} answered {Code}", step, code);
            _startFailed = true;
            _restore.Clear();
        }
    }

    private void IdleCheck()
    {
        lock (_gate)
        {
            if (Environment.TickCount64 - Interlocked.Read(ref _lastUse) < 3000) return;
            if (_session == null)
            {
                if (_starting is not { IsCompleted: false }) _startFailed = false;
                return;
            }
            var old = _session;
            _session = null;
            _closing = Task.Run(() => CloseSession(old));
        }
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
        s.Bus?.Dispose();
    }

    public void Dispose()
    {
        _idle.Dispose();
        StopCapture();
        _closing?.Wait(TimeSpan.FromSeconds(2));
    }

    // ---- portal plumbing ----

    private static async Task<(uint Code, Dictionary<string, VariantValue> Results)> Request(DBusConnection bus, CancellationToken cancellation,
        string member, string signature, PortalPanicShortcut.BodyWriter body)
    {
        cancellation.ThrowIfCancellationRequested();
        var result = await PortalPanicShortcut.RequestAsync(bus, member, signature, body, cancellation, ScreenCast, untilAnswered: true);
        // Request.Close can race a response already in flight, which the shared helper returns.
        cancellation.ThrowIfCancellationRequested();
        return result;
    }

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
            int x = int.MinValue, y = int.MinValue, w = 0, h = 0;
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

    internal sealed class RestoreGrant(Func<string> path)
    {
        private bool _accepted;
        private string? _current;

        internal string? Read(bool chooseScreens)
        {
            if (chooseScreens) return null;
            if (_accepted) return _current;
            try { var t = File.ReadAllText(path()).Trim(); return t.Length > 0 ? t : null; }
            catch { return null; }
        }

        internal void Accept(string? next, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            // The new selection supersedes the last one even if the desktop declines persistence
            // or the previous on-disk grant cannot be removed.
            _accepted = true;
            _current = string.IsNullOrWhiteSpace(next) ? null : next;
            try
            {
                if (_current == null) File.Delete(path());
                else File.WriteAllText(path(), _current);
            }
            catch (Exception ex) { Log.Debug(ex, "Desktop frames: could not update the saved share"); }
        }

        internal void Clear()
        {
            _accepted = true;
            _current = null;
            try { File.Delete(path()); }
            catch (Exception ex) { Log.Debug(ex, "Desktop frames: could not clear the saved share"); }
        }
    }
}
