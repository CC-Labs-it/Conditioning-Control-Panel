using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Serilog;
using Tmds.DBus.Protocol;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Do-not-disturb on a native Wayland session. WPF DoNotDisturbGuard reads the process behind the foreground window
/// (user32); <see cref="X11Windows"/> does the same from EWMH, but under Wayland X sees only XWayland clients, so a
/// native Wayland player in front read as "not privileged". Each desktop that offers a call is asked instead:
/// <list type="bullet">
/// <item>KDE Plasma (5 and 6): a small KWin script, loaded over D-Bus (<c>org.kde.kwin.Scripting</c>), pushes the
/// active window's pid and every normal window's pid back to this process with <c>callDBus</c> on each activation.</item>
/// <item>sway and other i3-IPC wlroots compositors: <c>GET_TREE</c> on <c>$SWAYSOCK</c>, the focused node's pid.</item>
/// <item>Hyprland: <c>j/activewindow</c> and <c>j/clients</c> on its request socket.</item>
/// </list>
/// GNOME Shell offers no call: <c>org.gnome.Shell.Introspect.GetWindows</c> answers only its portal allow-list (or
/// unsafe mode), so on GNOME a native Wayland window stays unread and XWayland windows still read through X11.
/// </summary>
internal static class WaylandForeground
{
    internal enum Desktop { None, Kde, Sway, Hyprland, Gnome, Other }

    internal static Func<string, string?> GetEnv = Environment.GetEnvironmentVariable;

