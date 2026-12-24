using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>
/// What both calibrations show: words for long enough to read them, then bubbles, one after another. Each closes in on
/// the dot in its middle and pops as soon as the eyes have come to rest on it, so nobody waits longer than needed, and
/// eyes that come late are waited for. How the eyes looked on each one is kept for both ways of finding the gaze dot.
/// </summary>
internal sealed class BubbleStage : Panel
{
    /// <summary>Words stay on the screen for at least this long.</summary>
    internal const int ReadMs = 2200;
    private const int FirstMs = 900;                               // the eyes come from the words
    private const int SampleMs = 400, SliceMs = 50, CeilingMs = 4000;
    private const int Enough = WebcamCalibrationFit.MinSamplesPerPoint;
    private const int SlowMs = 600, Fewer = 7;                     // a webcam that has not given Enough by then is slow (#909), and so many have to do: thirteen bubbles shall not take half a minute
    private const int LateMs = 700;                                // how much longer a bubble stays when the eyes came late to it, or blinked
    private const int LongMs = 17500;                              // no more bubbles than needed after this: a whole try takes 20 seconds at most, also when much of that goes wrong
    private const int Tries = 2;
    private const double OnItsWayS = .3;                          // the eyes need this long to set off after the bubble
    private const double LandedS = .1;                             // a last small jump of the eyes
    private const double RestS = .5, RestSlowS = BubbleAccuracyTest.DwellNeededMs / 1000.0;   // how long they rested on a bubble popped by looking; a slow webcam gives too few frames in the shorter one
    private const int StrictMs = 2500, GoesMs = 8000, PauseMs = 250, MouseMs = 1000;
    private const double Reach = 1.8;                              // a dot that is this many times too far off may pop it too, after StrictMs: there it has most to learn
    private const double Beside = 50, Away = 130, AwayShare = .15;   // DIPs: a dot this near to words may well be somebody reading them; how far from them the bubbles keep, less in a window that is not tall

    private readonly GazeBubbles _bubbles = new();
    private readonly StackPanel _words;
    private readonly GlowTextBlock _say;
    private readonly TextBlock _more;
    private readonly List<double> _at = new();                     // when each sample of this bubble came (WebcamTracker.Seconds)
    private (double Yaw, double Pitch)? _pose;
    private (double X, double Y)? _restedOn;                       // where the irises were on the bubble before
    private bool _running, _collecting, _cancelled;
    private Point? _gaze, _mouse;
    private long _gazeAt;
    private long? _mouseMoved;

    private static TimeProvider Time => WebcamCalibrationWindow.Time;
    private static WebcamTracker Tracker => WebcamTracker.Instance;
    private static Task Delay(int ms) => Task.Delay(TimeSpan.FromMilliseconds(ms), Time);
    private static double Ms(long since) => Time.GetElapsedTime(since).TotalMilliseconds;

    /// <summary>The order in which the bubbles come up, for a window of this size. Tests want the same one every time.</summary>
    internal Func<(double X, double Y)[], double, double, (double X, double Y)[]> Order = (places, w, h) => CalibrationBubbles.Shuffled(places, w, h, Random.Shared);
    /// <summary>Where the bubbles come up, in their order, and which of them is up (-1 between two).</summary>
    internal Point[] Places { get; private set; } = Array.Empty<Point>();
    internal int Active { get; private set; } = -1;
    /// <summary>How many points of the calibrated screen one of this window's is.</summary>
    internal double Points { get; set; } = 1;
    /// <summary>The irises on each bubble, once they rested, and the head on all of them: what the calibrated way fits.</summary>
    internal List<List<(double X, double Y, double Yaw, double Pitch, bool HasPose)>> Samples { get; } = new();
    internal List<(double Yaw, double Pitch)> Poses { get; } = new();
    /// <summary>The same looks for the gaze dot that remembers.</summary>
    internal List<(int Place, RememberedGaze.Taken Look)> Looks { get; } = new();
    internal Point? BubbleAt => _bubbles.At;
    internal int Pops { get; private set; }
    internal string? Words => _words.IsVisible ? _say.Text : null;

