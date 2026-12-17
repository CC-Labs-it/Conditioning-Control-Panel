using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Tc;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Reads the Terms &amp; Conditioning save the old WPF app (7.4.7) left in its own profile, once, on Windows, in the
/// background (handoff-1216/safety-749/SAVE-IMPORT-PLAN.md; the rules are Core <see cref="TcLegacySave"/>).
/// <para>COPY FIRST: the old <c>browser_data_tc\EBWebView\Default\Local Storage</c> folder is copied, without its LOCK
/// file, into a throwaway profile under the data folder; the old folder is only ever read (shared, read access) and no
/// browser opens it. A hidden 2x2 window off screen (the JackpotRemixBuilder pattern) loads the shipped page
/// <c>Resources/web/tc-import/index.html</c> as <c>https://ccp.game</c>, the old app's origin, so the copied storage is
/// that origin's; the page posts the T&amp;C keys and the window closes. The filtered keys go to
/// <see cref="TcLegacySave.HostFileName"/>, which the T&amp;C window seeds from (GameWindow.Tc.Import.cs).</para>
/// <para>NO NETWORK, layer by layer: the navigation fence admits only the import page and only once ccp.game is mapped to
/// the folder on this core (WebView2 answers a mapped name itself: no name lookup, no socket); every other request this
/// engine makes is answered 403 on the spot; the page's CSP refuses every load and connection (default-src 'none');
/// the one constant argument string makes every name lookup fail and turns the proxy and the background services off;
/// SmartScreen's reputation check is off on this core. A CCP_USERDATA_DIR sandbox reads only its own folder.</para>
/// <para>Any failure, a 20 s timeout or a missing engine leaves both saves untouched and counts one try (three starts,
/// then none); a refused save is none at once. The throwaway copy is deleted on every path. The log carries sizes and
/// states only, never a value or a path.</para>
/// </summary>
internal static class TcLegacySaveReader
{
    internal const string ImportProfileFolder = "browser_data_avalonia_tc_import";
    internal const string PageFolder = "tc-import";
    internal const string PageHost = "ccp.game";
    internal static readonly Uri PageUrl = new("https://" + PageHost + "/index.html");