    internal static bool IsWaylandSession() => OperatingSystem.IsLinux()
        && (string.Equals(GetEnv("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(GetEnv("WAYLAND_DISPLAY")));

    /// <summary>Which desktop's call to use, from the session's environment.</summary>
    internal static Desktop Detect(Func<string, string?> env)
    {
        if (!string.IsNullOrEmpty(env("HYPRLAND_INSTANCE_SIGNATURE"))) return Desktop.Hyprland;
        if (!string.IsNullOrEmpty(env("SWAYSOCK"))) return Desktop.Sway;
        var current = (env("XDG_CURRENT_DESKTOP") ?? "") + ":" + (env("XDG_SESSION_DESKTOP") ?? "");
        if (current.Contains("KDE", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(env("KDE_FULL_SESSION"))) return Desktop.Kde;
        if (current.Contains("GNOME", StringComparison.OrdinalIgnoreCase)) return Desktop.Gnome;
        return current == ":" ? Desktop.None : Desktop.Other;
    }

    /// <summary>The head's foreground seam on Linux: the desktop's own answer on Wayland, X11 otherwise (and where the
    /// desktop gave none).</summary>
    internal static string ForegroundProcess()
    {
        if (IsWaylandSession() && ActivePid() is int pid) return pid > 0 ? NameOf(pid) : "";
        return X11Windows.ForegroundProcess();
    }

    /// <summary>The picker's list on Linux: X11 windows plus, on Wayland, the desktop's native ones.</summary>
    internal static List<string> RunningWindowedProcesses()
    {
        var names = new SortedSet<string>(X11Windows.RunningWindowedProcesses(), StringComparer.OrdinalIgnoreCase);
        if (IsWaylandSession())
        {
            string self;
            try { self = DndProcessList.Normalize(Process.GetCurrentProcess().ProcessName); } catch { self = ""; }
            foreach (var pid in AllPids())
            {
                var name = NameOf(pid);
                if (name.Length > 0 && name != self) names.Add(name);
            }
        }
        return new List<string>(names);
    }

    /// <summary>The active window's pid (0 = none focused), or null when this desktop gave no answer.</summary>
    internal static int? ActivePid()
    {
        try
        {
            switch (Detect(GetEnv))
            {
                case Desktop.Kde: return KWinPush.Shared.Active();
                case Desktop.Sway: return ParseSway(SwayTree()).Focused;
                case Desktop.Hyprland: return ParseHyprPid(Hyprctl("j/activewindow"));
                default: return null;
            }
        }
        catch (Exception ex) { LogOnce(ex); return null; }
    }

    private static IReadOnlyList<int> AllPids()
    {
        try
        {
            switch (Detect(GetEnv))
            {
                case Desktop.Kde: return KWinPush.Shared.All();
                case Desktop.Sway: return ParseSway(SwayTree()).All;
                case Desktop.Hyprland: return ParseHyprClients(Hyprctl("j/clients"));
                default: return Array.Empty<int>();
            }
        }
        catch (Exception ex) { LogOnce(ex); return Array.Empty<int>(); }
    }

    private static int _logged;
    private static void LogOnce(Exception ex)
    {
        if (Interlocked.Exchange(ref _logged, 1) == 0) Log.Information("[DND] the Wayland desktop gave no foreground window ({Why})", ex.Message);
    }

    private static string NameOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return DndProcessList.Normalize(p.ProcessName); }
        catch { return ""; }
    }

    // ---- sway / i3 IPC ----

    private static string SwayTree()
    {
        var path = GetEnv("SWAYSOCK");
        if (string.IsNullOrEmpty(path)) return "";
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 1000, SendTimeout = 1000 };
        socket.Connect(new UnixDomainSocketEndPoint(path));
        using var stream = new NetworkStream(socket);
        stream.Write(I3Message(4 /* GET_TREE */, ""));
        var head = new byte[14];
        if (stream.ReadAtLeast(head, 14, false) < 14) return "";
        var body = new byte[BitConverter.ToInt32(head, 6)];
        stream.ReadAtLeast(body, body.Length, false);
        return Encoding.UTF8.GetString(body);
    }

    /// <summary>An i3-ipc request: the magic, the payload length, the type, the payload.</summary>
    internal static byte[] I3Message(int type, string payload)
    {
        var p = Encoding.UTF8.GetBytes(payload);
        var m = new byte[14 + p.Length];
        Encoding.ASCII.GetBytes("i3-ipc").CopyTo(m, 0);
        BitConverter.GetBytes(p.Length).CopyTo(m, 6);
        BitConverter.GetBytes(type).CopyTo(m, 10);
        p.CopyTo(m, 14);
        return m;
    }

    /// <summary>The focused window's pid (0 when the focus is on no window) and every window's pid in a sway tree.</summary>
    internal static (int? Focused, List<int> All) ParseSway(string json)
    {
        var all = new List<int>();
        if (string.IsNullOrWhiteSpace(json)) return (null, all);
        int focused = 0;
        using var doc = JsonDocument.Parse(json);
        void Walk(JsonElement n)
        {
            if (n.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number && pid.GetInt32() > 0)
            {
                all.Add(pid.GetInt32());
                if (n.TryGetProperty("focused", out var f) && f.ValueKind == JsonValueKind.True) focused = pid.GetInt32();
            }
            foreach (var key in new[] { "nodes", "floating_nodes" })
                if (n.TryGetProperty(key, out var kids) && kids.ValueKind == JsonValueKind.Array)
                    foreach (var k in kids.EnumerateArray()) Walk(k);
        }
        Walk(doc.RootElement);
        return (focused, all);
    }

    // ---- Hyprland ----

    private static string Hyprctl(string request)
    {
        var sig = GetEnv("HYPRLAND_INSTANCE_SIGNATURE");
        if (string.IsNullOrEmpty(sig)) return "";
        var runtime = GetEnv("XDG_RUNTIME_DIR");
        var path = !string.IsNullOrEmpty(runtime) && File.Exists(Path.Combine(runtime, "hypr", sig, ".socket.sock"))
            ? Path.Combine(runtime, "hypr", sig, ".socket.sock") : Path.Combine("/tmp/hypr", sig, ".socket.sock");
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 1000, SendTimeout = 1000 };
        socket.Connect(new UnixDomainSocketEndPoint(path));
        socket.Send(Encoding.UTF8.GetBytes(request));
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = socket.Receive(buf)) > 0) ms.Write(buf, 0, n);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The pid in <c>j/activewindow</c> (an empty object when nothing has focus: 0).</summary>
    internal static int? ParseHyprPid(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("pid", out var p)
            && p.ValueKind == JsonValueKind.Number ? Math.Max(0, p.GetInt32()) : 0;
    }

    internal static List<int> ParseHyprClients(string json)
    {
        var all = new List<int>();
        if (string.IsNullOrWhiteSpace(json)) return all;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var c in doc.RootElement.EnumerateArray())
                if (c.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.GetInt32() > 0) all.Add(p.GetInt32());
        return all;
    }

    // ---- KDE Plasma: a KWin script pushes the active window over D-Bus ----

    internal const string ObjectPath = "/io/github/CodeBambi/ConditioningControlPanel/Dnd";
    internal const string Interface = "io.github.CodeBambi.ConditioningControlPanel.Dnd";
    internal const string PluginName = "ccp-dnd-foreground";

    /// <summary>The KWin script (Plasma 6 names first, Plasma 5 names as the fallback) that calls this process back with
    /// the active window's pid and every normal window's pid, comma separated, on every activation.</summary>
    internal static string KWinScript(string service) =>
        "var svc = " + JsonSerializer.Serialize(service) + ";\n" +
        "function all() { var l = workspace.windowList ? workspace.windowList() : workspace.clientList(); var a = [];\n" +
        "  for (var i = 0; i < l.length; i++) if (l[i].normalWindow && l[i].pid > 0) a.push(l[i].pid); return a.join(','); }\n" +
        "function push(w) { callDBus(svc, " + JsonSerializer.Serialize(ObjectPath) + ", " + JsonSerializer.Serialize(Interface) +
        ", 'Active', String(w && w.pid > 0 ? w.pid : 0), all()); }\n" +
        "if (workspace.windowActivated) workspace.windowActivated.connect(push); else workspace.clientActivated.connect(push);\n" +
        "push(workspace.activeWindow !== undefined ? workspace.activeWindow : workspace.activeClient);\n";

    /// <summary>"pid" and "pid,pid,..." from the script, read as numbers; anything else is no answer.</summary>
    internal static (int Active, int[] All)? ParsePush(string active, string all)
    {
        if (!int.TryParse(active, out int a) || a < 0) return null;
        var list = new List<int>();
        foreach (var part in all.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part, out int p) && p > 0) list.Add(p);
        return (a, list.ToArray());
    }

    internal sealed class KWinPush : IPathMethodHandler
    {
        internal static readonly KWinPush Shared = new();
        private int _started;
        private volatile bool _live;
        private int _active;
        private int[] _all = Array.Empty<int>();
        // Kept for the process lifetime: the script calls back on this connection.
        internal DBusConnection? Bus { get; private set; }

        public string Path => ObjectPath;
        public bool HandlesChildPaths => false;

        /// <summary>The last pushed active pid, or null until KWin answered (the first read starts the script).</summary>
        internal int? Active() { Start(); return _live ? Volatile.Read(ref _active) : null; }
        internal int[] All() { Start(); return _live ? Volatile.Read(ref _all) : Array.Empty<int>(); }

        /// <summary>A push from the script (tests call it directly).</summary>
        internal bool Accept(string active, string all)
        {
            if (ParsePush(active, all) is not { } p) return false;
            Volatile.Write(ref _active, p.Active);
            Volatile.Write(ref _all, p.All);
            _live = true;
            return true;
        }

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var m = context.Request;
            if (m.MemberAsString == "Active" && m.SignatureAsString == "ss")
            {
                var r = m.GetBodyReader();
                Accept(r.ReadString(), r.ReadString());
                if (!context.NoReplyExpected)
                {
                    using var w = context.CreateReplyWriter(null);
                    context.Reply(w.CreateMessage());
                }
            }
            else context.ReplyUnknownMethodError();
            return default;
        }

        private void Start()
        {
            // A sandbox run (tests, kc, render-all) never loads a script into the user's desktop.
            if (SandboxNet.Active || Interlocked.Exchange(ref _started, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var bus = new DBusConnection(DBusAddress.Session!);
                    await bus.ConnectAsync();
                    bus.AddMethodHandler(this);
                    Bus = bus;
                    var dir = GetEnv("XDG_RUNTIME_DIR");
                    var file = System.IO.Path.Combine(string.IsNullOrEmpty(dir) ? System.IO.Path.GetTempPath() : dir, PluginName + ".js");
                    await File.WriteAllTextAsync(file, KWinScript(bus.UniqueName!));
                    await Call(bus, "unloadScript", "s", (ref MessageWriter w) => w.WriteString(PluginName));
                    await Call(bus, "loadScript", "ss", (ref MessageWriter w) => { w.WriteString(file); w.WriteString(PluginName); });
                    await Call(bus, "start", null, null);
                    Log.Information("[DND] KWin reports the foreground window over D-Bus");
                }
                catch (Exception ex) { LogOnce(ex); }
            });
        }

        // MessageWriter is a struct: a by-ref writer keeps one body (PortalPanicShortcut.BodyWriter).
        private delegate void Body(ref MessageWriter w);

        private static Task Call(DBusConnection bus, string member, string? signature, Body? args)
        {
            var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(destination: "org.kde.KWin", path: "/Scripting", @interface: "org.kde.kwin.Scripting", member: member, signature: signature);
            args?.Invoke(ref w);
            return bus.CallMethodAsync(w.CreateMessage()).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