    public BubbleStage()
    {
        IsHitTestVisible = false;
        _bubbles.Time = Time;
        _say = new GlowTextBlock { FontSize = 44, FontWeight = FontWeight.SemiBold, GlowColor = AmbientFxCanvas.Env.GlowColor, GlowRadius = 22, GlowOpacity = .55, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _more = new TextBlock { FontSize = 23, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB6, 0xE1)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        _words = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 900, IsVisible = false, Children = { _say, _more } };
        Children.Add(new GazeBackdrop());
        Children.Add(_bubbles);
        Children.Add(_words);
    }

    /// <summary>Words in the middle of the screen, long enough to read them.</summary>
    internal async Task SayAsync(string say, string more = "")
    {
        (_say.Text, _more.Text, _words.IsVisible) = (say, more, true);
        await Delay(ReadMs);
        _words.IsVisible = false;
    }

    /// <summary>One bubble at each of the places for a window of this size, in an order of its own. The last ones are left
    /// out when it takes too long. False when the eyes could not be seen on one of them, or it was cancelled.</summary>
    internal async Task<bool> RunAsync(Func<double, double, (double X, double Y)[]> places)
    {
        Begin();
        long began = Time.GetTimestamp();
        try
        {
            await SayAsync("Look at each bubble until it pops", "Right at the little dot in the middle");
            if (_cancelled) return false;                          // a closed window has no screen to ask about
            double w = Bounds.Width, h = Bounds.Height;            // only now: some desktops size a window after they have shown it
            Places = Order(places(w, h), w, h).Select(p => new Point(p.X, p.Y)).ToArray();
            foreach (var _ in Places) Samples.Add(new());
            for (int i = 0; i < Places.Length; i++)
            {
                if (i >= CalibrationBubbles.Needed && Ms(began) > LongMs)
                {
                    Log.Information("[Webcam] {Ms:F0} ms for {I} bubbles, the other {N} are left out", Ms(began), i, Places.Length - i);
                    Places = Places[..i];
                    Samples.RemoveRange(i, Samples.Count - i);
                    break;
                }
                if (_cancelled || !await LookAsync(i)) return false;
            }
            return true;
        }
        finally { Quit(); }
    }

    private void Begin()
    {
        _running = true;
        Tracker.OnRawIris += OnRawIris;
        Tracker.OnHeadPose += OnHeadPose;
        GazeDebugCursor.Quiet = true;                              // the eyes would follow it instead of resting on the bubble
    }

    /// <summary>One bubble that floats all over the screen, for the gaze dot that remembers: the eyes that follow it say in
    /// a few seconds how far that is off. False when they could not be seen, it was cancelled, or there is no
    /// <paramref name="room"/> for it (how much of a window of this size it may use).</summary>
    internal async Task<bool> FollowAsync(Func<double, double, (double W, double H)?> room)
    {
        Begin();
        try
        {
            await SayAsync("Follow the bubble with your eyes", "Right at the little dot in the middle");
            if (_cancelled || room(Bounds.Width, Bounds.Height) is not var (w, h)) return false;
            Point At(double ms) { var (x, y) = CalibrationBubbles.Along(ms / CalibrationBubbles.WayMs, w, h); return new Point(x, y); }
            Places = new[] { At(0) };
            Active = 0;
            _bubbles.Rise(Places[0]);
            await Delay(FirstMs);
            if (_cancelled) return false;

            long began = Time.GetTimestamp();
            double from = WebcamTracker.Seconds;
            _bubbles.Go(ago => At(Ms(began) - ago));
            await Delay(CalibrationBubbles.WayMs);
            if (_cancelled) return false;
            Looks.AddRange(Tracker.Remembered.Followed(from + OnItsWayS, WebcamTracker.Seconds, s => { var p = At((s - from) * 1000) * Points; return (p.X, p.Y); }).Select(l => (0, l)));
            Active = -1;
            if (Looks.Count == 0) { _bubbles.Leave(); return false; }
            Pop(.35f);
            return true;
        }
        finally { Quit(); }
    }

