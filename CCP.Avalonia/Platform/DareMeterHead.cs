using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Avalonia webcam probe for <see cref="DareCameraCheck"/> (WPF <c>AppDareCameraProbe</c>).</summary>
internal sealed class AvaloniaDareCameraProbe : IDareCameraProbe
{
    public bool Running => WebcamTracker.Instance.IsRunning;
    public bool FaceSeen => WebcamTracker.Instance.State == WebcamTrackingState.Tracking;
    public bool HeldOff => CoreSettings.Current?.CameraHeldOff == true;

    private Task<bool>? _start;
    private object? _owner;
    internal bool StartFailed => _start is { IsCompleted: true } task && (!task.IsCompletedSuccessfully || !task.Result);

    public bool TryStart()
    {
        var cam = WebcamTracker.Instance;
        if (cam.IsRunning || cam.IsStarting || HeldOff || !WebcamConsent.IsCurrent(CoreSettings.Current)) return false;
        _owner = new object();
        _start = cam.StartOwnedAsync(_owner);
        _ = _start.ContinueWith(t => Log.Debug("Dares camera start failed: {E}", t.Exception?.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);
        return true;
    }

    public void Stop()
    {
        if (_owner != null && _start != null) _ = ReleaseAsync(_owner, _start);
        _owner = null;
        _start = null;
    }

    private static async Task ReleaseAsync(object owner, Task<bool> start)
    {
        try
        {
            if (await start && CoreSettings.Current?.FocusGazeEnabled != true)
                await WebcamTracker.Instance.StopOwnedAsync(owner);
        }
        catch (Exception ex) { Log.Debug(ex, "Dares camera release failed"); }
    }
}

/// <summary>Avalonia host wiring for <see cref="DareMeterHooks"/> (WPF <c>DareMeterHooks</c> + <c>App.xaml.cs</c>).</summary>
internal static class DareMeterHead
{
    private static LockdownService? _lockdown;

    internal static DareMeter? Meter { get; private set; }
    internal static DareMeterHooks? Hooks { get; private set; }
    private static AvaloniaDareCameraProbe? _probe;
    internal static DareCameraState CameraState => Hooks?.CameraState switch
    {
        DareCameraState.Watching when _probe is { StartFailed: true, Running: false } => DareCameraState.Unavailable,
        var state => state ?? DareCameraState.Idle
    };

    internal static DareLive AppLive()
    {
        bool video = false;
        try
        {
            video = MandatoryVideoOverlay.Instance.IsLiveForDares || BrowserMediaSession.Shared.IsPlaying;
        }
        catch { video = false; }
        // WPF DareMeterWpfHost.ReadLive (:42-52): App.IsSessionRunning, which a pause never clears. A panic still
        // stops the counting itself (StopForPanic, PanicSurfaces) and Dares stay held until the player starts again.
        return new DareLive(CoreSession.IsEngineRunning, CoreSession.IsSessionRunning, video);
    }

    internal static void Start(DareMeter? meter = null, IDareMeterHost? host = null, IDareCameraProbe? camera = null, Func<DateTimeOffset>? now = null)
    {
        Stop();
        Meter = meter ?? new DareMeter(new DareMeter.FileStore(Path.Combine(CorePaths.UserData, "dares_meter.json")));
        camera ??= new AvaloniaDareCameraProbe();
        _probe = camera as AvaloniaDareCameraProbe;
        Hooks = new DareMeterHooks(Meter, host ?? new AvaloniaHost(), camera, now);
        Hooks.Attach();
        _lockdown = LockdownService.Current;
        if (_lockdown != null) _lockdown.LockdownDeactivated += OnLockdownDeactivated;
        Hooks.Wake();
    }

    internal static void Wake() => Hooks?.Wake();

    /// <summary>Panic cancel path (registered in <c>PanicSurfaces.All</c>): stop counting and release any camera opened by us.</summary>
    internal static void StopForPanic() => StopCountingOnUi();

    private static void OnLockdownDeactivated() => StopCountingOnUi();

    private static void StopCountingOnUi()
    {
        void Run()
        {
            try { Hooks?.StopCounting(); }
            catch (Exception ex) { Log.Debug("Dares meter stop failed: {E}", ex.Message); }
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    internal static void Stop()
    {
        if (_lockdown != null) { _lockdown.LockdownDeactivated -= OnLockdownDeactivated; _lockdown = null; }
        try { Hooks?.Dispose(); } catch (Exception ex) { Log.Debug("Dares meter hooks dispose failed: {E}", ex.Message); }
        Hooks = null;
        _probe = null;
        Meter = null;
    }

    private sealed class AvaloniaHost : IDareMeterHost
    {
        public DareLive ReadLive() => AppLive();
        public IUiTimer CreateTimer() => new FriendsHead.Timer();

        public IDisposable Subscribe(Action<int> onFlash, Action onBubble)
        {
            void Flash() => onFlash(Math.Max(1, FlashOverlay.LastDisplayedCount));
            FlashOverlay.Displayed += Flash;
            BubbleOverlay.Popped += onBubble;
            return new Unsub(() => { FlashOverlay.Displayed -= Flash; BubbleOverlay.Popped -= onBubble; });
        }

        private sealed class Unsub(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }
}
