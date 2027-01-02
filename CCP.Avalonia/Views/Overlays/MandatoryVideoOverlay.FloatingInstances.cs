using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Video;
using LibVLCSharp.Shared;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>WPF VideoService.FloatingInstances.cs:18-130: the run's clip (Show) is the first floating window; later triggers
/// join windows with their own LibVLC player, frame and reveal, up to MandatoryVideoFloatingCount. A clip's end closes only
/// its own window with its own credit; the last one ends the run. Which window has the sound is
/// <see cref="FloatingAudioFocus{T}"/>. Every teardown (CloseAll: panic, Esc, stop) closes all.</summary>
internal sealed partial class MandatoryVideoOverlay
{
    internal sealed class FloatingInstance(string clip)
    {
        public string Clip { get; } = clip;
        public Surface Surface { get; set; } = null!;
        public Window Window => Surface.Window;
        public IMandatoryPlayback? Playback { get; set; }
        public MediaPlayer? Player;
        public VlcVolumePump.Player? VolumePlayer;
        public Media? Media;
        public VlcFrameSink? Sink;
        public WriteableBitmap? Fill;
        public DispatcherTimer? Watch;
        public VideoReveal? Fade;
        public readonly Stopwatch SinceReady = new();
        public long StartMs, PlayedMs;
        /// <summary>WPF FloatingInstance.PlayingTick / FirstTimeMs / LastTimeMs (the first-frame proof without a frame).</summary>
        public long? PlayingAtMs;
        public long AdvancedMs, LastTimeMs = -1;
        public bool FrameSeen, Revealed, Closed, Held, VolumeHeld, CutStartChosen;
        public CreditOutroCard? OutroCard;
        public global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditBadge? CreditBadge;
        public Button? CreditButton;
        public bool OutroShown, OutroHolding;
        public long? OutroShownTs;
        public long OutroPausedMs;
        public DateTime? OutroPausedAt;
        public IDisposable? OutroTimer;
    }

    /// <summary>Joined windows, oldest first; the run's own clip is older than all of them. UI thread only.</summary>
    private readonly List<FloatingInstance> _floaters = new();
    private readonly FloatingAudioFocus<Window> _audioFocus = new();
    /// <summary>WPF _vanishing / _spareVanishing (:70-72): windows still shrinking, and the run's own end sparing them.</summary>
    private readonly Dictionary<FloatingInstance, Action> _vanishing = new();
    private bool _spareVanishing;
    internal int VanishingCount => _vanishing.Count;

    internal IReadOnlyList<FloatingInstance> Floaters => _floaters;
    /// <summary>The Media Log and the session log for a joined window's clip (test seam).</summary>
    internal Action<string> RecordJoinedClip { get; set; } = clip => App.RecordStartedVideo(clip, App.MediaHistory, App.Sessions?.SessionLog);
    private IEnumerable<Surface> AllSurfaces => _surfaces.Concat(_floaters.Select(f => f.Surface));

    /// <summary>WPF FloatingLimit (:86-87): "Most at once", whichever route the run's clip took. WPF caps a run whose
    /// clip is off the browser route at ONE window (ccp-bugs #1551, :166-172) because its joined windows are
    /// WebView2 pages; here every joined window has its own LibVLC player (<see cref="SpawnInstance"/>), so that cap
    /// only made "Most at once" and "Pop up together" do nothing for a LibVLC clip (preview bug 50, ccp-bugs #1880).</summary>
    public int FloatingLimit => MandatoryVideoPresentation.ClampCount(CoreSettings.Current.MandatoryVideoFloatingCount);

    /// <summary>BrowserVideoGate.ShouldUseBrowser for the run's clip (the scheduler's pre-roll asks it).
    /// The injected test decoder stands in for the browser route.</summary>
    internal Func<string, bool> FloatingRoute { get; set; }

    public bool FloatingBrowserRoute(string path)
    {
        try { return FloatingRoute(path); }
        catch (Exception ex) { Log.Debug("VideoService: floating route check failed - {Error}", ex.Message); return false; }
    }

