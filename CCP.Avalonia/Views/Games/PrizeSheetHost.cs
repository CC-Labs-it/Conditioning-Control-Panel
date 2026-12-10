using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>A window with a Sparkles wallet bar the counter sheet slides down under (WPF ICounterSheetDoor).</summary>
    internal interface ICounterSheetDoor
    {
        /// <summary>The window's own sheet, in its tree under the wallet bar. Null = none.</summary>
        CounterSheetView? CounterSheet { get; }
    }

    /// <summary>
    /// The counter SHEET for the wallet doors (WPF <c>PrizeCounterHostService.Sheet.cs</c>; owner 2026-11-17: "a Tab
    /// inside the window that smoothly comes down"): the launcher's chip and the panel's wallet (EMI's options say
    /// <c>wallet</c> too) slide the counter down inside their own window instead of opening the counter window. The
    /// same session as the window (<see cref="PrizeCounterSession"/>) with <see cref="CounterSheetRules.SheetUrl"/>'s
    /// page and <c>init.sheet = true</c>. It closes on the page's <c>close</c>, the scrim, a second wallet press, its
    /// door hiding or closing, and panic (PanicSurfaces "games"); losing activation to another app does not close it.
    /// The game doors (Back Room, Racing Thoughts, Piece by Piece, Rain's wardrobe) slide the same sheet down inside the
    /// game's own window, as WPF does (<see cref="TryLaunchOverGame"/>, <see cref="GameCounterSheet"/>, routed by
    /// <c>GameWindow.LaunchPrizeCounter</c>); the counter window opens only when that window cannot carry one (not up,
    /// or the Linux race running in its own Electron shell process).
    /// </summary>
    internal static class PrizeSheetHost
    {
        /// <summary>The door windows, by door (settable for tests). Null = that window is not up.</summary>
        internal static Func<Window?> LauncherDoor { get; set; } = () => Windows.LauncherWindow.Instance;
        internal static Func<Window?> PanelDoor { get; set; } = () => Windows.MainShellWindow.Current;

        private static CounterSheetView? _view;
        private static GameCounterSheet? _game;
        private static int _session;
        private static PrizeCounterSession? _counter;
        private static bool _closing;

        /// <summary>True while a sheet (a wallet door's or a game's) is the open counter.</summary>
        internal static bool IsOpen => _counter != null;

        /// <summary>The open sheet's page has its init (a kept Escape can reach it).</summary>
        internal static bool IsReady => _view?.IsPageReady(_session) == true;

        /// <summary>The player is looking at the open sheet: its door is the active window (WPF IsInFront).</summary>
        internal static bool InFront => _view?.IsForeground(_session) == true;

        /// <summary>The open sheet's view (tests).</summary>
        internal static CounterSheetView? OpenView => _counter == null ? null : _view;

        private static bool Up(Window? w) => w is { IsVisible: true } && w.WindowState != WindowState.Minimized;

        /// <summary>WPF SheetDoorView: the door's sheet for a wallet door now, or null (the counter window opens).</summary>
        private static CounterSheetView? DoorView(string from)
        {
            var launcher = LauncherDoor();
            var panel = PanelDoor();
            var door = CounterSheetRules.PickDoor(from, Up(launcher) && launcher is ICounterSheetDoor, Up(panel) && panel is ICounterSheetDoor) switch
            {
                CounterSheetRules.Door.Launcher => launcher,
                CounterSheetRules.Door.Panel => panel,
                _ => null,
            };
            return (door as ICounterSheetDoor)?.CounterSheet;
        }

        /// <summary>WPF Launch (:311) for a wallet door. True = handled here: the sheet opened, or this was the second
        /// press over an open sheet and closed it. False = no sheet (no door up, no room): the caller opens the window.</summary>
        internal static bool TryLaunch(string from, string? tab, Action<string>? onClosed)
        {
            if (_counter != null && _game == null)
            {
                if (CounterSheetRules.OnPress(true) != CounterSheetRules.Press.Close) return false;
                Log.Information("PrizeCounter: wallet pressed again, sheet closing");
                CloseFor(PrizeCounterRules.CloseBack);
                return true;
            }
            if (_counter != null) CloseFor(PrizeCounterRules.CloseBack);   // one counter at a time: the game's sheet goes first
            return DoorView(from) is { } view && Open(view, null, from, tab, onClosed);
        }

        /// <summary>WPF TryLaunchSheet with a game (PrizeCounterHostService.Sheet.cs:89): the sheet slides down inside the game's
        /// own window, the game goes still under the scrim. False = it could not open (no room): the caller opens the window.</summary>
        internal static bool TryLaunchOverGame(GameCounterSheet game, string from, string? tab, Action<string>? onClosed)
            => Open(game.View, game, from, tab, onClosed);

        /// <summary>The open game sheet's game (null: none, or a wallet door's sheet).</summary>
        internal static GameCounterSheet? OpenGame => _counter == null ? null : _game;

        /// <summary>WPF OpenSurface: what shows the open counter's sheet now (Window and None are the caller's).</summary>
        internal static CounterSheetRules.Surface OpenSurface => _counter == null ? CounterSheetRules.Surface.None
            : _game == null ? CounterSheetRules.Surface.DoorSheet : CounterSheetRules.Surface.GameSheet;

        private static bool Open(CounterSheetView view, GameCounterSheet? game, string from, string? tab, Action<string>? onClosed)
        {
            int session = 0;
            session = view.Open(why => WantsClose(session, why));
            if (session == 0) return false;
            (_view, _session, _game) = (view, session, game);
            // WPF TryLaunchSheet (PrizeCounterHostService.Sheet.cs:108-109): the page gets the keyboard as the sheet opens, and a
            // game's sheet (its page may be cold, made on this press) once more when its page first answers; a wallet door's
            // ready, and the ready of a reload, take nothing (a player who went to another app meanwhile is left there).
            bool focusOnReady = game != null;
            var counter = _counter = new PrizeCounterSession(m => view.Post(session, m), () => _closing || _session != session,
                CloseFor, opener => { Reload(view, session, opener); view.FocusPage(session); },   // WPF SignInFromPage PrizeCounterHostService.cs:590-591
                () => view.DoorWindow)
            {
                From = from, Tab = tab,
                Ready = () => { if (!focusOnReady) return; focusOnReady = false; view.FocusPage(session); },
                DecorateInit = init => Decorate(view, init, game != null),
                Other = m => OnStarFrame(view, session, m),
            };
            SparkleFlightDirector.PageFliesOver ??= w => _counter != null && _game == null && _view is { } v && ReferenceEquals(v.DoorWindow, w);
            counter.AddOnClosed(onClosed);
            // WPF TryLaunchSheet: the game's last frame goes still under the scrim as the sheet starts down.
            game?.Freeze();
            Reload(view, session, FriendsHead.Identity()?.UnifiedId);
            // A door behind the user's other apps (EMI's options) comes forward, never left behind someone else's app.
            try { if (!view.DoorWindow.IsActive) view.DoorWindow.Activate(); } catch (Exception ex) { Log.Debug("PrizeCounter: door forward: {E}", ex.Message); }
            view.FocusPage(session);   // WPF Sheet.cs:109 _host.FocusWeb()
            Log.Information("PrizeCounter: sheet down from {From} on {Tab}{Over}", from, tab ?? "(first)", game != null ? " over the game" : "");
            return true;
        }

        /// <summary>WPF Launch (:327): the same game's sheet asked again on another tab loads that tab; any ask brings it forward.</summary>
        internal static void Reopen(string from, string? tab, Action<string>? onClosed)
        {
            if (_counter is not { } c || _view is not { } view) return;
            c.AddOnClosed(onClosed);
            if (PrizeCounterRules.ReopensOnTab(c.Tab, tab))
            {
                (c.Tab, c.From) = (tab, string.IsNullOrWhiteSpace(from) ? c.From : from);
                Reload(view, _session, c.Opener);
            }
            BringForward();
        }

        /// <summary>WPF BringForward: raise the open sheet's window and hand its page the keyboard (never opens one).</summary>
        internal static void BringForward()
        {
            if (_view is { } v && _session != 0) v.FocusPage(_session);
        }

        /// <summary>WPF Launch (:336): a wallet press with no counter open while a modal holds the door only nudges its
        /// chip (the sheet would open under the dialog). True = the press is spent.</summary>
        internal static bool NudgeIfBusy(string from)
        {
            if (_counter != null) return false;
            try { return DoorView(from)?.NudgeIfBusy() == true; }
            catch (Exception ex) { Log.Debug("PrizeCounter: nudge check: {E}", ex.Message); return false; }
        }

        /// <summary>Pin the opener and hand the sheet's page to this open (a sign-in or a new tab loads it again).</summary>
        private static void Reload(CounterSheetView view, int session, string? opener)
        {
            if (_counter is not { } c || session != _session) return;
            c.Start(opener);
            view.Load(session, CounterSheetView.SheetUrl(),
                () => c.Handle(new JObject { ["type"] = "ready" }), c.Handle);
        }

        /// <summary>WPF BuildInit (:639) sheet additions: <c>sheet</c> and the wallet star's place in the page's pixels.</summary>
        private static void Decorate(CounterSheetView view, JObject init, bool overGame)
        {
            // A sheet over a game leaves `sheet` out, so the page draws its own wallet line (no wallet bar there, WPF _isSheet).
            if (overGame) return;
            init["sheet"] = true;
            // WPF :610 `_isSheet && WalletAt()`: only a wallet door's sheet has a wallet star for the page's stars to fly to.
            if (view.WalletAt() is { } at)
            {
                init["walletAt"] = new JObject { ["x"] = at.X, ["y"] = at.Y };
                // The host draws the stars' last leg over its bar (wallet-stars) and counts its chip itself (WPF :614).
                if (view.HostFlies) init["walletFly"] = true;
            }
        }

        /// <summary>WPF OnPageMessage (:542): the page's stars reached or left the wallet (<c>wallet-land</c>), or their
        /// whole paths for the host to draw (<c>wallet-stars</c>).</summary>
        private static void OnStarFrame(CounterSheetView view, int session, JObject m)
        {
            if (session != _session) return;
            // WPF :508/:513 `_isSheet`: over a game there is no wallet bar, so the page's star frames land nowhere.
            if (_game != null) { Log.Debug("PrizeCounter: sheet message '{Type}' over a game, ignored", (string?)m["type"]); return; }
            switch ((string?)m["type"])
            {
                case "wallet-land" when m["k"] is JValue { Type: JTokenType.Float or JTokenType.Integer } k:
                    SparkleFlightDirector.PageLanded(view.DoorWindow, k.Value<double>());
                    break;
                case "wallet-stars" when view.HostFlies:
                    SparkleFlightDirector.PageStars(view.DoorWindow, m, view.PageOrigin);
                    break;
                default:
                    Log.Debug("PrizeCounter: sheet message '{Type}'", (string?)m["type"]);
                    break;
            }
        }

        /// <summary>The sheet asks to go (scrim, its door hid or closed, no room, a dead page). Queued, never inside
        /// the view's own handler; a sheet that is no longer the open counter is ignored.</summary>
        private static void WantsClose(int session, string why)
        {
            if (session == 0 || session != _session) return;
            Log.Information("PrizeCounter: sheet closing ({Why})", why);
            Dispatcher.UIThread.Post(() => { if (session == _session && _counter != null) CloseFor(CounterSheetRules.SheetCloseReason(why)); });
        }

        /// <summary>WPF CloseFor (:412): the sheet slides back up on a calm close; panic, app exit and a dead page cut.
        /// Openers hear the reason once.</summary>
        internal static void CloseFor(string reason)
        {
            if (_closing || _counter is not { } c) return;
            _closing = true;
            try
            {
                c.NoteCloseReason(reason);
                try { _view?.Close(_session, animate: reason == PrizeCounterRules.CloseBack || reason == PrizeCounterRules.CloseWear); }
                catch (Exception ex) { Log.Debug("PrizeCounter: sheet close: {E}", ex.Message); }
                (_counter, _view, _session, _game) = (null, null, 0, null);
            }
            finally { _closing = false; }
            c.Closed();
        }

        /// <summary>PanicSurfaces "games" (WPF GameSurfaces.cs:66 CloseActive("panic")).</summary>
        internal static void CloseForPanic() => CloseFor(PrizeCounterRules.ClosePanic);

        /// <summary>WPF App.OnExit (:6433).</summary>
        internal static void CloseForExit() => CloseFor(PrizeCounterRules.CloseAppExit);

        /// <summary>WPF PostKeptEscape (:460): an Escape the panel kept as the counter's back goes to the page.</summary>
        internal static void PostKeptEscape()
        {
            if (_view is not { } v || _session == 0) return;
            v.Post(_session, new { type = "kept-escape" });
            v.FocusPage(_session);   // WPF :436 FocusWeb after the post
        }
    }
}
