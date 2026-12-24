using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>The screen the known places are on: its real size, and its size in the DIPs places are given in.</summary>
    /// <param name="Key">Names this screen together with the camera; each pair has its own memory.</param>
    public sealed record GazeScreen(string Key, double WidthCm, double HeightCm, double Width, double Height);

    /// <summary>
    /// The gaze dot that remembers its person. Every place they are known to have looked at (a calibration dot, a
    /// bubble popped by looking) teaches it what their eyes look like for that place, wherever they sit, and it keeps
    /// that for the next time. So it needs one calibration and then gets better by being used.
    ///
    /// <para>Frames come in on the capture thread (<see cref="See"/>), known looks on the UI thread. Learning and the
    /// file run one after the other on a low-priority thread of their own, which exists only while there is work.</para>
    ///
    /// <para>PRIVACY: a frame is turned into rows of numbers while it is looked at (<see cref="EyePicture"/>) and no
    /// picture outlives that. The numbers are kept for a few seconds, those of known looks also in a file on this
    /// computer (<see cref="GazeMemoryFile"/>); <see cref="Forget"/> deletes them all.</para>
    /// </summary>
    public sealed class RememberedGaze
    {
        /// <summary>Different places that must be known before the dot is shown: one calibration, of which a few bubbles may have been missed.</summary>
        public const int FirstLooks = 8;
        private const double SamePlace = 3;       // cm: looking at one place twice teaches little about the rest of the screen
        /// <summary>Known looks kept. When there are more, the oldest in the most crowded place goes.</summary>
        public const int MostLooks = 240;
        private const double KeepSeconds = 5;
        private const double Near = 5;            // degrees between the dot and a known place, beyond which the eyes were probably elsewhere
        private const double NearAtFirst = 8;     // the same while fewer than FewLooks are known, when the dot itself is often that far off
        private const int FewLooks = 40;
        private const double Jump = 3;            // cm the eyes must have come from to a place nobody asked them to look at,
        private const double CameFrom = .9, CameBy = .3;   // between these many seconds before the look
        private const double SomebodyElse = 8;    // degrees the looks of a calibration are usually off, beside what all are off alike: other eyes
        private const double Loose = 10;          // degrees each of them is usually off when only the others are known: the eyes were elsewhere on several (measured 4 to 8 when they never were)
        private const double Stray = 15;          // degrees one look is off, beside what all are off alike: the eyes were elsewhere
        private const double Alone = 12, Spoilt = .85;   // the same when nothing but the other looks is known: it is off by this, and without it the others are off by so much less
        private const int MostStray = 4;          // more than these missed: no good calibration
        private const double Alike = 3;           // three looks off in the same way within this: the world has changed, not the eyes
        private const double PutAside = 1.5;      // cm the dot must usually be off when the person stops to put it right, before all moves
        private const double Elsewhere = 12;      // cm: a way of finding the dot that is this far from a place they were asked to look at was wrong, however far it was; when both are, the eyes were not there
        private const double SaveEverySeconds = 60;

        /// <summary>What one frame said: the head, and both eyes as numbers together with their slightly wrong copies.</summary>
        /// <param name="Old">Where the calibrated way put this frame.</param>
        internal sealed record Shot(double At, double[] Turn, double[] Eyes, float[] Numbers, (double X, double Y)? Old = null);

        /// <summary>The frames of one known look, not learned yet.</summary>
        public sealed class Taken
        {
            internal Taken(GazeLook look, Shot[] before, double? oldMiss) => (Look, Before, OldMiss) = (look, before, oldMiss);
            internal GazeLook Look { get; }
            /// <summary>A few frames from just before the look, to see whether the eyes came from elsewhere.</summary>
            internal Shot[] Before { get; }
            /// <summary>How far today's calibrated way was off, in cm. Null when it had no answer.</summary>
            internal double? OldMiss { get; }
        }

        private readonly object _gate = new();
        private readonly Queue<Shot> _recent = new();
        private readonly GazeSteady _steady = new();
        private readonly Random _random = new(1);
        private readonly Queue<double> _ears = new();
        private bool _shutBefore = true, _shutLast = true;
        private volatile GazeModel? _model;
        private volatile bool _trusted, _collecting, _due;
        private volatile GazeScreen? _screen;
        private long _notBefore;
        private int _era;                        // under _gate: Forget starts a new one, and nothing of the old one is shown or saved any more

        // Touched only by the worker.
        private int _itsEra;                     // the one its job belongs to
        private GazeScreen? _learned;            // the screen all of this is about
        private List<GazeLook> _looks = new();
        private readonly List<((double Side, double Up) Off, GazeLook Look)> _waiting = new();
        private readonly Queue<(double New, double Old)> _misses = new();
        private bool _unsaved;
        private long _savedAt = long.MinValue;

        /// <summary>How many known looks the dot has learned from.</summary>
        public int Looks { get; private set; }
        /// <summary>The dot is good enough to be shown: a whole calibration is known, and on the last known looks it was no worse than the calibrated way.</summary>
        public bool Trusted => _trusted && _model != null;
        /// <summary>A calibration is running, so frames are kept even while nothing is known yet.</summary>
        public bool Collecting { get => _collecting; set => _collecting = value; }
        public GazeScreen? Screen => _screen;

        /// <summary>From now on places are on this screen. Loads what is remembered for it.</summary>
        public void UseScreen(GazeScreen screen)
        {
            if (_screen == screen) return;
            _screen = screen; _model = null; _trusted = false;
            Work(() =>
            {
                if (_unsaved) Save();
                _learned = screen; _unsaved = _due = false; _savedAt = long.MinValue;
                _model = null; _trusted = false;   // again: the last screen's learning may have ended in between
                _waiting.Clear(); _misses.Clear();
                (_looks, var misses) = GazeMemoryFile.Load(screen.Key);
                foreach (var miss in misses) _misses.Enqueue(miss);
                Learn();
            });
        }

        // ───────────────────────────── frames (capture thread) ─────────────────────────────

        /// <summary>One frame. Null while the eyes are shut, nothing is known yet, or the head could not be found.</summary>
        /// <param name="points">The 468 face points of this frame, with their <paramref name="depth"/>.</param>
        /// <param name="open">How open the eyes are (the blink detector's ratio, both eyes averaged).</param>
        /// <param name="old">Where the calibrated way puts this frame, so that both can be compared on known looks.</param>
        /// <returns>DIPs from the screen's top left corner.</returns>
        public (double X, double Y)? See(ReadOnlySpan<byte> bgr, int width, int height, int stride, float[][] points, float[] depth, double open, double seconds, (double X, double Y)? old = null)
        {
            if (_due && Environment.TickCount64 >= Interlocked.Read(ref _notBefore)) { _due = false; Work(Learn); }
            if (_screen == null || (_model == null && !_collecting)) return null;
            return Read(bgr, width, height, stride, points, depth, open, seconds) is { } shot ? Seen(shot with { Old = old }) : null;
        }

        /// <summary>The frame as numbers. Null while the eyes are shut or the head could not be found.</summary>
        internal Shot? Read(ReadOnlySpan<byte> bgr, int width, int height, int stride, float[][] points, float[] depth, double open, double seconds)
        {
            if (Shut(open)) return null;
            if (HeadPlace.Fit(points, depth, width, height) is not { } head) return null;
            var numbers = new float[GazeLook.Row * (1 + GazeLook.Copies)];
            // About how wrong a head usually is, in cm and as a share of its size; the same mistake for both eyes.
            var wrong = new (double X, double Y, double Scale)[GazeLook.Copies];
            for (int c = 0; c < wrong.Length; c++) wrong[c] = (Bell() * .05, Bell() * .05, 1 + Bell() * .03);
            for (int e = 0; e < 2; e++)
            {
                var cut = EyePicture.Cut(bgr, width, height, stride, head, e);
                EyePicture.Numbers(cut, numbers.AsSpan(e * EyePicture.Count, EyePicture.Count));
                for (int c = 0; c < wrong.Length; c++)
                    EyePicture.Numbers(EyePicture.CutWrong(cut, wrong[c].X, wrong[c].Y, wrong[c].Scale), numbers.AsSpan((c + 1) * GazeLook.Row + e * EyePicture.Count, EyePicture.Count));
            }
            return new Shot(seconds, head.Turn, head.Eyes(), numbers);
        }

        internal (double X, double Y)? Seen(Shot shot)
        {
            lock (_gate)
            {
                _recent.Enqueue(shot);
                while (shot.At - _recent.Peek().At > KeepSeconds) _recent.Dequeue();
            }
            if (_model is not { } model || !_trusted || _screen is not { } screen) return null;
            var (x, y) = model.Look(shot.Turn, shot.Eyes, shot.Numbers);
            if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
            var rest = _steady.Add(x, y, shot.At);
            return (Math.Clamp(rest.X / screen.WidthCm, 0, 1) * screen.Width, Math.Clamp(rest.Y / screen.HeightCm, 0, 1) * screen.Height);
        }

        private double Bell() => Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

        /// <summary>Lids on their way down or up bend the picture long before a blink counts as one, so a frame
        /// clearly below this person's usual opening, and the two after it, are left out.</summary>
        private bool Shut(double open)
        {
            _ears.Enqueue(open);
            while (_ears.Count > 121) _ears.Dequeue();
            bool shut = false;
            if (_ears.Count > 6)
            {
                var sorted = _ears.ToArray(); Array.Sort(sorted);
                shut = open < .72 * sorted[(int)(.8 * (sorted.Length - 1))];
            }
            bool any = shut || _shutLast || _shutBefore;
            _shutBefore = _shutLast; _shutLast = shut;
            return any;
        }

        /// <summary>No face: the dot starts afresh with the next one.</summary>
        public void NoFace() { _steady.Clear(); _shutLast = true; }

        // ───────────────────────────── known looks (UI thread) ─────────────────────────────

        /// <summary>The frames taken while the eyes rested on a known place. Null when there are too few of them, or the place was not on this screen.</summary>
        /// <param name="place">Where the place was at a given second, in DIPs of the screen (bubbles float).</param>
        public Taken? Take(double from, double to, Func<double, (double X, double Y)> place)
        {
            if (_screen is not { } screen) return null;
            Shot[] shots, before;
            lock (_gate)
            {
                shots = _recent.Where(s => s.At >= from && s.At <= to).ToArray();
                before = _recent.Where(s => s.At >= from - CameFrom && s.At <= from - CameBy).ToArray();
            }
            if (shots.Length < GazeLook.Frames) return null;
            if (shots.Select(s => place(s.At)).Any(p => !(p.X >= 0 && p.Y >= 0 && p.X <= screen.Width && p.Y <= screen.Height))) return null;
            var frames = GazeModel.Spread(shots.Length, GazeLook.Frames).Select(i =>
            {
                var s = shots[i]; var (x, y) = place(s.At);
                return new GazeLook.Frame(s.Turn, s.Eyes, x / screen.Width * screen.WidthCm, y / screen.Height * screen.HeightCm, s.Numbers);
            }).ToArray();
            var old = shots.Where(s => s.Old != null).ToList();
            double? miss = old.Count < GazeLook.Frames ? null : Distance(
                (Dense.Median(old.Select(s => s.Old!.Value.X)) - Dense.Median(old.Select(s => place(s.At).X))) / screen.Width * screen.WidthCm,
                (Dense.Median(old.Select(s => s.Old!.Value.Y)) - Dense.Median(old.Select(s => place(s.At).Y))) / screen.Height * screen.HeightCm);
            return new Taken(new GazeLook { Seen = frames, When = DateTime.UtcNow }, GazeModel.Spread(before.Length, 9).Select(i => before[i]).ToArray(), miss);
        }

        private static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);

        /// <summary>One known look. It counts when the dot already was close by.</summary>
        /// <param name="asked">The person was asked to look there. Then it also counts when the dot was off in the same way
        /// three times, and shows whether the dot is better than the calibrated way. Not asked: only when the eyes jumped there.</param>
        public void LookedAt(Taken taken, bool asked) => Work(() =>
        {
            var look = taken.Look;
            if (_model is not { } model) { if (asked) Add(look); return; }
            if (!asked && !Came(model, taken)) return;
            var off = model.Off(look);
            if (asked && taken.OldMiss is { } old && Missed(model, look) is var miss && Distance(miss.X, miss.Y) is var now && Math.Min(now, old) < Elsewhere)
            {
                // Bounded, so that one glance at another monitor does not outweigh all other looks.
                _misses.Enqueue((Math.Min(now, Elsewhere), Math.Min(old, Elsewhere)));
                while (_misses.Count > 8) _misses.Dequeue();
                _unsaved = true;
                Trust();
            }
            if (Distance(off.Side, off.Up) <= (_looks.Count < FewLooks ? NearAtFirst : Near)) { Add(look); return; }
            if (!asked) return;
            _waiting.Add((off, look));
            if (_waiting.Count > 4) _waiting.RemoveAt(0);
            var same = _waiting.Where(w => Distance(w.Off.Side - off.Side, w.Off.Up - off.Up) < Alike).Select(w => w.Look).ToArray();
            if (same.Length < 3) return;
            Move(same.Select(l => Missed(model, l)).ToList());
            Keep(same);
            Learn();
        });

        /// <summary>The person stopped to put the dot right (Quick Recal). Always believed: when it was off, everything
        /// remembered moves along with it, as a small push to the camera or the screen would have it. A place the eyes
        /// never came to is left out.</summary>
        public Task PutRight(IReadOnlyList<Taken> taken) => Ask(false, () =>
        {
            var there = taken;
            if (_model is { } model)
            {
                var beside = Beside(model, taken);
                there = taken.Where((_, i) => beside[i] <= Stray).ToList();
                var missed = there.Select(t => Missed(model, t.Look)).ToList();
                if (Distance(Dense.Median(missed.Select(m => m.X)), Dense.Median(missed.Select(m => m.Y))) > PutAside) Move(missed);
            }
            _waiting.Clear();
            Keep(there.Select(t => t.Look).ToArray());
            Learn();
            return true;
        });

        /// <summary>What a calibration is worth.</summary>
        /// <param name="Good">Its looks fit what is remembered, or at least each other, all but a few. Otherwise the eyes were
        /// often elsewhere or could not be seen well. Null: there are too few of them to tell.</param>
        /// <param name="There">The looks with the eyes on their place, as far as can be told.</param>
        public sealed record Verdict(bool? Good, IReadOnlyList<Taken> There)
        {
            /// <summary>These are the eyes that are remembered.</summary>
            internal bool Known { get; init; }
        }

        /// <summary>Looks at a finished calibration, and changes nothing yet.</summary>
        public Task<Verdict> Judge(IReadOnlyList<Taken> looked) => Ask(new Verdict(null, looked), () =>
        {
            if (_learned is not { } screen || looked.Count < FirstLooks) return new Verdict(null, looked);
            if (_model is { } model && Beside(model, looked) is var beside && Dense.Median(beside) <= SomebodyElse)
            {
                var on = looked.Where((_, i) => beside[i] <= Stray).ToList();
                Log.Information("[Webcam] calibration: {There} of {All} looks fit what is remembered, usually to {Off:0.0} degrees", on.Count, looked.Count, Dense.Median(beside));
                return new Verdict(looked.Count - on.Count <= MostStray, on) { Known = true };
            }
            // Nothing is known of these eyes, so the looks are asked of each other. A wrong one spoils the others around it,
            // and a good one in a corner is often far off as well. What tells them apart is how the others do without it.
            var looks = looked.Select(t => t.Look).ToList();
            var there = Enumerable.Range(0, looks.Count).ToList();
            for (var among = new GazeModel.Among(looks, screen.WidthCm); looks.Count - there.Count < MostStray;)
            {
                var off = among.Off(there);
                double Without(int i) => among.Off(there.Where(o => o != there[i]).ToList()).Sum() / (off.Sum() - off[i]);
                var worst = Enumerable.Range(0, there.Count).Where(i => off[i] > Alone).Select(i => (At: i, Spoils: Without(i))).DefaultIfEmpty((At: -1, Spoils: 1)).MinBy(w => w.Spoils);
                if (!(worst.Spoils <= Spoilt)) break;
                there.RemoveAt(worst.At);
            }
            double usual = Dense.Median(there.Select(i => GazeModel.Learn(there.Where(o => o != i).Select(o => looks[o]).ToList(), screen.WidthCm)!.Off(looks[i])).Select(o => Distance(o.Side, o.Up)));
            Log.Information("[Webcam] calibration: {There} of {All} looks fit each other, usually to {Off:0.0} degrees", there.Count, looked.Count, usual);
            return new Verdict(usual <= Loose, there.Select(i => looked[i]).ToList());
        });

        /// <summary>Learns a finished calibration. Everything remembered moves to where its looks say it belongs. When they
        /// fit each other but not what is remembered, somebody else sits here, and everything older is forgotten.</summary>
        public Task Calibrated(Verdict verdict) => Ask(false, () =>
        {
            if (_model is { } model)
            {
                if (verdict.Known) Move(verdict.There.Select(t => Missed(model, t.Look)).ToList());
                else if (verdict.Good != true) return false;        // cannot be told from a bad calibration
                else _looks.Clear();
            }
            _misses.Clear(); _waiting.Clear();
            Keep(verdict.There.Select(t => t.Look).ToArray());
            Learn();
            return true;
        });

        /// <summary>How far each of these looks is from where it belongs, in degrees, beside what all are off alike.</summary>
        private static List<double> Beside(GazeModel model, IReadOnlyList<Taken> looked)
        {
            var off = looked.Select(t => model.Off(t.Look)).ToList();
            double side = Dense.Median(off.Select(o => o.Side)), up = Dense.Median(off.Select(o => o.Up));
            return off.Select(o => Distance(o.Side - side, o.Up - up)).ToList();
        }

        /// <summary>The eyes jumped to this place just before. A bubble also pops when it floats by where they had been
        /// resting on something else; learning those would slowly pull the dot after the bubbles.</summary>
        private static bool Came(GazeModel model, Taken taken)
        {
            if (taken.Before.Length < GazeLook.Frames) return false;
            var before = taken.Before.Select(s => model.Look(s.Turn, s.Eyes, s.Numbers)).ToList();
            var now = taken.Look.Seen.Select(f => model.Look(f.Turn, f.Eyes, f.Numbers)).ToList();
            return Distance(Dense.Median(before.Select(p => p.X)) - Dense.Median(now.Select(p => p.X)), Dense.Median(before.Select(p => p.Y)) - Dense.Median(now.Select(p => p.Y))) > Jump;
        }

        /// <summary>How far the known place was from where the dot had it, in cm to the right and down.</summary>
        private static (double X, double Y) Missed(GazeModel model, GazeLook look)
        {
            var at = look.Seen.Select(f => { var (x, y) = model.Look(f.Turn, f.Eyes, f.Numbers); return (X: f.X - x, Y: f.Y - y); }).ToList();
            return (Dense.Median(at.Select(a => a.X)), Dense.Median(at.Select(a => a.Y)));
        }

        // ───────────────────────────── learning (worker) ─────────────────────────────

        /// <summary>Everything remembered moves by what these looks usually missed. That makes it another dot: how good
        /// the old one was says nothing any more, and the next looks show how good this one is.</summary>
        private void Move(IReadOnlyList<(double X, double Y)> missed)
        {
            _waiting.Clear(); _misses.Clear();
            double x = Dense.Median(missed.Select(m => m.X)), y = Dense.Median(missed.Select(m => m.Y));
            _looks = _looks.Select(l => new GazeLook { When = l.When, Seen = l.Seen.Select(f => f with { X = f.X + x, Y = f.Y + y }).ToArray() }).ToList();
        }

        private void Add(params GazeLook[] looks)
        {
            Keep(looks);
            // A big memory takes about a second to learn and one more look changes little, so it waits its turn.
            if (Environment.TickCount64 >= Interlocked.Read(ref _notBefore)) Learn(); else _due = true;
        }

        private void Keep(params GazeLook[] looks)
        {
            _looks.AddRange(looks);
            Thin(_looks, MostLooks);
            _unsaved = true;
        }

        private void Learn()
        {
            _due = false;
            if (_learned is not { } screen) return;
            long start = Environment.TickCount64;
            GazeModel? model;
            try { model = GazeModel.Learn(_looks, screen.WidthCm); }
            catch (Exception ex) { Log.Warning(ex, "[Webcam] the known looks could not be learned"); return; }
            lock (_gate)
            {
                // All was forgotten meanwhile, or the screen changed; then its own turn comes next.
                if (_itsEra != _era || !ReferenceEquals(_screen, screen)) return;
                _model = model; Looks = _looks.Count;
            }
            Trust();
            long took = Environment.TickCount64 - start;
            Interlocked.Exchange(ref _notBefore, start + took * 10);
            Log.Debug("[Webcam] learned {Looks} known looks in {Ms} ms", _looks.Count, took);
            if (_unsaved && (_savedAt == long.MinValue || Environment.TickCount64 - _savedAt > SaveEverySeconds * 1000)) Save();
        }

        /// <summary>How many different places were looked at.</summary>
        private int Places()
        {
            var places = new List<GazeLook.Frame>();
            foreach (var look in _looks)
                if (look.Seen[0] is var p && places.All(q => Distance(p.X - q.X, p.Y - q.Y) > SamePlace)) places.Add(p);
            return places.Count;
        }

        private void Trust()
        {
            bool trusted = Places() >= FirstLooks && !(_misses.Count >= 3 && _misses.Sum(m => m.New) > _misses.Sum(m => m.Old));
            lock (_gate)
            {
                if (_itsEra != _era || trusted == _trusted) return;
                _trusted = trusted;
            }
            Log.Information("[Webcam] the gaze dot {State} what it remembers ({Looks} known looks)", trusted ? "now follows" : "no longer follows", _looks.Count);
        }

        private void Save()
        {
            _savedAt = Environment.TickCount64;
            if (_learned is { } screen && GazeMemoryFile.Save(screen.Key, _looks, _misses, () => { lock (_gate) return _itsEra == _era; })) _unsaved = false;
        }

        /// <summary>The camera went off: what was learned since the last save goes to the file.</summary>
        public void Flush()
        {
            lock (_gate) _recent.Clear();
            Work(() => { if (_unsaved) Save(); });
        }

        /// <summary>Consent withdrawn. When this returns the dot is gone and so are the files, and nothing learned until
        /// now can come back. It does not wait for a learning under way: that one ends unheard, within about a second.</summary>
        public void Forget()
        {
            lock (_gate)
            {
                _era++;
                _recent.Clear(); _jobs.Clear();
                _screen = null; _model = null; _trusted = _due = false; Looks = 0;   // no screen: the next start begins afresh
                // In the same breath, so that a save asked for from now on (the camera going off) finds nothing to save.
                Work(() => { _looks = new(); _waiting.Clear(); _misses.Clear(); _learned = null; _unsaved = false; });
            }
            GazeMemoryFile.DeleteAll();
        }

        /// <summary>Too many looks: the oldest one of the most crowded sixth of the screen's places goes.</summary>
        internal static void Thin(List<GazeLook> looks, int most)
        {
            while (looks.Count > most)
            {
                var near = new double[looks.Count];
                for (int i = 0; i < looks.Count; i++)
                {
                    double a = double.MaxValue, b = a, c = a;   // the three nearest
                    for (int j = 0; j < looks.Count; j++)
                    {
                        if (j == i) continue;
                        double d = Distance(looks[i].Seen[0].X - looks[j].Seen[0].X, looks[i].Seen[0].Y - looks[j].Seen[0].Y);
                        if (d < a) (a, b, c) = (d, a, b); else if (d < b) (b, c) = (d, b); else if (d < c) c = d;
                    }
                    near[i] = a + b + c;
                }
                looks.RemoveAt(Enumerable.Range(0, looks.Count).OrderBy(i => near[i]).Take(Math.Max(3, looks.Count / 6)).MinBy(i => looks[i].When));
            }
        }

        // ───────────────────────────── the worker ─────────────────────────────

        private readonly Queue<Action> _jobs = new();
        private bool _working;

        /// <summary>A job somebody waits for. It ends with its answer, or with <paramref name="failed"/>; it never ends when
        /// all was forgotten before its turn (then the windows that wait are closed too).</summary>
        private Task<T> Ask<T>(T failed, Func<T> job)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);   // whoever waits must not go on on the worker
            Work(() =>
            {
                T answer = failed;
                try { answer = job(); }
                finally { done.SetResult(answer); }
            });
            return done.Task;
        }

        private void Work(Action job)
        {
            lock (_gate)
            {
                _jobs.Enqueue(job);
                if (_working) return;
                _working = true;
            }
            new Thread(() =>
            {
                while (true)
                {
                    Action next;
                    lock (_gate)
                    {
                        if (_jobs.Count == 0) { _working = false; Monitor.PulseAll(_gate); return; }
                        next = _jobs.Dequeue();
                        _itsEra = _era;
                    }
                    try { next(); }
                    catch (Exception ex) { Log.Warning(ex, "[Webcam] remembering a look failed"); }
                }
            }) { IsBackground = true, Name = "WebcamGazeMemory", Priority = ThreadPriority.BelowNormal }.Start();
        }

        internal bool WaitUntilIdle(TimeSpan most)
        {
            var end = DateTime.UtcNow + most;
            lock (_gate)
                while (_working)
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left)) return !_working;
                }
            return true;
        }
    }
}
