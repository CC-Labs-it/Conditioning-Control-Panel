using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// The Sparkles flight under the counter sheet (WPF SparkleFlightDirector PageFliesOver, PageLanded, PageStars): the
    /// sheet's page flies its stars to the wallet chip (init.walletAt) and hands the host their whole paths
    /// (<c>wallet-stars</c>, CONTRACT "Sheet additions"); the host draws the same paths in its flight layer above the bar,
    /// so the part over the page and the last leg over the bar read as one motion, and the chip counts as its copies
    /// land (a gain) or leave (a spend). A ledger change under the sheet waits <see cref="PendingMs"/> for the page's
    /// stars, then the number just goes there. Display only: the readout is held and released, never written.
    /// </summary>
    internal static partial class SparkleFlightDirector
    {
        /// <summary>True while the counter sheet is down over that window (set by <see cref="PrizeSheetHost"/>).</summary>
        internal static Func<Window, bool>? PageFliesOver { get; set; }

        /// <summary>How long a ledger change under the sheet waits for the page's stars.</summary>
        internal const int PendingMs = 1800;

        private static (ISparkleFlightHost Host, int From, int To, bool Out)? _pageGain;
        private sealed record SheetLive(ISparkleFlightHost Host, int From, int To, bool Out);
        private static SheetLive? _sheet;
        private static DispatcherTimer? _pendingTimer;

        static partial void ShowUnderSheetCore(object owner, ISparkleFlightHost host, SparkleChange change, ref bool handled)
        {
            if (_sheet is { } live && ReferenceEquals(live.Host, host) && live.Out == !change.IsGain && PageFliesOver?.Invoke(host.Window) == true)
            {
                // The page's flight started before its ledger change landed: it counts between the ledger's numbers.
                _sheet = live with { From = change.Before, To = change.Balance };
                _liveTo = change.Balance;
                handled = true;
                return;
            }
            if (PageFliesOver?.Invoke(host.Window) != true) return;
            Abort();
            CancelReturn(keep: host);
            var start = change.IsGain && Owed.Take(owner, change.Before) is { } o ? o.From : change.Before;
            _pageGain = (host, start, change.Balance, !change.IsGain);
            host.HoldCount(start);
            StartPending();
            handled = true;
        }

        static partial void StopSheetCore()
        {
            _pendingTimer?.Stop();
            if (_pageGain is { } pg) { _pageGain = null; pg.Host.ReleaseCount(snap: true); }
        }

        static partial void AbortSheetCore() => _sheet = null;

        private static void StartPending()
        {
            if (_pendingTimer == null)
            {
                _pendingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PendingMs) };
                _pendingTimer.Tick += (_, _) => PendingOver();
            }
            _pendingTimer.Stop();
            _pendingTimer.Start();
        }

        /// <summary>No page stars came for a change under the sheet: the number goes to the truth (tests call it).</summary>
        internal static void PendingOver()
        {
            _pendingTimer?.Stop();
            if (_pageGain is { } g && _sheet == null) { _pageGain = null; g.Host.ReleaseCount(); }
        }

        /// <summary>The page says its stars reached (or left) the wallet of <paramref name="window"/>: <paramref name="k"/>
        /// of them so far (1 = the last). Ignored while the host draws the page's stars itself.</summary>
        internal static void PageLanded(Window window, double k)
        {
            var host = Hosts.FirstOrDefault(h => ReferenceEquals(h.Window, window));
            if (host == null || !double.IsFinite(k)) return;
            if (_sheet is { } live && ReferenceEquals(live.Host, host)) return;
            k = Math.Clamp(k, 0, 1);
            bool last = k >= 1;
            if (_pageGain is { } g && ReferenceEquals(g.Host, host))
            {
                if (last) { _pageGain = null; _pendingTimer?.Stop(); host.HoldCount(g.To); host.ReleaseCount(); }   // lands on the number, then lets go
                else host.HoldCount((int)Math.Round(g.From + (g.To - g.From) * k));
            }
            else if (last) host.ReleaseCount();
            host.Kick(settle: last);
        }

        /// <summary>The DEBUG shop preview's pretend wallet has already moved when its stars fly (WPF HeaderWalletValue).</summary>
        private static bool PreviewMark
        {
#if DEBUG
            get => Windows.MainShellWindow.WalletPreviewOn();
#else
            get => false;
#endif
        }

        /// <summary>THE LAST LEG: the page's <c>wallet-stars</c> frame, drawn in the host's layer from
        /// <paramref name="originIn"/> (the page's (0, 0) in a visual). Motion Off, no wallet star or an unreadable frame:
        /// the number just goes to the truth.</summary>
        internal static void PageStars(Window window, JObject frame, Func<Visual, Point?> originIn)
        {
            var host = Hosts.FirstOrDefault(h => ReferenceEquals(h.Window, window));
            if (host == null) return;
            var pending = _pageGain is { } g && ReferenceEquals(g.Host, host) ? g : default((ISparkleFlightHost Host, int From, int To, bool Out)?);
            _pageGain = null;
            _pendingTimer?.Stop();
            if (Level == MotionLevel.Off || host.FlightPanel is not { } panel || host.WalletStar is not { } star)
            {
                host.ReleaseCount();
                host.Kick(settle: true);
                return;
            }
            var layer = LayerFor(host, panel);
            if (!TryCenter(star, layer, out var wallet) || originIn(layer) is not { } origin
                || SheetStarPlan.Read(frame, origin.X, origin.Y) is not { } flight)
            {
                host.ReleaseCount();
                host.Kick(settle: true);
                return;
            }
            var truth = Windows.MainShellWindow.WalletDisplayBalance(CoreSettings.Current.SkillPoints);
            var (from, to) = pending is { } p && p.Out == flight.Out ? (p.From, p.To)
                : SheetStarPlan.Counts(flight.Out, flight.Amount, truth, PreviewMark);
            Abort();
            var id = Begin(host, to);
            _sheet = new SheetLive(host, from, to, flight.Out);
            host.HoldCount(from);
            var n = flight.Stars.Count;
            var done = 0;
            void Step(int i)
            {
                if (id != _flightId || _sheet is not { } live) return;
                done++;
                host.HoldCount(SparkleFlightPlan.CountAt(live.From, live.To, done, n));
                if (done >= n)
                {
                    if (!flight.Out) layer.Ping(wallet, big: true);
                    host.Kick(settle: true);
                    _sheet = null;
                    Finish();
                    return;
                }
                host.Kick(settle: false);
                if (!flight.Out && done % 2 == 1) layer.Ping(wallet, big: false);
            }
            layer.Fly(flight, flight.Out ? Step : null, flight.Out ? null : Step);
        }
    }
}