    /// <summary>Floating windows on screen: the run's own (while it plays) and the joined ones.</summary>
    public int FloatingUp => (Floating ? _surfaces.Count : 0) + _floaters.Count;
    /// <summary>WPF _floatRunOpen: the windows own the run; the last one to close ends it.</summary>
    public bool FloatingRunOpen => Scheduler.IsPlaying && FloatingUp > 0;

    internal bool HasFloatingSound(Window w) => _audioFocus.HasSound(w);

    /// <summary>WPF TryFloatingTrigger (:109-118) and TryAddFloatingTestVideo (:872-904): a trigger while a
    /// floating video plays adds a window (or skips quietly at the limit); a Test press replaces the oldest.</summary>
    public bool TryFloatingTrigger(bool userInitiated)
    {
        if (!Floating && _floaters.Count == 0) return false;
        if (FloatingLimit < 2 && _floaters.Count == 0)
        {
            // One window is all there may be: a Test press replaces it (WPF :896), an automatic trigger waits.
            if (!userInitiated) return false;
            Scheduler.ForceCleanup();
            return Scheduler.Trigger(userInitiated: true);
        }
        AddFloatingInstance(replaceOldestAtLimit: userInitiated);
        return true;
    }

    /// <summary>WPF AddFloatingInstance (:122-150).</summary>
    private bool AddFloatingInstance(bool replaceOldestAtLimit)
    {
        try
        {
            if (!Scheduler.IsPlaying || _closing || _gracePaused || !Floats(strict: false)) return false;
            var decision = MandatoryVideoPresentation.DecideTrigger(FloatingUp, FloatingLimit, replaceOldestAtLimit);
            if (decision == MandatoryVideoPresentation.TriggerDecision.Skip)
            {
                Log.Information("VideoService: floating trigger skipped - {Up} up, that is the limit", FloatingUp);
                return false;
            }
            var clip = PickFloatingClip();
            if (clip == null) return false;
            if (decision == MandatoryVideoPresentation.TriggerDecision.ReplaceOldest)
                while (FloatingUp >= FloatingLimit && FloatingUp > 0)
                {
                    if (Floating && _surfaces.Count > 0) RetirePrimary("the oldest makes room", endRun: false);
                    else CloseInstance(_floaters[0], "the oldest makes room", endRun: false);
                }
            var ok = SpawnInstance(clip);
            if (decision == MandatoryVideoPresentation.TriggerDecision.Open && SpawnTogetherExtras() > 0) ok = true;
            if (decision == MandatoryVideoPresentation.TriggerDecision.ReplaceOldest && FloatingUp == 0) Scheduler.End();
            return ok;
        }
        catch (Exception ex)
        {
            Log.Debug("VideoService: floating add failed - {Error}", ex.Message);
            return false;
        }
    }

    /// <summary>WPF SpawnTogetherExtras (:255-269): "Pop up together" fills every free slot at once.</summary>
    private int SpawnTogetherExtras()
    {
        if (!CoreSettings.Current.MandatoryVideoFloatingTogether) return 0;
        var want = MandatoryVideoPresentation.WindowsToOpen(FloatingUp, FloatingLimit, together: true);
        var opened = 0;
        for (var i = 0; i < want && Scheduler.IsPlaying; i++)
        {
            var clip = PickFloatingClip();
            if (clip == null || !SpawnInstance(clip)) break;
            opened++;
        }
        if (opened > 0) Log.Information("VideoService: floating: {Opened} more opened together ({Up} up)", opened, FloatingUp);
        return opened;
    }

    /// <summary>WPF PickFloatingClip (:414-430): not a clip already up while the pool allows.</summary>
    private string? PickFloatingClip()
    {
        var up = new HashSet<string>(_floaters.Select(f => f.Clip), StringComparer.OrdinalIgnoreCase);
        if (_surfaces.Count > 0) up.Add(_source);
        string? repeat = null;
        for (var i = 0; i < 6; i++)
        {
            var p = Scheduler.PickNext();
            if (p == null) break;
            if (!up.Contains(p)) return p;
            repeat ??= p;
        }
        return repeat;
    }

