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

    public bool TryStart()
    {
        var cam = WebcamTracker.Instance;
        if (cam.IsRunning) return true;
        if (!WebcamConsent.IsCurrent(CoreSettings.Current)) return false;
        // StartAsync reads the stop generation now, so a panic/Lockdown stop queued behind it wins.
        _ = cam.StartAsync().ContinueWith(t => Log.Debug("Dares camera start failed: {E}", t.Exception?.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);
        return true;
    }

    public void Stop()
    {
        if (CoreSettings.Current?.FocusGazeEnabled == true) return;
        _ = WebcamTracker.Instance.StopAsync();
    }
}

/// <summary>Avalonia host wiring for <see cref="DareMeterHooks"/> (WPF <c>DareMeterHooks</c> + <c>App.xaml.cs</c>).</summary>
internal static class DareMeterHead
{
    private static LockdownService? _lockdown;

    internal static DareMeter? Meter { get; private set; }
    internal static DareMeterHooks? Hooks { get; private set; }
    internal static DareCameraState CameraState => Hooks?.CameraState ?? DareCameraState.Idle;

    internal static DareLive AppLive()
    {
        bool video = false;
        try
        {
            video = MandatoryVideoOverlay.Instance.IsLiveForDares || BrowserMediaSession.Shared.IsPlaying;
        }
        catch { video = false; }
        // A session paused by panic or StopEngine is not live for counting or camera checks.
        var session = CoreSession.IsSessionRunning && !CoreSession.IsSessionPaused;
        return new DareLive(CoreSession.IsEngineRunning, session, video);
    }

    internal static void Start(DareMeter? meter = null, IDareMeterHost? host = null, IDareCameraProbe? camera = null, Func<DateTimeOffset>? now = null)
    {
        Stop();
        Meter = meter ?? new DareMeter(new DareMeter.FileStore(Path.Combine(CorePaths.UserData, "dares_meter.json")));
        Hooks = new DareMeterHooks(Meter, host ?? new AvaloniaHost(), camera ?? new AvaloniaDareCameraProbe(), now);
        Hooks.Attach();
        _lockdown = LockdownService.Current;
        if (_lockdown != null) _lockdown.LockdownDeactivated += OnLockdownDeactivated;
        Hooks.Wake();
    }

    /// <summary>Counting again after a panic or Lockdown-end stop: the shell calls this on every engine start
    /// (sessions and resumes start the engine too), the moment WPF's never-stopped sampler sees the engine live.</summary>
    internal static void Wake() => OnUi(() => Hooks?.Wake(), "wake");

    /// <summary>Panic cancel path (registered in <c>PanicSurfaces.All</c>): stop counting and release any camera opened by us.</summary>
    internal static void StopForPanic() => StopCountingOnUi();

    private static void OnLockdownDeactivated() => StopCountingOnUi();

    private static void StopCountingOnUi() => OnUi(() => Hooks?.StopCounting(), "stop");

    private static void OnUi(Action action, string what)
    {
        void Run()
        {
            try { action(); }
            catch (Exception ex) { Log.Debug("Dares meter {What} failed: {E}", what, ex.Message); }
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    internal static void Stop()
    {
        if (_lockdown != null) { _lockdown.LockdownDeactivated -= OnLockdownDeactivated; _lockdown = null; }
        try { Hooks?.Dispose(); } catch (Exception ex) { Log.Debug("Dares meter hooks dispose failed: {E}", ex.Message); }
        Hooks = null;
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
