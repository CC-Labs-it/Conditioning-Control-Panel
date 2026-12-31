// PORTED (slice 1) from WPF LauncherWindow.xaml.cs/.Tiles.cs and LauncherHost.cs; rules are Core's
// LauncherCards/LauncherRules; slice 2 adds the boot surface and the second-instance handoff (WPF App.xaml.cs
// RouteBootSurface/RouteSurfaceHandoff, LauncherHost.OnBareRelaunch). Slice 3 adds the account chip, mod pill and panel-card status/stats (WPF LauncherWindow.xaml.cs:220-606).
// Slice 5 (FX) lives in LauncherWindow.Fx.cs. Game tiles open Views/Games/GameWindow (Breakout demo so far); the other games land with their frames.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.JustDrop;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Prizes;
using Serilog;
using WpfPlacement = ConditioningControlPanel.Avalonia.Controls.WpfPlacement;
using WpfPlacementMode = ConditioningControlPanel.Avalonia.Controls.WpfPlacementMode;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class LauncherWindow : Window
    {
        private const double TileRadius = 16;

        /// <summary>Cards whose destination exists on this head: padlock probe + how to open it.</summary>
        internal static readonly IReadOnlyDictionary<string, (Func<bool> Locked, Action<MainShellWindow> Open)> Destinations =
            new Dictionary<string, (Func<bool>, Action<MainShellWindow>)>(StringComparer.OrdinalIgnoreCase)
            {
                // WPF LauncherCatalogue.cs:243: the Back Room, free and never locked; the room's own gate asks a
                // signed-out player to sign in (GameWindow.BackRoomGate, WPF BackRoomHostService.LaunchCore).
                [Games.GameWindow.BackRoomId] = (() => false, _ => Games.GameWindow.Launch(Games.GameWindow.BackRoomId)),
                // WPF LauncherCatalogue.cs:298: the Arcademy behind DoorAvailable (ArcademyExposed here), padlocked below
                // Lab (LabOk); Launch runs the Lab demand and the audio-only refusal (GameWindow.ArcademyGate).
                ["arcademy"] = (ArcademyLocked, _ => Games.GameWindow.Launch("arcademy")),
                // Graded Intake: WPF LauncherCatalogue.cs:311 !IntakePass.CanStartIntake (Basic or Prime, or a free
                // account's unspent weekly pass); locked still opens the tab's gate.
                ["intake"] = (() => !App.IntakePass.CanStartIntake,
                              panel => panel.ShowTab("gradedintake")),
                // VR (WPF 7.4.7 LauncherCatalogue.cs:311): a panel page, not a window. Prime only; below Prime the tile
                // wears the padlock (LabOk) and the click still opens the page, which shows the Prime card over its
                // locked choices. The game itself runs in the headset, so no window is ever active.
                ["vr"] = (VrLocked, panel => panel.ShowTab(ConditioningControlPanel.Services.Vr.VrWire.PanelTabKey)),
                // WPF BreakoutHostService.LaunchDemo: free, no account; Play opens it via LaunchGameWindow.
                ["breakoutdemo"] = (() => false, _ => Games.GameWindow.Launch("breakoutdemo")),
                // Declutter 2026-11-15: ONE Breakout card, the full game for whoever holds it and the demo for
                // everyone else (LaunchIdFor); never locked, never an account ask.
                ["breakout"] = (() => false, _ => Games.GameWindow.Launch(LaunchIdFor("breakout"))),
                // WPF PieceByPieceHostService.Launch: free, no account (LauncherCards RequiresAccount: false).
                [Games.GameWindow.PbpId] = (() => false, _ => Games.GameWindow.Launch(Games.GameWindow.PbpId)),
                // WPF 7.2 LauncherCatalogue: always revealed, Prime padlock; Launch paints the refusal.
                ["race"] = (Games.GameWindow.GlassroadLocked, _ => Games.GameWindow.Launch("race")),
                ["raceclassic"] = (() => !ConditioningControlPanel.Services.Race.RacingAccess.CanLaunch, _ => Games.GameWindow.Launch("raceclassic")),
                // WPF LauncherCatalogue :241: Basic (or the daily-free drop); GameWindow.Launch runs DemandPremium.
                [Games.GameWindow.DtrhId] = (Games.GameWindow.DtrhLocked, _ => Games.GameWindow.Launch(Games.GameWindow.DtrhId)),
                // WPF LauncherCatalogue :250: never locked (the edition picks the game); the Games gate needs the tree.
                [Games.GameWindow.TcId] = (() => false, _ => Games.GameWindow.Launch(Games.GameWindow.TcId)),
                // WPF LauncherCatalogue.cs:330: free Goon launch once its host is registered.
                ["goon"] = (() => false, _ => Games.GameWindow.Launch("goon")),
                // The Tools door (WPF LauncherCatalogue.BuildTools): two panel tabs, the Mod Manager, two windows.
                ["deepereditor"] = (() => false, panel => panel.ShowDeeperEditorLayout()),
                ["sessioneditor"] = (() => false, panel => panel.ShowTab("presets")),
                ["modcreator"] = (() => false, panel => panel.OpenModManagerFromLauncher()),
                [Games.GameWindow.JustDropId] = (() => false, _ => Games.GameWindow.Launch(Games.GameWindow.JustDropId)),
                ["loom"] = (() => false, _ => Games.GameWindow.Launch("loom")),
            };

        /// <summary>The window a card opens: the one Breakout card plays the full game when the account holds
        /// it, else the free demo (WPF: <c>FullAllowed ? LaunchFull() : LaunchDemo()</c>), so it never refuses.</summary>
        internal static string LaunchIdFor(string id) =>
            string.Equals(id, "breakout", StringComparison.OrdinalIgnoreCase) && !BreakoutFull() ? "breakoutdemo" : id;

        /// <summary>A gate that cannot be read (no account, no tier) plays the demo, never a refusal.</summary>
        private static bool BreakoutFull()
        {
            try
            {
                return Games.GameWindow.Games.ContainsKey("breakout") && CoreAccount.IsLoggedIn
                    && ConditioningControlPanel.Services.TierGate.RequiresLab(Loc.Get("launcher_game_breakout_title")).Allowed;
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] breakout gate probe failed"); return false; }
        }

        /// <summary>WPF LauncherCatalogue :312 <c>!LabOk("launcher_game_vr_title", null)</c>: the padlock below Lab. A gate
        /// that cannot be read shows the padlock (WPF LabOk catches to false).</summary>
        internal static bool VrLocked()
        {
            try { return !ConditioningControlPanel.Services.TierGate.RequiresLab(Loc.Get("launcher_game_vr_title")).Allowed; }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] lab probe failed"); return true; }
        }

        /// <summary>WPF LauncherCatalogue :298 <c>!LabOk("launcher_game_arcademy_title", null)</c>: the padlock
        /// below Lab. A gate that cannot be read shows the padlock (WPF LabOk catches to false).</summary>
        internal static bool ArcademyLocked()
        {
            try { return !ConditioningControlPanel.Services.TierGate.RequiresLab(Loc.Get("launcher_game_arcademy_title")).Allowed; }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] lab probe failed"); return true; }
        }

        /// <summary>WPF LauncherCatalogue.Find(id)?.Available: a game.* palette row is listed only
        /// when this head can start it (seeded as SettingsPaletteIndex.GameAvailableProvider).
        /// The Arcademy is available only while its door is open (WPF ArcademyHostService.DoorAvailable).</summary>
        internal static bool CanStartGame(string id) => Destinations.ContainsKey(id)
            && (!string.Equals(id, "goon", StringComparison.OrdinalIgnoreCase) || Games.GameWindow.Games.ContainsKey("goon"))
            && (!string.Equals(id, "arcademy", StringComparison.OrdinalIgnoreCase) || Games.GameWindow.ArcademyExposed);

        internal static IEnumerable<LauncherCard> VisibleCards => LauncherCards.All.Where(c => CanStartGame(c.Id));

        /// <summary>Every card this head can open, behind either door (WPF LauncherCatalogue.All.Where(Available)).</summary>
        internal static IEnumerable<LauncherCard> OpenableCards => LauncherCards.Every.Where(Available);

        /// <summary>WPF LauncherEntry.IsRevealed: no card on this head has a reveal probe (null = always revealed).
        /// Since 7.2 the race tile wears the Prime padlock instead of a mystery face (LauncherCatalogue.cs:238).</summary>
        private static bool Revealed(string id) => true;

        private static LauncherWindow? _window;

        /// <summary>The panel that sent us here, else the app's main window.</summary>
        private MainShellWindow? _panel;
        private MainShellWindow? _engineSource;
        private MainShellWindow? Panel => _panel ?? MainShellWindow.Current;
        internal bool IsLinkedTo(MainShellWindow panel) => ReferenceEquals(_panel, panel);

        /// <summary>The launcher, if it has been built this run.</summary>
        internal static LauncherWindow? Instance => _window;

        /// <summary>WPF _statusTimer: the status line and the stats, every second while shown.</summary>
        private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

        /// <summary>Each available tile's reveal state at build (WPF LauncherWindow.xaml.cs:524).</summary>
        private readonly Dictionary<string, bool> _revealedAtBuild = new(StringComparer.OrdinalIgnoreCase);

        public LauncherWindow()
        {
            InitializeComponent();
            Overlays.WinterLayer.Attach(this, RootGrid, Overlays.WinterWindowKind.Launcher);
            InitializeSparkleFly();
            // A page swap shows the scroller with no layout yet: seat the tiles once it has a height.
            GamesScroller.SizeChanged += (_, _) => SeatGrid();
            RefreshEyebrows();
            LocalizationManager.Instance.LanguageChanged += OnEyebrowLanguageChanged;
            AddHandler(DragDrop.DragOverEvent, Launcher_DragOver);
            AddHandler(DragDrop.DropEvent, Launcher_Drop);
            GamesColumn.SizeChanged += (_, _) => SeatGrid();
            XpTrack.SizeChanged += (_, _) => RefreshStats();
            _statusTimer.Tick += (_, _) => { RefreshStatus(); RefreshStats(); RefreshSpReadout(); };
            CoreMods.ModChanged += OnModChanged;
            PrizeGrants.GrantsChanged += OnGrantsChanged;
            JustDropService.AvailabilityChanged += OnJustDropAvailabilityChanged;
            Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, this)) _window = null;
                _statusTimer.Stop();
                LocalizationManager.Instance.LanguageChanged -= OnEyebrowLanguageChanged;
                StopLobby();
                CancelLobbyClaim();
                _lobby?.Dispose();
                CoreMods.ModChanged -= OnModChanged;
                PrizeGrants.GrantsChanged -= OnGrantsChanged;
                JustDropService.AvailabilityChanged -= OnJustDropAvailabilityChanged;
                UnhookEngine();
                UnhookPanel();
            };
            // WPF OnIsVisibleChanged -> OnShown / OnHidden.
            PropertyChanged += (_, e) =>
            {
                if (e.Property != IsVisibleProperty) return;
                if (IsVisible) OnShown();
                else { _statusTimer.Stop(); StopLobby(); }
            };
            BuildTiles();
            HookUpdateChip();
            HookVeil();
            HookFx();
            HookResizeEdges();
            HookPress(PanelCta);
            HookPress(SpChip);
            HookLinks();
            SetUpSoundButton();
            MountCounterSheet();   // LauncherWindow.CounterSheet.cs (WPF LauncherWindow.xaml.cs:71)
        }

        // WPF LauncherWindow.xaml.cs:83-90, also reapplied when the language changes.
        private void RefreshEyebrows()
        {
            PanelEyebrow.Text = Loc.Get("launcher_section_panel").ToUpperInvariant();
            GamesEyebrow.Text = Loc.Get("launcher_section_games").ToUpperInvariant();
        }

        private void OnEyebrowLanguageChanged(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(RefreshEyebrows);

        /// <summary>WPF OnShown; its FX half is FxOnShown (LauncherWindow.Fx.cs).</summary>
        private void OnShown()
        {
            try
            {
                // The panel asked for a door (ShowDoor): open on its page; the doors play their entrance.
                if (TakePendingDoor() is { } asked) _door = asked;
                _doorsEnter = true;
                BuildTiles();
                StartEntrance();
                RefreshAccount();
                RefreshSpReadout(countUp: true);
                RefreshMod();
                RefreshStatus();
                RefreshStats();
                HookEngine();
                _statusTimer.Start();
                StartLobby();
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] OnShown failed"); }
        }

        /// <summary>WPF LauncherHost.Show: bring the launcher up, creating it on first use.</summary>
        internal static LauncherWindow Open()
        {
            var w = _window ??= new LauncherWindow();
            if (!w.IsVisible && PeekPendingDoor() is { } asked) w._door = asked;
            w.BuildTiles();
            w.SkipToPanel.IsChecked = CoreSettings.Current.LauncherSkipToPanel;
            if (!w.IsVisible) w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return w;
        }

        /// <summary>WPF LauncherHost.BackToLauncher: the panel's door; refused under Lockdown.</summary>
        internal static bool BackToLauncher(MainShellWindow panel) => ReturnToLauncher(panel, null);

        private static bool ReturnToLauncher(MainShellWindow panel, LauncherDoor? door)
        {
            if (MainShellWindow.LockdownActive)
            {
                try { Services.LockdownService.Current?.NotifyEscapeAttempt(Services.Possession.EscapeKinds.Close); } catch { }
                return false;
            }
            panel.FadeOutForLauncher(() =>
            {
                // Lockdown can begin during the fade: keep the panel as the live surface.
                if (MainShellWindow.LockdownActive) return;
                panel.HideForLauncher();
                _pendingDoor = door;
                try { OpenFor(panel); }
                finally { _pendingDoor = null; }
            });
            return true;
        }

        /// <summary>WPF LauncherHost.Show, tied to <paramref name="panel"/>.</summary>
        internal static LauncherWindow OpenFor(MainShellWindow panel) => Open().Link(panel);

        /// <summary>The launcher goes with its panel: hidden, it would keep a trayless process alive UI-less.</summary>
        private LauncherWindow Link(MainShellWindow panel)
        {
            // Also on a reused link: an X-to-tray may have happened since the last handoff.
            panel.ClearTrayHide();
            if (!ReferenceEquals(_panel, panel)) { UnhookPanel(); _panel = panel; panel.Closed += OnPanelClosed; }
            HookEngine();
            return this;
        }

        private void UnhookPanel()
        {
            if (_panel != null) _panel.Closed -= OnPanelClosed;
            _panel = null;
        }

        private void OnPanelClosed(object? sender, EventArgs e) => Close();

        /// <summary>WPF App.Boot: the surface this run opened with (decided in App, Core LauncherBoot.Decide).</summary>
        internal static BootDecision Boot { get; set; } = BootDecision.PanelFirst;

        /// <summary>WPF LauncherHost.SurfaceInPlay: the launcher is part of this run.</summary>
        internal static bool SurfaceInPlay => _window != null || Boot.Surface != BootSurface.Panel;

        /// <summary>WPF App.RouteBootSurface: tuck the panel away (it was shown only so its Opened work
        /// runs, as WPF's ShowHiddenForBoot) and bring the decided surface up. Any failure shows the panel.</summary>
        internal static void RouteBoot(MainShellWindow panel)
        {
            try
            {
                Platform.StartupLadder.Hold();
                panel.HideForLauncher(quiet: true);
                if (!(Boot.Surface == BootSurface.Game && Boot.GameId is { } id && LaunchGame(panel, id)))
                    OpenFor(panel);
            }
            catch (Exception ex)
            {
                Platform.StartupLadder.Release();
                Log.Error(ex, "[Launcher] boot routing failed; leaving the panel up");
                try { panel.ShowFromTray(); } catch (Exception ex2) { Log.Debug(ex2, "[Launcher] ShowFromTray after failed boot routing"); }
            }
        }

        /// <summary>WPF LauncherHost.LaunchGame (:335) for the cards this head can open; false = no such card here,
        /// the sign-in ask, or a gate that refused (the companion's open action reads it).</summary>
        internal static bool LaunchGame(MainShellWindow panel, string id)
        {
            var card = VisibleCards.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            if (card == null) return false;
            // The sign-in ask is owned by the launcher, so only then does it come on screen.
            var w = card.RequiresAccount && !CoreAccount.IsLoggedIn ? OpenFor(panel) : (_window ??= new LauncherWindow()).Link(panel);
            return w.Play(card);
        }

        /// <summary>WPF LauncherHost.OpenPanel without a launcher instance in hand.</summary>
        internal static void OpenPanel(MainShellWindow panel)
        {
            if (_window != null) _window.OpenPanel();
            else panel.ShowFromTray();
        }

        /// <summary>A second launch (Platform/SingleInstance): WPF RouteSurfaceHandoff for a
        /// <see cref="LauncherHandoff"/> payload, LauncherHost.OnBareRelaunch for none.</summary>
        internal static void RouteHandoff(MainShellWindow panel, string? payload)
        {
            try
            {
                if (payload == null)
                {
                    if (panel.IsVisible) panel.ShowFromTray();
                    else if (CoreSettings.Current.LauncherSkipToPanel) OpenPanel(panel);
                    else OpenFor(panel);
                    return;
                }
                var media = Services.Deeper.DeeperFileOpen.Decode(payload);
                var (kind, id) = LauncherHandoff.Decode(payload);
                // Row B257: under a Lockdown a hand-off for a player, a game or the panel only shows the panel, the
                // fallback for a refused or unknown game included (the launcher over a Lockdown cannot be closed, and its
                // close counts as an escape attempt). The panel cannot be hidden under a Lockdown. --launcher is unchanged.
                if (MainShellWindow.LockdownActive
                    && ((media.Action != null && media.Path != null) || kind == LauncherHandoff.PanelKind || kind == LauncherHandoff.GameKind))
                {
                    Log.Information("[Launcher] second instance asked for {Kind} {Id} under a Lockdown; showing the panel only", kind, id);
                    panel.ShowFromTray();
                    return;
                }
                if (media.Action != null && media.Path != null)
                {
                    // WPF App.xaml.cs:2209-2213 restores the shell before dispatch.
                    if (_window != null) _window.OpenPanel(p => p.HandlePendingFileOpen(media.Action, media.Path));
                    else
                    {
                        panel.ShowFromTray();
                        panel.HandlePendingFileOpen(media.Action, media.Path);
                    }
                    return;
                }
                Log.Information("[Launcher] second instance asked for {Kind} {Id}", kind, id);
                switch (kind)
                {
                    case LauncherHandoff.PanelKind:
                        OpenPanel(panel);
                        break;
                    case LauncherHandoff.GameKind:
                        if (id == null || !LaunchGame(panel, id)) OpenFor(panel);
                        break;
                    default:
                        if (panel.IsVisible) BackToLauncher(panel);   // Lockdown vetoes on its own
                        else OpenFor(panel);
                        break;
                }
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] surface handoff failed"); }
        }

        /// <summary>WPF SkipToPanel_Click: the box binds LauncherSkipToPanel; the click saves it.</summary>
        private void SkipToPanel_Click(object? sender, RoutedEventArgs e)
        {
            CoreSettings.Current.LauncherSkipToPanel = SkipToPanel.IsChecked == true;
            try { CoreSettings.Save(); }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] saving LauncherSkipToPanel failed"); }
        }

        /// <summary>WPF LauncherHost.OpenPanel: the launcher hides, the panel comes up, then <paramref name="then"/>.</summary>
        internal void OpenPanel(Action<MainShellWindow>? then = null)
        {
            if (MainShellWindow.LockdownActive) return;
            var panel = Panel;
            if (panel == null) { Log.Warning("[Launcher] OpenPanel with no main window"); return; }
            AfterExitBeat(() =>
            {
                if (MainShellWindow.LockdownActive) return;
                // WPF LauncherHost.cs:266 releases on panel open; a throw while showing must not
                // leave passive offers parked in the inbox for the rest of the run.
                try { Hide(); panel.ShowFromLauncher(); }
                finally { Platform.StartupLadder.Release(); }
                try { then?.Invoke(panel); }
                catch (Exception ex) { Log.Debug(ex, "[Launcher] step after OpenPanel failed"); }
            });
        }

        /// <summary>WPF LauncherHost.RequestClose, decided by Core's LauncherRules.Close.</summary>
        internal void RequestClose()
        {
            var panel = Panel;
            var outcome = LauncherRules.Close(MainShellWindow.LockdownActive,
                CoreEngine.IsRunning || CoreSession.IsSessionRunning || Games.GameWindow.IsAnyOpen(),
                panel is { IsVisible: true }, panel != null);
            switch (outcome)
            {
                case LauncherCloseOutcome.Veto:
                    try { Services.LockdownService.Current?.NotifyEscapeAttempt(Services.Possession.EscapeKinds.Close); } catch { }
                    break;
                case LauncherCloseOutcome.Hide:
                    // WPF hides behind the panel's tray icon. With no tray host (a bare Linux
                    // desktop) a hidden launcher over a hidden panel has no way back: minimize.
                    if (panel is { IsVisible: false } && !panel.TrayIconConfirmed()) WindowState = WindowState.Minimized;
                    else
                    {
                        // A later registration denial must bring this launcher back (no icon left).
                        if (panel is { IsVisible: false }) panel.MarkLauncherHiddenToTray();
                        Hide();
                    }
                    break;
                case LauncherCloseOutcome.Exit:
                    panel!.RequestExit();
                    break;
            }
        }

        /// <summary>Closing is never the user's own decision (WPF OnClosing): the host decides.
        /// An application shutdown and a Close() from code go through.</summary>
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (!e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                Dispatcher.UIThread.Post(RequestClose);
            }
            base.OnClosing(e);
        }

        // WPF LauncherWindow.xaml:29: the undecorated launcher has a five-pixel resize border.
        // Hand the gesture to the window manager, as the main shell does.
        internal WindowEdge? LastResizeEdge { get; private set; }
        private WindowEdge? _resizeCursorEdge;

        private WindowEdge? ResizeEdgeFor(PointerEventArgs e) =>
            WindowState == WindowState.Normal && CanResize ? MainShellWindow.EdgeAt(e.GetPosition(this), Bounds.Size) : null;

        private void HookResizeEdges()
        {
            AddHandler(PointerMovedEvent, (_, e) =>
            {
                var edge = ResizeEdgeFor(e);
                if (edge == _resizeCursorEdge) return;
                _resizeCursorEdge = edge;
                Cursor = edge is { } x ? new Cursor(MainShellWindow.CursorFor(x)) : null;
            }, RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (ResizeEdgeFor(e) is not { } edge || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                LastResizeEdge = edge;
                e.Handled = true;
                BeginResizeDrag(edge, e);
            }, RoutingStrategies.Tunnel);
        }

        private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                e.Handled = true;
            }
            else
            {
                if (WindowState == WindowState.Maximized)
                {
                    var point = this.PointToScreen(e.GetPosition(this));
                    double scale = RenderScaling;
                    WindowState = WindowState.Normal;
                    Position = new PixelPoint(point.X - LauncherPlacement.ToPx(Width / 2, scale),
                        point.Y - LauncherPlacement.ToPx(15, scale));
                }
                try { BeginMoveDrag(e); } catch (InvalidOperationException) { }
            }
        }

        private void BtnMinimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => RequestClose();

        // Lockdown: the launcher veil (LauncherWindow.Veil.cs) covers these doors; these refusals are the belt-and-braces layer (P05).
        private void PanelCta_Click(object? sender, RoutedEventArgs e) { if (MainShellWindow.LockdownActive) return; FxPanelLaunchBeat(); OpenPanel(); }

        /// <summary>WPF AccountChip_Click: the panel's account settings.</summary>
        private void AccountChip_Click(object? sender, RoutedEventArgs e)
        {
            if (!MainShellWindow.LockdownActive) OpenPanel(p => p.ShowTab("appsettings"));
        }

        /// <summary>WPF WalletChip_Click (LauncherWindow.xaml.cs:250): the wallet opens the Prize Counter over the
        /// launcher, the same door as the panel's SparkleWallet: LaunchPrizeCounter slides the sheet down inside this window
        /// (CounterSheetRules.PickSurface, LauncherWindow.CounterSheet.cs), and a second press closes it.</summary>
        private void WalletChip_Click(object? sender, RoutedEventArgs e)
        {
            try { Games.GameWindow.LaunchPrizeCounter(from: "launcher"); }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] Prize Counter failed to open"); }
        }

        private void SignIn_Click(object? sender, RoutedEventArgs e) { if (!MainShellWindow.LockdownActive) OpenSignIn(); }

        /// <summary>WPF StopLink_Click.</summary>
        private void StopLink_Click(object? sender, RoutedEventArgs e)
        {
            // Row C53: a stop that did not finish runs once more (nothing is running, so no refusal), then Start is offered.
            if (Panel?.TryFinishIncompleteStop() == true) { RefreshStatus(); return; }
            if (MainShellWindow.RefuseStopUnderLockdown()) return;
            try { MainShellWindow.StopEngine(); }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] StopEngine failed"); }
            RefreshStatus();
        }

        // WPF LauncherWindow.xaml.cs:410-428: hook on show, detach on close, marshal a stop to the UI.
        private void HookEngine()
        {
            var panel = Panel;
            if (ReferenceEquals(panel, _engineSource)) return;
            UnhookEngine();
            _engineSource = panel;
            if (_engineSource != null) _engineSource.EngineStopped += OnEngineStopped;
        }

        private void UnhookEngine()
        {
            if (_engineSource != null) _engineSource.EngineStopped -= OnEngineStopped;
            _engineSource = null;
        }

        private void OnEngineStopped(object? sender, EventArgs e)
        {
            if (Dispatcher.UIThread.CheckAccess()) RefreshStatus();
            else Dispatcher.UIThread.Post(RefreshStatus);
        }

        /// <summary>WPF RefreshStatus: running since HH:mm + Stop, or idle; the CTA reads Open or Launch.</summary>
        private bool? _ctaRunning;

        internal void RefreshStatus()
        {
            try
            {
                bool running = CoreEngine.RunningOrStopIncomplete;   // row B157: a stop that did not finish keeps Stop offered
                RefreshPanelComet();
                SyncRunningDot();
                StatusText.Text = running
                    ? Loc.GetF("launcher_panel_running", (CoreEngine.StartedUtc ?? DateTime.UtcNow).ToLocalTime().ToString("HH:mm"))
                    : Loc.Get("launcher_panel_idle");
                StopLink.IsVisible = running;
                if (_ctaRunning == running) return;
                _ctaRunning = running;
                PanelCtaText.Bind(TextBlock.TextProperty,
                    (global::Avalonia.Data.Binding)new Localization.StrExtension(running ? "launcher_panel_open" : "launcher_panel_launch")
                        .ProvideValue(null!));
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] RefreshStatus failed"); }
        }

        /// <summary>WPF RefreshAccount: the chip (name, initial, tier badge) when signed in, else the pill.</summary>
        internal void RefreshAccount()
        {
            try
            {
                var name = CoreSettings.Current.UserDisplayName;
                bool loggedIn = CoreAccount.IsLoggedIn;
                bool signedIn = loggedIn && !string.IsNullOrWhiteSpace(name);
                AccountName.Text = signedIn ? name!.Trim() : "-";
                AvatarInitial.Text = signedIn ? name!.Trim()[..1].ToUpperInvariant() : "-";
                AccountChipButton.IsVisible = loggedIn;
                SignInPill.IsVisible = !loggedIn;

                var tier = Platform.AccountSeed.Patreon?.CurrentTier ?? PatreonTier.None;
                string? badge = tier switch
                {
                    PatreonTier.Level1 => "features/tier_badge_t1.png",
                    PatreonTier.Level2 => "features/tier_badge_t2.png",
                    _ => null,
                };
                TierBadge.Source = badge == null ? null : ModArt.TryLoad(badge, 64);
                TierBadge.IsVisible = TierBadge.Source != null;
                if (TierBadge.Source == null) TierBadgePopup.IsOpen = false;
                RefreshSpReadout();
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] RefreshAccount failed"); }
        }

        // WPF LauncherWindow.Choreo.cs:610: count from zero on show, then from the last target.
        private double _spShown = double.NaN;
        private Tween _spTween;

        private void RefreshSpReadout(bool countUp = false)
        {
            // WPF Choreo.cs:620-627: the header wallet rule (the DEBUG shop preview shows its own wallet, signed in or not).
            var wallet = MainShellWindow.HeaderWalletValue(CoreSettings.Current.SkillPoints);
            int sp = wallet.Value;
#if DEBUG
            if (wallet.PreviewMark) ToolTip.SetTip(SpChip, "Preview wallet");   // WPF :625, plain literal (DEBUG chrome)
#endif
            SpChip.IsVisible = wallet.Show;
            if (!SpChip.IsVisible) { _spTween.On = false; _spShown = double.NaN; return; }
            // WPF Choreo.cs:630-638: stars are landing or owed, so they count the chip up (LauncherWindow.SparkleFly.cs)
            // and the show's count-up stops where they start.
            if (_spFlightHold) { if (!countUp) return; sp = _spHeldAt; }
            else if (countUp) sp -= Games.SparkleFlightDirector.OwedTo(CoreSettings.Current);
            // A chip that was hidden counts up from 0 here; WPF leaves its old number until the next show.
            double from = countUp || double.IsNaN(_spShown) ? 0 : _spShown;
            if (!countUp && Math.Abs(from - sp) < 0.5 && !double.IsNaN(_spShown)) return;
            SpOdometer(from, sp, countUp ? 0.9 : 0.6);
        }

        /// <summary>WPF MotionFx.Odometer on the chip's number: quad out, snapping when transitions are off or
        /// the change is under one.</summary>
        private void SpOdometer(double from, double to, double seconds)
        {
            _spShown = to;
            // WPF MotionFx.Odometer (MotionFx.cs:237): also snaps while the show is on screen (PanelQuiet).
            if (!global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowTransitions
                || global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.PanelQuiet || Math.Abs(to - from) < 0.5 || !FxLive)
            {
                _spTween.On = false;
                SpReadout.Text = to.ToString("N0");
                return;
            }
            _spTween.Go(from, to, seconds);
            SpReadout.Text = from.ToString("N0");
            EnsureFxClock();
        }

        private void StopSpTween()
        {
            if (!_spTween.On) return;
            _spTween.On = false;
            SpReadout.Text = _spShown.ToString("N0");
        }

        /// <summary>WPF TierBadge_MouseEnter/Leave: the big copy in a popup under the badge.
        /// WPF TierBadge.cs:22-97: wobble and popup scale share the frame clock.</summary>
        private void TierBadge_PointerEntered(object? sender, PointerEventArgs e)
        {
            if (TierBadge.Source is not { } src) return;
            TierBadgeBig.Source = src;
            double bigWidth = src.Size.Height > 0 ? TierBadgeBig.Height * src.Size.Width / src.Size.Height : TierBadgeBig.Height;
            TierBadgePopup.HorizontalOffset = (TierBadge.Bounds.Width - bigWidth) / 2 - TierBadgeBig.Margin.Left;
            TierBadgePopup.VerticalOffset = 2;   // WPF TierBadge.cs:80
            TierBadgePopup.IsOpen = true;
            _badgePopT = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowTransitions ? 0 : -1;
            _tierBigScale.ScaleX = _tierBigScale.ScaleY = _badgePopT == 0 ? 0.35 : 1;
            EnsureFxClock();
        }

        private void TierBadge_PointerExited(object? sender, PointerEventArgs e) => TierBadgePopup.IsOpen = false;

        /// <summary>WPF RefreshStats: level, Sparkle Points, time under and the XP bar.
        /// WPF LauncherWindow.xaml.cs:626-645: odometers and XP fill share our frame clock.</summary>
        internal void RefreshStats()
        {
            try
            {
                var s = CoreSettings.Current;
                int level = Math.Max(1, s.PlayerLevel);
                double xp = Math.Max(0, s.PlayerXP);
                double need = 0;
                try { need = ConditioningControlPanel.Services.XpCurve.GetXPForLevel(level, ConditioningControlPanel.Services.XpCurve.EpochOf(s)); } catch { }
                double minutes = Math.Max(0, s.TotalConditioningMinutes);

                int sparkles = Math.Max(0, s.SkillPoints);
                int hours = (int)(minutes / 60), mins = (int)(minutes % 60);
                StatTime.Text = hours > 0 ? $"{hours}h {mins:00}m" : $"{mins}m";

                double ratio = need > 0 ? Math.Clamp(xp / need, 0, 1) : 0;
                TweenStats(level, sparkles, XpTrack.Bounds.Width > 0 ? XpTrack.Bounds.Width * ratio : -1);
                XpCaption.Text = Loc.GetF("launcher_stat_xp", ((int)xp).ToString("N0"), ((int)need).ToString("N0"));
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] RefreshStats failed"); }
        }

        /// <summary>WPF RefreshMod: the pill reads the active mod's name.</summary>
        internal void RefreshMod()
        {
            try { ModPillText.Text = LauncherModMenu.Label(Loc.Get("launcher_mod_label"), App.Mods?.ActiveMod?.Name, "-"); }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] RefreshMod failed"); }
        }

        /// <summary>WPF OnModChanged: the pill at once, the tiles a dispatcher turn later (ccp-bugs #1292).
        /// Grant changes redraw when a tile reveal changes.</summary>
        private void OnModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(() =>
        {
            RefreshMod();
            RefreshTiles(LauncherTileTrigger.ModChanged);
        });

        /// <summary>WPF RefreshTiles: redraw when Core's LauncherTileRefresh says the event changed a tile.</summary>
        private void OnGrantsChanged() => Dispatcher.UIThread.Post(() => RefreshTiles(LauncherTileTrigger.GrantsChanged));

        /// <summary>ccp-bugs #2005: the server says about nine seconds after launch whether Just Drop is open, so a
        /// launcher already on screen kept counting four tools. Its card lives on the Tools door only.</summary>
        private void OnJustDropAvailabilityChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            // Hidden, or a page swap under way: the next show and the swap's own end rebuild the column.
            if (!IsVisible || _doorSwapping || _door == LauncherDoor.Games) return;
            try
            {
                BuildTiles();
                StartEntrance();
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] tool refresh failed"); }
        });

        internal void RefreshTiles(LauncherTileTrigger trigger)
        {
            try
            {
                var now = OpenableCards.Select(c => new KeyValuePair<string, bool>(c.Id, Revealed(c.Id)));
                if (!LauncherTileRefresh.ShouldRebuild(trigger, IsVisible, _revealedAtBuild, now)) return;
                Log.Information("[Launcher] {Trigger} redrawing tiles", trigger);
                BuildTiles();
                StartEntrance();
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] tile refresh on {Trigger} failed", trigger); }
        }

        /// <summary>WPF ModPill_Click: installed mods in stock order, the active one ticked, then Manage mods.</summary>
        private void ModPill_Click(object? sender, RoutedEventArgs e)
        {
            if (MainShellWindow.LockdownActive) return;
            try
            {
                var mods = App.Mods;
                var menu = WpfPlacement.Apply(new ContextMenu { MaxHeight = 420 }, WpfPlacementMode.Bottom);   // WPF Bottom: left edges level
                if (mods != null)
                {
                    var rows = mods.InstalledMods.Values.Select(m => new LauncherModRow(m.Id, m.Name, m.IsBuiltIn));
                    foreach (var row in LauncherModMenu.Order(rows))
                    {
                        var item = new MenuItem
                        {
                            Header = row.Name, ToggleType = MenuItemToggleType.CheckBox,
                            IsChecked = string.Equals(row.Id, mods.ActiveModId, StringComparison.OrdinalIgnoreCase),
                        };
                        var id = row.Id;
                        item.Click += (_, _) => SwitchMod(id);
                        menu.Items.Add(item);
                    }
                    menu.Items.Add(new Separator());
                }
                var manage = new MenuItem { Header = Loc.Get("launcher_mod_manage") };
                // WPF LauncherWindow.xaml.cs:365, :375: a menu row is no Button, so the window-wide click cue misses it.
                manage.Click += (_, _) => { LauncherSfx.Click(); OpenPanel(p => p.OpenModManagerFromLauncher()); };
                menu.Items.Add(manage);
                ModPill.ContextMenu = menu;
                menu.Open(ModPill);
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] mod menu failed"); }
        }

        internal void SwitchMod(string modId)
        {
            if (MainShellWindow.LockdownActive) { Log.Information("[Launcher] mod switch refused under Lockdown"); return; }
            LauncherSfx.Click();
            try
            {
                var panel = Panel;
                if (panel == null) { Log.Warning("[Launcher] mod switch with no main window"); return; }
                panel.SwitchActiveModFromLauncher(modId);
                RefreshMod();
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] mod switch to {Id} failed", modId); }
        }

        /// <summary>WPF LauncherHost.LaunchGame for the destinations this head has. False like WPF :335-375:
        /// the sign-in ask or a game whose gate refused; the leash gate and a panel tab count as handled.</summary>
        /// <param name="cue">False when the caller already played its own sound (Continue): no tile beat, no shake.</param>
        internal bool Play(LauncherCard card, bool cue = true)
        {
            if (!CanStartGame(card.Id) || !Destinations.TryGetValue(card.Id, out var dest)) return false;
            var launchId = LaunchIdFor(card.Id);
            bool game = Games.GameWindow.Games.ContainsKey(launchId);
            bool needsAccount = card.RequiresAccount && !CoreAccount.IsLoggedIn;
            // A panel tab that is locked still opens (its own gate paints the refusal), as WPF's does; a
            // game's gate runs in GameWindow.Launch. A pending leash punishment sends the tile to the gate
            // on the panel first (WPF LauncherHost.cs:360-366).
            bool locked = Locked(dest);
            if (cue) FxPlayBeat(card.Id, needsAccount || locked);
            var step = LauncherRules.Game(needsAccount, locked, MainShellWindow.LeashBlocksGames);
            if (step == LauncherGameStep.SignIn)
            {
                OpenSignIn();
                return false;
            }
            if (step == LauncherGameStep.Leash)
            {
                Log.Information("[Launcher] {Id} waits: a leash punishment is pending", card.Id);
                OpenPanel(p => p.PresentLeashGateFromLauncher());
                return true;
            }
            if (game)
            {
                if (!LaunchGameWindow(launchId)) return false;
                NoteLaunched(card);
                return true;
            }
            OpenPanel(dest.Open);
            NoteLaunched(card);
            return true;
        }

        /// <summary>WPF LauncherHost.LaunchGame (:335): the game opens, then the launcher hides behind it;
        /// the return poll brings the launcher back when the game closes and the panel is not up. A gate
        /// that refused leaves the launcher where it is.</summary>
        private bool LaunchGameWindow(string id)
        {
            var game = Games.GameWindow.Launch(id, duckMainWindow: false);
            HandoffGame(game, id);
            return game != null;
        }

        private void HandoffGame(Window? game, string id)
        {
            if (game == null) return;
            AfterExitBeat(() =>
            {
                bool shell = (game as Games.GameWindow)?.RaceShell?.IsAlive == true;   // the Linux race shell: its session window is never shown
                if (!game.IsVisible && !shell) return;
                Hide();
                if (!shell) game.Activate();
            });
            game.Closed += (_, _) =>
            {
                if (Panel is { IsVisible: true }) return;
                try { Show(); Activate(); }
                catch (Exception ex) { Log.Debug(ex, "[Launcher] return after {Id} failed", id); }
            };
        }

        private static bool Locked((Func<bool> Locked, Action<MainShellWindow> Open) dest)
        {
            try { return dest.Locked(); }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] lock probe threw"); return true; }
        }

        /// <summary>WPF LauncherWindow.OpenSignIn: the panel's login dialog, owned by the launcher.</summary>
        private bool _signingIn;
        internal async void OpenSignIn()
        {
            if (_signingIn || MainShellWindow.LockdownActive) return;
            var panel = Panel;
            if (panel == null) { Log.Warning("[Launcher] sign-in with no main window"); return; }
            _signingIn = true;
            try { await panel.OpenUnifiedLoginDialog(this); }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] sign-in dialog failed"); }
            finally { _signingIn = false; }
            RefreshAccount();
            FriendsChip.UpdatePill();
            RefreshStats();
            BuildTiles();
            StartEntrance();
        }

        internal void BuildTiles()
        {
            ClearHoverComet();
            StopWanderingSheen();
            GamesGrid.Children.Clear();
            _artDrifts.Clear();
            _revealedAtBuild.Clear();
            // The reveal record covers every card, shown or not, so a change behind a closed door still
            // repaints the page when it next opens.
            foreach (var card in OpenableCards)
                _revealedAtBuild[card.Id] = Revealed(card.Id);
            // Only the open door's page is tiled; the doors themselves leave the grid empty.
            foreach (var card in PageCards()) GamesGrid.Children.Add(CreateTile(card));
            ApplyDoorView();
            SeatGrid();   // the wander timer keeps running and picks from the new tiles; the CTA sheen is untouched
        }

        /// <summary>WPF GamesColumn_SizeChanged / FitTiles (LauncherWindow.xaml.cs:550): columns and card
        /// height from LauncherGridLayout; a block that fits sits centred, an overflowing one hangs from
        /// the top and the window grows once to seat it (7.1.5).</summary>
        internal void SeatGrid()
        {
            int count = GamesGrid.Children.Count;
            double width = GamesColumn.Bounds.Width;
            int columns = LauncherGridLayout.Columns(width, count);
            GamesGrid.Columns = columns;
            double height = LauncherGridLayout.TileHeight(LauncherGridLayout.TileWidth(width, columns));
            foreach (var tile in GamesGrid.Children) tile.Height = height;
            double available = GamesScroller.Bounds.Height;
            if (count == 0 || available <= 0 || width <= 0) return;
            double gridHeight = LauncherGridLayout.GridHeight(width, columns, LauncherGridLayout.Rows(count, columns));
            bool scroll = LauncherGridLayout.NeedsScroll(available, gridHeight);
            GamesGrid.VerticalAlignment = scroll ? VerticalAlignment.Top : VerticalAlignment.Center;
            if (scroll) GrowToFitTiles(available, gridHeight);
        }

        private bool _grewToFitTiles;

        /// <summary>WPF GrowToFitTiles (LauncherWindow.xaml.cs:583, 7.1.5): the first time the tiles
        /// overflow, the window grows once (never fighting a hand resize) by the overflow, capped at
        /// the screen's work area and kept centred on it. A short screen keeps the scroller.</summary>
        private void GrowToFitTiles(double available, double gridHeight)
        {
            if (_grewToFitTiles || WindowState != WindowState.Normal || !IsVisible) return;
            _grewToFitTiles = true;
            // No screen known: never grow blind past one.
            if (Screens.ScreenFromWindow(this) is not { } screen) return;
            double scale = screen.Scaling > 0 ? screen.Scaling : 1;
            var wa = screen.WorkingArea;
            double old = Bounds.Height > 0 ? Bounds.Height : Height;
            double grown = LauncherGridLayout.FitWindowHeight(old, available, gridHeight, wa.Height / scale);
            if (grown <= old + 0.5) return;
            // WPF 7.2.2 #1548 (LauncherPlacement.GrowWithin): one placement in pixels, kept wholly inside this
            // monitor's work area on both axes, so the grown window never straddles a monitor seam.
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            var placed = LauncherPlacement.GrowWithin(
                new PxRect(Position.X, Position.Y, LauncherPlacement.ToPx(w, scale), LauncherPlacement.ToPx(old, scale)),
                new PxRect(wa.X, wa.Y, wa.Width, wa.Height), LauncherPlacement.ToPx(grown, scale));
            Height = placed.Height / scale;
            if (placed.Width < LauncherPlacement.ToPx(w, scale)) Width = placed.Width / scale;
            Position = new PixelPoint(placed.Left, placed.Top);
            Log.Debug("[Launcher] grew {Old:0} -> {New:0} px to seat every tile row (placed {X},{Y} {W}x{H}px)",
                old, grown, placed.Left, placed.Top, placed.Width, placed.Height);
        }

        private Border CreateTile(LauncherCard card)
        {
            var dest = Destinations[card.Id];
            bool needsAccount = card.RequiresAccount && !CoreAccount.IsLoggedIn;
            bool locked = !needsAccount && Locked(dest);
            var hue = Color.FromRgb(card.R, card.G, card.B);

            var tile = new Border
            {
                CornerRadius = new CornerRadius(TileRadius),
                Background = Res("SurfaceBgBrush"),
                BorderBrush = locked ? Res("Tier2DiamondBorderBrush") : RimBrush(hue),
                BorderThickness = new Thickness(LauncherGridLayout.TileBorder),
                Margin = new Thickness(LauncherGridLayout.TileMargin),
                ClipToBounds = false,
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = card.Id,
            };

            var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            body.SizeChanged += (_, _) => body.Clip = new RectangleGeometry(new Rect(body.Bounds.Size), TileRadius, TileRadius);

            // --- the art plate: the mod's art, else the glyph plate (WPF Tiles.cs:96-133) ---
            var artSlide = new TranslateTransform();
            var artHost = new Panel { RenderTransform = artSlide, Margin = new Thickness(-7) };
            Image? artImage = null;
            var plate = new Panel { ClipToBounds = true, MinHeight = LauncherGridLayout.MinArtHeight };
            var art = TileArt(card);
            if (art != null)
                artHost.Children.Add(artImage = new Image { Source = art, Stretch = Stretch.UniformToFill });
            else
                BuildGlyphPlate(artHost, card.Glyph, hue);
            plate.Children.Add(artHost);
            var surface = ((ISolidColorBrush)Res("SurfaceBgBrush")).Color;
            plate.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Colors.Transparent, 0),
                        new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 0.55),
                        new GradientStop(Color.FromArgb(0xB0, surface.R, surface.G, surface.B), 0.88),
                        new GradientStop(surface, 1),
                    },
                },
            });
            if (needsAccount) plate.Children.Add(Pill("launcher_pill_sign_in", null, Res("AccentGradientBrush"), Brushes.White, 10));
            else if (locked) plate.Children.Add(Pill("launcher_prime_pill", "🔒", Res("Tier2DiamondBorderBrush"),
                new SolidColorBrush(Color.FromRgb(0x2A, 0x1C, 0x08)), 10));
            if (OpenTablesBadgeFor(card.Id, !needsAccount) is { } openBadge) plate.Children.Add(openBadge);
            if (card.IsNew) plate.Children.Add(Pill("exclusives_badge_new", null, Res("AccentGradientBrush"), Brushes.White,
                needsAccount || locked ? 40 : 10));
            if (LauncherDoorRules.OffersShortcut(card.Door)) plate.Children.Add(ShortcutButton(tile, card.Id));
            body.Children.Add(plate);

            // --- title, blurb, play: fixed heights so every title sits on the same line ---
            var text = new StackPanel
            {
                Margin = new Thickness(16, LauncherGridLayout.TextPadTop, 16, LauncherGridLayout.TextPadBottom),
                Height = LauncherGridLayout.TextHeight - LauncherGridLayout.TextPadTop - LauncherGridLayout.TextPadBottom,
            };
            Grid.SetRow(text, 1);
            var titleBrush = new SolidColorBrush(((ISolidColorBrush)Res("TextLightBrush")).Color);
            text.Children.Add(new TextBlock
            {
                Text = Loc.Get(card.TitleKey), FontFamily = new FontFamily("Fredoka, Segoe UI"), FontSize = 19,
                FontWeight = FontWeight.SemiBold, Foreground = titleBrush,
                Height = LauncherGridLayout.TitleHeight, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            text.Children.Add(new TextBlock
            {
                Text = Loc.Get(card.BlurbKey), FontSize = 14, Margin = new Thickness(0, LauncherGridLayout.BlurbGap, 0, 0),
                Foreground = Res("TextSecondaryBrush"), TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, Height = LauncherGridLayout.BlurbHeight,
            });
            var play = PlayButton(hue, locked, needsAccount);
            HookPress(play);
            play.Click += (_, _) => { if (!MainShellWindow.LockdownActive) Play(card); };
            text.Children.Add(play);
            body.Children.Add(text);

            // WPF Tiles.cs:220 (7.1.5): the WHOLE card is the Play button. A left press must start AND
            // end on the tile; the Play button handles its own press, so nothing fires twice.
            bool armed = false;
            tile.PointerPressed += (_, e) => { if (!e.Handled && e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed) armed = true; };
            tile.PointerExited += (_, _) => armed = false;
            tile.PointerReleased += (_, e) =>
            {
                bool was = armed;
                armed = false;
                if (!was || e.Handled || e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                if (!MainShellWindow.LockdownActive) Play(card);
            };

            var shadow = new Border { CornerRadius = tile.CornerRadius, IsHitTestVisible = false };
            tile.Child = new Panel { Children = { shadow, body } };
            DecorateTileFx(tile, hue, shadow, titleBrush, artSlide, artImage);
            if (locked)
            {
                global::ConditioningControlPanel.Avalonia.Controls.TierFxBorder.SetRimThickness(tile, tile.BorderThickness.Left);
                global::ConditioningControlPanel.Avalonia.Controls.TierFxBorder.SetTier(tile, 2);
            }
            return tile;
        }

        /// <summary>WPF BuildPlayButton: outline at rest, hue fill on hover; Sign in / Locked / Play.</summary>
        private Button PlayButton(Color hue, bool locked, bool needsAccount)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            if (!needsAccount)
                label.Children.Add(new TextBlock
                {
                    Text = locked ? "🔒" : "▶", FontSize = locked ? 13 : 11, Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            label.Children.Add(new TextBlock
            {
                Text = Loc.Get(needsAccount ? "launcher_sign_in" : locked ? "launcher_locked" : "launcher_play"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            IBrush fill = needsAccount ? Res("AccentGradientBrush")
                : locked ? Res("Tier2DiamondBorderBrush")
                : new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Lighten(hue, 0.15), 0), new GradientStop(Darken(hue, 0.75), 1) },
                };
            return new Button
            {
                Content = label,
                Theme = (ControlTheme)this.FindResource("LauncherPlay")!,
                Height = LauncherGridLayout.PlayHeight, Margin = new Thickness(0, LauncherGridLayout.PlayGap, 0, 0),
                Background = fill,
                BorderBrush = new SolidColorBrush(Lighten(hue, 0.25)),
                Foreground = new SolidColorBrush(Lighten(hue, 0.45)),
            };
        }

        private Border Pill(string key, string? icon, IBrush background, IBrush ink, double top)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon != null) row.Children.Add(new TextBlock { Text = icon, FontSize = 10, Margin = new Thickness(0, 0, 5, 0), Foreground = ink });
            row.Children.Add(new TextBlock { Text = Loc.Get(key), FontSize = 11, FontWeight = FontWeight.Bold, FontFamily = DoorFont, Foreground = ink });   // WPF Tiles.cs:322
            return new Border
            {
                Background = background, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 10, 3),
                Margin = new Thickness(12, top, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Child = row,
            };
        }

        /// <summary>WPF Tiles.cs:106-117: the mod's art, else the built-in vector covers, the demo's for the
        /// demo card and the portals cover for the one Breakout card.</summary>
        internal static IImage? TileArt(LauncherCard card)
        {
            IImage? art = Revealed(card.Id) ? ModArt.TryLoad(card.ArtPath, 640) : null;
            return art ?? card.Id switch
            {
                "breakoutdemo" => BreakoutCardArt.Demo,
                "breakout" => BreakoutCardArt.Full,
                _ => null,
            };
        }

        /// <summary>
        /// WPF BuildGlyphPlate (Tiles.cs:335-371): a warm radial in the card's hue, a road drawn in perspective
        /// (lanes converging on a low horizon, a dashed centre line) and the glyph sitting on it with a glow.
        /// The glow is baked once into a picture (<see cref="GlyphGlow"/>), never a live Effect on a tile.
        /// </summary>
        internal static void BuildGlyphPlate(Panel host, string glyph, Color hue)
        {
            host.Background = new RadialGradientBrush
            {
                GradientOrigin = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                Center = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.95, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Lighten(hue, 0.1), 0), new GradientStop(Darken(hue, 0.4), 1) },
            };

            var road = new Canvas { IsHitTestVisible = false, Opacity = 0.22 };
            var ink = Brushes.White;
            void Lane(double x0, double x1) => road.Children.Add(new global::Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Point(x0, 200), EndPoint = new Point(x1, 96), Stroke = ink, StrokeThickness = 1.5,
            });
            // The geometry assumes ~330 x 200 and the Viewbox scales it with the tile.
            Lane(-30, 150); Lane(90, 158); Lane(240, 172); Lane(360, 180);
            road.Children.Add(new global::Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Point(165, 200), EndPoint = new Point(165, 96), Stroke = ink, StrokeThickness = 2,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { 4, 5 },
            });
            road.Children.Add(new global::Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Point(0, 96), EndPoint = new Point(330, 96), Stroke = ink, StrokeThickness = 1, Opacity = 0.6,
            });
            host.Children.Add(new Viewbox
            {
                Stretch = Stretch.Fill, IsHitTestVisible = false,
                Child = new Grid { Width = 330, Height = 200, Children = { road } },
            });

            // The glyph and its glow share one centred box (Opacity 0.95 covers both, as the WPF element's does).
            var face = new TextBlock
            {
                Text = glyph, FontSize = 64, FontFamily = DoorFont, Foreground = Brushes.White, IsHitTestVisible = false,
            };
            var mark = new Panel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12), Opacity = 0.95, IsHitTestVisible = false,
            };
            var env = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier;
            double radius = Math.Min(20, global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.MaxGlowBlurRadius(env));
            if (global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowGlow(env) && GlyphGlow(face, radius) is { } baked)
                mark.Children.Add(new Image
                {
                    Source = baked, Stretch = Stretch.None, Margin = new Thickness(-GlyphGlowPad(radius)), IsHitTestVisible = false,
                    Tag = "glyph-glow",
                });
            mark.Children.Add(face);
            host.Children.Add(mark);
        }

        private static double GlyphGlowPad(double radius) => Math.Ceiling(radius * 1.5);

        private static readonly Dictionary<(string, double), global::Avalonia.Media.Imaging.Bitmap?> GlyphGlows = new();

        /// <summary>The WPF glyph's DropShadowEffect (white, depth 0, opacity 0.6, the tier's blur) rendered ONCE
        /// through <see cref="GlowBake"/> and reused: the tile itself never carries an Effect.</summary>
        private static global::Avalonia.Media.Imaging.Bitmap? GlyphGlow(TextBlock face, double radius)
        {
            if (radius <= 0 || string.IsNullOrEmpty(face.Text)) return null;
            lock (GlyphGlows)
            {
                if (GlyphGlows.TryGetValue((face.Text, radius), out var hit)) return hit;
                global::Avalonia.Media.Imaging.Bitmap? made = null;
                try
                {
                    made = GlowBake.Text(face, Brushes.White,
                        new DropShadowEffect { Color = Colors.White, OffsetX = 0, OffsetY = 0, BlurRadius = radius, Opacity = 0.6 },
                        GlyphGlowPad(radius));
                }
                catch (Exception ex) { Log.Debug(ex, "[Launcher] glyph glow bake failed"); }
                GlyphGlows[(face.Text, radius)] = made;
                return made;
            }
        }

        private IBrush Res(string key) => (IBrush)this.FindResource(key)!;

        /// <summary>WPF RimBrush: the hue at the corners, the glass border between.</summary>
        private IBrush RimBrush(Color hue)
        {
            var glass = ((ISolidColorBrush)Res("GlassBorderBrush")).Color;
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x99, hue.R, hue.G, hue.B), 0),
                    new GradientStop(glass, 0.6),
                    new GradientStop(Color.FromArgb(0x55, hue.R, hue.G, hue.B), 1),
                },
            };
        }

        private static Color Lighten(Color c, double t) => Color.FromRgb(
            (byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));

        private static Color Darken(Color c, double f) => Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
    }
}
