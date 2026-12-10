using System;
using System.Collections.Generic;
using File = System.IO.File;
using IOPath = System.IO.Path;
using ConditioningControlPanel.Services;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using ConditioningControlPanel.Avalonia.Helpers;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Descent;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// THE SPIRAL ROOM — the tab that replaced <c>SpiralMapWindow</c> (CONTRACT-FUSE-0816 §2.4,
    /// owner ruling 2026-08-16). Three states, one surface.
    ///
    /// <para>PORTED from ConditioningControlPanel/Views/Tabs/SpiralTabView.xaml.cs. Everything the
    /// original does to dodge the airspace problem is done here too, and for the same reason: a
    /// native web view is a child surface that paints over every framework element in the window,
    /// so the embed is CONSTRUCTED on entering the spiral state and dropped on the way out rather
    /// than merely hidden.</para>
    ///
    /// <para><b>What is real on this head:</b> the three states and the selection between them, the
    /// fog era's copy and its FX (the hero's pulse, the hairline's breath, the embers), the splash
    /// (its spiral geometry, spin, breath and marquee), the waiting room's ambience, the embed
    /// slab, the help chip and the 32px inset that keeps it alive over a browser.</para>
    ///
    /// <para><b>Where each WPF input comes from on this head</b> (none is a stub any more):</para>
    /// <list type="bullet">
    ///   <item><c>SpiralRoom.StateFor</c> (Core) reads the real settings and fuse. The withhold
    ///     reads the persisted migration gates through the shared <c>SpiralRoom.SpiralWithheldFor</c>,
    ///     with the live offer-in-hand input from <c>AccountSeed.Sync.HasLiveMigrationOffer</c>
    ///     (WPF DescentMigrationService.LiveOffer). Ceremony-open is retired on both heads.
    ///     The block comes from the shared DescentService.</item>
    ///   <item>The rig-only first-light reveal hands off on block arrival or its independent 12 s deadline.</item>
    ///   <item><c>SpiralEmbedView</c> carries the Core ready/state protocol over WebHost, reports a lost
    ///     browser process (<c>WebHost.BrowserProcessFailed</c>) and installs the page carrier at
    ///     document start (<c>WebHost.InjectCarrier</c>, with the after-navigation fallback).</item>
    ///   <item>Room SFX and the Windows motion cap are ported. <c>HelpPopover</c> is real on
    ///     this head and carries the shared Core topic.</item>
    /// </list>
    ///
    /// <para><b>Escape is never handled here.</b> The global panic key must reach its hook
    /// untouched; nothing in this tab looks at the keyboard at all.</para>
    /// </summary>
    public partial class SpiralTabView : UserControl
    {
        // ============================== the copy ==============================
        //
        // Every fog/waiting sentence is Core's DescentFuseCopy; only the splash line is this view's.

        /// <summary>The splash's one line, lower case to match the waiting room's register — the
        /// same voice saying the same kind of thing, one step earlier.</summary>
        private const string SplashCopy = "opening the spiral";

        // ============================== the fog era's FX ==============================
        //
        // Owner verdict on the live demo, 2026-08-16: "could use some FX, a bolder text, maybe some
        // little animation and flair." Everything below is opacity and transform ONLY — the two
        // glows are blurred once per text change into bitmaps (BakeGlows), because a live Effect under
        // the pulse or the breath re-runs its shader on every frame (P82 rule 3).

        /// <summary>The hero digits, at their own size. The "any moment now" phrase shares the
        /// TextBlock and gets <see cref="ImminentFontSize"/> instead: it is a sentence, not a
        /// readout, and at digit size it would wrap and stop being a hero at all.</summary>
        private const double HeroFontSize = 56;
        private const double ImminentFontSize = 30;

        /// <summary>The pulse's whole amplitude. Two percent is the ceiling the owner named.</summary>
        private const double PulseScale = 1.022;

        /// <summary>The glow's resting opacity, and the top of its one-shot flare.</summary>
        private const double GlowRest = 0.42;
        private const double GlowFlarePeak = 1.0;
        private const double GlowFlareSeconds = 0.95;

        private const double HairlineLo = 0.14;
        private const double HairlineHi = 0.46;
        private const double HairlineSeconds = 3.6;

        /// <summary>
        /// The embers, as fractions of the fog's own rectangle so they reflow with the window
        /// instead of clustering in a corner on a wide monitor. Curated rather than random: a seeded
        /// RNG would still be one more thing that can differ between two machines watching the same
        /// night, and nine specks is few enough to place by hand.
        ///
        /// <para>Tuple order: x fraction, y fraction, radius, the drift's period in seconds, and the
        /// peak opacity at the middle of that drift.</para>
        /// </summary>
        private static readonly (double Fx, double Fy, double R, double Seconds, double Peak)[] EmberSeeds =
        {
            (0.14, 0.86, 1.6, 19.0, 0.42),
            (0.27, 0.94, 2.4, 24.0, 0.30),
            (0.39, 0.80, 1.3, 16.5, 0.50),
            (0.52, 0.97, 2.0, 27.0, 0.26),
            (0.63, 0.84, 1.5, 21.0, 0.44),
            (0.74, 0.92, 2.6, 25.5, 0.24),
            (0.83, 0.78, 1.4, 17.5, 0.48),
            (0.91, 0.95, 1.9, 22.5, 0.32),
            (0.06, 0.90, 2.1, 28.0, 0.22),
        };

        /// <summary>The waiting panel's motes, in the little canvas's own coordinates rather than
        /// in fractions — that canvas has a fixed size, so there is nothing to reflow.</summary>
        private static readonly (double Fx, double Fy, double R, double Seconds, double Peak)[] MoteSeeds =
        {
            (0.12, 1.0, 1.5, 5.6, 0.50),
            (0.31, 1.0, 1.1, 7.4, 0.62),
            (0.50, 1.0, 1.8, 6.3, 0.38),
            (0.69, 1.0, 1.2, 8.1, 0.55),
            (0.88, 1.0, 1.5, 6.9, 0.44),
        };

        // ============================== the splash ==============================

        /// <summary>
        /// How long the splash will wait for an embed that has neither navigated nor failed before
        /// giving the browser its airspace anyway.
        ///
        /// <para><b>It exists so the splash cannot become the hang it was built to hide.</b> The
        /// embed is held invisible while it loads, and an engine that somehow never finishes (a
        /// wedged renderer, a runtime mid-update) would strand the spiral behind a spinning glyph
        /// with nothing on screen ever changing. On this deadline the room shows whatever the
        /// browser actually has, which is either the canvas or its own dark slab — and the slab at
        /// least tells the truth.</para>
        /// </summary>
        private static readonly TimeSpan SplashRevealDeadline = TimeSpan.FromSeconds(10);

        private const double SplashFadeSeconds = 0.4;

        /// <summary>WPF SpiralTabView.xaml.cs:57: how long the first light waits for a descent block
        /// before giving up and handing the room back quietly.</summary>
        private static readonly TimeSpan FirstLightBlockTimeout = TimeSpan.FromSeconds(12);

        // ============================== motion ==============================

        /// <summary>
        /// MotionFx's two gates, both real on this head. They are kept apart because the original
        /// distinguishes them: loops are ambient, the flare and the splash fade are transitions.
        ///
        /// <para>PROPERTIES, not the consts they replaced: MotionFx is a property on WPF too, and
        /// a field captured once would leave the ember loop running for the rest of the session
        /// after someone turned motion off mid-run.</para>
        ///
        /// <para>Env also applies WPF's Windows animation and Gentle Visuals caps.</para>
        /// </summary>
        private static bool AllowAmbientLoops => AmbientFxCanvas.Env.AllowAmbientLoops;

        private static bool AllowTransitions => AmbientFxCanvas.Env.AllowTransitions;

        // Test seams: headless has no browser engine, so the engine-path reveal is driven by faking both.
        internal static Func<bool> EngineAvailable = () => WebHost.IsAvailable;
        internal static Action<SpiralEmbedView> StartEmbed = e => e.Start();

        // ---- the parts ----
        private readonly Canvas _emberHost;
        private readonly StackPanel _fogCopy;
        private readonly Grid _fogHost;
        private readonly Grid _fogDigitsHost;
        private readonly TextBlock _fogDigits;
        private readonly Image _fogDigitsGlow;
        private readonly Rectangle _fogHairline;
        private readonly Grid _embedHost;
        private readonly Grid _spiralSplash;
        private readonly Ellipse _splashHalo;
        private readonly Path _splashGlyph;
        private readonly TextBlock _splashDot1, _splashDot2, _splashDot3;
        private readonly Border _waitingPanel;
        private readonly Image _waitingGlow;
        private readonly Canvas _waitingMotes;
        private readonly Button _btnSpiralHelp;
        private bool _helpAttached;

        private readonly DriftField _embers;
        private readonly DriftField _motes;

        // ---- clocks ----
        private SpiralFirstLightVisual? _visual;
        private BeatLoop? _fogFrames;
        private CancellationTokenSource? _fogFx;
        private CancellationTokenSource? _emberFx;
        private CancellationTokenSource? _splashFx;
        private CancellationTokenSource? _waitFx;
        private DispatcherTimer? _splashWatchdog;

        /// <summary>True while the splash owns the surface — set the instant the spiral era is
        /// painted, cleared when the embed is revealed, when it fails, or on leaving the tab.</summary>
        private bool _splashUp;
        // WPF spends these on paint, and rearms only on exit: visibility and OnTabShown both refresh.
        private bool _entrySfxSpent, _splashChimed;

        // The head resolves assets; Core owns the cue ladder and mix.
        internal Func<string, string> SoundResolver { get; set; } = ResolveRoomSound;

        private static string ResolveRoomSound(string name)
        {
            var relative = $"chaos/{name}.mp3";
            var path = CoreModArt.AudioOverridePath(relative) ??
                ContentLocator.Resolve(IOPath.Combine("Resources", "sounds", relative));
            return File.Exists(path) ? path : "";
        }

        private void PlayRoomSound(DescentRoomCue cue) => DescentRoomAudio.Play(
            cue, App.DescentCountdown?.AudioEnabled ?? true,
            CoreSettings.Current.MasterVolume, SoundResolver);

        /// <summary>The embed, for as long as this tab is the one on screen in the spiral state.</summary>
        private SpiralEmbedView? _embed;

        /// <summary>WPF _embedGaveUp: one failure per tab ENTRY. Cleared on the way out (Suspend),
        /// so the next entry earns a fresh attempt and a repaint in this one does not retry.</summary>
        private bool _embedGaveUp;

        private SpiralRoomState _state = SpiralRoomState.Waiting;
        internal SpiralRoomState RoomState => _state;   // test seam

        // ---- first light (WPF SpiralTabView.xaml.cs:188-192) ----
        private bool _firstLight;
        private bool _firstLightReduced;
        private double _firstLightElapsed;
        private bool _awaitingFirstBlock;
        private double _revealLastAt;
        private BeatLoop? _revealFrames;
        private DispatcherTimer? _blockWait;

        /// <summary>The fuse subscriptions are held only while the tab is on screen (P01).</summary>
        private DescentCountdownService? _wiredFuse;
        private DescentService? _wiredDescent;

        /// <summary>The phase the fog's pulse is keeping time to (WPF _pulsePhase); null = no loops.</summary>
        private DescentFusePhase? _pulsePhase;

        public SpiralTabView()
        {
            AvaloniaXamlLoader.Load(this);

            _fogHost = this.FindControl<Grid>("FogHost")!;
            _emberHost = this.FindControl<Canvas>("EmberHost")!;
            _fogCopy = this.FindControl<StackPanel>("FogCopy")!;
            _fogDigits = this.FindControl<TextBlock>("FogDigits")!;
            _fogDigitsGlow = this.FindControl<Image>("FogDigitsGlow")!;
            _fogHairline = this.FindControl<Rectangle>("FogHairline")!;
            _embedHost = this.FindControl<Grid>("EmbedHost")!;
            _spiralSplash = this.FindControl<Grid>("SpiralSplash")!;
            _splashHalo = this.FindControl<Ellipse>("SplashHalo")!;
            _splashGlyph = this.FindControl<Path>("SplashGlyph")!;
            _splashDot1 = this.FindControl<TextBlock>("SplashDot1")!;
            _splashDot2 = this.FindControl<TextBlock>("SplashDot2")!;
            _splashDot3 = this.FindControl<TextBlock>("SplashDot3")!;
            _waitingPanel = this.FindControl<Border>("WaitingPanel")!;
            _waitingGlow = this.FindControl<Image>("WaitingGlow")!;
            _waitingMotes = this.FindControl<Canvas>("WaitingMotes")!;
            _btnSpiralHelp = this.FindControl<Button>("BtnSpiralHelp")!;

            _fogDigitsHost = this.FindControl<Grid>("FogDigitsHost")!;

            this.FindControl<TextBlock>("FogEyebrow")!.Text = DescentFuseCopy.FogEyebrow;
            this.FindControl<TextBlock>("FogLine")!.Text = DescentFuseCopy.FogLine;
            this.FindControl<TextBlock>("FogTail")!.Text = DescentFuseCopy.FogTail;
            this.FindControl<TextBlock>("WaitingLine")!.Text = DescentFuseCopy.WaitingLine;
            this.FindControl<TextBlock>("SplashLine")!.Text = SplashCopy;

            _splashGlyph.Data = BuildSpiralGeometry();

            // The glows follow their text; baked only while attached, when Font.Mono has resolved.
            var waitingLine = this.FindControl<TextBlock>("WaitingLine")!;
            _fogDigits.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty || e.Property == TextBlock.FontSizeProperty) BakeGlows(fog: true);
            };
            waitingLine.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) BakeGlows(fog: false); };
            AttachedToVisualTree += (_, _) => { BakeGlows(fog: true); BakeGlows(fog: false); };

            _embers = new DriftField(_emberHost, EmberSeeds);
            _motes = new DriftField(_waitingMotes, MoteSeeds);

            // The embers are laid out in fractions of the fog's rectangle, so they follow the
            // window. WPF's SizeChanged is a Bounds change here.
            _emberHost.PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty) _embers.Reflow();
            };

            // WPF's Loaded/Unloaded pair. Detach is the window going away or this view being
            // re-parented, and it is also how --render-all disposes a view: every clock in this
            // file has to stop there or the next render inherits it.
            AttachedToVisualTree += (_, _) => Refresh();
            DetachedFromVisualTree += (_, _) => Suspend();

            // The tab system shows and hides rather than rebuilding, so this is the real entry and
            // exit hook — same shape as the WPF IsVisibleChanged. Leaving takes the browser with it.
            PropertyChanged += (_, e) =>
            {
                if (e.Property != IsVisibleProperty) return;
                if (IsVisible) { Refresh(); AnnounceEntry(); }
                else Suspend();
            };
        }

        /// <summary>
        /// The tab was navigated to. Called from <c>ShowTab("spiral")</c>, which can happen at any
        /// time and from anywhere (the rail entry, the fuse chip, the profile plate, the account
        /// menu, a first light), so the room is re-read from scratch rather than trusted from
        /// whenever this view was last painted.
        /// </summary>
        internal void OnTabShown()
        {
            // WPF SpiralTabView.xaml.cs:374-378: explicit navigation earns a retry, not another cue.
            _embedGaveUp = false;
            Refresh();
            AnnounceEntry();
        }

        // WPF SpiralTabView.xaml.cs:361-366 (DescentBarkWatcher.NotifySpiralOpened, BarkService.cs:481):
        // announce only once the entry resolves to the spiral. The bark rule owns the lifetime latch,
        // so a suppressed bark does not spend it here. Decoration: never throws, never blocks the entry.
        private void AnnounceEntry()
        {
            if (!IsVisible || _state != SpiralRoomState.Spiral) return;
            try
            {
                var block = App.Descent?.Current;
                Platform.BarkHead.Engine?.Raise("DescentFirstSpiralOpen", c => c
                    .Set("stage", (double)(block?.Stage?.N ?? 0))
                    .Set("banked_days", (double)(block?.Stage?.BankedDays ?? block?.DevotionDays ?? 0)));
            }
            catch (Exception ex) { Log.Debug("[Spiral] entry bark failed: {E}", ex.Message); }
        }

        /// <summary>WPF SpiralTabView.xaml.cs:247: subscribe to the block and fuse.</summary>
        private void Wire()
        {
            WireMigrationGate();
            if (!ReferenceEquals(_wiredDescent, App.Descent))
            {
                if (_wiredDescent != null) _wiredDescent.BlockChanged -= OnBlockChanged;
                _wiredDescent = App.Descent;
                if (_wiredDescent != null) _wiredDescent.BlockChanged += OnBlockChanged;
            }
            if (_wiredFuse != null || App.DescentCountdown is not { } fuse) return;
            _wiredFuse = fuse;
            fuse.PhaseChanged += OnPhaseChanged;
            fuse.Tick += OnFuseTick;
        }

        /// <summary>Unwire from the fuse that was wired, even if the static has been swapped since.</summary>
        private void Unwire()
        {
            UnwireMigrationGate();
            if (_wiredDescent != null) _wiredDescent.BlockChanged -= OnBlockChanged;
            _wiredDescent = null;
            if (_wiredFuse is not { } fuse) return;
            _wiredFuse = null;
            fuse.PhaseChanged -= OnPhaseChanged;
            fuse.Tick -= OnFuseTick;
        }

        // WPF SpiralTabView.xaml.cs:307-337. A null re-raise before arrival is not withdrawal.
        private void OnBlockChanged(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _wiredDescent) || !IsVisible) return;
            try
            {
                var block = _wiredDescent?.Current;
                if (_firstLight && _awaitingFirstBlock)
                {
                    if (block is null) return;
                    _awaitingFirstBlock = false;
                    StopBlockWait();
                    return;
                }
                if (_firstLight) return;
                if (_embed != null && block != null) _embed.PostState(block);
                Refresh();
            }
            catch (Exception ex) { Log.Debug("[Spiral] room block change: {E}", ex.Message); }
        }

        /// <summary>WPF OnPhaseChanged: repaint, then flare only if the room is still the fog.</summary>
        private void OnPhaseChanged(object? sender, DescentFusePhaseChangedEventArgs e)
        {
            if (!IsVisible) return;
            Refresh();
            if (_state == SpiralRoomState.Fog && !_firstLight) FlarePhaseChange();
        }

        /// <summary>WPF OnFuseTick: the hero digits, once a second, only in the fog.</summary>
        private void OnFuseTick(object? sender, TimeSpan remaining)
        {
            if (!IsVisible || _state != SpiralRoomState.Fog || _firstLight) return;
            ApplyReadout(DescentFuseCopy.TMinus(remaining), hero: true);
        }

        /// <summary>Park everything: no clocks, no browser, nothing holding a frame.</summary>
        private void Suspend()
        {
            Unwire();
            StopReveal();
            _firstLight = false;
            StopFogFrames();
            ApplyHelpChip(false);
            StopFogFx();
            HideSplash(fade: false);
            StopWaitingAmbience();
            TeardownEmbed();
            _entrySfxSpent = _splashChimed = false;
            _embedGaveUp = false;
        }

        // ============================== the state ==============================

        /// <summary>
        /// Read the world, ask <c>SpiralRoom</c>, paint the answer. The whole surface is computed
        /// from scratch every time so that arriving in any state lands on a correct, complete room
        /// rather than on the accumulated result of the transitions taken to get here.
        /// </summary>
        private void Refresh()
        {
            if (_firstLight) return;  // the reveal owns the surface until it hands back
            if (!IsVisible) return;   // a hidden tab paints nothing and holds no subscriptions
            Wire();
            try
            {
                var fuse = App.DescentCountdown;
                ApplyState(SpiralRoom.StateFor(
                    CoreSettings.Current,
                    fuse?.LastAnnouncedPhase ?? DescentFusePhase.Dark,
                    fuse?.IsArmed == true,
                    // WPF SpiralTabView.xaml.cs:419 and DescentMigrationService.cs:66,84-100.
                    spiralWithheld: SpiralRoom.SpiralWithheldFor(
                        CoreSettings.Current,
                        Platform.AccountSeed.Sync?.HasLiveMigrationOffer(CoreSettings.Current) == true,
                        false),
                    hasBlock: App.Descent?.Current != null));
            }
            catch (Exception ex)
            {
                Log.Debug("[Spiral] room refresh failed: {E}", ex.Message);
                // WPF: a predicate that threw lands on the state with the fewest promises.
                try { ApplyState(SpiralRoomState.Waiting); } catch { /* nothing left to do */ }
            }
        }

        internal void ApplyState(SpiralRoomState state)
        {
            _state = state;

            // THE "?" FOLLOWS THE STATE. It belongs to the two states that are a room you are being
            // asked to make sense of, and to neither of the two that are a ceremony: the fog says
            // nothing is clickable and means it, and the reveal is a one-shot the user should not be
            // able to interrupt with a help card.
            ApplyHelpChip(state != SpiralRoomState.Fog && !_firstLight);

            switch (state)
            {
                case SpiralRoomState.Fog:
                    // AIRSPACE: the browser must not exist while the fog is up.
                    TeardownEmbed();
                    _embedHost.IsVisible = false;
                    _waitingPanel.IsVisible = false;
                    StopWaitingAmbience();
                    HideSplash(fade: false);

                    _fogHost.IsVisible = true;
                    StartFogFrames();
                    _fogCopy.IsVisible = true;
                    ApplyFogReadout();
                    StartFogFx();
                    if (!_entrySfxSpent)
                    {
                        _entrySfxSpent = true;
                        PlayRoomSound(DescentRoomCue.FogEntry);
                    }
                    break;

                case SpiralRoomState.Spiral:
                    StopFogFx();
                    StopFogFrames();
                    _fogHost.IsVisible = false;
                    _fogCopy.IsVisible = false;

                    // A REPAINT IS NOT A RE-ENTRY. This state is re-applied on every block change,
                    // and the spiral era is exactly where those keep arriving — so once this entry
                    // has a browser, whatever state it reached (loading behind the splash, revealed,
                    // or handed to the waiting panel because it failed) is the state a repaint must
                    // leave alone. Without this, a routine sync would drop the splash back over a
                    // canvas that had already been revealed, with no watchdog left to lift it.
                    if (_embed != null) break;

                    // Same entry, embed already given up: the fallback stands until the next entry.
                    if (_embedGaveUp) { ShowWaitingUnderSpiral(); break; }

                    _waitingPanel.IsVisible = false;
                    StopWaitingAmbience();

                    if (EngineAvailable())
                    {
                        // AIRSPACE, one layer down. The slab is arranged either way, so the engine
                        // is handed a real rectangle and loads exactly as it would otherwise, but
                        // it cannot paint over the splash while it does.
                        // ponytail: WPF parked this at Visibility.Hidden — arranged but with no
                        // airspace — which has no clean twin over a NativeControlHost. IsVisible
                        // false is the nearest thing; a host with an engine should check that the
                        // page still loads while the splash is up.
                        _embedHost.IsVisible = false;
                        ShowSplash();
                        EnsureEmbed();
                        // Only if there is something to wait for: a build that threw has already
                        // handed the room to the waiting panel and stopped this watchdog once.
                        if (_embed is { HasFailed: false }) StartSplashWatchdog();
                    }
                    else
                    {
                        // NO ENGINE: no native surface to cover, so no splash. The embed fails
                        // synchronously in Start and hands the room to the waiting panel.
                        HideSplash(fade: false);
                        EnsureEmbed();
                        _embedHost.IsVisible = _embed is { HasFailed: false };
                    }
                    break;

                default:
                    StopFogFx();
                    StopFogFrames();
                    TeardownEmbed();
                    HideSplash(fade: false);
                    _fogHost.IsVisible = false;
                    _fogCopy.IsVisible = false;
                    _embedHost.IsVisible = false;
                    _waitingPanel.IsVisible = true;
                    StartWaitingAmbience();
                    break;
            }
        }

        /// <summary>
        /// Is the room actually SHOWING the spiral right now? The gate the first-open intro card
        /// stands on, and it is deliberately the painted state rather than "does a block exist":
        /// a card that explained banked days over a fog layer would be describing a map the user
        /// has not been given yet.
        /// </summary>
        internal bool IsShowingSpiral => _state == SpiralRoomState.Spiral && !_firstLight;

        /// <summary>
        /// THE FIRST LIGHT — the one-shot reveal the original plays inside this tab the moment the
        /// user's own ceremony commits (owner ruling 2026-08-16). Called by
        /// <c>DescentShowDirector</c> after it has brought the window forward and navigated here.
        ///
        /// <para>Port of WPF SpiralTabView.xaml.cs:758-858. It does not gate on the block: the intro
        /// plays over the wait, holds at the bloom until the block lands, and hands back to the
        /// ordinary selection on completion, on the twelve-second timeout, on a thrown frame or on
        /// leaving the tab (Suspend).</para>
        ///
        /// <para>WPF SpiralTabView.xaml.cs:790-800: the current block skips the wait; otherwise
        /// an independent dispatcher timer ends it even while the visual clock is parked.</para>
        /// </summary>
        internal void BeginFirstLight()
        {
            try
            {
                if (_firstLight) return;

                // AIRSPACE: whatever was on screen, the browser cannot be under a reveal - and
                // neither can the splash, the embers, the waiting panel or the "?".
                TeardownEmbed();
                _embedHost.IsVisible = false;
                _waitingPanel.IsVisible = false;
                _fogCopy.IsVisible = false;
                ApplyHelpChip(false);
                HideSplash(fade: false);
                StopFogFx();
                StopWaitingAmbience();
                StopFogFrames();

                var visual = EnsureVisual();
                _fogHost.IsVisible = true;

                // WPF SpiralTabView.xaml.cs:785 snapshots MotionFx.Level, including its OS and Gentle Visuals caps.
                _firstLightReduced = Platform.UiMotionPreference.ResolveLevel(
                    CoreSettings.Current.MotionLevel, Platform.UiMotionPreference.AnimationsEnabled,
                    CoreSettings.Current.GentleVisuals) != MotionLevel.Full;
                visual.Begin(_firstLightReduced);

                _firstLight = true;
                _firstLightElapsed = 0;
                _revealLastAt = 0;
                _awaitingFirstBlock = App.Descent?.Current is null;

                StopReveal();
                _revealFrames = new BeatLoop(visual, RevealFrame);
                _revealFrames.Start();
                if (_awaitingFirstBlock)
                {
                    _blockWait = new DispatcherTimer { Interval = FirstLightBlockTimeout };
                    _blockWait.Tick += OnBlockWaitElapsed;
                    _blockWait.Start();
                }

                Log.Information("[Spiral] first light opened in the room ({Motion}, block {State}).",
                    _firstLightReduced ? "reduced motion" : "full motion",
                    _awaitingFirstBlock ? "still in flight" : "already in hand");
            }
            catch (Exception ex)
            {
                Log.Debug("[Spiral] first light could not start: {E}", ex.Message);
                FinishFirstLight();
            }
        }

        /// <summary>WPF PaintFrame's first-light half: the intro runs freely
        /// up to the hand-off fade, which waits for the block; the deadline ends the wait.</summary>
        private void RevealFrame(double now)
        {
            if (!_firstLight || _visual == null) return;
            try
            {
                var dt = Math.Max(0, now - _revealLastAt);
                _revealLastAt = now;

                // THE HOLD at the hand-off fade. Clamped rather than WPF's "stop adding once past":
                // WPF steps every 20 ms, but a parked loop (minimised) resumes with one large dt
                // that would otherwise jump straight through the fade.
                var holdAt = SpiralFirstLightTimeline.HandoffStartSeconds(_firstLightReduced);
                _firstLightElapsed += dt;
                if (_awaitingFirstBlock) _firstLightElapsed = Math.Min(_firstLightElapsed, holdAt);

                _visual.SetFrame(_firstLightElapsed, now);

                if (SpiralFirstLightTimeline.IsComplete(_firstLightElapsed, _firstLightReduced))
                    FinishFirstLight();
            }
            catch (Exception ex)
            {
                Log.Debug("[Spiral] frame failed: {E}", ex.Message);
                FinishFirstLight();
            }
        }

        /// <summary>WPF FinishFirstLight: hand the room back to the ordinary selection. Idempotent.</summary>
        private void FinishFirstLight()
        {
            StopReveal();
            _awaitingFirstBlock = false;
            if (!_firstLight) return;
            _firstLight = false;
            _visual?.Begin(false);   // back to the fog era's posture for any later fog
            Refresh();
        }

        private void OnBlockWaitElapsed(object? sender, EventArgs e)
        {
            if (!_firstLight || !_awaitingFirstBlock) return;
            Log.Information("[Spiral] first light: no descent block within {Seconds}s - handing the room back quietly.",
                (int)FirstLightBlockTimeout.TotalSeconds);
            FinishFirstLight();
        }

        private void StopBlockWait()
        {
            if (_blockWait != null)
            {
                _blockWait.Stop();
                _blockWait.Tick -= OnBlockWaitElapsed;
                _blockWait = null;
            }
        }

        private void StopReveal()
        {
            StopBlockWait();
            _revealFrames?.Stop();
            _revealFrames = null;
        }

        private SpiralFirstLightVisual EnsureVisual()
        {
            if (_visual != null) return _visual;
            var accent = Color.FromRgb(0xFF, 0x69, 0xB4);
            if (this.TryFindResource("PinkColor", out var c) && c is Color color) accent = color;
            else if (this.TryFindResource("PinkBrush", out var b) && b is ISolidColorBrush brush) accent = brush.Color;
            _visual = new SpiralFirstLightVisual(accent);
            _fogHost.Children.Add(_visual);
            return _visual;
        }

        // The fog holds the Core reveal timeline before the first stroke, even under reduced
        // motion: snapping to a finished figure here would reveal a spiral still withheld by the fuse.
        private void StartFogFrames()
        {
            EnsureVisual();
            _visual!.Begin(false);
            if (!AllowAmbientLoops)
            {
                StopFogFrames();
                _visual.SetFrame(SpiralFirstLightTimeline.DrawStartSeconds, 0);
                return;
            }
            if (_fogFrames != null) return; // repaints must not restart the seeded field
            _fogFrames = new BeatLoop(_visual, t => _visual.SetFrame(SpiralFirstLightTimeline.DrawStartSeconds, t));
            _fogFrames.Start();
        }

        private void StopFogFrames()
        {
            _fogFrames?.Stop();
            _fogFrames = null;
        }

        // ============================== the "?" ==============================

        /// <summary>
        /// Show or hide the help chip, attaching its popover only when the room state exposes it.
        /// The attachment is deliberately lazy so a fog visit does not build a topic that cannot
        /// be opened. Hiding and detaching clear the attachment, which closes an
        /// open card and lets the next load build fresh localized content.
        /// </summary>
        private void ApplyHelpChip(bool show)
        {
            try
            {
                if (!show || !IsVisible)
                {
                    HelpPopover.Clear(_btnSpiralHelp);
                    _helpAttached = false;
                    _btnSpiralHelp.IsVisible = false;
                    return;
                }

                if (!_helpAttached)
                {
                    HelpPopover.Attach(_btnSpiralHelp, BuildDescentHelpContent());
                    _helpAttached = true;
                }

                _btnSpiralHelp.IsVisible = true;
            }
            catch (Exception ex) { Log.Debug("[Spiral] help chip: {E}", ex.Message); }
        }

        /// <summary>Build the shared topic at attach time so the current language is captured.</summary>
        private static HelpContent BuildDescentHelpContent() => new()
        {
            SectionId = "Descent",
            Icon = "◌",
            Title = Loc.Get("help_descent_title"),
            WhatItDoes = Loc.Get("help_descent_what"),
            Tips = new List<string>
            {
                Loc.Get("help_descent_tip_1"),
                Loc.Get("help_descent_tip_2"),
                Loc.Get("help_descent_tip_3"),
            },
            HowItWorks = Loc.Get("help_descent_how"),
        };

        // ============================== the fog readout ==============================

        /// <summary>
        /// The fog's readout: T-minus while the fuse is still burning, and a phrase once the instant
        /// has gone by without this account's ceremony having reached them. A countdown that ran out
        /// and kept showing 00:00 would read as broken; "any moment now" is what is actually true,
        /// because the server re-offers on every sync until a choice is taken.
        ///
        /// </summary>
        private void ApplyFogReadout()
        {
            var remaining = App.DescentCountdown?.Remaining;
            if (remaining is null || remaining.Value <= TimeSpan.Zero)
                ApplyReadout(DescentFuseCopy.FogImminent, hero: false);
            else
                ApplyReadout(DescentFuseCopy.TMinus(remaining.Value), hero: true);
        }

        /// <summary>
        /// Type the readout and size it for what it actually is.
        ///
        /// <para><b>The size is passed in, never sniffed off the string.</b> Both callers know which
        /// of the two things they are showing, and a "does it start with a digit" test would be one
        /// copy edit away from rendering a sentence at 56px bold — where it wraps, breaks the
        /// StackPanel's rhythm and stops looking like anything the app meant to draw.</para>
        ///
        /// <para>The blurred glow behind it follows both the text and the size by binding, so there
        /// is nothing to keep in step here.</para>
        /// </summary>
        private void ApplyReadout(string text, bool hero)
        {
            _fogDigits.Text = text;
            _fogDigits.FontSize = hero ? HeroFontSize : ImminentFontSize;
        }

        // ============================== the embed ==============================

        private void EnsureEmbed()
        {
            if (_embedGaveUp) { ShowWaitingUnderSpiral(); return; }
            if (_embed != null) return;
            if (!IsVisible) return;

            try
            {
                var embed = new SpiralEmbedView("map");
                _embed = embed;
                _embedHost.Children.Add(embed);
                embed.Navigated += (_, _) =>
                {
                    if (_embed != embed) return;
                    StopSplashWatchdog();
                    _embedHost.IsVisible = true;
                    HideSplash(fade: true);
                };
                embed.Failed += (_, reason) =>
                {
                    if (_embed != embed) return;
                    Log.Debug("[Spiral] room embed unavailable: {Reason}", reason);
                    _embedGaveUp = true;
                    TeardownEmbed();
                    ShowWaitingUnderSpiral();
                };
                // WPF SpiralTabView.xaml.cs:892: queue the accepted server block before boot.
                embed.PostState(App.Descent?.Current);
                StartEmbed(embed);
            }
            catch (Exception ex)
            {
                // Every failure ends on the waiting room — which is TODAY'S LIVE PATH, because the
                // canvas's ?mode=map route has not deployed yet. That is why the fallback is a room
                // rather than an apology.
                Log.Debug("[Spiral] room embed could not start: {E}", ex.Message);
                _embedGaveUp = true;
                TeardownEmbed();
                ShowWaitingUnderSpiral();
            }
        }

        /// <summary>The spiral state with no canvas in it. Deliberately NOT a state change: the
        /// gates still say "spiral", and the next entry retries.</summary>
        private void ShowWaitingUnderSpiral()
        {
            if (_state != SpiralRoomState.Spiral) return;
            StopSplashWatchdog();
            // No fade here, unlike the successful path: the splash is handing over to another
            // held-promise panel rather than to a finished spiral, and cross-fading one apology
            // into another just draws the eye to the swap.
            HideSplash(fade: false);
            _embedHost.IsVisible = false;
            _waitingPanel.IsVisible = true;
            StartWaitingAmbience();
        }

        private void TeardownEmbed()
        {
            StopSplashWatchdog();
            if (_embed == null) return;
            try
            {
                _embed.Dispose();
                _embedHost.Children.Remove(_embed);
            }
            catch (Exception ex) { Log.Debug("[Spiral] room embed teardown: {E}", ex.Message); }
            _embed = null;
        }

        private void StartSplashWatchdog()
        {
            StopSplashWatchdog();
            _splashWatchdog = new DispatcherTimer(DispatcherPriority.Normal)
            { Interval = SplashRevealDeadline };
            _splashWatchdog.Tick += OnSplashDeadline;
            _splashWatchdog.Start();
        }

        private void StopSplashWatchdog()
        {
            if (_splashWatchdog == null) return;
            try
            {
                _splashWatchdog.Stop();
                _splashWatchdog.Tick -= OnSplashDeadline;
            }
            catch (Exception ex) { Log.Debug("[Spiral] splash watchdog stop: {E}", ex.Message); }
            _splashWatchdog = null;
        }

        /// <summary>
        /// The embed said nothing inside the deadline. Reveal it anyway: whatever the browser has is
        /// more honest than a splash that has stopped meaning "loading" and started meaning "hung".
        ///
        /// <para>A successful navigation promotes the embed early; this deadline covers an engine
        /// that never reports a navigation outcome.</para>
        /// </summary>
        private void OnSplashDeadline(object? sender, EventArgs e)
        {
            StopSplashWatchdog();
            if (_state != SpiralRoomState.Spiral || _embed is null) return;

            Log.Information(
                "[Spiral] the embed said nothing within {Seconds}s - revealing it behind the splash anyway.",
                (int)SplashRevealDeadline.TotalSeconds);

            try
            {
                _embedHost.IsVisible = true;
                HideSplash(fade: true);
            }
            catch (Exception ex) { Log.Debug("[Spiral] splash deadline: {E}", ex.Message); }
        }

        // ============================== the fog era's FX ==============================

        /// <summary>
        /// Light the fog's own clocks: the hero's heartbeat, the hairline's breath, the embers.
        ///
        /// <para>Idempotent per PHASE like the original: a repaint that did not move the phase leaves
        /// the loops alone, so they do not jump back to the top of their cycles. A new phase restarts
        /// them at that phase's tempo (<see cref="SpiralRoom.FogPulseSecondsFor"/>); the embers
        /// keep their own token and run on, as in WPF.</para>
        /// </summary>
        private void StartFogFx()
        {
            var phase = App.DescentCountdown?.LastAnnouncedPhase ?? DescentFusePhase.Dark;
            if (_fogFx != null && _pulsePhase == phase) return;

            if (!AllowAmbientLoops)
            {
                StopFogFx();
                // Reduced motion gets the LOOK and none of the clocks: the layered glow, the
                // hairline and the bold digits are all still there, simply held still. The hero is
                // information; only its heartbeat is decoration.
                _fogDigitsGlow.Opacity = GlowRest;
                _fogHairline.Opacity = HairlineHi;
                return;
            }

            // A new phase restarts only the pulse and the hairline; the embers keep their own clock
            // and run on across phases, as WPF's idempotent _embers.Start() does.
            Cancel(ref _fogFx);
            _fogDigitsHost.RenderTransform = null;
            _emberHost.IsVisible = true;
            _emberFx ??= new CancellationTokenSource();
            _embers.Start(_emberFx.Token);   // idempotent; a running field is left running

            _pulsePhase = phase;
            _fogFx = new CancellationTokenSource();
            var token = _fogFx.Token;

            Breathe(_fogHairline, OpacityProperty, HairlineLo, HairlineHi, HairlineSeconds, token);

            // Half a breath in, half a breath out, on the host's whole RenderTransform.
            //
            // Both scales ride one animation so they cannot drift apart. It targets the HOST, not
            // a transform - see Pulse for why, and for why the XAML declares no transform at all.
            Pulse(_fogDigitsHost, SpiralRoom.FogPulseSecondsFor(phase), PulseScale, token);
        }

        /// <summary>
        /// Kill every fog clock and park the parts at rest. The explicit resting values are what the
        /// original's <c>BeginAnimation(…, null)</c> calls were for: without them the last animated
        /// value sticks, and a tab left mid-breath comes back very slightly too large forever.
        /// </summary>
        private void StopFogFx()
        {
            try
            {
                Cancel(ref _fogFx);
                Cancel(ref _emberFx);
                _pulsePhase = null;

                _fogDigitsHost.RenderTransform = null;
                _fogDigitsGlow.Opacity = GlowRest;
                _fogHairline.Opacity = HairlineHi;

                _embers.Stop();
                _emberHost.IsVisible = false;
            }
            catch (Exception ex) { Log.Debug("[Spiral] fog fx stop: {E}", ex.Message); }
        }

        /// <summary>
        /// THE PHASE FLARE — one glow swell when the countdown crosses into a nearer phase, and the
        /// only moment in the fog era that is an event rather than a loop.
        ///
        /// <para>It is the blurred duplicate's OPACITY that swells, not the blur radius and not the
        /// digits' size: the effect underneath it is set once and never animated, and the letters
        /// themselves never move, so a glance away and back does not find the readout a different
        /// shape.</para>
        ///
        /// <para>Its one caller is <see cref="OnPhaseChanged"/>.</para>
        /// </summary>
        private void FlarePhaseChange()
        {
            try
            {
                if (!AllowTransitions) return;

                // The end value is the XAML's resting 0.42, so the property is handed back at rest
                // whether or not the ramp is allowed to fill — the original used FillBehavior.Stop
                // for exactly this.
                var flare = new Animation
                {
                    Duration = TimeSpan.FromSeconds(GlowFlareSeconds),
                    Easing = new SineEaseInOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(OpacityProperty, GlowRest) } },
                        new KeyFrame { Cue = new Cue(0.22d), Setters = { new Setter(OpacityProperty, GlowFlarePeak) } },
                        new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(OpacityProperty, GlowRest) } },
                    },
                };
                _ = flare.RunAsync(_fogDigitsGlow, _fogFx?.Token ?? CancellationToken.None);
            }
            catch (Exception ex) { Log.Debug("[Spiral] phase flare: {E}", ex.Message); }
        }

        // ============================== the splash ==============================

        /// <summary>
        /// Raise the splash over the spiral era and start its clocks. Called every time the spiral
        /// state is painted with an engine behind it, so leaving the tab and coming back gets a
        /// fresh splash rather than the faded-out remains of the last one — which is why the opacity
        /// is reset here and not only on the way down.
        /// </summary>
        private void ShowSplash()
        {
            try
            {
                _splashUp = true;
                Cancel(ref _splashFx);
                _spiralSplash.Opacity = 1;
                _spiralSplash.IsVisible = true;

                if (!_splashChimed)
                {
                    _splashChimed = true;
                    PlayRoomSound(DescentRoomCue.SplashOpen);
                }

                if (!AllowAmbientLoops)
                {
                    // Held still, not hidden: somebody who turned motion off still has to be able to
                    // tell that something is happening, and the line plus the glyph say so.
                    _splashGlyph.RenderTransform = null;
                    _splashHalo.Opacity = 0.16;
                    _splashGlyph.Opacity = 0.92;
                    _splashDot1.Opacity = _splashDot2.Opacity = _splashDot3.Opacity = 0.6;
                    return;
                }

                _splashFx = new CancellationTokenSource();
                var token = _splashFx.Token;

                // One turn every 4.6s, about the glyph's own centre (Avalonia's default origin;
                // WPF SpiralTabView.xaml:148 RenderTransformOrigin 0.5,0.5; spin at .xaml.cs:1151).
                var spin = new RotateTransform();
                _splashGlyph.RenderTransform = spin;
                Loop(_splashGlyph, t => spin.Angle = 360 * (t % 4.6) / 4.6, token);

                Breathe(_splashHalo, OpacityProperty, 0.08, 0.30, 2.2, token);
                Breathe(_splashGlyph, OpacityProperty, 0.58, 0.96, 1.7, token);

                // The ellipsis, one dot at a time. Same clock, three offsets - a marquee rather than
                // three independent loops that would drift out of order within a minute.
                BeginDot(_splashDot1, 0.00, token);
                BeginDot(_splashDot2, 0.42, token);
                BeginDot(_splashDot3, 0.84, token);
            }
            catch (Exception ex) { Log.Debug("[Spiral] splash up: {E}", ex.Message); }
        }

        /// <summary>WPF SpiralTabView.xaml.cs:1168-1184: BeginTime offset, then 0.15 -> 0.95 at 34% -> 0.15,
        /// each key SineEase InOut, forever, at AmbientFrameRate 30.</summary>
        private static void BeginDot(Visual dot, double offsetSeconds, CancellationToken token)
        {
            const double cycle = 1.45;
            (double, double)[] keys = { (0, 0.15), (cycle * 0.34, 0.95), (cycle, 0.15) };
            Loop(dot, t =>
            {
                if (t >= offsetSeconds) dot.Opacity = BeatLoop.Keys((t - offsetSeconds) % cycle, keys, sine: true);
            }, token);
        }

        /// <summary>
        /// Take the splash down — faded when it is handing over to a finished spiral, instantly when
        /// it is handing over to the waiting panel or leaving the tab. Idempotent, and safe to call
        /// on a splash that was never up.
        /// </summary>
        private void HideSplash(bool fade)
        {
            try
            {
                if (!_splashUp && !_spiralSplash.IsVisible) return;
                _splashUp = false;

                Cancel(ref _splashFx);
                _splashGlyph.RenderTransform = null;

                if (!fade || !AllowTransitions)
                {
                    _spiralSplash.Opacity = 1;   // the resting value, for the next time it is raised
                    _spiralSplash.IsVisible = false;
                    return;
                }

                _splashFx = new CancellationTokenSource();
                var token = _splashFx.Token;
                var fadeOut = new Animation
                {
                    Duration = TimeSpan.FromSeconds(SplashFadeSeconds),
                    Easing = new QuadraticEaseOut(),
                    FillMode = FillMode.Forward,
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0d), Setters = { new Setter(OpacityProperty, 1d) } },
                        new KeyFrame { Cue = new Cue(1d), Setters = { new Setter(OpacityProperty, 0d) } },
                    },
                };
                CollapseAfterFade(fadeOut, token);
            }
            catch (Exception ex) { Log.Debug("[Spiral] splash down: {E}", ex.Message); }
        }

        /// <summary>
        /// WPF's <c>Completed</c> handler on the fade. Awaited rather than continued, so the tail
        /// resumes on the UI thread that started it — every line of it touches the tree.
        /// </summary>
        private async void CollapseAfterFade(Animation fadeOut, CancellationToken token)
        {
            try { await fadeOut.RunAsync(_spiralSplash, token); }
            catch (Exception ex) { Log.Debug("[Spiral] splash fade: {E}", ex.Message); return; }

            // A re-entry can raise the splash again inside these 400ms; if it did, _splashUp is
            // true again and this stale completion must not collapse the new one.
            if (_splashUp || token.IsCancellationRequested) return;
            try
            {
                _spiralSplash.Opacity = 1;
                _spiralSplash.IsVisible = false;
            }
            catch { /* the window went away under a 400ms fade */ }
        }

        /// <summary>
        /// The splash's glyph: an archimedean spiral, three turns, drawn as one open polyline. A
        /// StreamGeometry rather than a path string for the same reason the rail chip's clock is —
        /// the shape is arithmetic, and arithmetic is easier to re-tune than a mini-language. It is
        /// immutable once closed, which is what WPF's Freeze() bought.
        /// </summary>
        private static Geometry BuildSpiralGeometry()
        {
            const double turns = 3.0;
            const int steps = 200;
            const double maxRadius = 38;
            var centre = new Point(40, 40);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(centre, isFilled: false);
                for (int i = 1; i <= steps; i++)
                {
                    double t = i / (double)steps;
                    double angle = t * turns * 2 * Math.PI;
                    double radius = t * maxRadius;
                    ctx.LineTo(new Point(centre.X + radius * Math.Cos(angle),
                                         centre.Y + radius * Math.Sin(angle)));
                }
                ctx.EndFigure(false);
            }
            return geo;
        }

        // ============================== the waiting room's ambience ==============================

        /// <summary>
        /// Give the held promise a pulse. The line breathes and a few motes drift up behind it,
        /// because a panel that says "the spiral is finding you" and then sits perfectly still reads
        /// as a panel that stopped looking — which is the exact impression this whole pass exists to
        /// remove.
        /// </summary>
        private void StartWaitingAmbience()
        {
            try
            {
                StopWaitingAmbience();

                if (!AllowAmbientLoops)
                {
                    _waitingGlow.Opacity = 0.5;
                    return;
                }

                _waitFx = new CancellationTokenSource();
                var token = _waitFx.Token;
                Breathe(_waitingGlow, OpacityProperty, 0.18, 0.70, 3.1, token);
                _motes.Start(token);
            }
            catch (Exception ex) { Log.Debug("[Spiral] waiting ambience: {E}", ex.Message); }
        }

        private void StopWaitingAmbience()
        {
            try
            {
                Cancel(ref _waitFx);
                _waitingGlow.Opacity = 0.5;
                _motes.Stop();
            }
            catch (Exception ex) { Log.Debug("[Spiral] waiting ambience stop: {E}", ex.Message); }
        }

        /// <summary>Blur radii 16 (digits, WPF FogDigitsGlow) and 9 (waiting line), baked once per text change.</summary>
        private const double FogGlowBlur = 16, WaitingGlowBlur = 9;
        private static readonly IBrush FuseGold = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x52));

        private void BakeGlows(bool fog)
        {
            if (VisualRoot == null) return;
            try
            {
                var (source, image, blur) = fog
                    ? (_fogDigits, _fogDigitsGlow, FogGlowBlur)
                    : (this.FindControl<TextBlock>("WaitingLine")!, _waitingGlow, WaitingGlowBlur);
                double pad = blur * 2;
                GlowBake.Swap(image, GlowBake.Text(source, FuseGold, new BlurEffect { Radius = blur }, pad), pad);
            }
            catch (Exception ex) { Log.Debug("[Spiral] glow bake: {E}", ex.Message); }
        }

        // ============================== the loop helpers ==============================

        /// <summary>
        /// <c>MotionFx.GlowBreath</c> in Avalonia's terms: <paramref name="halfCycleSeconds"/> is
        /// the time from <paramref name="min"/> to <paramref name="max"/>, and Alternate does what
        /// WPF's AutoReverse did — which is why the number is HALF the breath, exactly as it is in
        /// the original's call sites.
        /// </summary>
        private static void Breathe(Visual target, AvaloniaProperty property,
                                    double min, double max, double halfCycleSeconds,
                                    CancellationToken token)
            => Loop(target, t => target.SetValue(property, min + (max - min) * BeatLoop.Breath(t, halfCycleSeconds)), token);

        /// <summary>An endless loop on the window's 30 fps beat (WPF AmbientFrameRate 30, :102), parked
        /// while hidden or minimised, and stopped by the clock group's token (P82 rule 2).</summary>
        private static void Loop(Visual owner, Action<double> step, CancellationToken token)
        {
            var loop = new BeatLoop(owner, step);
            loop.Start();
            token.Register(loop.Stop);
        }

        /// <summary>
        /// THE ONE TRANSFORM RULE ON THIS HEAD, learned the hard way and worth writing down.
        ///
        /// <para>WPF called <c>BeginAnimation</c> ON the named transform. Avalonia's animator for a
        /// transform property does the finding itself: it takes the CONTROL, and if that control has
        /// no <c>RenderTransform</c> it installs a group holding one of each and animates the child
        /// whose type owns the property. So every transform animation here targets the control and
        /// leaves <c>RenderTransform</c> unset in the XAML - handing it the transform object throws
        /// (a Transform is not a Visual), and animating <c>RenderTransform</c> itself needs an
        /// animator nothing registers by default.</para>
        ///
        /// <para>The resting state is <c>RenderTransform = null</c>, which is what the stop paths
        /// set: the animator's own group goes with it.</para>
        /// </summary>
        private static void Pulse(Visual target, double halfCycleSeconds, double scale,
                                  CancellationToken token)
        {
            // WPF :1033-1042: 1.0 -> scale, AutoReverse, SineEase InOut, both axes on one clock.
            var s = new ScaleTransform();
            target.RenderTransform = s;
            Loop(target, t => s.ScaleX = s.ScaleY = 1 + (scale - 1) * BeatLoop.Breath(t, halfCycleSeconds), token);
        }

        /// <summary>Cancel and clear one clock group. The resting values are the caller's job.</summary>
        private static void Cancel(ref CancellationTokenSource? cts)
        {
            var live = cts;
            cts = null;
            if (live == null) return;
            try { live.Cancel(); live.Dispose(); }
            catch { /* a token source disposed under a teardown race */ }
        }

        // ============================== the drift field ==============================

        /// <summary>
        /// A handful of specks drifting up through a Canvas, built once and started/stopped with the
        /// state that owns them. Used twice: the fog's embers (which reflow with the window) and the
        /// waiting panel's motes (which do not, because that canvas has a fixed size).
        ///
        /// <para><b>Transform and opacity only, and one clock per speck.</b> Nothing here touches
        /// Canvas.Top with an animation — that is a layout property, and animating layout is how the
        /// app has burned a frame budget before. The specks are POSITIONED by Canvas.Left/Top once
        /// per size change and MOVED by a TranslateTransform.</para>
        ///
        /// <para><b>It parks empty.</b> Stop() cancels every clock and drops the specks to zero
        /// opacity, so a collapsed field costs a few brushes and nothing else.</para>
        /// </summary>
        private sealed class DriftField
        {
            /// <summary>The fuse's gold, and never the mod accent — same law as every other fuse
            /// surface. Immutable, which is what WPF's Freeze() bought.</summary>
            private static readonly IBrush Gold = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x52));

            /// <summary>How far a speck travels in one cycle. Fixed device-independent pixels rather
            /// than a fraction of the host, so a resize repositions the field without having to
            /// rebuild every clock in it.</summary>
            private const double RiseDistance = 190;

            private readonly Canvas _host;
            private readonly (double Fx, double Fy, double R, double Seconds, double Peak)[] _seeds;
            private readonly List<Ellipse> _dots = new();
            private bool _running;

            /// <param name="seeds">Positions are FRACTIONS of the host's size, which is what lets
            /// the same field serve a full-bleed canvas that follows the window and a fixed 216px
            /// one inside a Border.</param>
            internal DriftField(Canvas host,
                                (double Fx, double Fy, double R, double Seconds, double Peak)[] seeds)
            {
                _host = host;
                _seeds = seeds;

                foreach (var seed in _seeds)
                {
                    var dot = new Ellipse
                    {
                        Width = seed.R * 2,
                        Height = seed.R * 2,
                        Fill = Gold,
                        Opacity = 0,
                        IsHitTestVisible = false,
                    };
                    _dots.Add(dot);
                    _host.Children.Add(dot);
                }

                Reflow();
            }

            /// <summary>Re-seat every speck for the host's current size. Cheap: property sets only,
            /// and the running clocks are on the transforms, so nothing is interrupted.</summary>
            internal void Reflow()
            {
                try
                {
                    double w = _host.Bounds.Width;
                    double h = _host.Bounds.Height;
                    if (w <= 0 || h <= 0)
                    {
                        // Before the first layout pass. An authored size is the fallback (the
                        // waiting panel's canvas has one); the fog's does not, and it gets a real
                        // size from the Bounds hook the moment it is arranged.
                        w = double.IsNaN(_host.Width) ? 0 : _host.Width;
                        h = double.IsNaN(_host.Height) ? 0 : _host.Height;
                        if (w <= 0 || h <= 0) return;
                    }

                    for (int i = 0; i < _dots.Count; i++)
                    {
                        Canvas.SetLeft(_dots[i], _seeds[i].Fx * w - _seeds[i].R);
                        Canvas.SetTop(_dots[i], _seeds[i].Fy * h - _seeds[i].R);
                    }
                }
                catch { /* a canvas mid-teardown is not worth a log line */ }
            }

            /// <summary>Start every speck's drift. Idempotent — a second call while running leaves
            /// the existing clocks alone rather than restarting the whole field in lockstep, which
            /// is the one thing that would make nine hand-placed specks look like a machine.</summary>
            internal void Start(CancellationToken token)
            {
                if (_running) return;
                _running = true;

                Reflow();

                // WPF SpiralTabView.xaml.cs:1407-1438: per speck a linear rise 0 -> -RiseDistance and a
                // fade 0 -> Peak at 42% -> 0 (each key SineEase InOut), both forever from a BeginTime of
                // i/n of its own cycle (so the field never breathes as one animal). One beat drives
                // every speck (WPF ran them at 20 fps; the shared beat is 30).
                var moves = new TranslateTransform[_dots.Count];
                var fades = new (double, double)[_dots.Count][];
                for (int i = 0; i < _dots.Count; i++)
                {
                    _dots[i].RenderTransform = moves[i] = new TranslateTransform();
                    fades[i] = new[] { (0d, 0d), (_seeds[i].Seconds * 0.42, _seeds[i].Peak), (_seeds[i].Seconds, 0d) };
                }
                Loop(_host, t =>
                {
                    for (int i = 0; i < _dots.Count; i++)
                    {
                        var seed = _seeds[i];
                        double off = seed.Seconds * (i / (double)Math.Max(1, _dots.Count));
                        if (t < off) continue;
                        double p = (t - off) % seed.Seconds;
                        moves[i].Y = -RiseDistance * p / seed.Seconds;
                        _dots[i].Opacity = BeatLoop.Keys(p, fades[i], sine: true);
                    }
                }, token);
            }

            /// <summary>Park the field invisible. The clocks themselves are cancelled by the token
            /// the owner passed to <see cref="Start"/>; this is the resting state behind them.</summary>
            internal void Stop()
            {
                _running = false;
                foreach (var dot in _dots)
                {
                    try
                    {
                        dot.RenderTransform = null;
                        dot.Opacity = 0;
                    }
                    catch { /* teardown race */ }
                }
            }
        }
    }
}
