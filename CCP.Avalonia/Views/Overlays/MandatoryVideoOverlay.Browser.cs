using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Video;
using ConditioningControlPanel.Services.Video.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// WPF VideoService.cs:3207 and VideoService.Browser.cs:110-441: an eligible clip plays in the browser
// engine (BrowserVideoEngineEnabled, BrowserVideoGate); LibVLC is the fallback.
internal sealed partial class MandatoryVideoOverlay
{
    private BrowserPlayback? _browser;
    private bool _forceLibVlc;   // WPF forceLibVlc / _browserFallbackDone: one browser attempt per clip
    private readonly List<Window> _controlHosts = new();

    internal BrowserPlayback? Browser => _browser;
    internal IReadOnlyList<Window> ControlHosts => _controlHosts;

    /// <summary>The native web view paints over everything drawn in its window, so a clip that needs
    /// floating chrome stays on LibVLC (WPF draws it inside the page, VideoService.Browser.cs:150-176).
    /// Attention targets (#6209) and Gentle Visuals (#6278: rate, stage fade, delayed controls) are drawn
    /// in the page, as WPF VideoService.Browser.cs:172-175,238 does for a browser session.</summary>
    private bool BrowserFits() => !_forceLibVlc && !Floating;

    /// <summary>WPF StartBrowserVideoPlayback (VideoService.Browser.cs:110): false leaves nothing to undo.</summary>
    private bool TryStartBrowser(string path)
    {
        if (!BrowserFits() || HasCredit(_source, CreditLookup) || _surfaces.Count == 0 || !BrowserVideoSurface.TryAcquire(this, path)) return false;
        var url = BrowserVideoSurface.Map(path);
        var views = new List<BrowserVideoSurface>();
        foreach (var _ in _surfaces)
        {
            var view = url == null ? null : BrowserVideoSurface.Create();
            if (view != null) { views.Add(view); continue; }
            foreach (var v in views) v.Dispose();
            BrowserVideoSurface.Release(this);
            if (url != null) BrowserVideoSurface.StoodDown = true;   // no engine: LibVLC from now on
            return false;
        }
        // WPF VideoService.Browser.cs:135-153: loop or fill short clips up to the minimum duration.
        var keepShort = LoopShortClipApplies(path);
        var loopUntilMs = VideoMinLoop.PageLoopUntilMs(keepShort, CoreSettings.Current.VideoMinDurationSeconds);
        var (fillUrls, fillSeconds) = (new List<string>(), 0.0);
        if (keepShort && CoreSettings.Current.MandatoryVideoFillShortWithOthers)
            foreach (var f in PlanFillClips(path))
                if (BrowserVideoSurface.Map(f.Path) is { } u) { fillUrls.Add(u); fillSeconds += f.Ms / 1000.0; }
        _browser = new BrowserPlayback(this, views) { LoopUntilMs = loopUntilMs, FillSeconds = fillSeconds };
        System.Threading.Volatile.Write(ref _playback, _browser);
        DropEntrance();   // the page's #stage fades in from black and owns its 3 s backstop
        PlayerVolume = EffectivePlayerVolume;
        var gentle = Services.Safety.GentleVisuals.On;
        var rate = MandatoryVideoPlaybackRules.PlaybackRate(gentle, Services.Safety.GentleVisuals.Speed);
        var fadeMs = gentle ? (int)Math.Round(Services.Safety.GentleVisuals.FadeSeconds * 1000) : 0;
        var blur = CoreSettings.Current.VideoBlurredBackgroundEnabled;
        for (var i = 0; i < views.Count; i++)
        {
            var (x, view) = (_surfaces[i], views[i]);
            x.Video.IsVisible = false;
            x.Picture.Children.Add(view.View);
            view.Message += m => OnBrowserMessage(view, m);
            view.Failed += media => OnBrowserFailed(view, media);
            // WPF BrowserVideoEngine.cs:554-557 and VideoService.Browser.cs:179: every surface carries strict.
            view.Start(url!, i == 0, PlayerVolume, rate, fadeMs, _strict, blur, loopUntilMs, fillUrls);
        }
        Log.Information("VideoService: {File} plays in the browser engine", System.IO.Path.GetFileName(path));
        return true;
    }

