using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.EmiDesk;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

// WPF EmiDeskWindow.Glass.cs:77-88, 174-215, 256-283, 294-342, 385-419, 440-477.
// Off-air, Shop At Home, Reruns, Pong and Browsing savers, the GIF rain offer and the wrong-channel exit; the other channels and effects remain pending.
// ONE director (WPF EmiChannels.Pick, uniform over the feasible channels): PollGlass owns the idle flip for
// every channel on this head, the GIF rain channel (EmiDeskWindow.Rain.cs) included. A new channel goes in
// GlassChannels + GlassFeasible + LandGlassChannel, never its own watcher or timer.
public partial class EmiDeskWindow
{
    private static readonly Random GlassRng = new();
    // WPF EmiChannels.All order, the channels this head can paint.
    internal static readonly string[] GlassChannels = { "pong", "spiral", "video", "burst", "rain", "browsing", "shop", "reruns", "coderain", "offair" };
    // Uniform over the feasible pool (WPF EmiChannels.Pick); tests swap it and restore it in finally.
    internal static Func<IReadOnlyList<string>, string> GlassPick = pool => pool[GlassRng.Next(pool.Count)];
    // Per-window test seam: always land this channel when it is feasible, else off-air.
    internal string? GlassChannelOverride { get; set; }
    private DispatcherTimer? _glassWatch;
    private BeatLoop? _glassFrames;
    private DateTime _glassActivity = DateTime.UtcNow, _glassPhase;
    private TimeSpan _glassIdle = NextGlassIdle();
    private Canvas? _glassLayer;
    private string? _glassChannel;
    private ShopPainter? _glassShop;
    private BrowsingPainter? _glassBrowsing;
    private RerunsPainter? _glassReruns;
    private PongPainter? _glassPong;
    private CodeRainPainter? _glassCodeRain;
    private SpiralPainter? _glassSpiral;
    private VideoPainter? _glassVideo;
    private BurstPainter? _glassBurst;
    private Rectangle? _glassDim;
    private TextBlock? _glassSignal;
    private bool _glassLive, _glassLanded, _glassMotion, _glassOffering;
    internal Action<string>? GlassOfferForTest;
    private double _glassScale, _nextGlassGlitchMs;

    private static TimeSpan NextGlassIdle() => EmiDebug.IdleMs is int ms
        ? TimeSpan.FromMilliseconds(ms)
        : TimeSpan.FromSeconds(30 + GlassRng.NextDouble() * 30); // WPF EmiChannels.cs:74-82

    // The partial hooks live in EmiDeskWindow.Rain.cs (one implementation each) and call these.
    private void HookGlassActivity()
    {
        PointerActivity += (_, _) => { if (!_rainGlassClick) NoteGlassActivity(); };
        Moved += (_, _) => NoteGlassActivity();
    }

    internal bool GlassClicked()
    {
        if (!_glassLive) return false;
        if (WrongInGrace) return true; // the release of the press it rode in on
        string? tapped = _glassLanded ? _glassChannel : null;
        string? videoPath = _glassVideo?.Path;
        // WPF Glass.cs:113-118: the channel closes (rest face, the wrong-channel roll) and THEN the effect fires.
        CloseChannel(declined: false);
        if (!ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced())
        {
            if (tapped == "spiral") EmiOffers.FireSpiral(fromAsk: false, host: this);
            else if (tapped == "video") EmiOffers.FireVideo(fromAsk: false, specificPath: videoPath, host: this);
            else if (tapped == "burst") EmiOffers.FireBurst(fromAsk: false, host: this);
        }
        return true;
    }

    // WPF EmiOffers.cs:414-430: six seconds at the user's opacity, with 85% as fallback.
    internal static Action<EmiDeskWindow> GlassSpiralEffect = host =>
    {
        int percent = CoreSettings.Current.SpiralOpacity;
        double opacity = percent > 0 ? Math.Clamp(percent / 100.0, .05, 1) : .85;
        global::ConditioningControlPanel.Avalonia.Views.Overlays.SpiralOverlay.ShowTimed(host, 6000, opacity);
    };

