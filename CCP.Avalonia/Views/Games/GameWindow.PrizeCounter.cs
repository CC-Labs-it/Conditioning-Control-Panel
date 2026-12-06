// THE PRIZE COUNTER (7.2 shop) on the shared GameWindow: WPF Services/PrizeCounter/PrizeCounterHostService.cs.
// Requests go through the Core PrizeCounterRelay pinned to the opener. Panic closes it (PanicSurfaces "games",
// WPF GameSurfaces.cs:66), app exit closes it (WPF App.xaml.cs:6433), a first Escape is the page's back
// (PanicPolicy.KeptEscapePage.Counter, WPF MainWindow.xaml.cs:1531). Openers hear the close once, with its reason.
// Part B: desk, chess, kart and Rain wear routing, remaining doors, Rain price cache, boot wallet read.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        internal const string PrizeCounterId = PrizeCounterRules.GameId;

        /// <summary>Test seams: the relay's transport (null = shared client) and server (null = sandbox: offline).</summary>
        internal static Func<HttpClient?> CounterHttp { get; set; } = () => null;
        internal static Func<string?> CounterServerBase { get; set; } = () => PbpServerBase();
        internal static Action<string> CounterNoteEvent { get; set; } = key => App.FeatureDayLog?.Note(key);
        internal static Func<string, bool> CounterWearProfile { get; set; } = id => Windows.MainShellWindow.Current?.WearProfileItemFromCounter(id) == true;
        /// <summary>WPF RequestSignIn: the panel's account sign-in over the counter.</summary>
        internal static Func<Window, Task> CounterSignIn { get; set; } = owner =>
            Windows.MainShellWindow.Current?.OpenUnifiedLoginDialog(owner) ?? Task.CompletedTask;
#if DEBUG
        internal static Func<bool> CounterPreviewOn { get; set; } = () => ShopPreviewBackend.Enabled;
        internal static Func<ShopPreviewBackend> CounterPreview { get; set; } = () => ShopPreviewBackend.Shared;
#endif

        private PrizeCounterSession? _counterSession;
        private PrizeCounterSession Counter => _counterSession ??= new PrizeCounterSession(Post, () => _closing, CloseFor, ReloadCounter, () => this)
        {
            Ready = () =>
            {
                IsReady = true;
                try { Web.Focus(); } catch (Exception ex) { Log.Debug("PrizeCounter: focus: {E}", ex.Message); }
            },
        };

        /// <summary>WPF Launch (:311): open the counter or bring it forward; a door naming another tab reloads it there.</summary>
        internal static GameWindow? LaunchPrizeCounter(string from = "wallet", string? tab = null, Action<string>? onClosed = null)
        {
            tab = PrizeCounterRules.CounterTab(tab);
            // WPF Launch: a wallet door slides the 2D sheet down inside its own window (PrizeSheetHost); its second
            // press closes it; one counter at a time. Game doors keep this window on this head (no game sheet yet).
            var want = CounterSheetRules.PickSurface(from, onClosed != null, force3D: true);   // force3D: no game sheet here, game doors get the window
            if (want == CounterSheetRules.Surface.DoorSheet && PrizeSheetHost.IsOpen)
            {
                if (PrizeSheetHost.TryLaunch(from, tab, onClosed)) return null;
            }
            else if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(PrizeCounterRules.CloseBack);
            var w = OpenCounterWindow();
            if (w == null && want == CounterSheetRules.Surface.DoorSheet && PrizeSheetHost.TryLaunch(from, tab, onClosed)) return null;
            if (w != null)
            {
                w.Counter.AddOnClosed(onClosed);
                if (PrizeCounterRules.ReopensOnTab(w.Counter.Tab, tab))
                {
                    (w.Counter.Tab, w.Counter.From) = (tab, string.IsNullOrWhiteSpace(from) ? w.Counter.From : from);   // WPF :320
                    w.ReloadCounter(w.Counter.Opener);
                }
                w.Activate(); return w;
            }
            try
            {
                w = new GameWindow(Games[PrizeCounterId]);
                (w.Counter.From, w.Counter.Tab) = (string.IsNullOrWhiteSpace(from) ? "wallet" : from, tab);
                w.Counter.AddOnClosed(onClosed);
                w.Load(Server()); w.CenterDefaultFrame(onMain: true); w.Show(); return w;
            }
            catch (Exception ex)
            {
                // A window that never opened raises no Closed: its openers hear the failure here.
                Log.Error(ex, "PrizeCounter: launch failed");
                PrizeCounterRules.NotifyOpeners(onClosed == null ? Array.Empty<Action<string>>() : new[] { onClosed }, PrizeCounterRules.CloseFailed);
                return null;
            }
        }

        /// <summary>WPF App.OnExit (:6433) CloseFor(CloseAppExit).</summary>
        internal static void CloseCounterForExit()
        {
            PrizeSheetHost.CloseForExit();
            OpenCounterWindow()?.CloseFor(PrizeCounterRules.CloseAppExit);
        }
        private static GameWindow? OpenCounterWindow() { lock (Open) return Open.Find(x => x.Spec.Id == PrizeCounterId); }

        /// <summary>WPF CloseFor (:412): the first reason named wins.</summary>
        internal void CloseFor(string reason) { Counter.NoteCloseReason(reason); Close(); }
        private void WireCounter()
        {
            // The lifetime's own close at shutdown is an app exit, never a back to the game under it.
            Closing += (_, e) => { if (e.CloseReason == WindowCloseReason.ApplicationShutdown) Counter.NoteCloseReason(PrizeCounterRules.CloseAppExit); };
            Closed += (_, _) => Counter.Closed();
        }

        private void StartCounter(string? opener) => Counter.Start(opener);

        /// <summary>WPF Reload (:376): the page again in the same window, with a fresh init.</summary>
        private void ReloadCounter(string? opener)
        {
            StartCounter(opener); IsReady = false;
            if (PageUrl != null) Web.Navigate(PageUrl);
        }

        /// <summary>WPF OnPageMessage (:441), through the counter's session.</summary>
        private void HandleCounter(JObject o) => Counter.Handle(o);
    }
}