    /// <summary>WPF SpawnInstance (:444-531): its own player and window, veiled until its first frame.</summary>
    private bool SpawnInstance(string clip)
    {
        var play = Scheduler.PlaybackPath(clip);
        if (play == null) return false;
        var f = new FloatingInstance(clip);
        try
        {
            var host = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            var screens = Targets(host, fillAll: true);
            f.Surface = Build(screens[_random.Next(screens.Count)], strict: false, f);
            _floaters.Add(f);
            f.SinceReady.Start();
            if (_playbackFactory != null)
            {
                f.Playback = _playbackFactory();
                f.Playback.SetAudioOff(true);   // WPF FloatingInstances.cs:534-535: veiled, it takes no sound until the reveal
                f.FrameSeen = true;
                RevealInstance(f);
            }
            else
            {
                if (LibVlcAudio.Shared is not { } vlc) { CloseInstance(f, "LibVLC is not available", endRun: false); return false; }
                var s = CoreSettings.Current;
                var player = f.Player = Untitled(new MediaPlayer(vlc) { EnableHardwareDecoding = s.VideoForceHardwareDecoding });
                f.Playback = new NativeMandatoryPlayback(player);
                f.Playback.SetAudioOff(true);   // WPF :534-535 (WatchInstance re-applies once the track exists)
                f.VolumeHeld = true;   // until the volume re-applied after Play lands (WPF VideoService.cs:4007-4015)
                ApplyInstanceVolume(f);
                var volume = f.VolumePlayer;
                var macRoute = OperatingSystem.IsMacOS() ? MacVideoRoute.Prepare() : null;
                void ReapplyOnPlaying() => volume?.Reapply(() => Dispatcher.UIThread.Post(() =>
                {
                    if (f.Closed || !f.VolumeHeld) return;
                    f.VolumeHeld = false;
                    ApplyInstanceVolume(f);
                }));
                player.Playing += (_, _) =>
                {
                    if (macRoute == null) ReapplyOnPlaying();
                    else macRoute.OnPlaying(player, () => !f.Closed && f.Player == player, ReapplyOnPlaying);
                };
                Media? sinkMedia = null;
                f.Sink = new VlcFrameSink(player, () => sinkMedia, bmp =>
                {
                    if (f.Closed) return;
                    FitFloatingFrame(f.Surface, bmp.PixelSize);
                    f.Surface.Video.Source = bmp;
                }, () =>
                {
                    f.FrameSeen = true;
                    if (f.Sink?.Bitmap is { } frame) UpdateFloatingFill(f, frame, s.VideoBlurredBackgroundEnabled);
                    f.Surface.Video.InvalidateVisual();
                }, largest: LargestShown(f.Surface, floating: true));
                player.Playing += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (f.Closed) return;
                    if (!OperatingSystem.IsMacOS()) LibVlcAudio.ApplyPreferredDevice(player);
                    player.SetRate(MandatoryVideoPlaybackRules.PlaybackRate(s.GentleVisuals, s.GentleSpeed));
                    _refreshFloating?.Invoke();
                });
                // Never torn down on LibVLC's own thread.
                player.EndReached += (_, _) => Dispatcher.UIThread.Post(() => OnFloatingPictureEnded(f));
                player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => CloseInstance(f, "player error"));
                f.Media = sinkMedia = new Media(vlc, play, VideoSelectionRules.IsRemoteMediaPath(play) ? FromType.FromLocation : FromType.FromPath);
                foreach (var option in RemoteVideoOptions.For(play)) f.Media.AddOption(option);
                if (MandatoryVideoScheduler.SoftwareDecodeOption(s.VideoForceHardwareDecoding) is { } sw) f.Media.AddOption(sw);
                LibVlcAudio.RouteBeforePlay(player);
                player.Play(f.Media);
            }
            f.Watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            f.Watch.Tick += (_, _) => WatchInstance(f);
            f.Watch.Start();
            Log.Information("VideoService: floating window {Up} of {Limit} up - {File}", FloatingUp, FloatingLimit, Path.GetFileName(clip));
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("VideoService: floating window could not start - {Error}", ex.Message);
            CloseInstance(f, "start failed", endRun: false);
            return false;
        }
    }

    /// <summary>WPF CheckReveal (:563-591) and the "time" message (:695-711): reveal or skip at the first-frame
    /// budget, the random start inside the cut, and the longest-video limit per window.</summary>
    internal void WatchInstance(FloatingInstance f)
    {
        if (f.Closed || f.Playback is not { } p) { f.Watch?.Stop(); return; }
        if (_gracePaused || f.OutroHolding) return;   // SetFloatingPaused holds its clocks; end card holds its own timer
        // Veiled or not the holder: silent, also for an audio track LibVLC selects after the last focus pass.
        p.SetAudioOff(InstanceAudioOff(f));
        if (!f.Revealed)
        {
            // WPF CheckReveal (:576-601): the ready clock starts with the player here (LibVLC has no page handshake).
            var readyMs = (long)f.SinceReady.Elapsed.TotalMilliseconds;
            NoteRevealProgress(p.IsPlaying, readyMs, p.IsPlaying ? p.Time : -1, ref f.PlayingAtMs, ref f.AdvancedMs, ref f.LastTimeMs);
            switch (MandatoryVideoPresentation.DecideFirstFrame(f.FrameSeen, f.PlayingAtMs is { } at ? readyMs - at : null, f.AdvancedMs, readyMs))
            {
                case MandatoryVideoPresentation.FirstFrameVerdict.Reveal: RevealInstance(f); break;
                case MandatoryVideoPresentation.FirstFrameVerdict.Skip: CloseInstance(f, "no first frame in time"); return;
            }
        }
        var s = CoreSettings.Current;
        if (!f.CutStartChosen && p.IsPlaying && p.IsSeekable && p.Length > 0)
        {
            f.CutStartChosen = true;
            var start = s.VideoCutRandomStart ? VideoLengthCapRules.StartOffsetMs(s.VideoMaxDurationSeconds, p.Length, CutRandom) : 0;
            if (start > 0) { p.Time = f.StartMs = start; return; }
        }
        SampleInstance(f);
        if (s.VideoMaxDurationSeconds > 0 && f.PlayedMs >= s.VideoMaxDurationSeconds * 1000L)
        {
            CloseInstance(f, "longest-video limit reached", animate: true);
            return;
        }
        if (!f.OutroShown && f.OutroCard != null && p.IsPlaying
            && CreditOutroTimingRules.ShouldStart(p.Time, f.PlayedMs, p.Length, s.VideoMaxDurationSeconds * 1000L, CreditOutroTimingRules.OutroMs))
            ShowFloatingCreditOutro(f);
    }

    private static void SampleInstance(FloatingInstance f)
    {
        if (f.Playback is { } p) f.PlayedMs = Math.Max(f.PlayedMs, p.Time - f.StartMs);
    }

    /// <summary>WPF FloatingInstances.cs:514: each joined clip supplies its own blurred background.</summary>
    internal static void UpdateFloatingFill(FloatingInstance f, WriteableBitmap frame, bool enabled)
    {
        if (f.Closed) return;
        var x = f.Surface;
        var aspect = (double)frame.PixelSize.Width / frame.PixelSize.Height;
        var bounds = x.Window.Bounds;
        var on = enabled && MandatoryVideoScheduler.NeedsBlurFill(aspect,
            bounds.Width > 0 && bounds.Height > 0 ? bounds.Width / bounds.Height : 16.0 / 9);
        x.Fill.IsVisible = x.Scrim.IsVisible = on;
        if (!on)
        {
            x.Fill.Source = null;
            f.Fill?.Dispose();
            f.Fill = null;
            return;
        }
        var height = Math.Max(1, (int)Math.Round(FillWidth / aspect));
        if (f.Fill == null || f.Fill.PixelSize.Height != height)
        {
            x.Fill.Source = null;
            f.Fill?.Dispose();
            f.Fill = new WriteableBitmap(new PixelSize(FillWidth, height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            x.Fill.Source = f.Fill;
        }
        Downscale(frame, f.Fill);
        x.Fill.InvalidateVisual();
    }

    /// <summary>WPF RevealInstance (:593-617): shown, it joins the sound rotation; controls after the fade.</summary>
    private void RevealInstance(FloatingInstance f)
    {
        if (f.Closed || f.Revealed) return;
        f.Revealed = true;
        // ccp-bugs #1587: a joined window records its clip at its first frame; the run's own clip is not a
        // FloatingInstance and is recorded once by the scheduler's VideoStarted (App.RecordStartedVideo).
        try { RecordJoinedClip(f.Clip); }
        catch (Exception ex) { Log.Debug("VideoService: floating media log failed - {Error}", ex.Message); }
        // WPF :613: focus first, so a window that does not take the sound is never heard when the reveal lifts its hold.
        _audioFocus.Join(f.Window, CoreSettings.Current.MandatoryVideoFloatingKeepSound);
        ApplyAudioFocus();
        // Keep watching Lockdown, and keep the existing picture fade running during the grow.
        // Controls need both the picture fade and WPF's reveal callback to finish.
        WatchForLocks();
        bool revealed = false, faded = false;
        void ShowWhenReady() { if (revealed && faded) ShowInstanceControls(f); }
        var w = f.Window;
        f.Fade = new VideoReveal(_videoFadeSeconds, tick => w.RequestAnimationFrame(_ => tick()),
            opacity => f.Surface.Picture.Opacity = opacity, () => { faded = true; ShowWhenReady(); });
        if (f.Surface.Reveal is { } reveal)
            reveal.Present(() => { revealed = true; ShowWhenReady(); });
        else revealed = true;
        if (!f.Closed) f.Fade.Start();
    }

    private void ShowInstanceControls(FloatingInstance f)
    {
        if (f.Closed || !ControlsAllowed) return;
        WatchForLocks();   // WPF VideoService.Controls.cs:66
        f.Surface.Buttons.Close.IsVisible = CloseAllowed;
        f.Surface.Buttons.SetMuted(_userMuted);   // WPF VideoService.Controls.cs:67: the shared mute
        f.Surface.Buttons.Row.IsVisible = true;
    }

    /// <summary>LibVLC volume is shared by the whole process on Windows (one audio session for every player), so a
    /// joined window's audio focus and its reveal hold go through its audio track, like WPF ApplyPrimaryAudioTrack
    /// (VideoService.FloatingInstances.cs:74-75, :378-401); volume and global mute are shared.</summary>
    private void ApplyInstanceVolume(FloatingInstance f)
    {
        if (f.Player is { } p)
        {
            if (f.VolumePlayer == null)
            {
                f.VolumePlayer = _sessionVolume.Add(value => p.Volume = LibVlcAudio.VlcVolumeFromPercent(value), EffectivePlayerVolume);   // linear level on LibVLC's cubic scale (preview bug 3)
            }
        }
        if (f.Surface is null) return;   // the reveal holds the sound while the window is still being built
        try { f.Playback?.SetAudioOff(InstanceAudioOff(f)); }
        catch (Exception ex) { Log.Debug("VideoService: floating audio switch failed - {Error}", ex.Message); }
    }

    /// <summary>Silent unless it holds the focus and is not held by its reveal (the mute button is the shared volume).</summary>
    private bool InstanceAudioOff(FloatingInstance f) => f.Held || f.VolumeHeld || !_audioFocus.HasSound(f.Window);

    /// <summary>WPF OnFloatingTouched (:256-260): a pressed window takes the sound.</summary>
    internal void TouchFloating(Window w)
    {
        if (_audioFocus.Touch(w)) ApplyAudioFocus();
    }

    /// <summary>WPF ApplyAudioFocus (:263-276): exactly one window unmuted and lit, the holder.</summary>
    private void ApplyAudioFocus()
    {
        var primary = Floating && _surfaces.Count > 0 ? _surfaces[0].Window : null;
        try { if (primary != null) _playback?.SetAudioOff(_revealAudioHeld || _volumeHeld || !_audioFocus.HasSound(primary)); }
        catch (Exception ex) { Log.Debug("VideoService: floating audio switch failed - {Error}", ex.Message); }
        foreach (var f in _floaters)
        {
            try { if (_audioFocus.Items.Contains(f.Window)) f.Playback?.SetAudioOff(InstanceAudioOff(f)); }
            catch (Exception ex) { Log.Debug("VideoService: floating audio switch failed - {Error}", ex.Message); }
        }
        _refreshFloating?.Invoke();
    }

    /// <summary>WPF VideoService.cs:6444-6456: one Resume card per screen holding a floating window. A card is
    /// hosted by a window on that screen; WPF's cards outlive the windows, so a closed host hands it on.</summary>
    private void ShowGraceCards()
    {
        foreach (var screen in AllSurfaces.GroupBy(x => x.Screen?.Bounds).Where(g => g.All(x => x.GraceHost == null)))
        {
            var x = screen.First();
            x.Layer.IsHitTestVisible = false;
            x.Grace.IsVisible = true;
            ShowGraceHost(x);
        }
    }

    /// <summary>WPF SetFloatingPaused (:366-376): the grace pause holds every joined window.</summary>
    private void SetFloatingPaused(bool paused)
    {
        foreach (var f in _floaters)
        {
            try { f.Playback?.SetPause(paused); } catch (Exception ex) { Log.Debug("VideoService: floating pause failed - {Error}", ex.Message); }
            if (paused)
            {
                f.SinceReady.Stop();
                if (f.OutroShownTs != null && f.OutroPausedAt == null) f.OutroPausedAt = Now;
            }
            else
            {
                f.SinceReady.Start();
                if (f.OutroPausedAt is { } pausedAt)
                {
                    f.OutroPausedMs += Math.Max(0, (long)(Now - pausedAt).TotalMilliseconds);
                    f.OutroPausedAt = null;
                }
            }
        }
    }

    /// <summary>The run's own clip goes; the joined windows play on, unless it was the last.</summary>
    private void EndPrimary(string reason)
    {
        if (_floaters.Count > 0) RetirePrimary(reason);
        else Scheduler.End();
    }

    private void RetirePrimary(string reason, bool endRun = true)
    {
        // WPF FloatingInstances.cs:417-430: a grace pause always ends in a resume, and the resume closes every
        // screen's card (WPF VideoService.cs:6325-6335); the joined windows play on, the grace spent.
        ResumeFromGrace("the first window closed");
        var duration = GetPrimaryDurationSeconds();
        if (duration <= 0 && !string.IsNullOrEmpty(_source))
            duration = (Scheduler.DurationOf == LengthOf ? TryCachedLengthOf(_source) : Scheduler.DurationOf?.Invoke(_source)) ?? 0;
        var watched = ClosePrimary(retire: true);
        if (watched >= 1) CoreProgression.TrackVideoWatched(watched, duration);   // WPF CreditInstance (:779-797)
        Log.Information("VideoService: floating window closed ({Reason}), {Left} left", reason, FloatingUp);
        ApplyAudioFocus();
        if (endRun && FloatingUp == 0 && Scheduler.IsPlaying) Scheduler.End();
    }

    /// <summary>WPF CloseInstance (:773-860): idempotent; credits its own clip, takes nothing with it, and
    /// only the last window to go ends the run. A natural end or the length cap (<paramref name="animate"/>)
    /// lets a shown window vanish first (:814-818), its clip playing on silently until it is gone.</summary>
    private void CloseInstance(FloatingInstance f, string reason, bool watchedToEnd = false, bool endRun = true, bool refocus = true, bool animate = false)
    {
        if (f.Closed) return;
        f.Closed = true;
        f.OutroTimer?.Dispose();
        f.OutroTimer = null;
        f.OutroHolding = false;
        var reveal = animate && f.Revealed ? f.Surface?.Reveal : null;
        if (reveal == null) f.OutroCard?.HideImmediate();
        _floaters.Remove(f);
        f.Watch?.Stop();
        f.Fade?.Dispose();
        double duration = 0;
        try
        {
            SampleInstance(f);
            if (f.Playback is { Length: > 0 } lenPlayback) duration = lenPlayback.Length / 1000.0;
            if (watchedToEnd && CoreSettings.Current.VideoMaxDurationSeconds <= 0 && f.Playback is { Length: > 0 } p)
                f.PlayedMs = Math.Max(f.PlayedMs, p.Length - f.StartMs);
        }
        catch (Exception ex) { Log.Debug("VideoService: floating position read failed - {Error}", ex.Message); }
        if (duration <= 0 && !string.IsNullOrEmpty(f.Clip))
        {
            try { duration = (Scheduler.DurationOf == LengthOf ? TryCachedLengthOf(f.Clip) : Scheduler.DurationOf?.Invoke(f.Clip)) ?? 0; }
            catch (Exception ex) { Log.Debug("VideoService: floating duration lookup failed - {Error}", ex.Message); }
        }
        if (f.PlayedMs >= 1000) CoreProgression.TrackVideoWatched(f.PlayedMs / 1000.0, duration);
        if (watchedToEnd) App.ChasterNote("video");
        if (f.Surface is { } surface)
        {
            _audioFocus.Remove(surface.Window);
            surface.Buttons.Row.IsVisible = false;   // WPF :797: the buttons go first, never left over a closing window
            CloseGraceHost(surface);
            if (_gracePaused && endRun) ShowGraceCards();   // its screen's Resume card moves to a window still up
        }
        var playback = f.Playback;
        var media = f.Media;
        var sink = f.Sink;
        var finished = false;
        void Finish()
        {
            if (finished) return;
            finished = true;
            _vanishing.Remove(f);
            try { f.Surface?.Reveal?.Cancel(); } // stop animation before joining a decoder thread
            catch (Exception ex) { Log.Debug("VideoService: floating reveal cancel failed - {Error}", ex.Message); }
            sink?.Detach();
            if (playback is NativeMandatoryPlayback native)
            {
                native.PrepareForTeardown();
                _ = VlcPlaybackRetirement.Retire(f.VolumePlayer, native.Stop, native.Dispose,
                    () => Dispatcher.UIThread.Post(() =>
                            {
                                try { media?.Dispose(); } catch (Exception ex) { Log.Debug("Video media disposal failed: {Error}", ex.Message); }
                                sink?.Free();
                            }));
            }
            else
            {
                try { playback?.Stop(); } catch { }
                try { playback?.Dispose(); } catch { }
                try { media?.Dispose(); } catch { }
                sink?.Free();
            }
            f.VolumePlayer = null;
            f.Playback = null;
            f.Player = null;
            f.Media = null;
            if (f.Surface is { } x)
            {
                f.OutroCard?.HideImmediate();
                x.Video.Source = null;
                x.Fill.Source = null;
                x.Fill.IsVisible = x.Scrim.IsVisible = false;
                x.Window.Close();
            }
            f.Sink = null;
            f.Fill?.Dispose();
            f.Fill = null;
        }
        if (reveal != null)
        {
            _vanishing[f] = Finish;
            reveal.Vanish(Finish);   // at once without full motion
        }
        else Finish();
        Log.Information("VideoService: floating window closed ({Reason}), {Left} left", reason, FloatingUp);
        if (refocus) ApplyAudioFocus();
        if (endRun && FloatingUp == 0 && Scheduler.IsPlaying)
        {
            // WPF EndFloatingRun (:280): the run ending because this window was the last spares its vanish.
            _spareVanishing = true;
            try { Scheduler.End(); }
            finally { _spareVanishing = false; }
        }
    }

    /// <summary>A vanishing window closed under it (or panic): its teardown runs now.</summary>
    private bool FinishVanishing(FloatingInstance f)
    {
        if (!_vanishing.TryGetValue(f, out var finish)) return false;
        finish();
        return true;
    }

    /// <summary>WPF CloseFloatingInstances (:862-890): every joined window goes now. Never throws.</summary>
    private void CloseFloatingInstances(string reason)
    {
        // A window still vanishing goes now too (panic, a stop), unless the run is ending because it was the last.
        if (!_spareVanishing)
            foreach (var f in _vanishing.Keys.ToList())
            {
                try { FinishVanishing(f); }
                catch (Exception ex) { Log.Debug("VideoService: floating vanish close failed - {Error}", ex.Message); }
            }
        foreach (var f in _floaters.ToList())
        {
            try { CloseInstance(f, reason, endRun: false, refocus: false); }
            catch (Exception ex) { Log.Debug("VideoService: floating close failed - {Error}", ex.Message); }
        }
    }
}
