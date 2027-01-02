using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The look bake (owner pick 2026-12-10, "local bake on close"): once she leaves the dressing room in a look whose
/// tube clips are not on this PC, her clips for it are rendered here, in the background, by the bake page
/// (<c>dressing/bake/</c>, her shipped tube set's own renderer) in a web view nobody sees, encoded and written into the
/// look's encrypted pack (Core <see cref="Avatar3dLookCache"/>, <see cref="Avatar3dLookBakeJob"/>); when the last clip is
/// in, <see cref="Landed"/> tells the tube, which plays its reveal and switches to them
/// (<see cref="Avatar3dShipped.WearLook"/>). Her start look never bakes: it is the shipped set.
/// <para>It stays out of the way: one look at a time (the latest one she left the room in), one frame at a time with a
/// rest as long as the frame took (about half of one core and a sliver of the GPU), the encoding on a low-priority
/// thread; it stands down (and drops its web view) while the engine, a session or Lockdown runs, while the dressing
/// room is down, on battery, and for ten minutes after a panic, and picks up again after the clips already in. A bake
/// that fails (the page errs, or a watchdog fires) is tried again after a rest that doubles each time
/// (<see cref="RetryAfter"/>), never at once.</para>
/// </summary>
internal static class Avatar3dLookBaker
{
    /// <summary>The bake page under the asset server's web root.</summary>
    internal const string PagePath = "dressing/bake/index.html";

    /// <summary>Longest wait for the page to dress her, and for one frame.</summary>
    internal static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(3), FrameTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long a bake stays down after a panic.</summary>
    internal static readonly TimeSpan PanicHold = TimeSpan.FromMinutes(10);

    /// <summary>A look whose bake failed is tried again after this, doubled after each failure up to
    /// <see cref="RetryMax"/> (preview bug 4: a failed look used to wait for the next launch).</summary>
    internal static readonly TimeSpan RetryFirst = TimeSpan.FromMinutes(2), RetryMax = TimeSpan.FromMinutes(30);

    /// <summary>When a look that failed <paramref name="failures"/> times may be tried again, counted from its last failure.</summary>
    internal static TimeSpan RetryAfter(int failures)
    {
        double minutes = RetryFirst.TotalMinutes * Math.Pow(2, Math.Clamp(failures, 1, 16) - 1);
        return TimeSpan.FromMinutes(Math.Min(minutes, RetryMax.TotalMinutes));
    }

    // ---- seams (tests replace them; the app's defaults below)

    /// <summary>Test hosts: the tube never starts the bake on its own.</summary>
    internal static bool Disabled { get; set; }

    /// <summary>The bake page's address (starts the asset server).</summary>
    internal static Func<Uri> PageUrl { get; set; } = () => new Uri(GameWindow.Server().Url(PagePath));

    /// <summary>The cache folder.</summary>
    internal static Func<string> CacheRoot { get; set; } = () => Path.Combine(CorePaths.UserData, Avatar3dLookCache.FolderName);

    /// <summary>The saved look record's text.</summary>
    internal static Func<string?> SavedLook { get; set; } = () => CoreSettings.Current?.Avatar3dLook;

    /// <summary>Her shipped pack (the clip list and timings come from it).</summary>
    internal static Func<Avatar3dPack?> ShippedPack { get; set; } = () => Avatar3dShipped.Pack;

    /// <summary>Whether her room files can be served (the page loads her model from them).</summary>
    internal static Func<bool> FilesInstalled { get; set; } = () => DressingRoom.FilesFolder() != null || Avatar3dShipped.HasRoom;

    /// <summary>Whether something else wants the machine now: the show (engine, session, Lockdown) or her room.</summary>
    internal static Func<bool> Busy { get; set; } = () => AmbientFxCanvas.Env.ShowOnScreen || DressingRoomHost.IsOpen;

    /// <summary>On battery power (Windows power status, Linux /sys/class/power_supply).</summary>
    internal static Func<bool> OnBattery { get; set; } = DefaultOnBattery;

    /// <summary>The clock (tests move it).</summary>
    internal static Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    /// <summary>Makes the page for a bake: the page's frames go to <c>onMessage</c>, frames to it through the returned
    /// sender; null when no panel can host one now. Disposing the handle drops the page.</summary>
    internal static Func<Uri, Action<string>, IBakePage?> PageFactory { get; set; } = HiddenPage.Create;

    /// <summary>Runs <c>work</c> after <c>delay</c> on the UI thread.</summary>
    internal static Func<Action, TimeSpan, IDisposable> Scheduler { get; set; } = (work, delay) => DispatcherTimer.RunOnce(work, delay);