    /// <summary>THE argument string of the import profile (WebView2 refuses a folder reopened with other arguments, and this
    /// one never changes): no host name resolves (the mapped ccp.game never asks), no proxy, no background services.</summary>
    internal const string BrowserArguments = "--host-resolver-rules=\"MAP * ~NOTFOUND\" --no-proxy-server"
        + " --disable-background-networking --disable-component-update --disable-sync --disable-domain-reliability";

    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>When the read starts: well after the first frame, when the start-up ladder, the updater check and the
    /// start-up art record (8 s) are behind it, so a WebView2 process never competes with the panel's first seconds.</summary>
    internal static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);

    internal enum Outcome { Skipped, Read, Nothing, Failed }

    /// <summary>Test seam: (throwaway profile folder, cancel) -> the page's message, or null when no answer came.</summary>
    internal static Func<string, CancellationToken, Task<string?>> ReadPage { get; set; } = ReadPageWithWebViewAsync;
    internal static Func<bool> IsWindows { get; set; } = OperatingSystem.IsWindows;

    private static readonly object Gate = new();
    private static Task<Outcome>? _run;
    private static CancellationTokenSource? _interrupt;

    internal static void Interrupt()
    {
        CancellationTokenSource? interrupt;
        lock (Gate) interrupt = _interrupt;
        try { interrupt?.Cancel(); }
        catch (Exception ex) { Log.Debug("TcImport: cancel: {E}", ex.GetType().Name); }
    }

    /// <summary>The running (or finished) read, or a finished task when none started.</summary>
    internal static Task Running { get { lock (Gate) return (Task?)_run ?? Task.CompletedTask; } }

    internal static void ResetForTests() { lock (Gate) { _run = null; _interrupt = null; } }

    /// <summary>App start: one read <see cref="StartDelay"/> after the first frame (App.axaml.cs).</summary>
    internal static void ScheduleAfterStart()
    {
        if (!IsWindows()) return;
        DispatcherTimer.RunOnce(TryBackgroundRead, StartDelay);
    }

    private static void TryBackgroundRead()
    {
        lock (Gate) if (_run != null) return;
        try
        {
            if (!DeferBackgroundRead())
            {
                _ = EnsureStarted();
                return;
            }
        }
        catch (Exception ex) { Log.Debug("TcImport: deferring background read: {E}", ex.GetType().Name); }
        DispatcherTimer.RunOnce(TryBackgroundRead, TimeSpan.FromMinutes(1));
    }

    internal static bool DeferBackgroundRead()
    {
        return CoreEngine.IsRunning || CoreSession.IsSessionRunning || LockdownService.Current?.IsActive == true
            || global::ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced() || Views.Windows.PanicSurfaces.AnyOwnsTheScreen()
            || Views.Windows.LockCardWindow.IsAnyOpen() || Views.Overlays.MandatoryVideoOverlay.Instance.Scheduler.IsPlaying
            || Views.Overlays.MandatoryVideoOverlay.Instance.IsLiveForDares;
    }

    /// <summary>Starts the read once per process (the T&amp;C window calls this too when it opens first). Windows only.</summary>
    internal static Task<Outcome> EnsureStarted()
    {
        lock (Gate)
        {
            if (_run != null) return _run;
            if (!IsWindows()) return _run = Task.FromResult(Outcome.Skipped);
            var userData = CorePaths.UserData;
            var old = TcLegacySave.OldStorageFolder(userData, CorePaths.WpfUserData, SandboxNet.Active);
            _interrupt = new CancellationTokenSource();
            var token = _interrupt.Token;
            return _run = Task.Run(() => RunOnceAsync(userData, old, ReadPage, token));
        }
    }

    internal static string StatePath(string userData) => Path.Combine(userData, TcLegacySave.StateFileName);
    internal static string HostPath(string userData) => Path.Combine(userData, TcLegacySave.HostFileName);

    internal static TcLegacySave.State ReadState(string userData)
    {
        try { var p = StatePath(userData); return TcLegacySave.ParseState(File.Exists(p) ? File.ReadAllText(p) : null); }
        catch (Exception ex) { Log.Debug("TcImport: state unreadable: {E}", ex.GetType().Name); return new(TcLegacySave.Stage.None, 0); }
    }

    internal static void WriteState(string userData, TcLegacySave.State s)
    {
        try { WriteAtomic(StatePath(userData), TcLegacySave.FormatState(s)); }
        catch (Exception ex) { Log.Warning("TcImport: state not written: {E}", ex.GetType().Name); }
    }

    /// <summary>The whole read with its file handling; <paramref name="readPage"/> is the hidden web view (or a test's stand-in).</summary>
    internal static async Task<Outcome> RunOnceAsync(string userData, string oldFolder,
        Func<string, CancellationToken, Task<string?>> readPage, CancellationToken ct, TimeSpan? timeout = null)
    {
        var temp = Path.Combine(userData, ImportProfileFolder);
        var clean = DeleteTemp(temp, attempts: 1); // also after a crash between "read" and cleanup
        var state = ReadState(userData);
        if (state.Stage == TcLegacySave.Stage.None && File.Exists(StatePath(userData)))
        {
            try
            {
                if (File.ReadAllText(StatePath(userData)).Trim() == "pending " + TcLegacySave.MaxTries)
                    WriteAtomic(StatePath(userData), "none failed"); // native crash on the last try
            }
            catch (Exception ex) { Log.Debug("TcImport: state cleanup: {E}", ex.GetType().Name); }
        }
        if (!TcLegacySave.ShouldRead(state, File.Exists(HostPath(userData)))) return Outcome.Skipped;
        if (!Directory.Exists(oldFolder))
        {
            WriteNone(userData, "nofolder");
            Log.Information("TcImport: no 7.4.7 T&C profile, nothing to import");
            return Outcome.Nothing;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!clean) throw new IOException("an earlier import copy is still held");
            var storage = Path.Combine(temp, "EBWebView", "Default", "Local Storage");
            var copied = await Task.Run(() => TcLegacySave.CopyStorage(oldFolder, storage), ct).ConfigureAwait(false);
            if (copied < 0)
            {
                WriteNone(userData, "nosave");
                Log.Warning("TcImport: the old storage is over the size cap, nothing imported");
                return Outcome.Nothing;
            }
            // Check the copy before Chromium can rotate or compact its LevelDB files.
            var evidence = copied > 0 && HasSaveBytes(storage);
            ct.ThrowIfCancellationRequested();
            // Count a native process crash even if no managed catch runs. Never start the
            // browser if writing the reservation failed. Failed() uses the original count.
            WriteAtomic(StatePath(userData), TcLegacySave.FormatState(new(TcLegacySave.Stage.Pending, state.Tries + 1)));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout ?? Timeout);
            ct.ThrowIfCancellationRequested();
            var body = await readPage(temp, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!PageAnswer(body, out var keys, out var empty, out var count) || (empty && evidence))
                return Failed(userData, state, "unreadable or incomplete import page answer");
            if (keys == null)
            {
                WriteNone(userData, count == 0 ? "empty" : "nosave");
                Log.Information("TcImport: read {Bytes} bytes, no save the game would load", copied);
                return Outcome.Nothing;
            }
            WriteAtomic(HostPath(userData), TcLegacySave.ToHostJson(keys));
            WriteState(userData, new(TcLegacySave.Stage.Read, 0));
            Log.Information("TcImport: 7.4.7 save read ({Keys} keys, save {Length} characters)", keys.Count, keys[TcLegacySave.SaveKey].Length);
            return Outcome.Read;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            WriteState(userData, new(TcLegacySave.Stage.Pending, state.Tries));
            return Outcome.Skipped;
        }
        catch (OperationCanceledException) { return Failed(userData, state, "timed out"); }
        catch (Exception ex) { return Failed(userData, state, ex.GetType().Name); }
        finally
        {
            // The browser may still be letting go of its files for a moment after its window closed.
            if (!await Task.Run(() => DeleteTemp(temp, attempts: 20)).ConfigureAwait(false))
                Log.Warning("TcImport: the import copy could not be deleted yet; the next start deletes it");
        }
    }

    private static bool HasSaveBytes(string storage)
    {
        foreach (var file in Directory.EnumerateFiles(storage, "*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".log", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".ldb", StringComparison.OrdinalIgnoreCase)) continue;
            // The whole copy has already passed the 64 MB cap.
            if (File.ReadAllBytes(file).AsSpan().IndexOf("fuzz.save.v2"u8) >= 0) return true;
        }
        return false;
    }

    private static void WriteNone(string userData, string reason)
    {
        try { WriteAtomic(StatePath(userData), "none " + reason); }
        catch (Exception ex) { Log.Warning("TcImport: state not written: {E}", ex.GetType().Name); }
    }

    private static Outcome Failed(string userData, TcLegacySave.State state, string why)
    {
        var next = TcLegacySave.AfterFailure(state);
        if (next.Stage == TcLegacySave.Stage.None) WriteNone(userData, "failed");
        else WriteState(userData, next);
        Log.Warning("TcImport: read failed ({Why}), state now {State}", why, TcLegacySave.FormatState(next));
        return Outcome.Failed;
    }

    /// <summary>The page's message: <c>{type:'tc-import', keys:{...}, n, err}</c>, as an object or as its JSON text (adapters
    /// differ). True when it is that message; <paramref name="keys"/> is then the filtered save, or null when the old
    /// origin holds no save the game would load.</summary>
    internal static bool PageAnswer(string? body, out IReadOnlyDictionary<string, string>? keys)
        => PageAnswer(body, out keys, out _, out _);

    private static bool PageAnswer(string? body, out IReadOnlyDictionary<string, string>? keys, out bool empty, out int count)
    {
        keys = null;
        empty = true;
        count = 0;
        if (string.IsNullOrEmpty(body)) return false;
        try
        {
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String) return PageAnswer(root.GetString(), out keys, out empty, out count);
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "tc-import"
                || !root.TryGetProperty("err", out var err) || err.ValueKind != JsonValueKind.False
                || !root.TryGetProperty("n", out var n) || !n.TryGetInt32(out count) || count < 0
                || !root.TryGetProperty("keys", out var map) || map.ValueKind != JsonValueKind.Object) return false;
            empty = !map.EnumerateObject().MoveNext();
            if (count == 0 && !empty) return false;
            keys = TcLegacySave.FilterJson(map.GetRawText());
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>Deletes the throwaway profile (and only that folder). True when it is gone.</summary>
    internal static bool DeleteTemp(string temp, int attempts)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
                return true;
            }
            catch (Exception) when (i + 1 < attempts) { Thread.Sleep(250); }
            catch (Exception ex) { Log.Debug("TcImport: copy delete: {E}", ex.GetType().Name); return false; }
        }
    }

    private static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    // ----- the hidden web view (Windows) -----

    internal static bool IsPage(Uri? u) => u is { IsAbsoluteUri: true } && u.Scheme == Uri.UriSchemeHttps
        && string.Equals(u.Host, PageHost, StringComparison.OrdinalIgnoreCase) && u.AbsolutePath == PageUrl.AbsolutePath
        && u.Query.Length == 0 && u.Fragment.Length == 0 && u.UserInfo.Length == 0 && u.IsDefaultPort;

    internal static string PageFolderPath => Path.Combine(AppContext.BaseDirectory, "Resources", "web", PageFolder);

    private static async Task<string?> ReadPageWithWebViewAsync(string profile, CancellationToken ct)
    {
        Window? window = null;
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                var folder = PageFolderPath;
                if (!File.Exists(Path.Combine(folder, "index.html"))) { answer.TrySetResult(null); return; }
                var mapped = false;
                var web = new WebHost
                {
                    WindowsUserDataFolder = profile,
                    WindowsBrowserArguments = BrowserArguments,
                    DiskMappedHost = PageHost,
                    SuppressNewWindows = true,
                    ConfigureNative = handle => mapped = ConfigureNative(handle, folder),
                };
                if (!web.HasEngine) { answer.TrySetResult(null); return; }
                // Only the import page, and only once ccp.game is the shipped folder on this core.
                web.AllowNavigation = u => mapped && IsPage(u);
                web.WebMessage += body => answer.TrySetResult(body);
                web.BrowserProcessFailed += () => answer.TrySetResult(null);
                web.NavigationFinished += (_, ok) => { if (!ok) answer.TrySetResult(null); };
                window = new Window { Width = 2, Height = 2, Position = new PixelPoint(-32000, -32000),
                    ShowInTaskbar = false, ShowActivated = false, CanResize = false, SystemDecorations = WindowDecorations.None, Content = web };
                window.Closing += (_, e) =>
                {
                    if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) Interrupt();
                };
                window.Closed += (_, _) => answer.TrySetResult(null);
                window.Show();
                web.Navigate(PageUrl);
            });
            return await answer.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // Closing the native view ends its browser processes; the caller then deletes the copy.
            if (window != null) await Dispatcher.UIThread.InvokeAsync(() => window.Close());
        }
    }

    /// <summary>The engine's settings, before the first navigation: SpiralWebView2Policy's (no dev tools, menus or keys),
    /// SmartScreen off, ccp.game = the page folder, every other request answered 403 here. True when ccp.game is mapped.</summary>
    private static bool ConfigureNative(IPlatformHandle? handle, string folder)
    {
        if (!OperatingSystem.IsWindows() || handle is not IWindowsWebView2PlatformHandle win || win.CoreWebView2 == IntPtr.Zero) return false;
        try { SpiralWebView2Policy.Attach(handle); }
        catch (Exception ex) { Log.Debug("TcImport: browser settings: {E}", ex.GetType().Name); }
        try { return Windows(win.CoreWebView2, folder); }
        catch (Exception ex) { Log.Warning("TcImport: page mapping failed: {E}", ex.GetType().Name); return false; }
    }

    // Keep SDK activation behind the Windows adapter boundary, as TcExpoVirtualHost does.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    private static bool Windows(IntPtr pointer, string folder)
    {
        var core = CoreWebView2.CreateFromComICoreWebView2(pointer);
        core.Settings.IsReputationCheckingRequired = false;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            try
            {
                if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) || !IsPage(u))
                    e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            }
            catch (Exception ex) { Log.Debug("TcImport: request check: {E}", ex.GetType().Name); }
        };
        core.SetVirtualHostNameToFolderMapping(PageHost, folder, CoreWebView2HostResourceAccessKind.Deny);
        return true;
    }
}
