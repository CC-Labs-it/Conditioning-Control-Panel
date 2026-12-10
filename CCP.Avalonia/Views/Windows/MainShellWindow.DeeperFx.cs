// PORTED-IN-PART from ConditioningControlPanel/MainWindow/MainWindow.DeeperFx.cs (207 lines).
//
// The hero loop is live: the Deeper header's wave glyph drifts. WPF ran two DoubleAnimations with
// AutoReverse + RepeatBehavior.Forever on one TranslateTransform; here one BeatLoop on the window's
// 30 fps beat writes both axes on the same SineEase InOut curve (lag fix, P82). The amplitudes and the deliberately
// mismatched half-periods are verbatim (3.0dip over 11.5s, 2.0dip over 15.5s), so the path still
// never repeats on a beat the eye can find and the glyph reads as floating, not as a pendulum.
//
// Start and pause are driven by SwitchTabFx: arriving at "deeper" runs it, leaving pauses it where it
// is, as WPF's paused clocks hold it. That replaces WPF's OnDeeperTabVisibilityChanged.
//
// WPF's gates are kept: MotionFx.AllowAmbientLoops (AmbientFxCanvas.Env) and DeeperFxOnScreen
// (active, not minimised; Activated/Deactivated/WindowState re-evaluate it). Deviation: WPF's
// DeeperGlyphFrameRate = 10 becomes the shared 30 fps beat - a separate 10 fps gate would land on
// frames the 30 fps beat skips and make the window compose more often, not less.
// OnDeeperRowHover (the 2px library-row lift) is driven by DeeperTabView's row enter/leave.

