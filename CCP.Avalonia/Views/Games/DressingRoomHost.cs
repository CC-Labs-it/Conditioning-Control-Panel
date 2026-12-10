using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>A window with its own dressing-room sheet under its wallet bar (the panel).</summary>
    internal interface IDressingRoomDoor
    {
        /// <summary>The window's dressing-room sheet, in its tree under the wallet bar. Null = none.</summary>
        CounterSheetView? DressingSheet { get; }
    }

    /// <summary>
    /// THE DRESSING ROOM, step one (owner 2026-12-08, ccp-avatar editor/PLAN.md "Build order" 1): the 3D companion's
    /// live try-on page in the panel's own counter sheet, opened from the hanger on the tube. It is the Prize
    /// Counter's sheet host (<see cref="CounterSheetView"/>: the same frame, slide, scrim, page bridge and reset), a
    /// second sheet on the panel with no wallet hole in its scrim, carrying <see cref="DressingRoom.PagePath"/>.
    /// Nothing is bought, owned or saved and the tube is never touched: the page puts her back on the host's
    /// <c>reset</c> after every close. One sheet at a time: opening it closes the counter sheet, and any counter
    /// launch closes it (GameWindow.LaunchPrizeCounter). It closes on the page's <c>close</c>, the scrim, a second
    /// hanger press, the door gone (switch off, pill on Classic, files missing), its window hiding or closing, and
    /// panic (PanicSurfaces "dressing-room"). Escape is never kept for it: with the panic key on Escape the press is
    /// a full panic, which closes it with everything else.
    /// </summary>
    internal static class DressingRoomHost
    {
        internal const string CloseBack = "back", ClosePanic = "panic", CloseDoorGone = "door-gone", CloseCounter = "counter";

        /// <summary>The panel (settable for tests).</summary>
        internal static Func<Window?> PanelDoor { get; set; } = () => Windows.MainShellWindow.Current;

        /// <summary>The page's address (a seam: tests and the render shot never start the asset server).</summary>
        internal static Func<Uri> PageUrl { get; set; } = () => new Uri(GameWindow.Server().Url(DressingRoom.PagePath));

        /// <summary>Gentle visuals as the page is told it on each open (a seam for tests).</summary>
        internal static Func<bool> Gentle { get; set; } = () => GentleVisuals.On;

        private static CounterSheetView? _view;
        private static int _session;
        private static bool _closing;

        /// <summary>True while the dressing room is down (or on its way).</summary>
        internal static bool IsOpen => _session != 0;

        /// <summary>The open sheet's view (tests).</summary>
        internal static CounterSheetView? OpenView => _session == 0 ? null : _view;

        /// <summary>The hanger: open the room, or close it when it is already down. False = it could not open (no
        /// panel, no room under the bar).</summary>
        internal static bool Toggle()
        {
            if (IsOpen) { CloseFor(CloseBack); return true; }
            return Open();
        }

        /// <summary>Slide the room down in the panel. The panel is brought up first when it is hidden or minimised.</summary>
        internal static bool Open()
        {
            if (IsOpen) return true;
            if (PanelDoor() is not { } panel || panel is not IDressingRoomDoor door) return false;
            if (!panel.IsVisible || panel.WindowState == WindowState.Minimized)
            {
                try { (panel as Windows.MainShellWindow)?.ShowFromTray(); }
                catch (Exception ex) { Log.Debug("DressingRoom: panel up: {E}", ex.Message); }
            }
            if (door.DressingSheet is not { } view) return false;
            if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRules.CloseBack);
            int session = 0;
            session = view.Open(why => WantsClose(session, why));
            if (session == 0) { Log.Information("DressingRoom: no room under the panel's bar"); return false; }
            (_view, _session) = (view, session);
            view.Load(session, PageUrl(), () => view.Post(session, new { type = "init", gentle = Gentle() }), m => OnPage(session, m));
            try { if (!panel.IsActive) panel.Activate(); } catch (Exception ex) { Log.Debug("DressingRoom: panel forward: {E}", ex.Message); }
            Log.Information("DressingRoom: sheet down");
            return true;
        }

        /// <summary>The page's frames once it is live: only <c>close</c> means anything here (logs are the bridge's).</summary>
        private static void OnPage(int session, JObject m)
        {
            if (session != _session) return;
            if ((string?)m["type"] == "close") Dispatcher.UIThread.Post(() => { if (session == _session) CloseFor(CloseBack); });
            else Log.Debug("DressingRoom: page message '{Type}'", (string?)m["type"]);
        }

        /// <summary>The sheet asks to go (scrim, its door hid or closed, no room, a dead page): queued, never inside the
        /// view's own handler.</summary>
        private static void WantsClose(int session, string why)
        {
            if (session == 0 || session != _session) return;
            Log.Information("DressingRoom: sheet closing ({Why})", why);
            Dispatcher.UIThread.Post(() => { if (session == _session) CloseFor(why == "scrim" ? CloseBack : why); });
        }

        /// <summary>Close the room: it slides up on a calm close (the page's Close, the scrim, the hanger) and cuts on
        /// anything else. The page is kept for the next open and told to put her back.</summary>
        internal static void CloseFor(string reason)
        {
            if (_closing || _session == 0) return;
            _closing = true;
            try
            {
                var (view, session) = (_view, _session);
                (_view, _session) = (null, 0);
                try { view?.Close(session, animate: reason == CloseBack); }
                catch (Exception ex) { Log.Debug("DressingRoom: sheet close: {E}", ex.Message); }
                Log.Information("DressingRoom: closed ({Reason})", reason);
            }
            finally { _closing = false; }
        }

        /// <summary>PanicSurfaces "dressing-room".</summary>
        internal static void CloseForPanic() => CloseFor(ClosePanic);
    }
}
