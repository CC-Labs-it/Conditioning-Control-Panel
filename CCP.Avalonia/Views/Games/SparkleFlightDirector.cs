using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>A window that shows a wallet the stars can fly to (the launcher, the panel).</summary>
    internal interface ISparkleFlightHost
    {
        Window Window { get; }
        /// <summary>The panel the flight layer is added to, over the window's content.</summary>
        Panel? FlightPanel { get; }
        /// <summary>The wallet's star: where gains land and spends leave. Null = nowhere to land (Lockdown's veil).</summary>
        Control? WalletStar { get; }
        /// <summary>The element that earned it, when the window knows; null = the window's bottom middle.</summary>
        Control? OriginFor(SparkleSource source);
        /// <summary>Show <paramref name="value"/> and hold it against balance refreshes.</summary>
        void HoldCount(int value);
        /// <summary>Drop the hold: the readout goes back to the balance (at once when <paramref name="snap"/>).</summary>
        void ReleaseCount(bool snap = false);
        /// <summary>The wallet star kicks; <paramref name="settle"/> is the last, bigger one.</summary>
        void Kick(bool settle);
    }

    /// <summary>
    /// WPF Services/Prizes/SparkleFlightDirector.cs: turns a <see cref="SparklesLedger.Changed"/> into stars. A gain flies
    /// from the spot to the wallet of the window in front (the launcher when it is in front, else the panel), the number
    /// counting as they land, soft bells climbing and a chord on the last; a spend sends stars out of the wallet. Nothing
    /// flies for a sign-out or the first fill of an empty wallet. Motion Off: the number changes and one bell plays.
    /// BANK ON RETURN: a gain made while no wallet window is in front is owed (<see cref="SparkleOwedBook"/>) and flies
    /// as one flight when the launcher or the panel next comes to the front. PANIC: <see cref="Stop"/> ends a flight and
    /// its sounds at once, the number snaps to the balance and nothing stays owed.
    /// </summary>
    internal static partial class SparkleFlightDirector
    {
        /// <summary>Pure: may this change fly at all?</summary>
        internal static bool ShouldFly(SparkleChange c)
            => c.Amount != 0 && c.Source != SparkleSource.Reset &&
               (c.Source == SparkleSource.Discovery || !c.IsGain || c.Before != 0);

        /// <summary>A beat after the window comes to the front before owed stars leave (its own show settles).</summary>
        internal const int ReturnDelayMs = 650;

        private static readonly List<ISparkleFlightHost> Hosts = new();
        private static readonly Dictionary<ISparkleFlightHost, SparkleFlightLayer> Layers = new();
        private static readonly SparkleOwedBook Owed = new();
        private static readonly Random Dice = new();
        private static bool _listening;
        private static int _flightId;
        private static ISparkleFlightHost? _live;
        private static int? _liveTo;
        private static DispatcherTimer? _watchdog;
        private static ISparkleFlightHost? _returnHost;
        private static DispatcherTimer? _returnTimer;

        private static MotionLevel Level => AmbientFxCanvas.Env.Level;

        public static void Register(ISparkleFlightHost host)
        {
            if (!_listening) { SparklesLedger.Changed += OnChanged; _listening = true; }
            if (Hosts.Contains(host)) return;
            Hosts.Add(host);
            host.Window.Deactivated += (_, _) =>
            {
                if (ReferenceEquals(_live, host)) Abort();
                if (ReferenceEquals(_returnHost, host)) CancelReturn(keep: null);
            };
            host.Window.Activated += (_, _) => Guard(() => OnReturn(host));
        }

        public static void Unregister(ISparkleFlightHost host)
        {
            if (ReferenceEquals(_live, host)) Abort();
            if (ReferenceEquals(_returnHost, host)) CancelReturn(keep: null);
            Hosts.Remove(host);
            if (Layers.Remove(host, out var layer)) layer.Clear();
        }

        /// <summary>The live layer over a host's window (tests and shots).</summary>
        internal static SparkleFlightLayer? LayerOf(Window w) => Layers.FirstOrDefault(p => ReferenceEquals(p.Key.Window, w)).Value;

        /// <summary>A flight is showing, or will show on return, the credit that left the wallet at
        /// <paramref name="balance"/>: the panel's "+N" badge stays quiet (the flight wins).</summary>
        internal static bool Covers(int balance)
            => (_live != null && _liveTo == balance) || (Owed.Owed > 0 && Owed.Balance == balance && Level != MotionLevel.Off);

        /// <summary>WPF SparkleFlightDirector.OwedTo (:89): Sparkles still to fly to <paramref name="settings"/>'s wallet
        /// (none under Off motion, where nothing flies), so a count-up can stop where the stars start.</summary>
        internal static int OwedTo(AppSettings? settings)
            => settings == null || Level == MotionLevel.Off ? 0 : Owed.OwedTo(settings, settings.SkillPoints);

        /// <summary>PANIC (PanicSurfaces "sparkle-flight"): stars and bells stop now, the number snaps to the balance,
        /// and nothing owed flies afterwards.</summary>
        internal static void Stop()
        {
            SparkleSfx.StopAll();
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Stop); return; }
            Owed.Clear();
            StopSheet();
            CancelReturn(keep: null, snap: true);
            Abort(snap: true);
            foreach (var layer in Layers.Values) layer.Clear();   // the last landing's ring and motes too
        }

        private static void OnChanged(object? sender, SparkleChange change)
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnChanged(sender, change)); return; }
            Guard(() => Present(sender, change));
        }

        private static void Guard(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Debug("Sparkle flight: {E}", ex.Message); Abort(); }
        }

        private static void Present(object? sender, SparkleChange change)
        {
            if (sender == null || !ReferenceEquals(sender, CoreSettings.Current)) return;
            var shown = ShouldFly(change) && Show(sender, change);
            Owed.Note(sender, change, shown);
        }

        /// <summary>Plays the change in the wallet window in front. False = none was in front.</summary>
        private static bool Show(object owner, SparkleChange change)
        {
            // The focused window first (the launcher may be owned by the panel, so both can count as in front).
            var host = Hosts.FirstOrDefault(h => InFront(h) && h.Window.IsActive) ?? Hosts.FirstOrDefault(InFront);
            if (host == null) return false;
            if (ShowUnderSheet(owner, host, change)) return true;
            Abort();
            CancelReturn(keep: host);
            if (!change.IsGain) { FlySpend(host, change.Amount); return true; }
            // Stars still owed from before ride along with this one.
            var from = Owed.Take(owner, change.Before) is { } owed ? owed.From : change.Before;
            FlyGain(host, from, change.Balance, host.OriginFor(change.Source));
            return true;
        }

        /// <summary>Hook for the counter sheet (SparkleFlightDirector.Sheet.cs); without it nothing is under a sheet.</summary>
        static partial void ShowUnderSheetCore(object owner, ISparkleFlightHost host, SparkleChange change, ref bool handled);
        static partial void StopSheetCore();

        private static bool ShowUnderSheet(object owner, ISparkleFlightHost host, SparkleChange change)
        {
            bool handled = false;
            ShowUnderSheetCore(owner, host, change, ref handled);
            return handled;
        }

        private static void StopSheet() => StopSheetCore();

        /// <summary>The launcher or the panel came to the front: hold the number where the owed stars start, and fly
        /// them after a beat.</summary>
        private static void OnReturn(ISparkleFlightHost host)
        {
            var s = CoreSettings.Current;
            if (s == null || _live != null) return;
            var owed = Owed.OwedTo(s, s.SkillPoints);
            if (owed <= 0) return;
            if (Level == MotionLevel.Off) { Owed.Clear(); host.ReleaseCount(snap: true); return; }
            CancelReturn(keep: host);
            _returnHost = host;
            host.HoldCount(s.SkillPoints - owed);
            if (_returnTimer == null)
            {
                _returnTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReturnDelayMs) };
                _returnTimer.Tick += (_, _) => Guard(FlyOwed);
            }
            _returnTimer.Stop();
            _returnTimer.Start();
        }

        /// <summary>The return beat is over (tests call it at once).</summary>
        internal static void FlyOwed()
        {
            _returnTimer?.Stop();
            var host = _returnHost;
            _returnHost = null;
            if (host == null) return;
            var s = CoreSettings.Current;
            // Not in front any more, or nowhere to land (Lockdown's veil): the stars stay owed.
            if (s == null || !Hosts.Contains(host) || !InFront(host) || host.FlightPanel == null
                || host.WalletStar is not { IsEffectivelyVisible: true } star || star.Bounds.Width <= 0)
            {
                host.ReleaseCount();
                return;
            }
            if (Owed.Take(s, s.SkillPoints) is not { } owed) { host.ReleaseCount(); return; }
            Abort();
            FlyGain(host, owed.From, owed.To, origin: null);
        }

        private static void CancelReturn(ISparkleFlightHost? keep, bool snap = false)
        {
            _returnTimer?.Stop();
            var host = _returnHost;
            _returnHost = null;
            if (host != null && !ReferenceEquals(host, keep)) host.ReleaseCount(snap);
        }

        private static void FlyGain(ISparkleFlightHost host, int before, int balance, Control? origin)
        {
            var count = SparkleFlightPlan.StarCount(balance - before, Level);
            if (count == 0 || host.FlightPanel is not { } panel || host.WalletStar is not { } star
                || !TryCenter(star, LayerFor(host, panel), out var wallet))
            {
                host.ReleaseCount();
                SparkleSfx.Bell(3);
                return;
            }
            var layer = LayerFor(host, panel);
            var from = TryCenter(origin, layer, out var spot) ? spot : BottomMiddle(layer, panel);
            var paths = SparkleFlightPlan.Gain(from.X, from.Y, wallet.X, wallet.Y, count, Dice);
            var id = Begin(host, balance);
            var landed = 0;
            var lastTick = double.NegativeInfinity;
            host.HoldCount(before);
            SparkleSfx.Air(up: true);
            layer.Fly(paths, _ =>
            {
                if (id != _flightId) return;
                landed++;
                host.HoldCount(SparkleFlightPlan.CountAt(before, balance, landed, count));
                if (landed >= count)
                {
                    layer.Ping(wallet, big: true);
                    host.Kick(settle: true);
                    SparkleSfx.Chord();
                    Finish();
                    return;
                }
                host.Kick(settle: false);
                if (landed % 2 == 1) layer.Ping(wallet, big: false);
                var now = Environment.TickCount64;
                if (now - lastTick >= SparkleFlightPlan.TickGapMs) { lastTick = now; SparkleSfx.Bell(SparkleFlightPlan.BellFor((double)landed / count)); }
            });
        }

        private static void FlySpend(ISparkleFlightHost host, int amount)
        {
            var count = SparkleFlightPlan.StarCount(amount, Level);
            if (count == 0 || host.FlightPanel is not { } panel || host.WalletStar is not { } star
                || !TryCenter(star, LayerFor(host, panel), out var wallet))
            {
                SparkleSfx.Bell(3);
                return;
            }
            var layer = LayerFor(host, panel);
            var bottom = BottomMiddle(layer, panel);
            // The number goes down at once (the buy already happened); the stars leave after it.
            host.ReleaseCount();
            host.Kick(settle: false);
            var paths = SparkleFlightPlan.Spend(wallet.X, wallet.Y, bottom.X, bottom.Y, count, Dice);
            var id = Begin(host, balance: null);
            var gone = 0;
            var lastTick = double.NegativeInfinity;
            SparkleSfx.Air(up: false);
            layer.Fly(paths, i =>
            {
                if (id != _flightId) return;
                if (++gone >= count) { Finish(); return; }
                var now = Environment.TickCount64;
                if (now - lastTick >= SparkleFlightPlan.TickGapMs) { lastTick = now; SparkleSfx.Bell(SparkleFlightPlan.BellFor(1 - (double)i / count)); }
            });
        }

        private static int Begin(ISparkleFlightHost host, int? balance)
        {
            _live = host;
            _liveTo = balance;
            _watchdog ??= NewWatchdog();
            _watchdog.Stop();
            _watchdog.Start();
            return ++_flightId;
        }

        private static DispatcherTimer NewWatchdog()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SparkleFlightPlan.WatchdogMs) };
            t.Tick += (_, _) => Abort();
            return t;
        }

        private static Point BottomMiddle(Control layer, Control panel)
        {
            var w = layer.Bounds.Width > 0 ? layer.Bounds.Width : panel.Bounds.Width;
            var h = layer.Bounds.Height > 0 ? layer.Bounds.Height : panel.Bounds.Height;
            return new Point(w / 2, h - 48);
        }

        /// <summary>The window is on screen and it, or a window it owns, has the focus.</summary>
        private static bool InFront(ISparkleFlightHost h)
        {
            var w = h.Window;
            if (!w.IsVisible || w.WindowState == WindowState.Minimized) return false;
            return w.IsActive || w.OwnedWindows.Any(o => o.IsActive);
        }

        private static SparkleFlightLayer LayerFor(ISparkleFlightHost host, Panel panel)
        {
            if (Layers.TryGetValue(host, out var layer) && ReferenceEquals(layer.Parent, panel)) return layer;
            layer = new SparkleFlightLayer { ZIndex = 9999 };
            if (panel is Grid grid)
            {
                Grid.SetRowSpan(layer, Math.Max(1, grid.RowDefinitions.Count));
                Grid.SetColumnSpan(layer, Math.Max(1, grid.ColumnDefinitions.Count));
            }
            panel.Children.Add(layer);
            layer.Measure(panel.Bounds.Size);
            layer.Arrange(new Rect(panel.Bounds.Size));
            Layers[host] = layer;
            return layer;
        }

        private static bool TryCenter(Control? el, Visual to, out Point center)
        {
            center = default;
            try
            {
                if (el == null || !el.IsEffectivelyVisible || el.Bounds.Width <= 0) return false;
                if (el.TranslatePoint(new Point(el.Bounds.Width / 2, el.Bounds.Height / 2), to) is not { } p) return false;
                center = p;
                return !double.IsNaN(p.X) && !double.IsNaN(p.Y);
            }
            catch { return false; }
        }

        /// <summary>The last star is home: the readout goes back to the truth.</summary>
        private static void Finish()
        {
            _watchdog?.Stop();
            var host = _live;
            (_live, _liveTo) = (null, null);
            host?.ReleaseCount();
        }

        /// <summary>Ends a live flight now. The number is put right; the stars just go.</summary>
        private static void Abort(bool snap = false)
        {
            _flightId++;
            AbortSheetCore();
            _watchdog?.Stop();
            var host = _live;
            (_live, _liveTo) = (null, null);
            if (host == null) return;
            if (Layers.TryGetValue(host, out var layer)) layer.Clear();
            host.ReleaseCount(snap);
        }

        static partial void AbortSheetCore();
    }
}
