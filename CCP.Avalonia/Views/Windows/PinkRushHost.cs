// PORTED from ConditioningControlPanel/Services/Progression/SkillTreeService.cs (#region Pink Rush, Start :866,
// Stop :895) and MainWindow.Enhancements.cs OnPinkRushStarted/OnPinkRushEnded (:2121, :2186). The rules
// (roll, window, 3x) are Core PinkRushRules; this owns the two timers, the wash and the popup.
// Lockdown: WPF refuses nothing here (the popup is a dismissable toast, not a door).

using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    internal static class PinkRushHost
    {
        /// <summary>Clock and roll seams: tests step them (P08).</summary>
        internal static Func<DateTime> Now = () => DateTime.Now;
        internal static Func<double> Roll = Random.Shared.NextDouble;
        /// <summary>The screen wash; tests count it to prove the Perk effects gate.</summary>
        internal static Action Wash = WashScreens;

        private static DispatcherTimer? _check;
        private static DispatcherTimer? _expiry;

        /// <summary>The open popup, if any (WPF MainWindow._pinkRushPopup).</summary>
        internal static PinkRushPopup? Popup { get; private set; }

        internal static bool IsChecking => _check?.IsEnabled == true;

        /// <summary>WPF SkillTreeService.Start, called by StartEngine: arm the check when the skill is owned.</summary>
        internal static void Start()
        {
            SkillTreeEngineStart.Apply(CoreSettings.Current, Now(), DateTime.UtcNow);
            CoreSettings.Save();
            Arm();
        }

        internal static void Arm()
        {
            if (!SkillTreeRules.HasSkill(CoreSettings.Current, PinkRushRules.SkillId)) return;
            if (_check is null)
            {
                _check = new DispatcherTimer { Interval = PinkRushRules.CheckInterval };
                _check.Tick += (_, _) => CheckTick();
            }
            _check.Start();
        }

        /// <summary>WPF PinkRushCheckTimer_Tick.</summary>
        internal static void CheckTick()
        {
            if (PinkRushRules.ShouldStart(CoreSettings.Current, Roll())) Begin();
        }

        /// <summary>WPF StartPinkRush + OnPinkRushStarted.</summary>
        internal static void Begin()
        {
            var s = CoreSettings.Current;
            PinkRushRules.Begin(s, Now());
            if (_expiry is null)
            {
                _expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _expiry.Tick += (_, _) => ExpiryTick();
            }
            _expiry.Start();
            Raise(Started, "started");   // WPF SkillTreeService.cs:255, heard first by the bark (BarkService.cs:814)
            Log.Information("Pink Rush activated! 60 seconds of 3x XP");

            // Perk effects Off (WPF 7.2.3 296207d57) drops the wash; the 3x still pays.
            if (PerkEffectsRules.ShowsVisuals(s.PerkEffects)) Wash();
            ClosePopup();
            // Perk-announcement opt-out: only the popup goes; the 3x and the wash stay (WPF :2160).
            if (s.SuppressPerkNotifications)
            {
                Log.Information("Pink Rush activated! Popup suppressed by SuppressPerkNotifications.");
                return;
            }
            Popup = new PinkRushPopup(s.PinkRushEndTime!.Value);
            Popup.Closed += (sender, _) => { if (ReferenceEquals(sender, Popup)) Popup = null; };
            Popup.Show();
        }

        /// <summary>WPF PinkRushTimer_Tick.</summary>
        internal static void ExpiryTick()
        {
            if (PinkRushRules.IsDue(CoreSettings.Current, Now())) End();
        }

        /// <summary>WPF EndPinkRush + OnPinkRushEnded: the 3x stops and the popup closes.</summary>
        internal static void End()
        {
            PinkRushRules.Clear(CoreSettings.Current);
            _expiry?.Stop();
            Raise(Ended, "ended");   // WPF SkillTreeService.cs:279 (BarkService.cs:816), before the popup closes
            ClosePopup();
            Log.Information("Pink Rush ended");
        }

        /// <summary>WPF SkillTreeService.PinkRushStarted / PinkRushEnded. Ended also fires from the engine-stop
        /// <see cref="Stop"/>, as WPF's EndPinkRush does.</summary>
        internal static event Action? Started, Ended;

        private static void Raise(Action? handler, string what)
        {
            try { handler?.Invoke(); }
            catch (Exception ex) { Log.Debug("Pink Rush {What} handler threw: {E}", what, ex.Message); }
        }

        /// <summary>WPF SkillTreeService.Stop, called on every engine stop (so panic and exit too).</summary>
        internal static void Stop()
        {
            _check?.Stop();
            _expiry?.Stop();
            if (CoreSettings.Current.PinkRushActive) End();
            else ClosePopup();
        }

        private static void ClosePopup()
        {
            var p = Popup;
            Popup = null;
            try { p?.Close(); } catch { /* already closing */ }
        }

        internal const double WashPeakOpacity = 0.6;

        /// <summary>The wash's timing: with the switch off it appears at its peak in one frame and fades out over
        /// 500 ms (unchanged); under Gentle Visuals it starts at 0 and rises over the switch's rise time
        /// (<see cref="ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(int, bool)"/>) before the same
        /// fade-out (B32, review G3).</summary>
        internal static (double StartOpacity, int RiseMs, int FadeMs) WashPlan(bool gentle)
            => gentle ? (0, ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(0, true), 500) : (WashPeakOpacity, 0, 500);

        /// <summary>WPF's half-second pink wash (FF1493 at alpha 100, window opacity 0.6 -> 0 over 500 ms).
        /// Only where a click-through tint can reach the screen, as PinkFilterOverlay refuses otherwise.</summary>
        private static void WashScreens()
        {
            try
            {
                var host = MainShellWindow.Current;
                if (host is null || !PinkFilterOverlay.CanShowTint(host)) return;
                var plan = WashPlan(ConditioningControlPanel.Services.Safety.GentleVisuals.On);
                foreach (var screen in ScreenList.Enumerate(host))
                {
                    var w = new TintOverlayWindow { Opacity = plan.StartOpacity };
                    w.SetTint(0xFF, 0x14, 0x93, 100 / 255.0);
                    if (!X11Overlay.SetClickThrough(w, true) || !X11Overlay.SetOverrideRedirect(w, screen.Bounds)) { w.Close(); return; }
                    w.PlaceOn(screen);   // geometry only after override-redirect, as X11Overlay.SetOverrideRedirect requires
                    w.Show();
                    void FadeOut()
                    {
                        w.Transitions = new Transitions
                        {
                            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(plan.FadeMs) }
                        };
                        w.Opacity = 0;
                        DispatcherTimer.RunOnce(() => { try { w.Close(); } catch { } }, TimeSpan.FromMilliseconds(plan.FadeMs));
                    }
                    if (plan.RiseMs <= 0) { FadeOut(); continue; }
                    // B32: under Gentle Visuals the wash rises from nothing over the switch's rise time first.
                    w.Transitions = new Transitions
                    {
                        new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(plan.RiseMs) }
                    };
                    w.Opacity = WashPeakOpacity;
                    DispatcherTimer.RunOnce(() => { try { FadeOut(); } catch { } }, TimeSpan.FromMilliseconds(plan.RiseMs));
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Pink Rush flash effect failed: {Error}", ex.Message);
            }
        }
    }
}