    /// <summary>Runs the CPU-heavy part (decode, encode, encrypt) off the UI thread.</summary>
    internal static Func<Action, Task> Worker { get; set; } = work => Task.Run(() =>
    {
        var thread = Thread.CurrentThread;
        var keep = thread.Priority;
        try { thread.Priority = ThreadPriority.BelowNormal; work(); }
        finally { thread.Priority = keep; }
    });

    /// <summary>A bake page: frames in, its own frames out through the factory's callback.</summary>
    internal interface IBakePage : IDisposable
    {
        void Post(string json);
    }

    // ---- state (UI thread)

    private sealed class Run
    {
        public required string Hash;
        public required JObject Record;
        public required Avatar3dLookCache.Writer Writer;
        public IBakePage? Page;
        public Avatar3dLookBakeJob? Job;
        public IDisposable? Timer;
        public readonly Stopwatch Frame = new();
        public bool Working, Ready, Asked;   // Ready: the order went out; Asked: the page itself said ready
    }

    private static Run? _run;
    private static bool _started;
    private static DateTime _heldUntil;
    private static Task _work = Task.CompletedTask;   // the last frame's encode, which may still write into a pack
    private static IDisposable? _poll;
    private static readonly Dictionary<string, (int Count, DateTime RetryAt)> Failed = new(StringComparer.Ordinal);

    /// <summary>Whether the look failed lately and waits for its next try.</summary>
    private static bool Resting(string hash) => Failed.TryGetValue(hash, out var f) && Now() < f.RetryAt;

    /// <summary>The look's clips are in (UI thread): its name.</summary>
    internal static event Action<string>? Landed;

    /// <summary>Progress of the bake running (UI thread): the look's name and 0..1; null name = no bake running.</summary>
    internal static event Action<string?, double>? ProgressChanged;

    /// <summary>The look baking now, if any.</summary>
    internal static string? Baking => _run?.Hash;

    /// <summary>0..1 of the bake running (0 while the page dresses her).</summary>
    internal static double Progress => _run?.Job?.Progress ?? 0;

    internal static Avatar3dLookCache Cache => new(CacheRoot());

    /// <summary>The look's finished pack, or null (none, partial, or her start look).</summary>
    internal static Avatar3dPack? CompletePack(string? hash)
    {
        if (hash == null) return null;
        try { return Cache.OpenComplete(hash, Array.Empty<string>()); }
        catch (Exception ex) { Log.Debug("Avatar3d bake: the {Look} pack did not open ({E})", hash, ex.Message); return null; }
    }

    /// <summary>
    /// Starts watching (idempotent, UI thread): she wears the saved look's clips at once when they are baked, every
    /// new look she leaves the room in is queued, and the bake picks up whenever the machine is free again.
    /// </summary>
    internal static void Start()
    {
        if (_started || Disabled) return;
        _started = true;
        var hash = Avatar3dLookWatch.SavedHash;
        if (CompletePack(hash) is { } pack) { Avatar3dShipped.WearLook(hash, pack); Cache.Touch(hash); }
        Avatar3dLookWatch.Changed += _ => Kick();
        DressingRoomHost.Closed += _ => Kick();
        AmbientFxCanvas.Env.MotionGateChanged += () => Dispatcher.UIThread.Post(Kick);
        _poll = DispatcherTimer.Run(() => { Kick(); return true; }, TimeSpan.FromSeconds(30));
        Dispatcher.UIThread.Post(Kick, DispatcherPriority.Background);
    }

    private static (string? Look, string? Why) _waiting;

    /// <summary>Whether a bake may run now.</summary>
    internal static bool MayRun(out string why)
    {
        why = "";
        if (Now() < _heldUntil) { why = "after a panic"; return false; }
        if (Busy()) { why = "busy"; return false; }
        if (OnBattery()) { why = "on battery"; return false; }
        if (!FilesInstalled() || ShippedPack() == null) { why = "no files"; return false; }
        return true;
    }

    /// <summary>Looks at what she wears and what the machine is doing, and starts, keeps, or stops a bake. UI thread.</summary>
    internal static void Kick()
    {
        try
        {
            var stored = SavedLook();
            var hash = Avatar3dLookHash.Of(stored);
            if (_run != null && _run.Hash != hash) Stop("she wears another look");
            if (!MayRun(out var why))
            {
                if (_run != null) Stop(why);
                else if (hash != null && _waiting != (hash, why) && CompletePack(hash) == null)
                {
                    // ccp-bugs #1948, #2053: a look that waits left no trace at all in a report.
                    _waiting = (hash, why);
                    Log.Information("Avatar3d bake: look {Look} waits ({Why})", hash, why);
                }
                return;
            }
            _waiting = default;
            if (_run != null || hash == null || Resting(hash) || !_work.IsCompleted) return;
            if (CompletePack(hash) != null) return;
            var record = Avatar3dLookRecord.Read(stored);
            if (record == null) return;
            Begin(hash, record);
        }
        catch (Exception ex) { Log.Warning("Avatar3d bake: {E}", ex.Message); }
    }

