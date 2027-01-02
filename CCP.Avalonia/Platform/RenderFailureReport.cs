using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Diagnostics/RenderFailureReport.cs (ccp-bugs #1565, #1570, #1585): the extra block a
/// render failure writes into crash.log, because the stack never names the GPU, the monitors or the
/// windows that were up when it died. On Windows the adapters come from DXGI (no device is made,
/// Platform/DxgiAdapters); on Linux from /sys/class/drm (driver, vendor and device ids), with the
/// session type, and no new native dependency. The window and monitor walk only reads properties and
/// runs only on the UI thread. Every part is best effort: a part that throws is left out, and
/// <see cref="Build"/> never throws.
/// </summary>
internal static class RenderFailureReport
{
    /// <summary>Windows listed at most; a crash storm of overlay windows must not flood the report.</summary>
    internal const int MaxWindows = 24;

    private static string? _adapters;
    private static readonly object Gate = new();

    /// <summary>Test seam: the adapter line's source (null = the platform's own).</summary>
    internal static Func<string>? AdapterSource;
    /// <summary>Test seam: the sysfs root the Linux adapter read walks.</summary>
    internal static string DrmRoot = "/sys/class/drm";

    /// <summary>Reads the adapter list off the UI thread at startup, so the crash path only prints it.</summary>
    internal static void WarmAdapters()
    {
        try { System.Threading.Tasks.Task.Run(() => { try { Adapters(); } catch { } }); } catch { }
    }

    /// <summary>The whole block (WPF's shape), or just its heading when nothing could be read.</summary>
    internal static string Build()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("Render diagnostics:");
            Safe(sb, () => "- GPU: " + Adapters());
            Safe(sb, Session);
            if (OperatingSystem.IsMacOS())
            {
                Safe(sb, () => "- Private memory: " + MacPerf.PrivateMemory());
                Safe(sb, () => "- Runtime: " + MacPerf.RuntimeLine());
                Safe(sb, () => "- Memory: " + MacPerf.MemoryLine());
            }
            else Safe(sb, () => "- Private memory: " + (System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB");
            Safe(sb, Monitors);
            Safe(sb, Windows);
            Safe(sb, UiStack);
            return sb.ToString();
        }
        catch { return ""; }
    }

    internal static void ResetForTests() { lock (Gate) _adapters = null; }

    private static bool OnUiThread()
    {
        try { return Dispatcher.UIThread.CheckAccess(); } catch { return false; }
    }

    private static IClassicDesktopStyleApplicationLifetime? Lifetime =>
        global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    /// <summary>WPF UiStack: the UI thread's own frames, built without file info so no source path reaches the log.</summary>
    private static string? UiStack()
    {
        if (!OnUiThread()) return null;
        return "- UI stack:" + Environment.NewLine + new System.Diagnostics.StackTrace(1, false).ToString().TrimEnd();
    }

    private static void Safe(StringBuilder sb, Func<string?> part)
    {
        try
        {
            var text = part();
            if (!string.IsNullOrEmpty(text)) sb.AppendLine(text);
        }
        catch { /* a diagnostic part never breaks the crash report */ }
    }

    private static string Adapters()
    {
        lock (Gate)
        {
            if (_adapters != null) return _adapters;
            List<string> rows;
            if (AdapterSource is { } source) return _adapters = source();
            if (OperatingSystem.IsWindows())
                rows = DxgiAdapters.List().Where(a => !a.IsSoftware)
                    .Select(a => FormatAdapter(a.Name, a.VendorId, a.DedicatedBytes)).ToList();
            else if (OperatingSystem.IsLinux()) rows = LinuxAdapters(DrmRoot);
            else rows = new();
            _adapters = rows.Count == 0 ? "(none listed)" : string.Join("; ", rows);
            return _adapters;
        }
    }

    internal static string FormatAdapter(string? name, uint vendorId, ulong dedicatedBytes) =>
        string.Format(CultureInfo.InvariantCulture, "{0} (vendor 0x{1:X4}, {2} MB dedicated)",
            (name ?? "?").Trim(), vendorId, dedicatedBytes / (1024 * 1024));

    /// <summary>Linux: each DRM card (card0, card1; never its connectors) as its kernel driver and PCI ids,
    /// read from sysfs files the kernel exposes to every user.</summary>
    internal static List<string> LinuxAdapters(string root)
    {
        var rows = new List<string>();
        if (!Directory.Exists(root)) return rows;
        foreach (var card in Directory.GetDirectories(root, "card*").OrderBy(p => p, StringComparer.Ordinal))
        {
            try
            {
                var name = Path.GetFileName(card);
                if (name.Contains('-')) continue;   // card0-HDMI-A-1 is a connector, not a GPU
                var device = Path.Combine(card, "device");
                string Read(string file)
                {
                    try { var p = Path.Combine(device, file); return File.Exists(p) ? File.ReadAllText(p).Trim() : ""; }
                    catch { return ""; }
                }
                var driver = "";
                try
                {
                    var link = new DirectoryInfo(Path.Combine(device, "driver")).LinkTarget;
                    if (!string.IsNullOrEmpty(link)) driver = Path.GetFileName(link.TrimEnd('/', '\\'));
                }
                catch { }
                if (driver.Length == 0)
                    driver = Read("uevent").Split('\n').Select(l => l.Trim())
                        .FirstOrDefault(l => l.StartsWith("DRIVER=", StringComparison.Ordinal))?.Substring(7) ?? "";
                rows.Add(FormatLinuxAdapter(name, driver, Read("vendor"), Read("device")));
            }
            catch { /* one odd card never hides the rest */ }
        }
        return rows;
    }

    internal static string FormatLinuxAdapter(string card, string? driver, string? vendor, string? device) =>
        string.Format(CultureInfo.InvariantCulture, "{0} driver {1} (vendor {2}, device {3})", card,
            string.IsNullOrWhiteSpace(driver) ? "?" : driver.Trim(),
            string.IsNullOrWhiteSpace(vendor) ? "?" : vendor.Trim(),
            string.IsNullOrWhiteSpace(device) ? "?" : device.Trim());

    /// <summary>Linux only: x11 or wayland, which decides which overlay paths could run at all.</summary>
    private static string? Session()
    {
        if (!OperatingSystem.IsLinux()) return null;
        var type = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        return "- Session: " + (string.IsNullOrWhiteSpace(type) ? "unknown" : type.Trim());
    }

    /// <summary>WPF Monitors: every screen's physical bounds, primary marked. Read through the main window,
    /// on the UI thread only (Avalonia screens hang off a top level).</summary>
    private static string? Monitors()
    {
        if (!OnUiThread()) return null;
        var lifetime = Lifetime;
        var top = lifetime?.MainWindow ?? lifetime?.Windows.FirstOrDefault();
        var screens = top?.Screens?.All;
        if (screens == null || screens.Count == 0) return null;
        return FormatMonitors(screens.Select(s => new MonitorRow(s.Bounds.Width, s.Bounds.Height, s.Bounds.X, s.Bounds.Y, s.Scaling, s.IsPrimary)).ToList());
    }

    internal readonly record struct MonitorRow(int Width, int Height, int X, int Y, double Scaling, bool Primary);

    internal static string FormatMonitors(IReadOnlyCollection<MonitorRow> rows) =>
        "- Monitors: " + string.Join("; ", rows.Select(s => string.Format(CultureInfo.InvariantCulture,
            "{0}x{1} at ({2},{3}), scale {4:0.00}{5}", s.Width, s.Height, s.X, s.Y, s.Scaling, s.Primary ? " primary" : "")));

    /// <summary>WPF Windows: the app's visible windows. Only on the UI thread (Avalonia objects refuse other threads).</summary>
    private static string? Windows()
    {
        if (!OnUiThread()) return null;
        var lifetime = Lifetime;
        if (lifetime == null) return null;
        var rows = new List<WindowRow>();
        foreach (var w in lifetime.Windows.ToArray())
        {
            try
            {
                if (!w.IsVisible) continue;
                rows.Add(new WindowRow(w.GetType().Name, w.ClientSize.Width, w.ClientSize.Height, w.RenderScaling,
                    w.WindowState.ToString(), w.ActualTransparencyLevel != WindowTransparencyLevel.None, w.Topmost));
            }
            catch { /* one odd window never hides the rest */ }
        }
        return FormatWindows(rows);
    }

    internal readonly record struct WindowRow(string Type, double Width, double Height, double Dpi, string State,
        bool Transparent, bool Topmost);

    /// <summary>Largest first (the monitor-sized surfaces are the suspects), capped at <see cref="MaxWindows"/>.
    /// WPF's software/hardware column has no per-window answer on this head and is left out.</summary>
    internal static string FormatWindows(IReadOnlyCollection<WindowRow> rows)
    {
        var sb = new StringBuilder();
        sb.Append("- Visible windows: ").Append(rows.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var r in rows.OrderByDescending(r => r.Width * r.Height * r.Dpi * r.Dpi).Take(MaxWindows))
        {
            sb.AppendLine();
            sb.Append(string.Format(CultureInfo.InvariantCulture, "  - {0} {1:0}x{2:0} px, dpi {3:0.00}, {4}{5}{6}",
                r.Type, r.Width * r.Dpi, r.Height * r.Dpi, r.Dpi, r.State,
                r.Transparent ? ", transparent" : "", r.Topmost ? ", topmost" : ""));
        }
        if (rows.Count > MaxWindows)
            sb.AppendLine().Append("  - (").Append((rows.Count - MaxWindows).ToString(CultureInfo.InvariantCulture)).Append(" more)");
        return sb.ToString();
    }
}