    private void StartGlassWatch()
    {
        if (_glassWatch != null) return;
        _glassActivity = DateTime.UtcNow;
        _glassWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _glassWatch.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            if (now - _glassActivity >= _glassIdle) TryFlipGlassNow(now);
        };
        _glassWatch.Start();
    }

    private void StopGlassWatch()
    {
        _glassWatch?.Stop();
        _glassWatch = null;
        CloseChannel(declined: false, silent: true);   // WPF TearDownGlass
        EmiOffers.ClearVideoOwnership();
    }

    // WPF Glass.cs:182-186: coming back is not a decline.
    internal void NoteGlassActivity()
    {
        _glassActivity = DateTime.UtcNow;
        if (!_glassLive || WrongInGrace) return;
        CloseChannel(declined: false);
    }

    internal bool GlassIsLive => _glassLive;
    internal bool GlassHasLanded => _glassLanded;
    internal string? GlassChannel => _glassChannel;

    // WPF EmiDeskWindow.Glass.cs:229-230, 237-250, 256-290.
    internal bool GlassRestedFor(int ms, DateTime? now = null) => ((now ?? DateTime.UtcNow) - _glassActivity).TotalMilliseconds >= ms;
    internal bool TryFlipGlassNow(DateTime? now = null)
    {
        if (_preparingGlass || _glassLive || !GlassMayFlip()) return false;
        _glassActivity = now ?? DateTime.UtcNow;
        _ = PrepareGlassAsync(_glassActivity);
        return true;
    }

    private bool _preparingGlass;
    private EmiDeskMedia? _mediaCache, _preparedMedia;
    private List<Bitmap>? _preparedImages;
    private string? _preparedVideo;

    private async Task PrepareGlassAsync(DateTime activity)
    {
        _preparingGlass = true;
        List<Bitmap>? decoded = null;
        try
        {
            var media = _mediaCache is { Current: true } cached ? cached : (_mediaCache = new EmiDeskMedia());
            bool Ready() => _glassActivity == activity && media.Current && !_glassLive && GlassMayFlip();
            var has = await media.Available();
            if (!Ready()) return;
            var pool = new List<string>(GlassChannels.Length);
            foreach (var id in GlassChannels)
                if (id == "video" ? has.Videos : id == "burst" ? has.Images : GlassFeasible(id)) pool.Add(id);
            while (true)
            {
                var pick = ChooseGlassChannel(pool);
                string? video = null;
                if (pick is "rain" or "burst")
                {
                    var paths = await media.Images();
                    if (!Ready()) return;
                    decoded = await Task.Run(() => DecodeGlassImages(paths, pick == "rain" ? 40 : 96));
                    if (!Ready()) return;
                    if (pick == "rain")
                    {
                        if (TryShowRainChannel(decoded)) { _glassActivity = DateTime.UtcNow; _glassIdle = NextGlassIdle(); return; }
                        foreach (var image in decoded) image.Dispose();
                        decoded = null;
                        pool.Remove("rain");
                        continue;
                    }
                }
                else if (pick == "video")
                {
                    var paths = await media.Videos();
                    if (!Ready()) return;
                    if (paths.Count > 0) video = paths[GlassRng.Next(paths.Count)];
                }
                if (!OpenGlassFlip(pick, DateTime.UtcNow)) return;
                _preparedMedia = media;
                _preparedImages = decoded;
                decoded = null;
                _preparedVideo = video;
                return;
            }
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] glass beat failed"); }
        finally
        {
            if (decoded != null) foreach (var image in decoded) image.Dispose();
            _preparingGlass = false;
            if (!_glassLive && !_rainGlass && _glassActivity == activity) _glassActivity = DateTime.UtcNow;
        }
    }
    private bool GlassMayFlip()
    {
        try
        {
            return !_rainGlass && !_closingForGood && IsVisible && !PresentationActive && !InputLocked &&
                !Transiting && !ChainLive && !AskLive && _bubble is not { IsVisible: true } &&
                !RingOpen && CoreSettings.Current.EmiDeskGlass && !EmiLineEngine.BedtimeSet &&
                EmiLineEngine.Instance?.HoldActive != true && CoreEngine.Video?.IsPlaying != true;
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] glass gate probe failed"); return false; }
    }
    // Deterministic clock driver for headless tests. The live watch and fidgets use PrepareGlassAsync.
    internal void PollGlass(DateTime now)
    {
        if (!_glassLive && GlassMayFlip() && now - _glassActivity >= _glassIdle && !BeginGlassFlip(now)) _glassActivity = now;
    }

    private bool BeginGlassFlip(DateTime now)
    {
        var pool = new List<string>(GlassChannels.Length);
        foreach (var id in GlassChannels) if (GlassFeasible(id)) pool.Add(id);
        var pick = ChooseGlassChannel(pool);
        if (pick == "rain")
        {
            if (TryShowRainChannel())
            {
                _glassActivity = now;
                _glassIdle = NextGlassIdle();
                return true;
            }
            // No usable picture: draw again without rain, so the pick stays uniform over what can show.
            pool.Remove("rain");
            pick = ChooseGlassChannel(pool);
        }

        return OpenGlassFlip(pick, now);
    }

    private bool OpenGlassFlip(string pick, DateTime now)
    {
        if (!OpenGlassLayer(pick, now)) return false;
        _glassLanded = false;
        PaintGlassGlitch();
        _nextGlassGlitchMs = 55;
        return true;
    }

    // One layer and ONE BeatLoop per live channel; every channel, the wrong one included, opens through here.
    private bool OpenGlassLayer(string channel, DateTime now)
    {
        var rect = GlassRect;
        if (rect.Width <= 4 || rect.Height <= 4) return false;
        _glassLayer = new Canvas { Width = rect.Width, Height = rect.Height, ClipToBounds = true, IsHitTestVisible = false };
        GlassHost.Children.Add(_glassLayer);
        _glassChannel = channel;
        _glassLive = true;
        _glassPhase = now;
        StopIdleBeats();
        _glassFrames = new BeatLoop(_glassLayer, seconds => AdvanceGlass(now.AddSeconds(seconds)));
        _glassFrames.Start();
        return true;
    }

    // WPF EmiDeskWindow.Glass.cs:480-536 and EmiChannels.cs:150-160: once a window session, 1 in 40, ANY live,
    // non-silent channel exit (a tap, the user coming back, the untouched 10 s expiry, a line or hold taking the
    // face) is not a clean cut and the wrong channel flashes for 1.4 s. It rides exits only, never the rotation,
    // never its own exit, never while a chain or a question owns her; full motion only.
    internal static Func<bool> GlassRollWrong = () => GlassRng.Next(40) == 0;
    private const int WrongLifeMs = 1400;
    // A press closes the channel and lands the wrong one; that same gesture's release (or a window move
    // a few frames later) must not cut it at once. A later tap or a hold or panic always does.
    private const int WrongGraceMs = 350;
    internal bool WrongInGrace => _glassWrong != null && (DateTime.UtcNow - _glassPhase).TotalMilliseconds < WrongGraceMs;
    private bool _wrongAired;
    private WrongPainter? _glassWrong;

    private void MaybeLandWrong()
    {
        // WPF's gates (Glass.cs:484-486, EmiChannels.RollWrong): once, not closing, visible, no chain, no question,
        // full motion. Kept beside them: one channel at a time on the glass (_glassLive, the rain layer) and a
        // presentation (WPF closes its channel silently before one, so no exit can roll there). Kept on purpose
        // as comfort and safety guards: Gentle visuals (WPF reaches the same answer through MotionFx.Level, which
        // Gentle visuals caps at Reduced) and the five-minute post-panic quiet (it is a flash).
        if (_wrongAired || _glassLive || _rainGlass || AskLive || _closingForGood || !IsVisible ||
            PresentationActive || ChainLive || AmbientFxCanvas.Env.Level != MotionLevel.Full ||
            ConditioningControlPanel.Services.Safety.GentleVisuals.On ||
            ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced() ||
            !GlassRollWrong())
            return;
        if (!OpenGlassLayer("wrong", DateTime.UtcNow)) return;
        _wrongAired = true;
        _glassLanded = true;
        _glassWrong = new WrongPainter(_glassLayer!.Width, _glassLayer.Height, GlassRng);
        _glassWrong.Attach(_glassLayer);
        _glassWrong.Tick(0);
    }

    internal void AdvanceGlass(DateTime now)
    {
        if (!_glassLive) return;
        double elapsed = (now - _glassPhase).TotalMilliseconds;
        if (!_glassLanded)
        {
            if (elapsed < 220)
            {
                if (elapsed >= _nextGlassGlitchMs)
                {
                    PaintGlassGlitch();
                    _nextGlassGlitchMs = (Math.Floor(elapsed / 55) + 1) * 55;
                }
                return;
            }
            _glassLanded = true;
            _glassPhase = now;
            LandGlassChannel();
            _glassOffering = true;
            try
            {
                if (GlassOfferForTest != null) GlassOfferForTest(_glassChannel!);
                else EmiDeskService.Instance.Fire("glassOffer", new { channel = _glassChannel });
            }
            finally { _glassOffering = false; }
            return;
        }
        if (_glassWrong != null)
        {
            // No decline and no second roll: it simply cuts out (WPF EmiDeskWindow.Glass.cs:529).
            if (elapsed >= WrongLifeMs) { CloseChannel(declined: false); return; }
            _glassWrong.Tick(elapsed);
            return;
        }
        if (elapsed >= 10_000)
        {
            // WPF EmiChannels.cs:58-59 and EmiDeskWindow.Glass.cs:411-412, 466-490: an untouched channel ends in
            // the wordless effectDeclined hold (a HOLD row: a face, no bubble), and that exit can carry the
            // wrong channel like any other.
            CloseChannel(declined: true);
            return;
        }
        if (_glassPong != null)
        {
            // Stricter than WPF, which keeps the channel to its 10 s end: a motion drop mid-air puts her face back.
            if (!PongFeasible(AmbientFxCanvas.Env.Level)) { CloseChannel(declined: false); return; }
            _glassPong.Tick(elapsed);
        }
        if (_glassCodeRain != null)
        {
            if (!PongFeasible(AmbientFxCanvas.Env.Level)) { CloseChannel(declined: false); return; }
            _glassCodeRain.Tick(elapsed);
        }
        _glassSpiral?.Tick(elapsed); // WPF EmiDeskWindow.Glass.cs:421-427: every channel frame.
        _glassVideo?.Tick(elapsed);
        _glassBurst?.Tick(elapsed);
        _glassReruns?.Tick(elapsed);
        _glassShop?.Tick(elapsed);
        if (_glassMotion) _glassBrowsing?.Tick(elapsed); // the pages hold as a still below full motion
        if (_glassMotion && _glassSignal != null && _glassDim != null)
        {
            Canvas.SetLeft(_glassSignal, (10 + (int)(elapsed / 1000) % 6 * 4) * _glassScale);
            _glassDim.Opacity = .45 + .02 * Math.Sin(elapsed / 900) + (elapsed % 3300 < 60 ? -.06 : 0);
        }
    }

    // WPF EmiChannels.Feasible: a channel with nothing behind it is never offered.
    private static bool GlassFeasible(string id) => id switch
    {
        "pong" or "coderain" => PongFeasible(AmbientFxCanvas.Env.Level),
        "video" => EmiOffers.HasVideos(),
        "burst" => EmiOffers.HasImages(),
        "reruns" => RerunsPainter.HasMaterial(),
        // Rain refuses in TryShowRainChannel when no picture decodes; PollGlass then draws again without it.
        _ => true,
    };

    private string ChooseGlassChannel(List<string> pool)
    {
        if (pool.Count == 0) return "offair";
        var pick = GlassChannelOverride ?? GlassPick(pool);
        return pick != null && pool.Contains(pick) ? pick : "offair";
    }

    private void LandGlassChannel()
    {
        if (_glassLayer == null) return;
        if (_glassChannel == "coderain" && PongFeasible(AmbientFxCanvas.Env.Level))
        {
            _glassLayer.Children.Clear();
            _glassCodeRain = new CodeRainPainter(_glassLayer.Width, _glassLayer.Height, GlassRng);
            _glassCodeRain.Attach(_glassLayer);
            _glassCodeRain.Tick(0);
            return;
        }
        if (_glassChannel == "spiral")
        {
            _glassLayer.Children.Clear();
            _glassSpiral = new SpiralPainter(_glassLayer.Width, _glassLayer.Height);
            _glassSpiral.Attach(_glassLayer);
            _glassSpiral.Tick(0);
            return;
        }
        if (_glassChannel == "video" && (_preparedMedia == null
            ? VideoPainter.TryBuild(_glassLayer.Width, _glassLayer.Height)
            : VideoPainter.FromPath(_glassLayer.Width, _glassLayer.Height, _preparedMedia.Current ? _preparedVideo : null)) is { } video)
        {
            _glassLayer.Children.Clear();
            _glassVideo = video;
            _glassVideo.Attach(_glassLayer);
            _glassVideo.Tick(0);
            return;
        }
        if (_glassChannel == "burst" && (_preparedMedia == null
            ? BurstPainter.TryBuild(_glassLayer.Width, _glassLayer.Height)
            : _preparedMedia.Current && _preparedImages != null
                ? BurstPainter.FromDecoded(_glassLayer.Width, _glassLayer.Height, _preparedImages) : null) is { } burst)
        {
            _glassLayer.Children.Clear();
            _preparedImages = null;
            _glassBurst = burst;
            _glassBurst.Attach(_glassLayer);
            _glassBurst.Tick(0);
            return;
        }
        if (_glassChannel == "pong" && PongFeasible(AmbientFxCanvas.Env.Level))
        {
            _glassLayer.Children.Clear();
            _glassPong = new PongPainter(_glassLayer.Width, _glassLayer.Height, GlassRng);
            _glassPong.Attach(_glassLayer);
            return;
        }
        if (_glassChannel == "reruns" && RerunsPainter.GetTape() is { } tape)
        {
            _glassLayer.Children.Clear();
            _glassReruns = new RerunsPainter(_glassLayer, tape);
            _glassReruns.Tick(0);
            return;
        }
        if (_glassChannel == "browsing")
        {
            _glassLayer.Children.Clear();
            _glassMotion = AmbientFxCanvas.Env.Level == MotionLevel.Full;
            _glassBrowsing = new BrowsingPainter(_glassLayer.Width, _glassLayer.Height);
            _glassBrowsing.Attach(_glassLayer);
            _glassBrowsing.Tick(0);
            return;
        }
        if (_glassChannel == "shop")
        {
            _glassShop = new ShopPainter(_glassLayer, GlassRng.Next(3));
            return;
        }
        _glassChannel = "offair";
        PaintOffAir();
    }

    private void PaintGlassGlitch()
    {
        if (_glassLayer == null) return;
        var c = _glassLayer;
        c.Children.Clear();
        AddGlassBox(c, 0, 0, c.Width, c.Height, "#0E0E1C", 1);
        int bands = 3 + GlassRng.Next(3);
        for (int i = 0; i < bands; i++)
        {
            double h = Math.Max(1, c.Height * (.03 + GlassRng.NextDouble() * .10));
            AddGlassBox(c, (GlassRng.NextDouble() - .5) * c.Width * .5,
                GlassRng.NextDouble() * Math.Max(1, c.Height - h), c.Width, h, "#FF69B4", .18 + GlassRng.NextDouble() * .5);
        }
    }

    // WPF EmiChannels.Screensavers.cs:292-419: off-air bars, plate, labels and hum.
    private void PaintOffAir()
    {
        if (_glassLayer == null) return;
        var c = _glassLayer;
        c.Children.Clear();
        double w = c.Width, h = c.Height, k = _glassScale = Math.Max(.1, w / 152);
        string[] bars = { "#B36A75", "#5A6B84", "#F5F0E1", "#4E8C86", "#7A5C87", "#2F2F3D" };
        for (int i = 0; i < bars.Length; i++) AddGlassBox(c, i * w / 6, 0, w / 6 + 1, h, bars[i], 1);
        _glassDim = AddGlassBox(c, 0, 0, w, h, "#000000", .45);
        var plate = new Ellipse { Width = 60 * k, Height = 60 * k, Fill = Brush.Parse("#1A1A2E") };
        Canvas.SetLeft(plate, w / 2 - 30 * k); Canvas.SetTop(plate, h / 2 - 36 * k); c.Children.Add(plate);
        var font = new FontFamily("avares://CCP.Avalonia/Resources/emi/fonts#Press Start 2P, Consolas, monospace");
        double size = Math.Max(6, 12 * k);
        var brb = new TextBlock { Text = Loc.Get("emi_desk_offair_brb"), FontFamily = font, FontSize = size, Foreground = Brush.Parse("#F5F0E1") };
        double brbWidth = FitGlassLabel(brb, w);
        Canvas.SetLeft(brb, (w - brbWidth) / 2); Canvas.SetTop(brb, h / 2 - size); c.Children.Add(brb);
        _glassSignal = new TextBlock { Text = Loc.Get("emi_desk_offair_no_signal"), FontFamily = font, FontSize = Math.Max(5, 7 * k), Foreground = Brush.Parse("#F5F0E1"), Opacity = .85 };
        FitGlassLabel(_glassSignal, w - 30 * k); // WPF: initial 10k plus five 4k steps.
        Canvas.SetLeft(_glassSignal, 10 * k); Canvas.SetTop(_glassSignal, h - Math.Max(9, 16 * k)); c.Children.Add(_glassSignal);
        for (double y = 0; y < h; y += 2) AddGlassBox(c, 0, y, w, 1, "#000000", .16);
        _glassMotion = AmbientFxCanvas.Env.Level == MotionLevel.Full;
    }

    private static double FitGlassLabel(TextBlock label, double room)
    {
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = label.DesiredSize.Width;
        if (width <= room || width <= 0) return width;
        double scale = Math.Max(0, room) / width;
        label.RenderTransformOrigin = RelativePoint.TopLeft;
        label.RenderTransform = new ScaleTransform(scale, scale);
        return width * scale;
    }

    private static Rectangle AddGlassBox(Canvas c, double x, double y, double w, double h, string color, double opacity)
    {
        var box = new Rectangle { Width = w, Height = h, Fill = Brush.Parse(color), Opacity = opacity };
        Canvas.SetLeft(box, x); Canvas.SetTop(box, y); c.Children.Add(box); return box;
    }

    internal void CloseGlassForPanic()
    {
        _glassOffering = false;
        // Stricter than WPF, kept: panic takes the glass down SILENTLY before its hold lands, so a panic never
        // fires effectDeclined and never rolls the wrong channel (WPF's panic hold closes it as a decline).
        CloseChannel(declined: false, silent: true);
        // The rain channel, its ask and a pending or owned cascade go with the glass on panic.
        CloseRainGlass(declined: false, silent: true);
        EmiGifRain.Stop();
        EmiOffers.ClearVideoOwnership();
    }

    /// <summary>A tear-down that takes the glass with it: no face, no decline, no roll (WPF TearDownGlass).</summary>
    private void CloseGlass() => CloseChannel(declined: false, silent: true);

    // WPF EmiDeskWindow.Glass.cs:440-491 CloseChannel. Declined = shown and not taken. A live, non-silent close
    // puts her rest face back (unless a chain or a question owns it), fires the wordless effectDeclined hold
    // on a decline, and may land the once-a-session wrong channel.
    private void CloseChannel(bool declined, bool silent = false)
    {
        if (_glassOffering) return; // WPF: the offer cannot close its own channel.
        // WPF has one CloseChannel for every channel (Glass.cs:440-491), so a question, a spoken line or a
        // hold that takes her face closes the rain channel too; rain draws on its own layer here.
        if (_rainGlass)
        {
            CloseRainGlass(declined, silent);
            if (!_glassLive) return;
        }
        if (_preparedImages != null) foreach (var image in _preparedImages) image.Dispose();
        _preparedMedia = null;
        _preparedVideo = null;
        _preparedImages = null;
        bool wasLive = _glassLive;
        string? id = _glassChannel;
        _glassLive = _glassLanded = false;
        _glassFrames?.Stop(); _glassFrames = null;
        if (_glassLayer != null) GlassHost.Children.Remove(_glassLayer);
        _glassShop = null; _glassReruns = null; _glassPong = null; _glassCodeRain = null; _glassSpiral = null; _glassVideo = null; _glassBurst?.Dispose(); _glassBurst = null; _glassBrowsing = null; _glassWrong = null; _glassChannel = null;
        _glassLayer = null; _glassDim = null; _glassSignal = null;
        _glassActivity = DateTime.UtcNow;
        _glassIdle = NextGlassIdle();
        if (!wasLive || silent) return;
        AfterChannelExit(id, declined);
    }

    // The tail every live channel exit shares, the rain channel's included (WPF has one CloseChannel for all).
    private void AfterChannelExit(string? id, bool declined)
    {
        if (!_closingForGood && IsVisible && !ChainLive && !AskLive)
        {
            DrawFace(EmiChains.RestFace);
            RestartIdleBeats();
        }
        if (declined) EmiDeskService.Instance.Fire("effectDeclined", new { channel = id ?? "offair" });
        if (id != "wrong") MaybeLandWrong();
    }
}