    private static string? _pageless;

    private static void Begin(string hash, JObject record)
    {
        var cache = Cache;
        cache.Evict(Avatar3dShipped.Look?.Hash, hash);
        var run = new Run { Hash = hash, Record = record, Writer = cache.Begin(hash) };
        cache.Touch(hash);   // a half-baked look is kept by when it was last picked (preview bug 34)
        _run = run;
        var page = PageFactory(PageUrl(), json => Dispatcher.UIThread.Post(() => OnPage(run, json)));
        if (page == null)
        {
            _run = null;
            if (_pageless != hash) Log.Warning("Avatar3d bake: no window can host the page, look {Look} is tried again every 30 s", hash);
            _pageless = hash;
            return;
        }
        _pageless = null;
        run.Page = page;
        Watchdog(run, PrepareTimeout, "the page did not dress her");
        Log.Information("Avatar3d bake: baking look {Look} ({Clips} clips already in)", hash, run.Writer.Paths.Count);
        ProgressChanged?.Invoke(hash, 0);
    }

    private static void Watchdog(Run run, TimeSpan after, string what)
    {
        run.Timer?.Dispose();
        run.Timer = Scheduler(() => { if (_run == run) Fail(run, what); }, after);
    }

    /// <summary>Tests: a frame from the page of the bake running.</summary>
    internal static void OnPageForTests(string body) { if (_run is { } run) OnPage(run, body); }

    /// <summary>A frame from the page (UI thread).</summary>
    private static void OnPage(Run run, string body)
    {
        if (_run != run) return;
        JObject m;
        try { m = JObject.Parse(GameWindow.Unwrap(body)); }
        catch (JsonException) { return; }
        if (WebHost.HandlePageLog(m, "avatar3d-bake")) return;
        switch ((string?)m["type"])
        {
            case "ready":
                // The page's own ready and the finished load both say it. WebKitGTK reports the finished load before
                // the page's script listens, so an order sent on that report can be lost: the page's own ready sends
                // the order once more while the page has not answered (the page takes the same look twice as one).
                bool own = (string?)m["from"] != "load";
                if (run.Job != null || (own ? run.Asked : run.Ready)) return;
                run.Ready = true;
                if (own) run.Asked = true;
                run.Page?.Post(JsonConvert.SerializeObject(new { type = "bake", look = run.Record }));
                break;
            case "baking":
                try
                {
                    var shipped = ShippedPack() is { } pack ? Avatar3dLookBakeJob.ShippedClips(pack) : new Dictionary<string, int>();
                    run.Job = new Avatar3dLookBakeJob(run.Writer, shipped);
                    run.Job.Start(m);
                    if (run.Job.Skipped.Count > 0) Log.Debug("Avatar3d bake: shipped clips kept for {Clips}", string.Join(", ", run.Job.Skipped));
                }
                catch (Exception ex) { Fail(run, ex.Message); return; }
                ProgressChanged?.Invoke(run.Hash, run.Job.Progress);   // a resumed look shows its share at once (preview bug 34)
                Ask(run);
                break;
            case "frame":
                if (run.Job == null || run.Working) return;
                run.Timer?.Dispose(); run.Timer = null;
                var took = run.Frame.Elapsed;
                run.Working = true;
                var job = run.Job;
                (_work = Worker(() => job.AddFrame(m))).ContinueWith(t => Dispatcher.UIThread.Post(() =>
                {
                    run.Working = false;
                    if (_run != run) return;
                    if (t.Exception is { } ex) { Fail(run, ex.GetBaseException().Message); return; }
                    ProgressChanged?.Invoke(run.Hash, job.Progress);
                    // rest as long as the frame took (render and readback in the page): about half a core, a sliver of GPU
                    var rest = TimeSpan.FromMilliseconds(Math.Clamp(took.TotalMilliseconds, 15, 750));
                    run.Timer = Scheduler(() => { if (_run == run) { run.Timer = null; Ask(run); } }, rest);
                }));
                break;
            case "error":
                Fail(run, (string?)m["msg"] ?? "the page stopped");
                break;
        }
    }

    private static void Ask(Run run)
    {
        if (run.Job == null) return;
        if (!MayRun(out var why)) { Stop(why); return; }
        if (run.Job.Next is not { } next) { Finish(run); return; }
        run.Frame.Restart();
        run.Page?.Post(JsonConvert.SerializeObject(new { type = "frame", clip = next.Clip, i = next.Frame }));
        Watchdog(run, FrameTimeout, "a frame never came");
    }