    private const int FillCandidateProbe = 48;
    private double? CachedDuration(string path) =>
        Scheduler.DurationOf == LengthOf ? CachedLengthOf(path) : Scheduler.DurationOf?.Invoke(path);   // a cache read, never a parse
    private static bool ClipHasEnhancement(string path) { try { return EnhancementResolver.ResolveForLocalMedia(path).Enhancement != null; } catch { return true; } }

    // WPF VideoService.cs:7105-7116: "Fill the minimum" keeps a short clip on the same terms as the loop.
    private bool LoopShortClipApplies(string? path)
    {
        var s = CoreSettings.Current;
        return (s.MandatoryVideoLoopShortClips || s.MandatoryVideoFillShortWithOthers) && s.VideoMinDurationSeconds > 0 && !string.IsNullOrEmpty(path)
            && VideoMinLoop.Applies(true, s.VideoMinDurationSeconds, Floating, Scheduler.RandomSegmentSeconds > 0,
                s.VideoEnhanceIfPossible && ClipHasEnhancement(path), credited: HasCredit(_source, CreditLookup));
    }

    // WPF VideoService.Browser.cs:555-591: pick cached local clips to follow a short clip until the minimum.
    private List<(string Path, long Ms)> PlanFillClips(string path)
    {
        var s = CoreSettings.Current;
        var candidates = new List<(string Path, long Ms)>();
        try
        {
            foreach (var f in Scheduler.LocalFillPool.OrderBy(_ => Random.Shared.Next()))
            {
                if (candidates.Count >= FillCandidateProbe) break;
                if (string.Equals(f, path, StringComparison.OrdinalIgnoreCase) || CachedDuration(f) is not { } sec || sec <= 0) continue;
                if (!File.Exists(f) || BrowserVideoSurface.Map(f) == null || HasCredit(f, CreditLookup) || (s.VideoEnhanceIfPossible && ClipHasEnhancement(f))) continue;
                candidates.Add((f, (long)Math.Round(sec * 1000)));
            }
        }
        catch (Exception ex) { Log.Debug(ex, "VideoService: fill candidate probe failed"); return new(); }
        return VideoMinFill.Plan(path, (long)Math.Round((CachedDuration(path) ?? 0) * 1000), s.VideoMinDurationSeconds, candidates, Random.Shared);
    }

    /// <summary>The LibVLC path's clocks after Play (MandatoryVideoOverlay.cs:355-362). The funscript follows
    /// the page's time reports; the Core scheduler starts it after Show.</summary>
    private void StartBrowserClocks(string path)
    {
        BeginEnhancement(path);
        _sinceReady.Restart();
        _guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _guard.Tick += (_, _) => GuardTick();
        _guard.Start();
    }

    private bool BrowserCurrent(BrowserVideoSurface view) =>
        _browser != null && !_closing && _browser.Views.Count > 0 && ReferenceEquals(_browser.Views[0], view);

