using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// Steam on this head: the pink filter's Super look (WPF <c>Services/Compositor/SteamLayer</c>).
    /// The rules and the picture are Core's (<see cref="SuperStageHost"/>, <see cref="SteamDraw"/>,
    /// <see cref="SteamWordsDraw"/>); this class seeds the stage's seams, steps it on a 30 fps clock
    /// and lays a <see cref="SteamCanvas"/> over the tint windows' flat wash while the fog is on; the wash steps
    /// aside behind its veil only while Steam really replaces it (<see cref="PinkFilterOverlay.PushStepAside"/>).
    ///
    /// <para><b>Rides the tint windows on purpose.</b> They already carry the two refusals that
    /// matter (click-through and per-pixel transparency, <see cref="PinkFilterOverlay"/>), the
    /// monitor target and the stacking order, so the fog can never be shown where the tint could
    /// not. No tint window, no fog.</para>
    ///
    /// <para><b>Threads.</b> The stage steps on the UI thread under <see cref="Gate"/> and publishes
    /// triple-buffered snapshots per attached canvas; the render thread swaps and draws snapshots
    /// without acquiring <see cref="Gate"/>.</para>
    /// </summary>
    internal static class SteamOverlay
    {
        /// <summary>Held for UI-thread stage steps and blast/sweep/froth updates.</summary>
        internal static readonly object Gate = new();

        private static readonly object CanvasesGate = new();
        private static readonly List<SteamCanvas> ActiveCanvases = new();

        internal static void RegisterCanvas(SteamCanvas canvas)
        {
            lock (CanvasesGate)
            {
                if (!ActiveCanvases.Contains(canvas)) ActiveCanvases.Add(canvas);
            }
        }

        internal static void UnregisterCanvas(SteamCanvas canvas)
        {
            lock (CanvasesGate) ActiveCanvases.Remove(canvas);
        }

        private static SteamCanvas[] SnapshotCanvases()
        {
            lock (CanvasesGate) return ActiveCanvases.Count == 0 ? Array.Empty<SteamCanvas>() : ActiveCanvases.ToArray();
        }

        /// <summary>The fog is what the tint windows draw right now.</summary>
        internal static bool On { get; private set; }

        /// <summary>The Gentle visuals fade in, 0..1 (1 while Gentle is off): a fresh fog layer, words included, rises
        /// from nothing over <see cref="GentleVisuals.FadeSeconds"/>, as WPF SteamLayer (GentleFades). Off and
        /// panic cut, as the Whirlpool does here: the Core stage drops the fog field the moment Steam goes off.</summary>
        internal static double ShowAlpha { get; private set; } = 1;

        /// <summary>The filter's own colour and strength, as of the last tick.</summary>
        internal static (byte R, byte G, byte B, double Opacity) Look { get; private set; }

        /// <summary>Seconds the fog has been drawing, for the billow.</summary>
        internal static double T { get; private set; }

        /// <summary>Monotonic step counter incremented on each 30 Hz steam tick so shared-stage
        /// 60 Hz repaints from other overlays can blit the cached fog image instead of re-rasterizing.</summary>
        internal static long StepVersion { get; private set; }

        /// <summary>The player's own subliminal words, read now and then.</summary>
        internal static string[] Pool { get; private set; } = Array.Empty<string>();

        private static DispatcherTimer? _timer;
        private static long _last;
        private static double _poolAge = 1e9;

        /// <summary>Called once at startup, before anything can light a Super effect. No latch: every
        /// call seeds again, so a seam put back by the test isolation never stays unseeded.</summary>
        internal static void Seed()
        {
            SuperStageHost.PostToUi = a =>
            {
                if (Dispatcher.UIThread.CheckAccess()) a();
                else Dispatcher.UIThread.Post(a);
            };
            // This head has no compositor engine: a Super surface is up when its base overlay is, and only
            // under the "Unified overlay renderer" switch, as WPF SuperStageWpf.cs:20 asks App.CompositorEnabled
            // (App.xaml.cs:1140: the setting; the engine always exists there). Switch off: no Steam, no Whirlpool.
            SuperStageHost.EngineUp = () => CoreSettings.Current.UnifiedOverlayHost
                && (PinkFilterOverlay.IsShowing || SpiralOverlay.IsShowing);
            // WPF SuperStageWpf.cs: the cursor and the restless pool's click, Win32 or X11.
            SuperStageHost.CursorProvider = SuperPointer.Cursor;
            SuperStageHost.ClickProvider = SuperPointer.Click;
            SuperStageHost.SteamSurface = Set;
            // WPF App.xaml.cs MotionFx.Level: the worn fog mix, the step-aside fade and the worn
            // word motion read the player's motion level (capped by the OS and Gentle visuals).
            SuperStepAside.LevelProvider = () => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level;
            // WPF FontPickerHelper.BundledFaceStream: "Fredoka (bundled)" off the app's own asset
            // (the Bold static cut, as the subliminal card draws it), for the Afterglow line's face.
            global::ConditioningControlPanel.Services.Compositor.SubliminalLayer.BundledFaceStream ??= BundledFace;
            // The tier-events hook (a lapse tears every Super effect down) is AccountSeed's: it binds
            // the providers it creates and the identity change, and rebinds them on a re-seed.
        }

        /// <summary>The bundled Fredoka file for the picker's sentinel name, or null for any other name.</summary>
        internal static System.IO.Stream? BundledFace(string name)
        {
            if (!string.Equals(name, "Fredoka (bundled)", StringComparison.OrdinalIgnoreCase)) return null;
            try { return AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/fonts/fredoka/Fredoka-Bold.ttf")); }
            catch (Exception ex) { Log.Debug("Steam: bundled Fredoka: {E}", ex.Message); return null; }
        }

        /// <summary>The stage's Steam surface switch. UI thread. Idempotent: it also dresses tint
        /// windows that were opened since the last call. Off (the fog going off, the Creep star going
        /// off, panic through Core <c>SuperStageHost.Stop</c>) also forgets the Afterglow line, as WPF
        /// <c>SteamLayer.Hide</c> does.</summary>
        private static void Set(bool on)
        {
            bool was = On;
            On = on;
            if (!on) AfterglowLineOverlay.ClearFogLine();
            foreach (var w in PinkFilterOverlay.Shown) w.SetSteam(on);
            PinkFilterOverlay.SetHostedSteam(on);
            if (on)
            {
                StepVersion++;
                if (!was)
                {
                    // WPF SteamLayer GentleFades: a fresh fog layer rises from nothing, words and all.
                    ShowAlpha = GentleVisuals.On ? 0 : 1;
                    ReadLook();
                }
                StartTimer();
                var canvases = SnapshotCanvases();
                if (canvases.Length > 0)
                {
                    lock (Gate)
                    {
                        foreach (var c in canvases) c.PublishFromUiTickLocked();
                    }
                }
            }
            else
            {
                foreach (var c in SnapshotCanvases()) c.ResetTickSnapshot();
                // Panic or the engine stop: the tint goes with the fog, nothing left to fade back.
                if (!SuperStageHost.EngineUp()) PinkFilterOverlay.SnapVeil();
            }
            if (!on && PinkFilterOverlay.VeilSettled) StopTimer();
            SyncStageClock();
            // The flat tint steps aside while the fog replaces it, and comes back from behind its veil after. Last: the
            // Super read can re-enter the stage's Sync (a settings swap raises every effect), so nothing of this switch
            // runs after it. No tint on screen, nothing to veil: the tint's own show pushes before it maps.
            if (PinkFilterOverlay.IsShowing)
            {
                PinkFilterOverlay.PushStepAside();
                if (!PinkFilterOverlay.VeilSettled) StartTimer();
            }
        }

        /// <summary>The flat tint's veil needs the clock (it steps on Steam's tick, WPF PinkTintLayer.Update).</summary>
        internal static void WakeVeil() => StartTimer();

        private static void StartTimer()
        {
            if (_timer != null) return;
            _last = 0;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, Tick);
            _timer.Start();
        }

        private static void StopTimer()
        {
            if (_timer == null) return;
            _timer.Stop();
            _timer = null;
        }

        /// <summary>True while the Steam tick runs (the fog, or the flat tint's veil moving).</summary>
        internal static bool IsTicking => _timer != null;

        private static void Tick(object? sender, EventArgs e)
        {
            try
            {
                long now = Stopwatch.GetTimestamp();
                double dt = _last == 0 ? 0 : Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1);
                _last = now;
                if (On)
                {
                    _poolAge += dt;
                    if (ShowAlpha < 1) ShowAlpha = GentleVisuals.On ? Math.Min(1, ShowAlpha + dt / GentleVisuals.FadeSeconds) : 1;
                    if (_poolAge > 50) ReadPool();
                    ReadLook();
                    var canvases = SnapshotCanvases();
                    lock (Gate)
                    {
                        // The stage clock steps the stage every frame while it runs (WPF SteamLayer.Update); else here.
                        if (!StageClockRunning) SuperStageHost.Step();
                        T += dt;
                        StepVersion++;
                        foreach (var c in canvases) c.PublishFromUiTickLocked();
                    }
                    foreach (var w in PinkFilterOverlay.Shown) w.InvalidateSteam();
                    PinkFilterOverlay.InvalidateHostedSteam();
                    // WPF's 500 ms reconciler re-asks every tick: a hold that ended or a lapse moves the tint.
                    if (PinkFilterOverlay.IsShowing) PinkFilterOverlay.PushStepAside();
                }
                PinkFilterOverlay.StepVeil(dt);
                if (!On && PinkFilterOverlay.VeilSettled) StopTimer();
            }
            catch (Exception ex) { Log.Debug("Steam: tick failed: {E}", ex.Message); }
        }

        // ---- the stage clock (audit d5 A5: pool rest detection) ----
        // WPF steps the shared stage on every engine frame at the display's refresh (SteamLayer.Update and
        // WhirlpoolLayer.Update call SuperStageHost.Step, CompositorEngine.cs:248), and the stage smooths the cursor
        // speed 0.3 a step (SuperStageHost.cs:137), so how fast a stopped cursor reads as resting (the pool takes the
        // spot, the cursor stops wiping) follows the frame rate. The fog and the pool still repaint about 30 times a
        // second on their own ticks; only the step rides every frame of a Super surface's window.
        private static FrameClock? _stageClock;
        private static Visual? _stageOwner;
        private static long _lastStageFrame;

        /// <summary>The frame clock stepped the stage within the last 100 ms, so the 30 fps ticks leave the step to it.
        /// A window whose frames stop coming (closed, hidden, a headless run) hands the step straight back to them.</summary>
        internal static bool StageClockRunning => _stageClock != null && _lastStageFrame != 0
            && Stopwatch.GetElapsedTime(_lastStageFrame).TotalSeconds < 0.1;

        /// <summary>The every-frame stage clock exists (tests).</summary>
        internal static bool StageClockArmed => _stageClock != null;

        /// <summary>Start the every-frame stage step while the fog or the pool is up, stop it when both are gone. UI thread.</summary>
        internal static void SyncStageClock()
        {
            bool want = On || WhirlpoolOverlay.On;
            var owner = want ? StageClockOwner() : null;
            if (_stageClock != null && ReferenceEquals(owner, _stageOwner)) return;
            _stageClock?.Stop();
            _stageClock = null;
            _stageOwner = null;
            _lastStageFrame = 0;
            if (owner == null) return;   // nothing up, or no surface on screen yet: the 30 fps ticks step the stage
            _stageOwner = owner;
            _stageClock = new FrameClock(owner) { Interval = TimeSpan.Zero };
            _stageClock.Tick += (_, _) =>
            {
                try
                {
                    lock (Gate) SuperStageHost.Step();
                    _lastStageFrame = Stopwatch.GetTimestamp();
                }
                catch (Exception ex) { Log.Debug("Super stage: frame step failed: {E}", ex.Message); }
            };
            _stageClock.Start();
        }

        /// <summary>A window the fog or the pool draws in: its frames pace the stage step.</summary>
        private static Visual? StageClockOwner()
        {
            Visual? v = PinkFilterOverlay.Shown.Count > 0 ? PinkFilterOverlay.Shown[0]
                : PinkFilterOverlay.HostedShown.Count > 0 ? PinkFilterOverlay.HostedShown[0].Root
                : SpiralOverlay.PulseOwner;
            return v != null && TopLevel.GetTopLevel(v) != null ? v : null;
        }

        private static void ReadLook()
        {
            // WPF SteamLayer.cs:118 wears PinkTintLayer.LastLook: the colour the tint was last told to show
            // (hot pink until it first shows), never the setting read fresh.
            var (r, g, b) = PinkFilterOverlay.LastColor;
            // The painted strength: the Accessibility limit already applied (WPF PinkTintLayer.LastLook).
            Look = (r, g, b, PinkComfortLimit.Apply(PinkFilterOverlay.PaintedOpacity));
        }

        private static void ReadPool()
        {
            _poolAge = 0;
            try
            {
                var pool = CoreSettings.Current.SubliminalPool;
                Pool = pool == null
                    ? Array.Empty<string>()
                    : pool.Where(k => k.Value && k.Key.Length is > 0 and <= 16).Select(k => k.Key.ToLowerInvariant()).ToArray();
            }
            catch (Exception ex) { Log.Debug("Steam words: {E}", ex.Message); }
        }
    }

    /// <summary>One monitor's fog: fills a tint window and draws the shared stage's field for it.</summary>
    internal sealed class SteamCanvas : Control
    {
        private static readonly SKTypeface Face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;

        private sealed class FrameSlot
        {
            public SteamField? Field;
            public readonly SteamWords Words = new();
            public long DirtyEpoch;
            public long StepVersion = -1;
            public double T;
            public SKColor Colour;
            public double Strength;
            public string? Font;
            public bool SteamOn;
            /// <summary>The Gentle visuals fade-in of the whole layer, fog and words (WPF BaseLayer.VisibilityAlpha).</summary>
            public double ShowAlpha = 1;
            /// <summary>Two-tone (shop look, WPF SteamLayer.cs:123-137): this slot's own mix grid and colour ramp,
            /// filled on the UI tick, read by the render thread only after the slot is handed over.</summary>
            public bool TwoTone;
            public readonly FogMixField Mix = new();
            public (byte R, byte G, byte B)[]? Ramp;
        }

        private readonly PixelRect _px;
        private readonly string _fieldKey;
        private readonly double _scale;
        private volatile float _renderScale;
        private readonly SteamDraw _fog = new();
        private readonly SteamWords _words = new();
        private readonly SteamWordsDraw _wordsDraw = new();
        private readonly object _drawGate = new();
        private readonly object _snapGate = new();
        private readonly FrameSlot[] _slots = { new(), new(), new() };
        private int _writeIdx = 0, _readyIdx = 1, _renderIdx = 2;
        private long _dirtyEpoch;
        private long _readySeq;
        private long _renderSeq;
        private volatile bool _hasTickSnapshot;
        private long _drawnDirtyEpoch = -1;
        private long _drawnVersion = -1;
        private SKColor _drawnColour;
        private double _drawnStrength = -1;
        private bool _drawnTwoTone;
        private string[]? _poolSeen;
        private string? _fontName;
        private SKTypeface? _wordFace;

        /// <summary>This monitor's fog words (tests read the Afterglow line slot).</summary>
        internal SteamWords Words => _words;
        private double _lastT = -1;
        private bool _gone;

        /// <param name="px">The monitor in virtual-desktop device pixels (what the cursor is read in).</param>
        /// <param name="scale">Device pixels per DIP on that monitor.</param>
        public SteamCanvas(PixelRect px, double scale)
        {
            _px = px;
            _fieldKey = new System.Drawing.Rectangle(px.X, px.Y, px.Width, px.Height).ToString();
            _scale = scale > 0 ? scale : 1;
            _renderScale = (float)_scale;
            IsHitTestVisible = false;
        }

        /// <summary>--render-all only (RenderProof builds every view with no arguments): one
        /// 1280x720 monitor at scale 1. Internal, so no production caller ships the sample.</summary>
        internal SteamCanvas() : this(new PixelRect(0, 0, 1280, 720), 1) { }

        private void RefreshRenderScale()
        {
            var rs = TopLevel.GetTopLevel(this) is Window w && w.IsVisible && w.DesktopScaling > 0
                ? w.DesktopScaling
                : (TopLevel.GetTopLevel(this)?.RenderScaling is > 0 and var s ? s : _scale);
            _renderScale = (float)(rs > 0 ? rs : 1);
        }

        public override void Render(DrawingContext context)
        {
            RefreshRenderScale();
            context.Custom(new Op(this, new Rect(Bounds.Size)));
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            RefreshRenderScale();
            SteamOverlay.RegisterCanvas(this);
            if (SteamOverlay.On)
            {
                lock (SteamOverlay.Gate) PublishFromUiTickLocked();
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            SteamOverlay.UnregisterCanvas(this);
            _hasTickSnapshot = false;
            lock (_drawGate)
            {
                if (_gone) return;
                _gone = true;
                _drawnVersion = -1;
                _drawnDirtyEpoch = -1;
                _fog.Dispose();
                _wordsDraw.Dispose();
            }
        }

        internal void ResetTickSnapshot() => _hasTickSnapshot = false;

        /// <summary>UI thread (or tests): publishes one snapshot while caller holds <see cref="SteamOverlay.Gate"/>.</summary>
        internal void PublishFromUiTick()
        {
            lock (SteamOverlay.Gate) PublishFromUiTickLocked();
        }

        /// <summary>Caller holds <see cref="SteamOverlay.Gate"/>.</summary>
        internal void PublishFromUiTickLocked() => PublishLocked(fromTick: true);

        private void PublishLocked(bool fromTick)
        {
            if (fromTick) RefreshRenderScale();
            var rect = new System.Drawing.Rectangle(_px.X, _px.Y, _px.Width, _px.Height);
            SuperStageHost.NoteScreen(rect, _scale);
            var slot = _slots[_writeIdx];
            var stage = SuperStageHost.Stage;
            if (!stage.SteamOn)
            {
                slot.SteamOn = false;
                lock (_snapGate)
                {
                    (_writeIdx, _readyIdx) = (_readyIdx, _writeIdx);
                    _readySeq++;
                }
                if (fromTick) _hasTickSnapshot = true;
                return;
            }

            var field = stage.Field(_fieldKey, rect.X, rect.Y, rect.Width, rect.Height);
            var set = CoreSettings.Current;
            field.Heal = SteamOptions.HealRate(set.SteamFogReturn);
            field.Drift = SteamOptions.Drift(set.SteamDrift);
            double t = SteamOverlay.T;
            long stepVersion = SteamOverlay.StepVersion;
            var pool = SteamOverlay.Pool;
            var look = SteamOverlay.Look;
            double showAlpha = SteamOverlay.ShowAlpha;
            // WPF SteamLayer.Render: the fog at its own strength; the Gentle fade-in is the layer's alpha (below).
            double strength = PinkComfortLimit.FogStrength(SteamOptions.Strength(look.Opacity));
            // WPF SteamLayer.cs:122-137: the filter's own colour always (the shop sells no fog colours); the worn
            // Two-tone adds its second colour, moving through the fog on the mix's shared clock (still at motion Off,
            // half at Reduced and under Gentle visuals, whose level cap the motion level already carries). The worn
            // look comes from the account's worn looks (WornFog reads WornLooks, owned rows only).
            var worn = ConditioningControlPanel.Services.Prizes.WornFog.Shown((look.R, look.G, look.B));
            var colour = new SKColor(worn.Main.R, worn.Main.G, worn.Main.B);
            slot.TwoTone = worn.TwoTone;
            if (worn.TwoTone)
            {
                double aspect = rect.Width / (double)Math.Max(1, rect.Height);
                slot.Mix.Fill(48, Math.Clamp((int)Math.Round(48 / aspect), 12, 64), aspect,
                    ConditioningControlPanel.Services.Prizes.WornFog.MixTime(
                        ConditioningControlPanel.Services.Prizes.WornFog.MixSpeed(SuperStepAside.LevelProvider())));
                slot.Ramp = FogMix.Ramp(worn.Main, worn.Second);
            }

            if (slot.Field == null || slot.Field.W != field.W || slot.Field.H != field.H)
                slot.Field = new SteamField(rect.Width, rect.Height);
            Array.Copy(field.Fog, slot.Field.Fog, field.Fog.Length);
            Array.Copy(field.Mem, slot.Field.Mem, field.Mem.Length);
            Array.Copy(field.ShiftX, slot.Field.ShiftX, field.ShiftX.Length);
            Array.Copy(field.ShiftY, slot.Field.ShiftY, field.ShiftY.Length);
            if (field.Dirty)
            {
                _dirtyEpoch++;
                field.ClearDirty();
            }

            // Words step on the live field (WPF SteamLayer): Forget must clear the live wipe marks,
            // or the next snapshot copies them back and a place wiped once speaks every rest period.
            if (!ReferenceEquals(pool, _poolSeen)) { _poolSeen = pool; _words.SetPool(pool); }
            double dt = _lastT < 0 ? 0 : Math.Clamp(t - _lastT, 0, 0.1);
            _lastT = t;
            _words.Line = AfterglowLineOverlay.FogLine;
            bool stepDirty = slot.StepVersion != stepVersion || _dirtyEpoch != slot.DirtyEpoch || colour != slot.Colour || Math.Abs(strength - slot.Strength) > 1e-4;
            if (stepDirty || dt > 0) _words.Step(field, dt, GentleVisuals.On, set.SteamWordsInFog);

            slot.Words.CopyFrom(_words);
            slot.DirtyEpoch = _dirtyEpoch;
            slot.StepVersion = stepVersion;
            slot.T = t;
            slot.Colour = colour;
            slot.Strength = strength;
            slot.Font = set.SubliminalFont;
            slot.ShowAlpha = showAlpha;
            slot.SteamOn = true;

            lock (_snapGate)
            {
                (_writeIdx, _readyIdx) = (_readyIdx, _writeIdx);
                _readySeq++;
            }
            if (fromTick) _hasTickSnapshot = true;
        }

        /// <summary>Render thread. Swaps the latest published triple-buffer slot without touching
        /// <see cref="SteamOverlay.Gate"/> once live ticks are active.</summary>
        internal void Draw(SKCanvas canvas)
        {
            if (!_hasTickSnapshot)
            {
                lock (SteamOverlay.Gate) PublishLocked(fromTick: false);
            }

            FrameSlot slot;
            lock (_snapGate)
            {
                if (_readySeq != _renderSeq)
                {
                    (_renderIdx, _readyIdx) = (_readyIdx, _renderIdx);
                    _renderSeq = _readySeq;
                }
                slot = _slots[_renderIdx];
            }

            if (!slot.SteamOn || slot.Field == null) return;

            var rect = new System.Drawing.Rectangle(_px.X, _px.Y, _px.Width, _px.Height);
            bool rebuildFog = slot.StepVersion != _drawnVersion
                || slot.DirtyEpoch != _drawnDirtyEpoch
                || slot.Colour != _drawnColour
                || Math.Abs(slot.Strength - _drawnStrength) > 1e-4
                || slot.TwoTone != _drawnTwoTone
                || !_fog.HasCachedImage;

            lock (_drawGate)
            {
                if (_gone) return;
                var bounds = new SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom);

                if (slot.ShowAlpha <= 0) return;
                int saved = canvas.Save();
                // WPF CompositorEngine.DrawLayers (:516-522): a layer fading in under Gentle visuals draws through one
                // alpha layer, so the words rise with the fog and never pop in over it. At 1 there is no layer.
                if (slot.ShowAlpha < 1)
                {
                    using var fade = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(slot.ShowAlpha * 255)) };
                    canvas.SaveLayer(fade);
                }
                try
                {
                    canvas.Scale(1f / _renderScale);
                    canvas.Translate(-rect.X, -rect.Y);
                    if (rebuildFog)
                    {
                        _fog.Draw(canvas, bounds, slot.Field, slot.Colour, slot.Strength, Array.Empty<string>(), null, Face, slot.T,
                            slot.TwoTone ? slot.Mix : null, slot.TwoTone ? slot.Ramp : null);
                        _drawnVersion = slot.StepVersion;
                        _drawnDirtyEpoch = slot.DirtyEpoch;
                        _drawnColour = slot.Colour;
                        _drawnStrength = slot.Strength;
                        _drawnTwoTone = slot.TwoTone;
                    }
                    else
                    {
                        _fog.DrawCached(canvas, bounds);
                    }

                    if (_wordFace == null || !string.Equals(slot.Font, _fontName, StringComparison.Ordinal))
                        (_fontName, _wordFace) = (slot.Font, AfterglowLineDraw.FaceFor(slot.Font));
                    _wordsDraw.Draw(canvas, bounds, slot.Field, slot.Words, slot.Colour, _wordFace,
                        ConditioningControlPanel.Services.Looks.WornWordStyle.Current,
                        ConditioningControlPanel.Services.Looks.WornWordStyle.Motion);
                }
                finally { canvas.RestoreToCount(saved); }
            }
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly SteamCanvas _owner;
            public Op(SteamCanvas owner, Rect bounds) { _owner = owner; Bounds = bounds; }
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                try { _owner.Draw(leased.SkCanvas); }
                catch (Exception ex) { Log.Debug("Steam: draw failed: {E}", ex.Message); }
            }
        }
    }
}