    private static void Finish(Run run)
    {
        try
        {
            run.Job!.Complete();
            var cache = Cache;
            cache.Touch(run.Hash);
            Failed.Remove(run.Hash);
            Drop(run);
            cache.Evict(Avatar3dShipped.Look?.Hash, run.Hash);
            Log.Information("Avatar3d bake: look {Look} is baked", run.Hash);
            ProgressChanged?.Invoke(null, 1);
            Landed?.Invoke(run.Hash);
        }
        catch (Exception ex) { Fail(run, ex.Message); return; }
        Dispatcher.UIThread.Post(Kick);
    }

    private static void Fail(Run run, string why)
    {
        if (_run != run) return;
        int count = (Failed.TryGetValue(run.Hash, out var before) ? before.Count : 0) + 1;
        var wait = RetryAfter(count);
        Failed[run.Hash] = (count, Now() + wait);   // tried again after a rest (the 30 s poll picks it up), never at once
        Log.Warning("Avatar3d bake: look {Look} stopped: {Why}; the tube keeps the clips it plays, tried again in {Minutes} min (failure {Count})",
            run.Hash, why, wait.TotalMinutes, count);
        Drop(run);
        ProgressChanged?.Invoke(null, 0);
    }

    /// <summary>Stands the bake down (it resumes after the clips already in when the machine is free).</summary>
    internal static void Stop(string why)
    {
        if (_run is not { } run) return;
        Log.Information("Avatar3d bake: look {Look} paused ({Why})", run.Hash, why);
        Drop(run);
        ProgressChanged?.Invoke(null, 0);
    }

    private static void Drop(Run run)
    {
        if (_run == run) _run = null;
        run.Timer?.Dispose(); run.Timer = null;
        try { run.Page?.Dispose(); } catch (Exception ex) { Log.Debug("Avatar3d bake: page drop: {E}", ex.Message); }
        run.Page = null;
    }

    /// <summary>PanicSurfaces "look-bake": the page goes now and nothing bakes for <see cref="PanicHold"/>.</summary>
    internal static void StopForPanic()
    {
        _heldUntil = Now() + PanicHold;
        Stop("panic");
    }

    /// <summary>Tests: forget everything.</summary>
    internal static void ResetForTests()
    {
        if (_run != null) Drop(_run);
        _poll?.Dispose(); _poll = null;
        _started = false;
        _heldUntil = default;
        Failed.Clear();
        Landed = null;
        ProgressChanged = null;
    }

    // ---- battery

    private static bool DefaultOnBattery()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return GetSystemPowerStatus(out var s) && s.ACLineStatus == 0;
            if (OperatingSystem.IsLinux()) return X11DynamicWallpaper.OnBattery();
            if (OperatingSystem.IsMacOS()) return !MacExternalPower.Connected;
        }
        catch (Exception ex) { Log.Debug("Avatar3d bake: power status: {E}", ex.Message); }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    // ---- the page nobody sees

    /// <summary>
    /// The bake page in a web view kept hidden inside the panel's window (the counter sheet's way: a hidden slot whose
    /// template is built by hand, so the browser attaches and runs while nothing shows). Muted; navigation locked to
    /// the asset server's own origin.
    /// </summary>
    private sealed class HiddenPage : IBakePage
    {
        private readonly Panel _holder;
        private readonly Panel _host;
        private readonly WebHost _web;

        private HiddenPage(Panel host, Uri url, Action<string> onMessage)
        {
            _host = host;
            _web = new WebHost { HostedPageMotion = true, HostedPageSink = true };
            _web.AllowNavigation = u => GameWindow.SameOrigin(u, url);
            _web.WebMessage += json =>
            {
                if (_web.CurrentUrl is { } at && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(at, url)) onMessage(json);
            };
            // the page says ready while it loads, before the engine names its document: the finished load says it again
            _web.NavigationFinished += (_, ok) => onMessage(ok ? "{\"type\":\"ready\",\"protocol\":1,\"from\":\"load\"}" : "{\"type\":\"error\",\"msg\":\"the page did not load\"}");
            _web.BrowserProcessFailed += () => onMessage("{\"type\":\"error\",\"msg\":\"the browser failed\"}");
            _holder = new Panel { IsVisible = false, IsHitTestVisible = false, Width = 1, Height = 1 };
            _holder.Children.Add(_web);
            host.Children.Add(_holder);
            CounterSheetView.BuildHidden(_web);
            _ = _web.SetEngineMutedAsync(true);
            _web.Navigate(url);
        }

        internal static IBakePage? Create(Uri url, Action<string> onMessage)
        {
            if (DressingRoomHost.PanelDoor() is not IDressingRoomDoor { DressingSheet: { Parent: Panel host } }) return null;
            return new HiddenPage(host, url, onMessage);
        }

        public void Post(string json) => _ = _web.PostJsonAsync(json);

        public void Dispose()
        {
            _host.Children.Remove(_holder);
            _holder.Children.Remove(_web);
            (_web as IDisposable)?.Dispose();
        }
    }
}