using System;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>Drift amplitudes in DIPs, verbatim from WPF. Small on purpose: the glyph sits
        /// next to a title, and anything the eye can measure against that baseline reads as a
        /// wobble.</summary>
        private const double DeeperGlyphDriftY = 3.0;
        private const double DeeperGlyphDriftX = 2.0;

        /// <summary>Half-periods; 23s and 31s round trips, mismatched so the path does not repeat
        /// on an obvious beat.</summary>
        private const double DeeperRowLiftPx = 2.0;
        private const int DeeperRowLiftMs = 150;
        private const double DeeperGlyphDriftYSeconds = 11.5;
        private const double DeeperGlyphDriftXSeconds = 15.5;

        private bool _deeperFxInitialized;
        private TranslateTransform? _deeperGlyphDrift;
        private global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop? _deeperGlyphClock;
        private double _deeperGlyphT;   // the drift's place in seconds, kept across a pause

        /// <summary>True while the wave glyph drifts (tests).</summary>
        internal bool DeeperGlyphDrifting => _deeperGlyphClock?.IsRunning == true;

        /// <summary>
        /// Resolves the glyph and gives it the transform the drift animates. Once, on the first
        /// arrival at the tab - called from EnsureTabFx.
        /// </summary>
        private void EnsureDeeperFx()
        {
            if (_deeperFxInitialized) return;
            _deeperFxInitialized = true;
            try
            {
                // WPF InitializeDeeperFx: park the drift while the window is inactive or minimised.
                Activated += OnDeeperFxWindowStateish;
                Deactivated += OnDeeperFxWindowStateish;
                PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) OnDeeperFxWindowStateish(null, EventArgs.Empty); };

                // FindControl, not the generated field: DeeperTabView loads with
                // AvaloniaXamlLoader.Load, so DeeperWaveGlyph is null on it despite compiling.
                var glyph = Named<Tabs.DeeperTabView>("DeeperTab")
                    ?.FindControl<Control>("DeeperWaveGlyph");
                if (glyph == null) return;

                if (glyph.RenderTransform is TranslateTransform existing) _deeperGlyphDrift = existing;
                else if (glyph.RenderTransform == null)
                {
                    _deeperGlyphDrift = new TranslateTransform();
                    glyph.RenderTransform = _deeperGlyphDrift;
                }
                // else: an authored transform. Never clobbered - the glyph simply does not drift.
            }
            catch (Exception ex) { Log.Warning(ex, "EnsureDeeperFx failed"); }
        }

        /// <summary>
        /// Runs the drift while the Deeper tab is the one showing. Called from SwitchTabFx with the
        /// incoming tab key: leaving the tab pauses it where it is, ambient motion switched off
        /// parks it flat.
        /// </summary>
        private void ApplyDeeperGlyphDrift(string tab)
        {
            try
            {
                // WPF DeeperFx.cs:97-99: with ambient loops off the drift stops and the glyph goes home.
                if (_deeperGlyphDrift == null
                    || !global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowAmbientLoops)
                { StopDeeperGlyphDrift(); return; }
                if (!string.Equals(tab, "deeper", StringComparison.OrdinalIgnoreCase)
                    || !IsActive || WindowState == WindowState.Minimized)
                {
                    // WPF DeeperFx.cs:101-111 (DeeperFxOnScreen: active, not minimised, the tab visible) pauses the
                    // clocks where they are and resumes them from there: the glyph neither snaps home nor jumps on return.
                    PauseDeeperGlyphDrift();
                    return;
                }
                if (_deeperGlyphClock != null) return;    // already drifting

                // WPF :141-147 (-A -> A, AutoReverse, SineEase InOut) on the 30 fps beat. RunAsync on the
                // TranslateTransform threw (P82), so the drift used to be inert.
                var drift = _deeperGlyphDrift!;
                var resumeAt = _deeperGlyphT;
                _deeperGlyphClock = new global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop(this, t =>
                {
                    var at = _deeperGlyphT = resumeAt + t;
                    drift.Y = DeeperGlyphDriftY * (2 * global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Breath(at, DeeperGlyphDriftYSeconds) - 1);
                    drift.X = DeeperGlyphDriftX * (2 * global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Breath(at, DeeperGlyphDriftXSeconds) - 1);
                });
                _deeperGlyphClock.Start();
            }
            catch (Exception ex) { Log.Debug("ApplyDeeperGlyphDrift: {E}", ex.Message); }
        }

        private void OnDeeperFxWindowStateish(object? sender, EventArgs e) => ApplyDeeperGlyphDrift(CurrentTab ?? "");

        /// <summary>WPF row hover lift: a 2px rise, not a scale (full-width rows in a ScrollViewer
        /// would clip a scale). Interaction motion: eased at every level but Off, which snaps.</summary>
        internal void OnDeeperRowHover(Control? row, bool on)
        {
            if (row == null) return;
            try
            {
                if (row.RenderTransform is not TranslateTransform slide)
                {
                    if (row.RenderTransform != null) return;   // an authored transform is never clobbered
                    row.RenderTransform = slide = new TranslateTransform();
                }
                slide.Transitions = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowTransitions
                    ? new Transitions { new DoubleTransition { Property = TranslateTransform.YProperty,
                        Duration = TimeSpan.FromMilliseconds(DeeperRowLiftMs), Easing = new QuadraticEaseOut() } }
                    : null;
                slide.Y = on ? -DeeperRowLiftPx : 0;
            }
            catch (Exception ex) { Log.Debug("OnDeeperRowHover: {E}", ex.Message); }
        }

        /// <summary>Holds the glyph where it is and keeps the drift's place for the resume.</summary>
        private void PauseDeeperGlyphDrift()
        {
            var clock = _deeperGlyphClock;
            if (clock == null) return;
            _deeperGlyphClock = null;
            try { clock.Stop(); }
            catch (Exception ex) { Log.Debug("PauseDeeperGlyphDrift: {E}", ex.Message); }
        }

        private void StopDeeperGlyphDrift()
        {
            var clock = _deeperGlyphClock;
            _deeperGlyphClock = null;
            _deeperGlyphT = 0;
            try
            {
                clock?.Stop();
                // A stopped loop leaves the property wherever it stopped: back to the baseline.
                if (_deeperGlyphDrift != null) { _deeperGlyphDrift.X = 0; _deeperGlyphDrift.Y = 0; }
            }
            catch (Exception ex) { Log.Debug("StopDeeperGlyphDrift: {E}", ex.Message); }
        }
    }
}
