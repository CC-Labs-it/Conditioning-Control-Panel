using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The only way this head opens anything outside the app: a web link, a file or a folder. Every launch
    /// asks <see cref="SandboxNet.Allows"/> first, so a CCP_USERDATA_DIR sandbox (tests, kc, render-all)
    /// never opens a real site; a refused launch is logged. <c>SandboxNetTests.EveryLaunchGoesThroughExternalOpener</c>
    /// fails when a new Process.Start(UseShellExecute) / Launcher / NavigateUri call bypasses it.
    /// </summary>
    internal static class ExternalOpener
    {
        /// <summary>Test seam for the shell half (Process.Start with UseShellExecute: xdg-open on Linux).</summary>
        internal static Func<string, bool> Shell = target =>
        {
            using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        };

        // WPF Helpers/BrowserLauncher.cs:43-51: after the association fails, try these Windows
        // browser handlers in order. Seams keep the Windows path testable on Linux.
        internal static Func<bool> IsWindows = OperatingSystem.IsWindows;
        internal static Func<ProcessStartInfo, bool> StartBrowserFallback = info =>
        {
            if (SandboxNet.Active) return false; // Never launch a browser from a sandboxed test or render.
            using var p = Process.Start(info);
            return true;
        };

        /// <summary>Outside a sandbox everything non-empty goes to the shell, as before. Inside one: local paths, and
        /// URIs by <see cref="SandboxNet.Allows"/>; never a UNC path or file://host (that is a network share).</summary>
        internal static bool Allowed(string? target) => Allowed(target, SandboxNet.Active);

        internal static bool Allowed(string? target, bool sandboxed)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            if (!sandboxed) return true;
            var unc = target.StartsWith(@"\\", StringComparison.Ordinal) || target.StartsWith("//", StringComparison.Ordinal);
            if (!unc && Path.IsPathRooted(target) && !target.Contains("://")) return true;
            if (!unc && Uri.TryCreate(target, UriKind.Absolute, out var uri) && SandboxNet.Allows(uri, sandboxed)) return true;
            // Host only: a signed URL's query string must not reach the log.
            Log.Warning("Sandbox: refused to open {Host}", Uri.TryCreate(target, UriKind.Absolute, out var u) ? u.Host : "(not a URL)");
            return false;
        }

        /// <summary>Shell-open <paramref name="target"/> (WPF Process.Start with UseShellExecute). False when refused or failed.</summary>
        public static bool Open(string? target) => Open(target, out _);

        internal static bool Open(string? target, out string? error)
        {
            error = null;
            if (!Allowed(target)) return false;
            try { Services.CheckoutWatch.NoteOpened(target); if (Shell(target!)) return true; }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Warning("Could not open {Target}: {Error}", Path.IsPathRooted(target!) ? target : "link", ex.Message);
            }
            if (TryWindowsBrowserFallbacks(target!)) { error = null; return true; }
            return false;
        }

        private static bool TryWindowsBrowserFallbacks(string target)
        {
            // Open also handles files and folders. BrowserLauncher's fallbacks apply only to web URLs.
            if (!IsWindows() || !Uri.TryCreate(target, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return false;

            bool Try(string file, string? arguments, params string[] parts)
            {
                try
                {
                    var info = new ProcessStartInfo { FileName = file, UseShellExecute = false, CreateNoWindow = true };
                    if (arguments != null) info.Arguments = arguments;
                    else foreach (var part in parts) info.ArgumentList.Add(part);
                    return StartBrowserFallback(info);
                }
                catch (Exception ex) { Log.Debug("Fallback browser launcher {File} failed: {Error}", file, ex.Message); return false; }
            }

            if (Try(WindowsPrograms.Explorer, null, target)) return true;
            // cmd expands percent variables even in quotes. Skip this strategy for shell-sensitive
            // URLs; explorer and rundll32 still receive the original URL as a single argument.
            if (target.IndexOfAny(new[] { '%', '!', '^', '"', '\\', '\r', '\n' }) < 0
                && Try(WindowsPrograms.Cmd, $"/d /c start \"\" \"{target}\"")) return true;
            return Try(WindowsPrograms.Rundll, null, WindowsPrograms.UrlHandler, target);
        }

        /// <summary>Test seam for the select-the-file half of <see cref="Reveal"/>: gets a full path to an existing
        /// file, true when the file manager took it.</summary>
        internal static Func<string, bool> SelectInFileManager = SelectNative;

        /// <summary>
        /// WPF ExplorerLauncher.RevealInExplorer: the file manager with <paramref name="path"/> selected; a folder
        /// opens as itself; a file that is gone (deleted, drive detached) settles for its folder (#998). A desktop
        /// that cannot select (no FileManager1 service) also gets the folder. False when nothing opened. Never throws.
        /// </summary>
        public static bool Reveal(string? path)
        {
            if (!Allowed(path)) return false;
            try
            {
                if (File.Exists(path))
                {
                    var full = Path.GetFullPath(path!);
                    return SelectInFileManager(full) || Open(Path.GetDirectoryName(full));
                }
                if (Directory.Exists(path)) return Open(Path.GetFullPath(path!));
                var dir = Path.GetDirectoryName(path);
                return Directory.Exists(dir) && Open(dir);
            }
            catch (Exception ex) { Log.Warning("[Reveal] failed: {Error}", ex.Message); return false; }
        }

        /// <summary>Test seam for <see cref="TrustDesktopFile"/>; runs <c>gio set &lt;path&gt; metadata::trusted true</c>
        /// in production on Linux when a D-Bus session is active.</summary>
        internal static Func<ProcessStartInfo, bool> StartTrustProcess = info =>
        {
            if (SandboxNet.Active) return false;
            using var proc = Process.Start(info);
            if (proc == null) return false;
            if (!proc.WaitForExit(2000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        };

        /// <summary>GNOME desktop-icons extensions require metadata::trusted=true in addition to +x;
        /// best-effort only when a D-Bus session is present so headless runs never hang.</summary>
        internal static bool TrustDesktopFile(string? path)
        {
            if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path)) return false;
            if (!Allowed(path)) return false;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
                return false;
            try
            {
                var psi = new ProcessStartInfo("gio")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("set");
                psi.ArgumentList.Add(path!);
                psi.ArgumentList.Add("metadata::trusted");
                psi.ArgumentList.Add("true");
                return StartTrustProcess(psi);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[Launcher] gio metadata::trusted skipped for {Path}", path);
                return false;
            }
        }

        /// <summary>Explorer <c>/select</c> on Windows (compiled here, not run on Linux CI), Finder <c>open -R</c> on
        /// macOS, the freedesktop FileManager1.ShowItems call elsewhere. The argument strings live in
        /// <see cref="ConditioningControlPanel.Helpers.RevealArguments"/>.</summary>
        private static bool SelectNative(string full)
        {
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
            if (OperatingSystem.IsWindows())
            {
                // A pre-built command line, so Arguments rather than ArgumentList (see RevealArguments).
                psi.FileName = WindowsPrograms.Explorer;
                psi.Arguments = ConditioningControlPanel.Helpers.RevealArguments.ExplorerSelect(full);
                if (psi.Arguments == null) return false;
                using var _ = Process.Start(psi);
                return true;
            }
            psi.FileName = OperatingSystem.IsMacOS() ? "open" : "dbus-send";
            foreach (var a in OperatingSystem.IsMacOS() ? new[] { "-R", full } : ConditioningControlPanel.Helpers.RevealArguments.FreedesktopShowItems(full))
                psi.ArgumentList.Add(a);
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            try
            {
                using var p = Process.Start(psi);
                // dbus-send --print-reply answers at once; a missing service is a non-zero exit, so the folder opens instead.
                // A file manager still starting after the wait counts as taken: falling back would open a second window.
                return p != null && (!p.WaitForExit(3000) || p.ExitCode == 0);
            }
            catch (System.ComponentModel.Win32Exception) { return false; }   // swallow: no dbus-send / open here, the folder opens instead
        }

        /// <summary>Open through the window's platform launcher (portal-aware), else the shell. False when refused or failed.</summary>
        public static async Task<bool> OpenAsync(TopLevel? top, string? target)
        {
            if (!Allowed(target)) return false;
            try
            {
                Services.CheckoutWatch.NoteOpened(target);
                if (top?.Launcher is { } l && (Directory.Exists(target)
                        ? await l.LaunchDirectoryInfoAsync(new DirectoryInfo(target!))
                        : await l.LaunchUriAsync(Path.IsPathRooted(target!) ? new Uri(Path.GetFullPath(target!)) : new Uri(target!))))
                    return true;
            }
            catch (Exception ex) { Log.Debug("Launcher failed, trying the shell: {Error}", ex.Message); }
            return Open(target);
        }
    }
}
