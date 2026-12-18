using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Webcam;

namespace ConditioningControlPanel.Avalonia.Views.Deeper;

public partial class EnhancementPlayerWindow
{
    private Enhancement? _webcamEnhancement;
    // Preview bugs 12 and 27: the banner memory, which also owes one more offer after the camera stops.
    private readonly DeeperCameraOffer _cameraOffer = new();
    private bool _webcamWasOn, _webcamStoppedHere, _webcamStopInFlight;
    private bool _playerStartedWebcam, _webcamClosed, _webcamStarting;
    private readonly object _cameraOwner = new();
    private Button EyeButton => this.FindControl<Button>("BtnEyeTracking")!;
    private Border CameraBanner => this.FindControl<Border>("WebcamBanner")!;
    private Button CameraEnable => this.FindControl<Button>("WebcamEnable")!;
    private TextBlock CameraText => this.FindControl<TextBlock>("WebcamBannerText")!;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        WebcamTracker.Instance.StateChanged += WebcamStateChanged;
        if (_uiTimer != null) _uiTimer.Tick += WebcamTick;
        WebcamStateChanged();
        WebcamTick(null, EventArgs.Empty);
    }

    /// <summary>WPF App.xaml.cs:713: a fresh adapter per bind; the host disposes it on unbind, which unhooks the tracker.
    /// Preview bug 56: seeded by the bind itself, never in OnLoaded. Avalonia posts Loaded after Show, and the hub loads
    /// the file straight after Show, so the first player of a session bound a video enhancement with no camera and its
    /// blink rules stayed deaf until the player was reopened.</summary>
    private static void SeedWebcamProvider() =>
        EnhancementHostService.WebcamProvider ??= () => new TrackerEnhancementWebcam(WebcamTracker.Instance);

    protected override void OnClosed(EventArgs e)
    {
        _webcamClosed = true;
        WebcamTracker.Instance.StateChanged -= WebcamStateChanged;
        if (_uiTimer != null) _uiTimer.Tick -= WebcamTick;
        if (_playerStartedWebcam || _webcamStarting) _ = WebcamTracker.Instance.StopOwnedAsync(_cameraOwner);
        base.OnClosed(e);
    }

    private void WebcamStateChanged()
    {
        bool on = WebcamStatus.IsLive(WebcamTracker.Instance.State) || WebcamTracker.Instance.State == WebcamTrackingState.Starting;
        EyeButton.Content = IconLabel.ForKey(on ? "deeper_player_btn_eye_tracking_stop" : "deeper_player_btn_eye_tracking_start");
        // Whatever stopped the camera (the panic key, an error, the hotkey), the next start may ask again;
        // the player's own eye tracking button is the user's choice and does not.
        if (!on) _playerStartedWebcam = false;
        if (_webcamWasOn && !on)
        {
            _cameraOffer.CameraStopped(byThisPlayer: _webcamStoppedHere);
            if (_cameraOffer.ReofferPending) Serilog.Log.Information("[Deeper] camera stopped; the player will offer the camera again at the next start");
        }
        // Preview bug 43: the tracker posts its state events, so an "on" event queued before the player's own stop
        // can arrive after the click. Only a new start (off to on) seen after that stop has run clears the note.
        if (on && !_webcamWasOn && !_webcamStopInFlight) _webcamStoppedHere = false;
        _webcamWasOn = on;
    }

    private void WebcamTick(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_webcamEnhancement, _loadedEnhancement))
        {
            _webcamEnhancement = _loadedEnhancement;
            _cameraOffer.Loaded(_loadedEnhancement);
            CameraBanner.IsVisible = false;
        }
        bool needed = EnhancementCapabilities.NeedsWebcam(_loadedEnhancement);
        EyeButton.IsVisible = needed;
    }

    private void WebcamPlay_Click(object? sender, RoutedEventArgs e) => OfferWebcamBeforePlay();

    private void OfferWebcamBeforePlay()
    {
        if (_isPlaying || (_isVideoMode ? !_videoNavigated : _audioPath == null)) return;
        WebcamTick(null, EventArgs.Empty);
        var settings = CoreSettings.Current;
        bool shown = _cameraOffer.ShouldOffer(new DeeperCameraOfferContext(
            NeedsWebcam: EnhancementCapabilities.NeedsWebcam(_loadedEnhancement),
            CameraOn: WebcamTracker.Instance.IsRunning || WebcamTracker.Instance.IsStarting,
            ConsentCurrent: WebcamConsent.IsCurrent(settings),
            CameraHeldOff: settings?.CameraHeldOff == true,
            ChromeHidden: PlayerChromeHidden()));
        if (!shown) return;
        CameraText.Text = Loc.Get("deeper_player_webcam_banner_text");
        CameraEnable.IsVisible = true;
        CameraBanner.IsVisible = true;
    }

    /// <summary>The player's controls are out of sight, so a second camera offer waits for a later start: the
    /// player's own fullscreen window, a Lockdown, or a Takeover web video holding the screen.</summary>
    private bool PlayerChromeHidden()
    {
        if (_videoFullscreenWindow != null) return true;
        if (LockdownService.Current?.IsActive == true) return true;
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        return media.IsTakeover && media.HoldsScreen;
    }

    private async void EyeTracking_Click(object? sender, RoutedEventArgs e)
    {
        var tracker = WebcamTracker.Instance;
        if (tracker.IsRunning || tracker.IsStarting)
        {
            _playerStartedWebcam = false;
            _webcamStoppedHere = true;
            _webcamStopInFlight = true;
            try { await tracker.StopAsync(); }
            finally { _webcamStopInFlight = false; }
            return;
        }
        string title = IconText.BareLoc("deeper_player_btn_eye_tracking_start");
        if (!WebcamConsent.IsCurrent(CoreSettings.Current))
        {
            await MessageDialog.ShowAsync(this, title, Loc.Get("deeper_player_eye_tracking_first_time"), MessageIcon.Information);
            return;
        }
        if (!await MessageDialog.AskConsentAsync(this, title, Loc.Get("deeper_player_eye_tracking_confirm_start"), MessageIcon.Question)) return;
        if (_webcamClosed) return;
        // WPF EnhancementPlayerWindow.xaml.cs:910 (and the banner :807) name the tracker state in the failure line.
        if (!await StartPlayerWebcam() && !_webcamClosed)
            await MessageDialog.ShowAsync(this, title, string.Format(Loc.Get("deeper_player_eye_tracking_start_failed_fmt"), tracker.State), MessageIcon.Warning);
    }

    private void WebcamDismiss_Click(object? sender, RoutedEventArgs e) => CameraBanner.IsVisible = false;
    private async void WebcamEnable_Click(object? sender, RoutedEventArgs e)
    {
        if (!WebcamConsent.IsCurrent(CoreSettings.Current))
        {
            CameraText.Text = Loc.Get("deeper_player_eye_tracking_first_time");
            CameraEnable.IsVisible = false;
            return;
        }
        CameraEnable.IsEnabled = false;
        try
        {
            if (await StartPlayerWebcam()) CameraBanner.IsVisible = false;
            else CameraText.Text = string.Format(Loc.Get("deeper_player_eye_tracking_start_failed_fmt"), WebcamTracker.Instance.State);
        }
        finally { CameraEnable.IsEnabled = true; }
    }

    private async Task<bool> StartPlayerWebcam()
    {
        if (_webcamStarting || WebcamTracker.Instance.IsRunning) return false;
        _webcamStarting = true;
        try
        {
            bool started = await WebcamTracker.Instance.StartOwnedAsync(_cameraOwner);
            if (started && _webcamClosed) { await WebcamTracker.Instance.StopOwnedAsync(_cameraOwner); return false; }
            if (started) _playerStartedWebcam = true;
            return started;
        }
        finally { _webcamStarting = false; }
    }
}