    private async Task<bool> LookAsync(int i)
    {
        for (int attempt = 1; !_cancelled; attempt++)
        {
            var seen = Samples[i];
            seen.Clear(); _at.Clear();
            Active = i;
            _bubbles.Rise(Places[i]);
            await Delay(attempt == 1 && i > 0 ? GazeBubbles.CloseMs : FirstMs);
            if (_cancelled) return false;

            double from = WebcamTracker.Seconds;
            long began = Time.GetTimestamp(), enough = 0;
            int need = Enough, rest = 0;
            RememberedGaze.Taken? look = null;
            _collecting = true;
            for (int wait = SampleMs; ; wait = SliceMs)
            {
                await Delay(wait);
                if (_cancelled) return false;
                if (seen.Count < Enough && Ms(began) >= SlowMs) need = Fewer;
                if (seen.Count < need)
                {
                    if (Ms(began) >= CeilingMs) break;
                    continue;
                }
                if (enough == 0) enough = Time.GetTimestamp();
                rest = WebcamCalibrationFit.RestFrom(seen, _restedOn);
                // Eyes that seem to be on the bubble before even now: they hardly look any different on this one, or they never
                // came. The newest samples count; when they do not fit the other bubbles, this one is left out in the end.
                double landed = rest == 0 ? from + LandedS : _at[rest < seen.Count ? rest : seen.Count - need];
                var place = Places[i] * Points;
                look = Tracker.Remembered.Take(landed, WebcamTracker.Seconds, _ => (place.X, place.Y));
                if (seen.Count - rest >= need && (look != null || !Tracker.Remembered.Saw(from)) || Ms(enough) >= LateMs) break;
            }
            _collecting = false;
            Active = -1;

            if (seen.Count >= need)
            {
                if (look != null) { look.Stayed = rest == seen.Count; Looks.Add((i, look)); }
                if (seen.Count - rest >= need) seen.RemoveRange(0, rest);
                _restedOn = WebcamCalibrationFit.RestOf(seen);
                Pop(.35f);
                return true;
            }
            Log.Information("[Webcam] bubble {I} of {N}: {Seen} samples, too few (try {Attempt})", i + 1, Places.Length, seen.Count, attempt);
            _bubbles.Leave();
            if (attempt == Tries) return false;
            await SayAsync("Couldn't see your eyes", "Turn towards your webcam. This bubble comes again.");
        }
        return false;
    }

    /// <summary>After a calibration, for as long as the window is open: bubbles to pop with the gaze dot. Each pop teaches it.</summary>
    /// <param name="words">What is on the screen beside them, buttons too. It gets read first, no bubble comes up near it,
    /// and eyes that are on it do not pop the nearest one.</param>
    internal async Task PlayAsync(params Rect[] words)
    {
        var around = words.Select(r => r.Inflate(Math.Min(Away, Bounds.Height * AwayShare))).ToArray();
        var near = words.Select(r => r.Inflate(Beside)).ToArray();
        var before = new List<(double X, double Y)>();
        var aimed = new List<((double X, double Y) Target, (double X, double Y) Measured)>();
        (double X, double Y)? OffWords((double X, double Y) p) =>
            near.Any(r => r.Contains(new Point(p.X, p.Y))) || _mouseMoved is { } moved && Ms(moved) < MouseMs ? null : p;
        _running = true;
        Tracker.OnGazeMove += OnGaze;
        try
        {
            await Delay(ReadMs);
            while (!_cancelled)
            {
                var at = CalibrationBubbles.Next(Bounds.Width, Bounds.Height, (x, y) => !around.Any(r => r.Contains(new Point(x, y))), before, Random.Shared);
                before.Add(at);
                _bubbles.Rise(new Point(at.X, at.Y), closed: 0);
                bool its = Tracker.Remembers;
                if (!its) Tracker.SetGazeAttractor(at.X, at.Y, BubbleAccuracyTest.PopRadiusX);   // the calibrated way cannot stay on a bubble by itself
                var dwell = new BubbleAccuracyTest.Dwell(at.X, at.Y);
                // After a calibration that was not good, the dot that remembers waits behind the calibrated one. Bubbles are
                // where it shows that it knows better, and it could not when only the other one can pop them.
                var hidden = its ? null : new BubbleAccuracyTest.Dwell(at.X, at.Y);
                bool Popped() => dwell.Popped || hidden is { Popped: true };
                long since = Time.GetTimestamp();
                while (!Popped() && Ms(since) < GoesMs)
                {
                    await Delay(BubbleAccuracyTest.TickMs);
                    if (_cancelled) return;
                    (double X, double Y)? dot = _gaze is { } g && Ms(_gazeAt) < BubbleAccuracyTest.FreshGazeMs ? (g.X, g.Y) : null;
                    var raw = Tracker.LastPreLockGaze is { } r ? (r.X, r.Y) : dot ?? default;
                    dwell.Tick((long)Ms(since), OffWords(raw) == null ? null : dot, raw, Ms(since) < StrictMs ? 1 : Reach);
                    if (hidden != null)
                    {
                        var behind = Tracker.Remembered.Last is { } l && (WebcamTracker.Seconds - l.At) * 1000 < BubbleAccuracyTest.FreshGazeMs ? OffWords((l.X, l.Y)) : null;
                        hidden.Tick((long)Ms(since), behind, behind ?? default);
                    }
                    double progress = Math.Max(dwell.Progress, hidden?.Progress ?? 0);
                    _bubbles.Closed = progress;
                    // The dot goes while the bubble closes in: the eyes shall rest on the bubble's middle, not beside it on the dot.
                    GazeDebugCursor.Quiet = progress > (GazeDebugCursor.Quiet ? 0 : .15);
                }
                GazeDebugCursor.Quiet = false;
                Tracker.ClearGazeAttractor();
                if (Popped())
                {
                    Pop(.5f);
                    double now = WebcamTracker.Seconds;
                    if (!its && dwell.Popped) aimed.Add((at, dwell.PopSample));   // those points were the calibrated way's
                    if (!Tracker.RememberLook(now - RestS, now, _ => at, asked: true)) Tracker.RememberLook(now - RestSlowS, now, _ => at, asked: true);
                    if (aimed.Count == 4) { Trim(aimed); aimed.Clear(); }
                }
                else _bubbles.Leave();
                await Delay(PauseMs);
            }
        }
        finally { Quit(); }
    }

