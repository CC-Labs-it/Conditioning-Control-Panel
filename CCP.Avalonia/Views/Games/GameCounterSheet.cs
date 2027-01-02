using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.PrizeCounter;
using Serilog;
using Step = ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetRulesHead.GameStep;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// THE COUNTER SHEET OVER A GAME (WPF <c>Controls/GameCounterSheet.cs</c>; owner 2026-11-17: "retire the 3D counter: doors
    /// inside the games open the new 2D shop"). One per game window (Back Room, Racing Thoughts, chess, Rain's wardrobe), made on
    /// the first door press: the same <see cref="CounterSheetView"/> the launcher and the panel carry, hung from a thin strip at
    /// the window's top edge that dims with the scrim.
    ///
    /// <para>AIRSPACE, as WPF. The game is a native web view over the whole window, so no Avalonia scrim can cover it. While the
    /// sheet is open the game's last frame is shown as a still picture under the scrim (<see cref="WebViewStill"/>: WebView2
    /// <c>CapturePreviewAsync</c>, WebKitGTK <c>webkit_web_view_get_snapshot</c>, the page's own canvas as the last resort), and
    /// the game's WKWebView is hidden on Mac or its native window is cut to an empty shape (<see cref="NativeViewCut"/>).
    /// The page stays loaded, draws nothing and takes no click, so the scrim takes them. When the sheet is fully up
    /// again the shape goes and the still is dropped. Order of events = WPF: sheet opens, Freeze (capture, still in, cut within
    /// <see cref="CounterSheetRulesHead.GameStillBudgetMs"/>), and on close the slide up, then Thaw.</para>
    ///
    /// <para>The layer lives in the window's overlay layer, over the window's own content, so the game's web view is never
    /// reparented (a moved native view restarts its page on some engines).</para>
    /// </summary>
    internal sealed class GameCounterSheet
    {
        private static readonly ConditionalWeakTable<Window, GameCounterSheet> ByWindow = new();

        /// <summary>The game's last frame (tests swap it: no web engine headless).</summary>
        internal static Func<WebHost, Task<Bitmap?>> Capture { get; set; } = WebViewStill.CaptureAsync;

        /// <summary>Cut the game's native view out (true) or put it back (false); false = nothing to shape (tests swap it).</summary>
        internal static Func<WebHost, bool, bool> CutGame { get; set; } =
            (web, cut) => OperatingSystem.IsMacOS()
                ? web.SetMacGameCut(cut)
                : NativeViewCut.Apply(web.NativeView?.TryGetPlatformHandle(), cut, TopLevel.GetTopLevel(web)?.TryGetPlatformHandle());

        /// <summary>The still budget's timer (tests run it at once).</summary>
        internal static Action<TimeSpan, Action> After { get; set; } = (t, a) => DispatcherTimer.RunOnce(a, t);

        /// <summary>Every step as it happens, in order (tests read the order of events).</summary>
        internal static event Action<GameCounterSheet, Step>? Stepped;

        private readonly Window _window;
        private readonly WebHost _game;
        private readonly Panel _layer;
        private readonly Image _still;
        private int _freeze;
        private bool _cut;

        public CounterSheetView View { get; }

        /// <summary>The window this sheet hangs in.</summary>
        internal Window Window => _window;

        /// <summary>The game's native view is cut out (tests).</summary>
        internal bool IsCut => _cut;

        /// <summary>The still shows under the scrim (tests).</summary>
        internal bool ShowsStill => _still.IsVisible && _still.Source != null;

        /// <summary>The strip over the window's top edge (tests).</summary>
        internal Border Strip { get; }

        private GameCounterSheet(Window window, WebHost game, Panel overlay, string from)
        {
            (_window, _game) = (window, game);
            _layer = new Panel { Name = "GameCounterSheetLayer" };
            Size(window.ClientSize);
            window.PropertyChanged += (_, e) => { if (e.Property == TopLevel.ClientSizeProperty) Size(window.ClientSize); };
            _still = new Image { Stretch = Stretch.Fill, IsVisible = false, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _layer.Children.Add(_still);
            Strip = new Border { Height = CounterSheetRules.GameTopDip, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
            _layer.Children.Add(Strip);
            overlay.Children.Add(_layer);
            View = CounterSheetView.Mount(window, _layer, Strip, from, walletChip: null, warm: false);   // made on a press: cold by design
            View.FocusDoorOnClose = false;
            // The strip above the scrim dims with it, so the whole game reads as under the sheet.
            Strip.Background = View.ScrimLayer.Background;
            Strip.Opacity = View.ScrimLayer.Opacity;
            View.ScrimLayer.PropertyChanged += (_, e) => { if (e.Property == Visual.OpacityProperty) Strip.Opacity = View.ScrimLayer.Opacity; };
            View.Retracted += Thaw;
            window.Closed += (_, _) => { ++_freeze; _cut = false; DropStill(); };
        }

        private void Size(Size client) => (_layer.Width, _layer.Height) = (Math.Max(0, client.Width), Math.Max(0, client.Height));

        /// <summary>This game window's sheet, made on first use. Null = the window cannot carry one (not up, no overlay layer):
        /// the door opens the counter window instead (WPF For).</summary>
        internal static GameCounterSheet? For(Window? window, WebHost? game, string from)
        {
            try
            {
                if (window == null || game == null || !window.IsVisible || window.WindowState == WindowState.Minimized) return null;
                if (ByWindow.TryGetValue(window, out var have)) return have;
                if (OverlayLayer.GetOverlayLayer(window) is not { } overlay) return null;
                var made = new GameCounterSheet(window, game, overlay, from);
                ByWindow.Add(window, made);
                // Laid out now: the first press measures the strip and the window before the sheet opens.
                window.UpdateLayout();
                return made;
            }
            catch (Exception ex) { Log.Warning("PrizeSheet: no sheet over {From}: {E}", from, ex.Message); return null; }
        }

        /// <summary>The sheet just opened: the game's last frame goes under the scrim, then the game is cut out.</summary>
        public void Freeze()
        {
            int token = ++_freeze;
            Stepped?.Invoke(this, Step.Freeze);
            _ = CaptureAsync(token);
            After(TimeSpan.FromMilliseconds(CounterSheetRulesHead.GameStillBudgetMs), () => Cut(token));
        }

        private async Task CaptureAsync(int token)
        {
            try
            {
                var current = OperatingSystem.IsMacOS() && _game.HasEngine ? _game.PinMacCounterDocument() : null;
                var bmp = await Capture(_game).ConfigureAwait(true);
                if (bmp == null) return;
                if (token != _freeze || current?.Invoke() == false) { bmp.Dispose(); return; }
                PlaceStill();
                if (current != null && (token != _freeze || !current())) { bmp.Dispose(); return; }
                _still.Source = bmp;
                _still.IsVisible = true;
                Stepped?.Invoke(this, Step.Still);
            }
            catch (Exception ex) { Log.Debug("PrizeSheet: game still failed: {E}", ex.Message); }
            finally { Cut(token); }
        }

        /// <summary>The still covers exactly where the game's view is in the window.</summary>
        private void PlaceStill()
        {
            if (_game.TranslatePoint(default, _layer) is { } at)
            {
                _still.Margin = new Thickness(at.X, at.Y, 0, 0);
                (_still.Width, _still.Height) = (_game.Bounds.Width, _game.Bounds.Height);
            }
        }

        /// <summary>Hide the game's WKWebView or empty its native window shape until the sheet retracts.</summary>
        private void Cut(int token)
        {
            if (token != _freeze || _cut) return;
            _cut = true;
            try { if (!CutGame(_game, true)) Log.Debug("PrizeSheet: the game's view has no native window to cut here"); }
            catch (Exception ex) { Log.Debug("PrizeSheet: game cut failed: {E}", ex.Message); }
            Stepped?.Invoke(this, Step.Cut);
        }

        /// <summary>The sheet is fully up: the game draws and takes input again, the still goes.</summary>
        private void Thaw()
        {
            ++_freeze;
            if (_cut)
            {
                try { CutGame(_game, false); }
                catch (Exception ex) { Log.Debug("PrizeSheet: game uncut failed: {E}", ex.Message); }
                _cut = false;
            }
            DropStill();
            Stepped?.Invoke(this, Step.Thaw);
        }

        private void DropStill()
        {
            var old = _still.Source as IDisposable;
            _still.Source = null;
            _still.IsVisible = false;
            if (old != null) Dispatcher.UIThread.Post(old.Dispose, DispatcherPriority.Background);
        }
    }
}