    private void OnBrowserMessage(BrowserVideoSurface view, JsonElement message)
    {
        var type = message.GetProperty("type").GetString();
        if (type == "key")
        {
            // WPF OnBrowserKey (:741): a focused page eats keys, so it reports them to the window's handlers.
            // Any page, mirrors included: without the global panic listener this is the only way out (WPF
            // relies on its always-on keyboard hook, BrowserVideoEngine.cs:724-736).
            if (message.TryGetProperty("key", out var k) && PageKey(k.GetString()) is { } key)
            {
                var alt = message.TryGetProperty("alt", out var a) && a.ValueKind == JsonValueKind.True;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_browser == null || _closing || !_browser.Views.Contains(view) || _surfaces.Count == 0) return;
                    var window = (_surfaces.FirstOrDefault(x => x.Picture.Children.Contains(view.View)) ?? _surfaces[0]).Window;
                    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = alt ? KeyModifiers.Alt : KeyModifiers.None });
                });
            }
            return;
        }
        if (type is "attentionClick" or "attentionMove")
        {
            // WPF OnBrowserAttentionClicked / OnBrowserAttentionMoved (VideoService.Browser.cs:756-800): any page,
            // mirrors included, since each monitor carries its own copy of the batch.
            if (!message.TryGetProperty("id", out var idProp) || idProp.GetString() is not { Length: > 0 } id) return;
            double P(string n) => message.TryGetProperty(n, out var v) && v.TryGetDouble(out var d) ? d : 0;
            var bounds = (P("xPct"), P("yPct"), P("wPct"), P("hPct"));
            // Hit plays the pop and scores, so it runs after the page callback, on the thread that owns _targets.
            Dispatcher.UIThread.Post(() =>
            {
                if (_browser == null || _closing || !_browser.Views.Contains(view)) return;
                var target = _targets.FirstOrDefault(t => t.Page == view && t.Id == id);
                if (type == "attentionMove") target?.PageMoved(bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4);
                // WPF BrowserAttentionTarget.Hit (AttentionTargets.cs:589-591): only the grace pause's SetPaused refuses a
                // raced click; a voice hold's page pause makes the targets unclickable in the page itself (player.css:103).
                else if (!_gracePaused) target?.Hit();
            });
            return;
        }
        if (!BrowserCurrent(view)) return;
        switch (type)
        {
            case "time":
                // WPF OnBrowserTime (VideoService.Browser.cs:585): the pause state comes from the message (#874).
                if (message.TryGetProperty("paused", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) _browser!.Paused = p.GetBoolean();
                if (message.TryGetProperty("playedMs", out var played) && played.TryGetInt64(out var playedMs)) _browser!.PlayedMs = Math.Max(0, playedMs);
                // WPF OnBrowserTime (VideoService.Browser.cs:648): watch credit is the page's playedMs, so loop and fill passes count.
                if (message.TryGetProperty("ms", out var t) && t.TryGetDouble(out var ms))
                {
                    Interlocked.Exchange(ref _watchedMs, message.TryGetProperty("playedMs", out var pm) && pm.TryGetDouble(out var pms) ? (long)pms : (long)ms);
                    RaisePlaybackTime(_browser!.TimeMs = (long)ms);
                }
                break;
            case "meta":
                if (message.TryGetProperty("width", out var width) && width.TryGetInt32(out var w) && w > 0 &&
                    message.TryGetProperty("height", out var height) && height.TryGetInt32(out var h) && h > 0)
                    _browser!.VideoAspect = (double)w / h;
                // WPF OnBrowserMeta (VideoService.Browser.cs:495-530): ignore non-positive durations
                // and backfill VideoMetadataCache for non-temp clips without a LibVLC parse (#6283).
                if (message.TryGetProperty("durationMs", out var d) && d.TryGetDouble(out var len) && double.IsFinite(len) && (long)len > 0)
                {
                    _browser!.LengthMs = (long)len;
                    if (!_closing) System.Threading.Volatile.Write(ref _primaryDurationSeconds, len / 1000.0);
                    BackfillBrowserDuration(_path, len / 1000.0);
                    // WPF VideoService.Browser.cs:501-509: the pass count comes with the length and re-arms the safety deadline.
                    _browser.LoopPasses = _browser.LoopUntilMs > 0 && _browser.FillSeconds <= 0
                        ? VideoMinLoop.Passes(true, (int)(_browser.LoopUntilMs / 1000), _browser.LengthMs) : 1;
                    SafetyDeadline.Arm(Now, _browser.PlannedSeconds);
                    _safetyLengthArmed = true;
                }
                SampleCutPlayback();
                break;
            case "playing":
                if (_browser!.Started) break;
                _browser.Started = true;   // synchronous, as WPF OnBrowserPlaying (:520)
                FirstFrameMs = _sinceShow.ElapsedMilliseconds;
                FrameTs = Stopwatch.GetTimestamp();
                if (!_gracePaused) _sinceFrame.Start();
                OnPlayerPlaying(true);
                RevealVideoSurfaces();
                Services.Audio.RecentSounds.Shared.Note("video", _path, CoreEngine.IsRunning, false, DateTime.Now);
                break;
            case "ended":
                // WPF OnBrowserEnded (:571): the natural end funnel, off the page callback.
                Dispatcher.UIThread.Post(() =>
                {
                    if (!BrowserCurrent(view)) return;
                    if (Scheduler.IsPlaying && FirstFrameMs >= 0) App.ChasterNote("video");
                    OnNaturalVideoEnd();
                });
                break;
        }
    }

    /// <summary>WPF VideoService.Browser.cs:520-530: warm VideoMetadataCache from page meta,
    /// skipping per-play media temp paths whose GUID keys would never be hit again.</summary>
    private static void BackfillBrowserDuration(string? path, double seconds)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && !IsMediaTempPath(path))
                MetadataCache().StoreDuration(path, seconds);
        }
        catch (Exception ex) { Log.Debug("VideoService: browser duration backfill failed - {Error}", ex.Message); }
    }

    /// <summary>WPF VideoService.Browser.cs:595-608: true for a clip under CorePaths.MediaTemp().</summary>
    internal static bool IsMediaTempPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            var root = CorePaths.MediaTemp();
            if (string.IsNullOrEmpty(root)) return false;
            var rootFull = System.IO.Path.GetFullPath(root)
                .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return System.IO.Path.GetFullPath(path).StartsWith(rootFull + System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>WPF TranslateDomKey (VideoService.Browser.cs:851-881): DOM key values to key names.</summary>
    internal static Key? PageKey(string? dom)
    {
        if (string.IsNullOrEmpty(dom)) return null;
        var name = dom.Length == 1 && char.IsAsciiDigit(dom[0]) ? "D" + dom
            : dom switch
            {
                " " => "Space", "Backspace" => "Back", "Enter" => "Return",
                "ArrowUp" => "Up", "ArrowDown" => "Down", "ArrowLeft" => "Left", "ArrowRight" => "Right",
                "," => "OemComma", "." => "OemPeriod", "-" => "OemMinus", "=" => "OemPlus", ";" => "OemSemicolon",
                "'" => "OemQuotes", "[" => "OemOpenBrackets", "]" => "OemCloseBrackets", "\\" => "OemBackslash",
                "/" => "OemQuestion", "`" => "OemTilde", _ => dom,
            };
        return HotkeyNames.TryParse(name, out var key) ? key : null;
    }

    /// <summary>WPF OnBrowserFailed (:576) and FallbackToLibVlc (:361): a mirror drops alone; the primary
    /// replays the clip through LibVLC before playback starts (or under strict, unless the file is to
    /// blame), otherwise the clip ends through the natural funnel.</summary>
    private void OnBrowserFailed(BrowserVideoSurface view, bool mediaFailure)
    {
        var playback = _browser;
        if (playback == null || _closing || !playback.Views.Contains(view)) return;
        if (!ReferenceEquals(playback.Views[0], view))
        {
            Log.Warning("VideoService: a browser mirror failed - dropping it");
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_browser, playback) || _closing || !playback.Views.Contains(view)) return;
                var surface = _surfaces.FirstOrDefault(x => x.Picture.Children.Contains(view.View));
                // WPF closes a startup failure or a process crash outside strict playback and keeps a late page error covered.
                var uncover = (!view.Playing || view.ProcessFailed) && VideoSurfaceHealth.ShouldUncoverDeadSurface(_strict);
                playback.Drop(view);
                if (!uncover || surface == null || !_surfaces.Remove(surface)) return;
                var controls = _controlHosts.FirstOrDefault(w => ReferenceEquals(w.Content, surface.Buttons.Row));
                if (controls != null)
                {
                    _controlHosts.Remove(controls);
                    controls.Content = null;
                    controls.Close();
                }
                CloseGraceHost(surface);   // a grace card on that monitor goes with it, as CloseAll does
                surface.Window.Hide();
                surface.Window.Close();
            });
            return;
        }
        // WPF OnBrowserFailed (VideoService.Browser.cs:670-680) and BrowserVideoEngine.IsAvailable (:208): only a
        // file-blaming error marks the clip and only a dead browser process counts a strike. A player page
        // that loaded but failed the clip (WPF RaiseFailed blameFile: false, :858-861, :1021) replays this clip on LibVLC
        // and leaves the engine to the next clip. An engine that cannot be built stands down in TryStartBrowser, and
        // one whose player page never loaded stands down here: WPF's dead environment (:206-208), which this head
        // cannot tell from a slow one, so every later clip does not wait out the 20 s start deadline on black.
        if (mediaFailure) BrowserUnsafeVideoCache.Add(_path, "mandatory video media error");
        else if (view.ProcessFailed) BrowserVideoSurface.RecordProcessFailure();
        else if (!view.PageLoaded) BrowserVideoSurface.StoodDown = true;
        var action = VideoSurfaceHealth.DecideBrowserFailure(true, _forceLibVlc, playback.Started, _strict, mediaFailure);
        if (action == VideoSurfaceHealth.BrowserFailureAction.Ignore) return;
        _forceLibVlc = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_browser, playback) || _closing) return;
            if (action == VideoSurfaceHealth.BrowserFailureAction.EndClip)
            {
                Log.Warning("VideoService: browser playback failed mid-clip - ending the video");
                OnNaturalVideoEnd();
                return;
            }
            Log.Warning("VideoService: browser playback failed - replaying {File} via LibVLC", System.IO.Path.GetFileName(_path));
            var muted = _userMuted;
            var duration = GetPrimaryDurationSeconds();
            if (duration <= 0 && !string.IsNullOrEmpty(_source))
                duration = (Scheduler.DurationOf == LengthOf ? TryCachedLengthOf(_source) : Scheduler.DurationOf?.Invoke(_source)) ?? 0;
            var watched = ClosePrimary(retire: true);
            if (watched >= 1) CoreProgression.TrackVideoWatched(watched, duration);
            _userMuted = muted;
            Play(_path, _strict);   // a fresh max-length cap, as WPF FallbackToLibVlc (VideoService.Browser.cs:383-463)
        });
    }

    /// <summary>WPF VideoControlsOverlay is its own window (VideoService.Controls.cs:63); here only the
    /// browser path needs one, because the web view covers the in-window row.</summary>
    private void LiftControls(Surface x)
    {
        if (x.Buttons.Row.Parent is not Panel panel) return;
        panel.Children.Remove(x.Buttons.Row);
        var host = new Window
        {
            Title = "CCP Video", WindowDecorations = WindowDecorations.None, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, CanResize = false, SizeToContent = SizeToContent.WidthAndHeight,
            Background = Brushes.Transparent, TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
            WindowStartupLocation = WindowStartupLocation.Manual, Content = x.Buttons.Row,
        };
        if (x.PanicTunnel != null) host.AddHandler(InputElement.KeyDownEvent, x.PanicTunnel, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Forward video keys if this window receives them.
        if (x.OnKey != null) host.KeyDown += (_, e) => x.OnKey(e);
        host.Opened += (_, _) =>
        {
            DenyVideoMouseActivate(host);
            MakeVideoNonActivating(host, true);
            host.Position = new PixelPoint(
                x.Window.Position.X + (int)((x.Window.Bounds.Width - host.Bounds.Width) * x.Window.RenderScaling), x.Window.Position.Y);
        };
        _controlHosts.Add(host);
        host.Show();
    }

    private void CloseControlHosts()
    {
        foreach (var host in _controlHosts) { host.Content = null; host.Close(); }
        _controlHosts.Clear();
    }

    /// <summary>The page player behind the decoder boundary, so grace pause, guards, the cut clock and
    /// teardown stay shared with LibVLC. Disposal releases the one browser session.</summary>
    internal sealed class BrowserPlayback(MandatoryVideoOverlay owner, List<BrowserVideoSurface> views) : IMandatoryPlayback
    {
        internal IReadOnlyList<BrowserVideoSurface> Views => views;
        internal long TimeMs, LengthMs, PlayedMs, LoopUntilMs;
        internal double VideoAspect, FillSeconds;
        internal int LoopPasses = 1;
        internal bool Started, Paused;
        internal double PlannedSeconds => LengthMs <= 0 ? 0
            : FillSeconds > 0 ? LengthMs / 1000.0 + FillSeconds
            : VideoMinLoop.SafetySeconds(LengthMs / 1000.0, LoopPasses);
        public long Time { get => TimeMs; set { foreach (var v in views) v.Seek(value); } }
        public long Length => LengthMs;
        public bool IsPlaying => Started && !Paused;
        public bool IsSeekable => LengthMs > 0;
        public bool HasVideo => false;   // no frame callbacks: the page's own 10 s start and stall checks own it
        public void SetPause(bool paused)
        {
            Paused = paused;   // the paused frame stays on screen, as WPF PausePrimary
            foreach (var v in views) { if (paused) v.Pause(); else v.Resume(); }
        }
        internal void ShowViews(bool visible) { foreach (var v in views) v.View.IsVisible = visible; }
        internal void SetVolume(int volume) { foreach (var v in views) v.SetVolume(volume); }
        internal void Drop(BrowserVideoSurface view)
        {
            views.Remove(view);
            (view.View.Parent as Panel)?.Children.Remove(view.View);
            view.Dispose();
        }
        public void Stop() { foreach (var v in views) v.Stop(); }
        public void Dispose()
        {
            foreach (var v in views.ToList()) Drop(v);
            BrowserVideoSurface.Release(owner);
        }
    }
}