    /// <summary>The calibrated way has no memory; what it is off by on four bubbles corrects it.</summary>
    private void Trim(List<((double X, double Y) Target, (double X, double Y) Measured)> aimed)
    {
        if (BubbleAccuracyTest.FitTrim(aimed, Bounds.Width, Bounds.Height) is not { Apply: true } fit) return;
        Tracker.ApplyGazeTrim(fit.X0, fit.X1, fit.Y0, fit.Y1, Bounds.Width / 2, Bounds.Height / 2, persist: true);
        Log.Information("[Webcam] four bubbles corrected the calibrated dot: rms {Before:F0} to {After:F0} DIPs", fit.RmsBefore, fit.RmsAfter);
    }

    private void Pop(float volume)
    {
        _bubbles.Pop();
        WebcamQuickRecalWindow.Play(new[] { "bubbles/Pop.mp3", "bubbles/Pop2.mp3", "bubbles/Pop3.mp3" }[Pops++ % 3], volume);
    }

    /// <summary>Where the mouse is. Whoever moves it is on the way to a button and looks there, whatever bubble is near.
    /// One that lies still says nothing; Windows tells its place again whenever something shows up under it.</summary>
    internal void MouseAt(Point at)
    {
        if (_mouse is { } was && Point.Distance(was, at) < 3) return;
        if (_mouse != null) _mouseMoved = Time.GetTimestamp();
        _mouse = at;
    }

    internal void OnRawIris(double dx, double dy)
    {
        if (!_collecting || Active < 0) return;
        Samples[Active].Add((dx, dy, _pose?.Yaw ?? 0, _pose?.Pitch ?? 0, _pose.HasValue));
        _at.Add(WebcamTracker.Seconds);
    }

    internal void OnHeadPose(double yaw, double pitch)
    {
        _pose = (yaw, pitch);
        if (_collecting) Poses.Add((yaw, pitch));
    }

    private void OnGaze(Point p) => (_gaze, _gazeAt) = (p, Time.GetTimestamp());

    /// <summary>The window closes: nothing goes on, and nothing listens to the webcam any more.</summary>
    internal void Cancel() { _cancelled = true; Quit(); }

    private void Quit()
    {
        if (!_running) return;                                     // a closed window has nothing to say any more: the next one may run already
        _running = _collecting = false;
        Active = -1;
        _bubbles.Stop();
        Tracker.OnRawIris -= OnRawIris;
        Tracker.OnHeadPose -= OnHeadPose;
        Tracker.OnGazeMove -= OnGaze;
        Tracker.ClearGazeAttractor();
        GazeDebugCursor.Quiet = false;
    }
}
