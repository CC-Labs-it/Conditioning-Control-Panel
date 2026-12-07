using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;

namespace ConditioningControlPanel.Services.Dares;

/// <summary>The WPF app's webcam probe: <c>App.Webcam</c> and the player's hand-stop flag.</summary>
public sealed class AppDareCameraProbe : IDareCameraProbe
{
    public bool Running => App.Webcam?.IsRunning == true;
    public bool FaceSeen => App.Webcam?.State == WebcamTrackingState.Tracking;
    public bool HeldOff => App.Settings?.Current?.CameraHeldOff == true;

    public bool TryStart()
    {
        var cam = App.Webcam;
        if (cam == null || cam.IsRunning) return cam != null;
        if (!WebcamTrackingService.IsConsentCurrent()) return false;
        _ = Task.Run(() =>
        {
            try { cam.Start(); }
            catch (Exception ex) { App.Logger?.Debug("Dares camera start failed: {E}", ex.Message); }
        });
        return true;
    }

    public void Stop()
    {
        var cam = App.Webcam;
        // Focus Gaze may have come to rely on it meanwhile: then it stays open.
        if (cam == null || App.Settings?.Current?.FocusGazeEnabled == true) return;
        _ = cam.StopAsync();
    }
}

/// <summary>WPF wiring for the shared Core <see cref="DareMeterHooks"/>.</summary>
public sealed class DareMeterWpfHost : IDareMeterHost
{
    public static DareMeterHooks Create(DareMeter meter, Func<DateTimeOffset>? now = null, IDareCameraProbe? camera = null) =>
        new(meter, new DareMeterWpfHost(), camera ?? new AppDareCameraProbe(), now);

    public DareLive ReadLive()
    {
        bool video = false;
        try
        {
            var v = App.Video;
            if (v != null) video = (v.IsPlaying && !v.IsGracePaused && v.IsPrimaryMediaPlaying) || v.HasFloatingInstances;
            if (!video) video = App.BrowserMedia?.IsPlaying == true;
        }
        catch { video = false; }
        return new DareLive(App.IsEngineRunning, App.IsSessionRunning, video);
    }

    public IUiTimer CreateTimer() => new FriendsServiceApp.Timer();

    public IDisposable Subscribe(Action<int> onFlash, Action onBubble)
    {
        void Flash(object? _, EventArgs __) => onFlash(Math.Max(1, App.Flash?.LastDisplayedImagePaths.Count ?? 0));
        try { if (App.Flash != null) App.Flash.FlashDisplayed += Flash; } catch (Exception ex) { App.Logger?.Debug("Dares flash hook failed: {E}", ex.Message); }
        try { if (App.Bubbles != null) App.Bubbles.OnBubblePopped += onBubble; } catch (Exception ex) { App.Logger?.Debug("Dares bubble hook failed: {E}", ex.Message); }
        return new Unsub(() =>
        {
            try { if (App.Flash != null) App.Flash.FlashDisplayed -= Flash; } catch { }
            try { if (App.Bubbles != null) App.Bubbles.OnBubblePopped -= onBubble; } catch { }
        });
    }

    private sealed class Unsub(Action dispose) : IDisposable { public void Dispose() => dispose(); }
}
