using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos
{
    /// <summary>
    /// The Down the Rabbit Hole hub ("the Dollhouse"): opened from the Lab card. A main menu
    /// lands first; behind it are four tabs — BAG (pocket slots + the whole collection as
    /// clickable tiles), THE TOYBOX (unlock/deepen toys, accessories and habits), SETTINGS
    /// (run setup), and THE LOOKING GLASS (the seamstress's bench, mantras and stats).
    ///
    /// PORTED from ConditioningControlPanel/Chaos/ChaosHubWindow.xaml.cs. What changed and why:
    ///
    ///  - Balances, rank, stats, habits, toys, accessories, charms and her bench read the active
    ///    slot through Core (<c>ChaosMeta</c>, <c>ChaosUpgrades</c>, <c>ChaosLifetimeBoons</c>,
    ///    <c>ChaosBench</c>, <c>RevealService</c>), and train / unlock / deepen / equip / habit
    ///    switch / bench buy spend and save it with WPF's prices and gates (see <c>Shelf</c>).
    ///    The constructor reloads the save via <c>ChaosMeta.Init</c>, except under
    ///    <c>RenderProof.Rendering</c>, where it draws the in-memory state and writes nothing.
    ///    Mantras and the codex read Core discovery state and catalogues; every hub and bench
    ///    ChaosSfx cue (click, tick, equip, unequip, denied, deepen, unlock, reveal chime) plays
    ///    through <c>PlayCue</c>. Lesson/script locks and unlock cards are ported
    ///    (<see cref="ChaosUnlockCardLayer"/>).
    ///  - <c>BuildBench</c> is inlined over Core <c>ChaosBench</c>; first-open reveal flashes
    ///    live in ChaosHubWindow.Reveals.cs; reveal visibility clamps are <c>ApplyReveals</c>, and
    ///    the CCP_CHAOS_DEBUG strip is not carried: a developer surface WPF builds only under that
    ///    environment variable (WPF ChaosHubWindow.Debug.cs:10-21), never on a player's launch.
    ///  - The menu flipbook and WPF's ApplyBreath motion live in ChaosHubWindow.Menu.cs; the Skia fog,
    ///    per-frame glint masks, blooms, sheen and twinkles draw in <see cref="ChaosHubMenuFx"/> and the
    ///    logo's in <see cref="ChaosHubLogoFx"/>, both behind Enhanced FX as in WPF and held still at
    ///    motion Off; the menu music lives in ChaosHubWindow.Music.cs.
    ///  - <c>Visibility</c> -> <c>IsVisible</c>; <c>DragMove()</c> -> <c>BeginMoveDrag(e)</c>;
    ///    <c>MouseLeftButtonDown</c> -> <c>PointerPressed</c>; <c>StateChanged</c> ->
    ///    <c>GetObservable(WindowStateProperty)</c>; <c>ToolTip =</c> -> <c>ToolTip.SetTip</c>;
    ///    <c>FindResource</c> -> <c>this.FindResource</c>; <c>App.Logger</c> -> Serilog's static
    ///    <c>Log</c>; <c>FontWeights.X</c> -> <c>FontWeight.X</c>; <c>Cursors.Hand</c> ->
    ///    <c>new Cursor(StandardCursorType.Hand)</c>.
    ///  - The constructor is parameterless, as in WPF, which also makes it the constructor
    ///    <c>--render-all</c> discovers. It lands on the main menu, exactly as the WPF one does.
    /// </summary>
    public partial class ChaosHubWindow : Window
    {
        // WPF ChaosHubWindow.xaml.cs:30-45: one live hub, released when it closes.
        internal static ChaosHubWindow? Current { get; private set; }

        internal static Func<Window?> OwnerWindow = () => Views.Windows.MainShellWindow.Current;

        // WPF ChaosOverlayWindow.xaml.cs:873-883 and DtrhHostService.cs:949-952.
        internal static void OpenAt(string? tab = null)
        {
            if (ChaosRunHost.IsActive) return;
            var hub = Current;
            if (hub == null)
            {
                hub = new ChaosHubWindow();
                var owner = OwnerWindow();
                // Avalonia requires a visible owner; the launcher can leave the shell hidden.
                if (owner?.IsVisible == true) hub.Show(owner);
                else hub.Show();
            }
            hub.BindShell(OwnerWindow());
            if (tab != null) hub.NavigateTo(tab);
            else hub.Activate();
        }

        // WPF DtrhHostService.cs:950-952 and ChaosOverlayWindow.xaml.cs:880-882 own the hub by the main
        // window, so it closes with it. A hub shown without an owner (hidden shell) follows the shell too.
        private Window? _shell;

        internal void BindShell(Window? shell)
        {
            if (ReferenceEquals(_shell, shell)) return;
            if (_shell != null) _shell.Closed -= ShellClosed;
            _shell = shell;
            if (_shell != null) _shell.Closed += ShellClosed;
        }

        private void ShellClosed(object? sender, EventArgs e) => Close();

        private static readonly Random _rng = new();
        private int _waves = 5;

        // ---- palette (the same literals the WPF code-behind builds brushes from) ----
        private static readonly Color Gold = Color.FromRgb(0xFF, 0xD7, 0x00);
        private static readonly Color BoonAccent = Color.FromRgb(0xE8, 0x43, 0x93);
        private static readonly IBrush White = Brushes.White;
        private static readonly IBrush BodyText = new ImmutableSolidColorBrush(Color.FromRgb(0xAA, 0xB8, 0xB8));
        private static readonly IBrush FlavorText = new ImmutableSolidColorBrush(Color.FromArgb(0xCC, 0xB0, 0xB0, 0xC8));
        private static readonly IBrush MutedText = new ImmutableSolidColorBrush(Color.FromRgb(0x88, 0xA0, 0xC0));
        private static readonly IBrush DimText = new ImmutableSolidColorBrush(Color.FromRgb(0x77, 0x77, 0x90));
        private static readonly IBrush RowBg = new ImmutableSolidColorBrush(Color.FromRgb(0x22, 0x1F, 0x40));
        private static readonly IBrush CardBg = new ImmutableSolidColorBrush(Color.FromRgb(0x1C, 0x1A, 0x36));
        private static readonly IBrush GoldBrush = new ImmutableSolidColorBrush(Gold);

        private const double TILE = 96;

        // ---- named parts (WPF got these as generated fields; Avalonia looks them up) ----
        private readonly Grid _dollhouseView, _menuView, _menuLeftCol, _panelImprove, _titleBar, _menuArtClip;
        private readonly Border _menuArtPanel, _menuOptions, _menuHowTo, _dragBar, _herCornerCard, _howToImageBox;
        private readonly StackPanel _menuTitleBar;
        private readonly ToggleButton _tabLoadout, _tabEnhance, _tabRun, _tabImprove, _tabDiary, _tglTesting;
        private readonly ToggleButton _segMedium, _segHard, _segExtreme;
        private readonly Control _panelLoadout, _panelEnhance, _panelRun, _panelDiary;
        private readonly StackPanel _testingBody, _pocketSlotsHost, _boonHostSkills, _boonHostAccessories;
        private readonly StackPanel _habitsHost, _herCornerHost, _improvementsHost, _mantrasHost, _diaryHost;
        private readonly StackPanel _howToBody, _howToDots;
        private readonly Panel _grpDifficulty, _grpLength, _grpMotion, _grpPool;
        private readonly UniformGrid _tilesAccessories, _tilesSkills, _tilesHabits;
        private readonly TextBlock _txtHint, _txtRank, _txtSparks, _txtGold, _menuRank, _menuSparks, _menuGold;
        private readonly TextBlock _txtAccCount, _txtSkillCount, _txtHabitCount, _txtWaves;
        private readonly IconGlyph _menuMuteIcon;
        private readonly TextBlock _stSparks, _stRuns, _stTimeUnder, _stBestScore, _stBestCombo, _stDefused, _stTimeHeld;
        private readonly TextBlock _howToStep, _howToTitle, _hdrDiary;
        private readonly Button _howToBack, _howToNext, _btnMenuStory;
        private readonly CheckBox _chkShake, _chkFlashes, _chkSkiaFx, _chkPinTop, _chkSharedHost, _chkAnnouncer;
        private readonly CheckBox _chkNarrative, _chkBackdrop, _chkTunnel, _chkBoonDraft, _chkCurses, _chkDarters;
        private readonly CheckBox _optFullscreen;
        private readonly Slider _sldShake, _sldEffect, _sldBackdropOpacity;
        private readonly ComboBox _cmbAccKey1, _cmbAccKey2;

        /// <summary>The non-clickable unlock-card layer every purchase announces itself on.</summary>
        internal ChaosUnlockCardLayer UnlockCards { get; }

        private T Part<T>(string name) where T : Control => this.FindControl<T>(name)
            ?? throw new InvalidOperationException($"ChaosHubWindow: no '{name}' in the XAML");

        internal static Action<string, float> PlayCue = ChaosOverlayWindow.ChaosSfx.Play;
        private bool _uiSoundsReady;

        public ChaosHubWindow()
        {
            AddHandler(Button.ClickEvent, (_, _) => { if (_uiSoundsReady) PlayCue("ui_click", 0.3f); }, RoutingStrategies.Bubble, true);
            // Init runs WPF's on-load refunds/sanitize, which can save. A render draws the
            // in-memory state instead, so --render-all never writes a real profile.
            if (!RenderProof.Rendering) ChaosMeta.Init();
            AvaloniaXamlLoader.Load(this);
            var logo = ChaosArt.TryLoad(ChaosArt.FilePath("menu_logo.png"));
            Part<Image>("MenuLogoImage").Source = logo;
            Part<StackPanel>("MenuLogoFallback").IsVisible = logo == null;
            // WPF ChaosHubWindow.xaml.cs:108-118: optional title and dollhouse art.
            var banner = ChaosArt.MenuImage("banner.png");
            Part<Image>("BannerImage").Source = banner;
            Part<Image>("BannerImage").IsVisible = banner != null;
            var backdrop = ChaosArt.Resolve("hub", "backdrop");
            Part<Image>("HubBackdrop").Source = backdrop;
            Part<Image>("HubBackdrop").IsVisible = backdrop != null;

            _dollhouseView = Part<Grid>("DollhouseView");
            UnlockCards = new ChaosUnlockCardLayer(Part<Grid>("UnlockCardLayer"));
            // A --render-all instance is never shown, so it never becomes the live hub.
            if (!RenderProof.Rendering) Current = this;
            Closed += (_, _) =>
            {
                BindShell(null);
                UnlockCards.Stop();
                StopRevealFlashes();
                foreach (var timer in _balanceAnims.Values) timer.Stop();
                _balanceAnims.Clear();
                _balanceTickOwner = null;
                StopMenuArt();
                if (ReferenceEquals(Current, this)) Current = null;
            };
            _menuView = Part<Grid>("MenuView");
            _menuLeftCol = Part<Grid>("MenuLeftCol");
            _panelImprove = Part<Grid>("PanelImprove");
            _titleBar = Part<Grid>("TitleBar");
            _menuArtClip = Part<Grid>("MenuArtClip");
            _menuArtPanel = Part<Border>("MenuArtPanel");
            _menuOptions = Part<Border>("MenuOptions");
            _menuHowTo = Part<Border>("MenuHowTo");
            _dragBar = Part<Border>("DragBar");
            _herCornerCard = Part<Border>("HerCornerCard");
            _howToImageBox = Part<Border>("HowToImageBox");
            _menuTitleBar = Part<StackPanel>("MenuTitleBar");
            _tabLoadout = Part<ToggleButton>("TabLoadout");
            _tabEnhance = Part<ToggleButton>("TabEnhance");
            _tabRun = Part<ToggleButton>("TabRun");
            _tabImprove = Part<ToggleButton>("TabImprove");
            _tabDiary = Part<ToggleButton>("TabDiary");
            _tglTesting = Part<ToggleButton>("TglTesting");
            _tglTesting.Content = TestingLabel(false);
            _segMedium = Part<ToggleButton>("SegMedium");
            _segHard = Part<ToggleButton>("SegHard");
            _segExtreme = Part<ToggleButton>("SegExtreme");
            _panelLoadout = Part<ScrollViewer>("PanelLoadout");
            _panelEnhance = Part<ScrollViewer>("PanelEnhance");
            _panelRun = Part<ScrollViewer>("PanelRun");
            _panelDiary = Part<ScrollViewer>("PanelDiary");
            _testingBody = Part<StackPanel>("TestingBody");
            _pocketSlotsHost = Part<StackPanel>("PocketSlotsHost");
            _boonHostSkills = Part<StackPanel>("BoonHostSkills");
            _boonHostAccessories = Part<StackPanel>("BoonHostAccessories");
            _habitsHost = Part<StackPanel>("HabitsHost");
            _herCornerHost = Part<StackPanel>("HerCornerHost");
            _improvementsHost = Part<StackPanel>("ImprovementsHost");
            _mantrasHost = Part<StackPanel>("MantrasHost");
            _diaryHost = Part<StackPanel>("DiaryHost");
            _howToBody = Part<StackPanel>("HowToBody");
            _howToDots = Part<StackPanel>("HowToDots");
            _grpDifficulty = Part<StackPanel>("GrpDifficulty");
            _grpLength = Part<StackPanel>("GrpLength");
            _grpMotion = Part<StackPanel>("GrpMotion");
            _grpPool = Part<WrapPanel>("GrpPool");
            _tilesAccessories = Part<UniformGrid>("TilesAccessories");
            _tilesSkills = Part<UniformGrid>("TilesSkills");
            _tilesHabits = Part<UniformGrid>("TilesHabits");
            _txtHint = Part<TextBlock>("TxtHint");
            _txtRank = Part<TextBlock>("TxtRank");
            _txtSparks = Part<TextBlock>("TxtSparks");
            _txtGold = Part<TextBlock>("TxtGold");
            _menuRank = Part<TextBlock>("MenuRank");
            _menuSparks = Part<TextBlock>("MenuSparks");
            _menuGold = Part<TextBlock>("MenuGold");
            _txtAccCount = Part<TextBlock>("TxtAccCount");
            _txtSkillCount = Part<TextBlock>("TxtSkillCount");
            _txtHabitCount = Part<TextBlock>("TxtHabitCount");
            _txtWaves = Part<TextBlock>("TxtWaves");
            _menuMuteIcon = Part<IconGlyph>("MenuMuteIcon");
            _stSparks = Part<TextBlock>("StSparks");
            _stRuns = Part<TextBlock>("StRuns");
            _stTimeUnder = Part<TextBlock>("StTimeUnder");
            _stBestScore = Part<TextBlock>("StBestScore");
            _stBestCombo = Part<TextBlock>("StBestCombo");
            _stDefused = Part<TextBlock>("StDefused");
            _stTimeHeld = Part<TextBlock>("StTimeHeld");
            _howToStep = Part<TextBlock>("HowToStep");
            _howToTitle = Part<TextBlock>("HowToTitle");
            _hdrDiary = Part<TextBlock>("HdrDiary");
            _howToBack = Part<Button>("HowToBack");
            _howToNext = Part<Button>("HowToNext");
            _btnMenuStory = Part<Button>("BtnMenuStory");
            _chkShake = Part<CheckBox>("ChkShake");
            _chkFlashes = Part<CheckBox>("ChkFlashes");
            _chkSkiaFx = Part<CheckBox>("ChkSkiaFx");
            _chkPinTop = Part<CheckBox>("ChkPinTop");
            _chkSharedHost = Part<CheckBox>("ChkSharedHost");
            _chkAnnouncer = Part<CheckBox>("ChkAnnouncer");
            _chkNarrative = Part<CheckBox>("ChkNarrative");
            _chkBackdrop = Part<CheckBox>("ChkBackdrop");
            _chkTunnel = Part<CheckBox>("ChkTunnel");
            _chkBoonDraft = Part<CheckBox>("ChkBoonDraft");
            _chkCurses = Part<CheckBox>("ChkCurses");
            _chkDarters = Part<CheckBox>("ChkDarters");
            _optFullscreen = Part<CheckBox>("OptFullscreen");
            _sldShake = Part<Slider>("SldShake");
            _sldEffect = Part<Slider>("SldEffect");
            _sldBackdropOpacity = Part<Slider>("SldBackdropOpacity");
            _cmbAccKey1 = Part<ComboBox>("CmbAccKey1");
            _cmbAccKey2 = Part<ComboBox>("CmbAccKey2");

            // The three drag strips. WPF hooked MouseLeftButtonDown -> DragMove().
            foreach (var strip in new Control[] { _titleBar, _menuTitleBar, _dragBar })
                strip.PointerPressed += DragWindow;
            _menuArtClip.PointerPressed += MenuArt_Click;
            _menuHowTo.PointerPressed += HowTo_Backdrop_Click;
            _hdrDiary.PointerPressed += Diary_PopOut;

            // WPF: StateChanged += OnHubStateChanged. Avalonia has no such event.
            this.GetObservable(WindowStateProperty).Subscribe(new AnonymousObserver<WindowState>(OnHubStateChanged));

            LoadFromSettings();
            BuildHabits();
            BuildLifetimeBoons();
            BuildLoadoutTiles();
            BuildBench();
            BuildHerCorner();
            BuildMantras();
            BuildDiary();
            RefreshTopBar();
            RefreshStats();
            ApplyUnlocks();
            ShowTab("loadout");
            _btnMenuStory.IsEnabled = StoryModeEnabled;   // greyed until story ships
            UpdateMuteIcon(CoreSettings.Current.ChaosMenuMusicMuted);
            SetupMenuMotion();   // before ShowMenuView, which starts the menu art
            ShowMenuView();      // the main menu is the landing view; the dollhouse waits behind it
            _uiSoundsReady = true;
            Opened += (_, _) => { IntroShown = OnHubOpenedReveals(); FireHubGreeting(); };   // WPF ChaosHubWindow.xaml.cs:81 Loaded
        }

        private bool _dollhouseBeatsFired;

        /// <summary>The first-open pass, awaited by tests. Null until the window opened.</summary>
        internal System.Threading.Tasks.Task? IntroShown { get; private set; }

        /// <summary>WPF ChaosHubWindow.Reveals.cs:139-153: the first hub open ever shows the intro card
        /// modally BEFORE anything else speaks, then marks <c>SeenIntroGuide</c> and saves - on any
        /// close, panic included, exactly as WPF's ShowDialog returned. A render never opens it.
        /// Then the first-open bark and hub_open reveal pass run, in WPF order.</summary>
        internal async System.Threading.Tasks.Task OnHubOpenedReveals()
        {
            if (_dollhouseBeatsFired || RenderProof.Rendering) return;
            _dollhouseBeatsFired = true;
            ChaosIntroWindow? intro = null;
            try
            {
                if (!ChaosMeta.State.SeenIntroGuide)
                {
                    intro = new ChaosIntroWindow();
                    await intro.ShowDialogSafe(this);
                    ChaosMeta.State.SeenIntroGuide = true;
                    ChaosMeta.Save();
                }
            }
            catch (Exception ex) { Log.Warning("Chaos intro guide failed ({E})", ex.Message); }
            if (_revealClosed) return; // A closed hub must not start FX after the modal returns.
            // WPF's modal ignored panic, so it never reached here on one. After a panic she must not
            // speak or chime: SeenDollhouse and the pending reveals wait for the next open.
            if (intro?.ClosedByPanic == true) return;
            try
            {
                if (!ChaosMeta.State.SeenDollhouse)
                {
                    ChaosMeta.State.SeenDollhouse = true;
                    ChaosMeta.Save();
                    Platform.BarkHead.Engine?.Raise("ChaosDollhouseFirstOpen");
                }
            }
            catch (Exception ex) { Log.Debug("Dollhouse first-open beat: {E}", ex.Message); }
            RunRevealFlashes();
        }

        /// <summary>WPF <c>ChaosModeService.StoryModeEnabled</c> (false in 7.4.5): one switch for both heads' run and hub.</summary>
        private static bool StoryModeEnabled => ChaosRunHost.StoryModeEnabled;

        /// <summary>WPF FireHubGreeting (ChaosHubWindow.xaml.cs:87-106): the Madam's hub-return card, a short beat after
        /// the hub paints. Silent while Story is off or the player has the narrative off.</summary>
        private void FireHubGreeting()
        {
            try
            {
                if (!StoryModeEnabled) return;
                if (CoreSettings.Current?.NarrativeModeEnabled != true) return;
                DispatcherTimer.RunOnce(() =>
                {
                    if (!ReferenceEquals(Current, this)) return;   // the hub closed in the meantime
                    ChaosNarrativeHooks.OnHubMoment("hub_return", new ChaosNarrativeContext { RankIndex = (int)ChaosMeta.RankIndex });
                }, TimeSpan.FromMilliseconds(350));
            }
            catch (Exception ex) { Log.Debug("ChaosHub.FireHubGreeting: {E}", ex.Message); }
        }

        /// <summary>Avalonia's <c>IObservable.Subscribe</c> wants an observer; this is the
        /// smallest one that calls back. (Avalonia's own ReactiveUI helpers are not referenced.)</summary>
        private sealed class AnonymousObserver<T> : IObserver<T>
        {
            private readonly Action<T> _onNext;
            public AnonymousObserver(Action<T> onNext) => _onNext = onNext;
            public void OnCompleted() { }
            public void OnError(Exception error) { }
            public void OnNext(T value) => _onNext(value);
        }

        // ============================ tabs / gating ============================

        private void ApplyUnlocks()
        {
            // All four tabs render from the first visit (the drops cost is the real gate, and
            // run setup must be reachable before run #1).
            _tabLoadout.IsEnabled = true;
            _tabEnhance.IsEnabled = true;
            _tabRun.IsEnabled = true;
            _tabImprove.IsEnabled = true;
            ApplyReveals();   // WPF xaml.cs:73-74: ApplyUnlocks, then the reveal gates on top
        }

        private const string RevealWallTip = "there's a wall here that isn't quite a wall.";

        /// <summary>WPF ChaosHubWindow.Reveals.cs:54-132 (ported from #4013): hide or show every
        /// gated surface from the current reveal state. Presentation only, never writes settings.</summary>
        internal void ApplyReveals()
        {
            try
            {
                // The Looking Glass is greyed behind a "???" wall, not hidden, until Slipping.
                bool glass = RevealService.IsUnlocked(RevealIds.TabLookingGlass);
                _tabImprove.IsEnabled = glass;
                _tabImprove.Opacity = glass ? 1.0 : 0.40;
                _tabImprove.Content = glass ? "the Looking Glass" : Glyphed(13, "???", IconKind.LockClosed);
                // WPF Reveals.cs:66-72: the locked wall gets a rich ChaosTips card.
                if (glass) ToolTip.SetTip(_tabImprove, null);
                else ChaosOverlayWindow.ChaosTips.Attach(_tabImprove, "???", RevealWallTip,
                    ChaosRanks.RankSpecifics(ChaosRank.Slipping, ChaosMeta.State.RunsCompleted));
                ToolTip.SetShowOnDisabled(_tabImprove, !glass);
                if (!glass && _tabImprove.IsChecked == true) ShowTab("loadout");

                // Toybox shelves follow the sewn pockets; the bag grids mirror them.
                bool toys = RevealService.IsUnlocked(RevealIds.SectionToys);
                bool accessories = RevealService.IsUnlocked(RevealIds.SectionAccessories);
                foreach (var name in new[] { "HdrToys", "BoonHostSkills", "CardBagToys" }) Part<Control>(name).IsVisible = toys;
                foreach (var name in new[] { "HdrAccessories", "BoonHostAccessories", "CardBagAccessories" }) Part<Control>(name).IsVisible = accessories;
                Part<Control>("StubToys").IsVisible = !toys;
                Part<Control>("StubAccessories").IsVisible = !accessories;
                // WPF Reveals.cs:46-49.
                ChaosOverlayWindow.ChaosTips.Attach(Part<Control>("StubToys"), "???", RevealWallTip,
                    "opens with your first toy pocket. she sews pockets for gold (her corner, later her bench).");
                ChaosOverlayWindow.ChaosTips.Attach(Part<Control>("StubAccessories"), "???", RevealWallTip,
                    "opens with your first accessory pocket. she sews pockets for gold (her corner, later her bench).");

                _herCornerCard.IsVisible = RevealService.IsUnlocked(RevealIds.HerCorner);
                if (_herCornerCard.IsVisible) BuildHerCorner();

                // A hidden pill cannot stay the selection: clamp on screen only (_diffAutoClamped
                // keeps SaveToSettings from writing the fallback over the saved choice).
                _segMedium.IsVisible = RevealService.IsUnlocked(RevealIds.PillTeasing);
                _segHard.IsVisible = RevealService.IsUnlocked(RevealIds.PillRelentless);
                if ((!_segMedium.IsVisible && _segMedium.IsChecked == true) || (!_segHard.IsVisible && _segHard.IsChecked == true))
                {
                    SetSegment(_grpDifficulty, "Easy");
                    _diffAutoClamped = true;
                }

                // Looking Glass internals are bench purchases; don't strand the player on a vanished tab.
                Part<Border>("CardMantras").IsVisible = RevealService.IsUnlocked(RevealIds.StartPicker);
                _tabDiary.IsVisible = DiaryUnlocked;
                if (!DiaryUnlocked && _tabDiary.IsChecked == true) ShowTab("loadout");
                bool stats = RevealService.IsUnlocked(RevealIds.StatsPanel);
                Part<Control>("HdrStats").IsVisible = stats;
                Part<Control>("StatsGrid").IsVisible = stats;

                // Toy keybinds mirror the sewn pockets: none = no hints at all.
                int pockets = ChaosMeta.SlotsFor(ChaosBoonCategory.Skill);
                Part<Control>("CardKeybinds").IsVisible = pockets >= 1;
                Part<Control>("RowToyKey2").IsVisible = pockets >= 2;
                Part<TextBlock>("TxtKeybindsSub").Text = pockets >= 2
                    ? "your equipped toys fire on these, mid-descent."
                    : "your equipped toy fires on this, mid-descent. the second pocket isn't sewn yet.";
                Part<TextBlock>("TxtPocketsSub").Text = ChaosMeta.State.ToyPockets + ChaosMeta.State.AccessoryPockets == 0
                    ? "you fall in with empty hands, for now."
                    : "what you take down with you. choose like it matters.";
            }
            catch (Exception ex) { Log.Warning("ApplyReveals failed ({E})", ex.Message); }
        }

        private void Tab_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton { IsEnabled: true } tb) ShowTab(tb.Tag?.ToString() ?? "loadout");
            else if (sender is ToggleButton tb2) tb2.IsChecked = false;
        }

        private void ShowTab(string tag)
        {
            // The old Habits tab folded into the Toybox; external callers may still ask for it.
            if (tag == "habits") tag = "enhance";
            if (tag == "improve" && !_tabImprove.IsEnabled) tag = "loadout";
            // The diary lives behind its own reveal — nothing met yet, nothing to read.
            if (tag == "diary" && !DiaryUnlocked) tag = "loadout";

            _panelLoadout.IsVisible = tag == "loadout";
            _panelEnhance.IsVisible = tag == "enhance";
            _panelRun.IsVisible     = tag == "run";
            _panelImprove.IsVisible = tag == "improve";
            _panelDiary.IsVisible   = tag == "diary";

            _tabLoadout.IsChecked = tag == "loadout";
            _tabEnhance.IsChecked = tag == "enhance";
            _tabRun.IsChecked     = tag == "run";
            _tabImprove.IsChecked = tag == "improve";
            _tabDiary.IsChecked   = tag == "diary";

            _txtHint.Text = tag switch
            {
                "loadout" => "click a tile to slip it into a pocket. + takes you where it's sold.",
                "enhance" => "spend your emotes. deepen what you like.",
                "run"     => "dress up the fall, then FALL IN.",
                "improve" => "the bench, the mantras, how far you've fallen.",
                "diary"   => "everything you've met down there. click an entry to pop it out.",
                _ => "",
            };
        }

        /// <summary>WPF xaml.cs:174: the Diary is a bench purchase (Core reveal).</summary>
        private static bool DiaryUnlocked => RevealService.IsUnlocked(RevealIds.Diary);

        /// <summary>WPF "🧪 testing options ▸/▾": a Tier-2 violet beaker and a fold chevron.</summary>
        private static StackPanel TestingLabel(bool open)
        {
            var label = Glyphed(13, IconKind.Beaker, "testing options", open ? IconKind.ChevronDown : IconKind.ChevronRight);
            label.Children[0].Bind(IconGlyph.ForegroundProperty, label.Children[0].GetResourceObservable(IconBrushes.Tier2));
            return label;
        }

        /// <summary>Settings tab: fold the dev/test knobs (bubble pool, mantra toggles, loops)
        /// in and out. Collapsed every open — the casual read stays short.</summary>
        private void TestingToggle_Click(object? sender, RoutedEventArgs e)
        {
            bool open = _tglTesting.IsChecked == true;
            _testingBody.IsVisible = open;
            _tglTesting.Content = TestingLabel(open);
        }

        /// <summary>A + tile wants to take the player shopping.</summary>
        private void JumpToTab(string tag) => ShowTab(tag);

        /// <summary>External navigation (the loadout sidebar's empty "+" tiles): switch tab and
        /// bring the Dollhouse forward.</summary>
        public void NavigateTo(string tag)
        {
            ShowTab(tag);
            try { Activate(); } catch { /* not shown yet */ }
        }

        // ============================ top bar / stats ============================

        private int _shownSparks = -1, _shownGold = -1;
        private readonly Dictionary<TextBlock, DispatcherTimer> _balanceAnims = new();
        private DispatcherTimer? _balanceTickOwner;

        private void RefreshTopBar()
        {
            AnimateBalance(_txtSparks, _shownSparks, Live.Sparks);
            AnimateBalance(_txtGold, _shownGold, Live.Gold);
            _shownSparks = Live.Sparks;
            _shownGold = Live.Gold;
            _txtRank.Text = LiveRank;
            // mirror onto the main-menu chips (plain text; the animated balance lives on the top bar)
            _menuRank.Text = LiveRank;
            _menuSparks.Text = MenuChipNumber(Live.Sparks);
            _menuGold.Text = MenuChipNumber(Live.Gold);
            RefreshTabBadges();   // every balance change re-counts what the shelves can sell
        }

        /// <summary>WPF ChaosHubWindow.xaml.cs:210: the menu chips print the plain number (no group
        /// separator); only the animated top bar and the stats sheet use N0.</summary>
        internal static string MenuChipNumber(int value) => value.ToString(System.Globalization.CultureInfo.CurrentCulture);

        /// <summary>Signposting on the shop tabs: a small count of what's buyable RIGHT NOW
        /// (drops purchases on the Toybox, gold purchases on the Looking Glass) — the answer
        /// to "is there anything for me in there?" without scanning four shelves.</summary>
        private void RefreshTabBadges()
        {
            SetTabBadge(_tabEnhance, "the Toybox", CountAffordableToybox());
            // A walled Looking Glass keeps its "???" face; WPF's badge refresh rewrote it.
            if (_tabImprove.IsEnabled) SetTabBadge(_tabImprove, "the Looking Glass", CountAffordableBench());
        }

        private static void SetTabBadge(ToggleButton tab, string label, int count)
        {
            if (count <= 0)
            {
                tab.Content = label;
                ToolTip.SetTip(tab, null);
                return;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new Border
            {
                Background = new SolidColorBrush(BoonAccent),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = count.ToString(), Foreground = White, FontSize = 10.5, FontWeight = FontWeight.Bold },
            });
            tab.Content = row;
            ToolTip.SetTip(tab, count == 1 ? "1 thing you can afford right now" : $"{count} things you can afford right now");
        }

        /// <summary>Drops purchases buyable this instant: untrained habits + boon unlocks +
        /// boon level-ups — the same gates the shelf buttons enforce.</summary>
        private static int CountAffordableToybox()
        {
            // WPF xaml.cs:249, same gates the shelf buttons enforce (lesson, rank, her script).
            int n = 0;
            foreach (var u in ChaosUpgrades.All)
                if (!ChaosMeta.IsOwned(u.Id) && !ChaosMeta.IsPurchaseRankLocked(u.Id)
                    && !ChaosLessons.IsLessonBlocked(u.Id) && ChaosMeta.CanAfford(u.Id)) n++;
            foreach (var b in ChaosLifetimeBoons.LegacyAll)
            {
                int level = ChaosMeta.BoonLevel(b.Id);
                if (level <= 0)
                {
                    if (!ChaosMeta.IsBoonRankLocked(b.Id) && !ChaosMeta.IsAccessoryScriptLocked(b.Id)
                        && !ChaosLessons.IsLessonBlocked(b.Id) && ChaosMeta.CanAffordUnlock(b.Id)) n++;
                }
                else if (level < b.MaxLevel && !ChaosMeta.IsCapstonePurchaseRankLocked(b.Id)
                         && ChaosMeta.CanAffordUpgrade(b.Id)) n++;
            }
            return n;
        }

        /// <summary>Gold purchases buyable this instant at her bench (rank + reveal gated).</summary>
        private static int CountAffordableBench() =>
            ChaosBench.Items.Count(i => !ChaosBench.IsOwned(i) && !ChaosBench.IsRankShort(i) && !ChaosBench.IsHazy(i) && Live.Gold >= i.Cost);

        /// <summary>Roll a top-bar balance from its last shown value to the new one (~500ms) so
        /// spending visibly *costs* — first paint just snaps. WPF layers a soft tick cue under it.</summary>
        private void AnimateBalance(TextBlock tb, int from, int to)
        {
            if (_balanceAnims.TryGetValue(tb, out var old))
            {
                old.Stop();
                _balanceAnims.Remove(tb);
                if (ReferenceEquals(_balanceTickOwner, old)) _balanceTickOwner = null;
            }
            if (from < 0 || from == to || !IsLoaded)
            {
                tb.Text = to.ToString("N0");
                return;
            }

            const int DURATION_MS = 500, FRAME_MS = 33;
            int elapsed = 0, lastTick = -90;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FRAME_MS) };
            _balanceAnims[tb] = timer;
            _balanceTickOwner ??= timer;
            timer.Tick += (_, _) =>
            {
                elapsed += FRAME_MS;
                if (elapsed >= DURATION_MS)
                {
                    timer.Stop();
                    _balanceAnims.Remove(tb);
                    if (ReferenceEquals(_balanceTickOwner, timer)) _balanceTickOwner = null;
                    tb.Text = to.ToString("N0");
                    return;
                }
                double eased = 1 - Math.Pow(1 - elapsed / (double)DURATION_MS, 3);
                tb.Text = ((int)Math.Round(from + (to - from) * eased)).ToString("N0");
                if (ReferenceEquals(_balanceTickOwner, timer) && elapsed - lastTick >= 90)
                {
                    lastTick = elapsed;
                    PlayCue("count_tick", 0.4f);
                }
            };
            timer.Start();
        }

        private void RefreshStats()
        {
            _stSparks.Text = Live.Sparks.ToString("N0");
            _stRuns.Text = Live.RunsCompleted.ToString("N0");
            _stTimeUnder.Text = FormatPlaytime(Live.TotalRunSeconds);
            _stBestScore.Text = Live.BestScore.ToString("N0");
            _stBestCombo.Text = Live.BestCombo.ToString("N0");
            _stDefused.Text = Live.TotalDefused.ToString("N0");
            _stTimeHeld.Text = FormatPlaytime(Live.TotalChannelSeconds);
        }

        private static string FormatPlaytime(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m {t.Seconds}s";
        }

        // ============================ habits (the Toybox) ============================

        private static Color BranchColor(string branch) => branch switch
        {
            "Control" => Color.FromRgb(0x49, 0xB6, 0xE8),
            "Greed"   => Color.FromRgb(0xE8, 0xB4, 0x43),
            "Depth"   => Color.FromRgb(0x8B, 0x5C, 0xF6),
            _         => Color.FromRgb(0xE8, 0x43, 0x93)
        };

        private static string BranchLabel(string branch) => branch switch
        {
            "Control" => "RESTRAINT",
            "Greed"   => "CRAVING",
            _         => "DEPTH",
        };

        /// <summary>One grouped list of the trainable passives — untrained rows sell, trained
        /// rows toggle on/off.</summary>
        private void BuildHabits()
        {
            _habitsHost.Children.Clear();
            foreach (var u in Shelf.Habits) _habitsHost.Children.Add(BuildUpgradeRow(u));
            foreach (var b in Shelf.Charms) _habitsHost.Children.Add(BuildLifetimeBoonRow(b, habitVoice: true));
        }

        /// <summary>One habit card, in the same dress as the boon rows (72px art, big card,
        /// gold edge while switched on) — the Habits list is one cohesive shelf.</summary>
        private Border BuildUpgradeRow(SampleHabit u)
        {
            bool owned = u.Owned;
            bool afford = Live.Sparks >= u.Cost;
            bool on = owned && u.On;
            var accent = BranchColor(u.Branch);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            // ---- icon: shipped art, or a branch-tinted glyph ----
            var icon = ArtIcon(UpgradeArt(u), u.Glyph, 72, 14, accent, owned ? 1.0 : 0.5);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            // ---- middle: name + desc + flavor + branch tag ----
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = u.Name, Foreground = White, FontSize = 14, FontWeight = FontWeight.SemiBold });
            mid.Children.Add(new TextBlock { Text = u.Desc, Foreground = BodyText, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            if (!string.IsNullOrEmpty(u.Flavor))
                mid.Children.Add(new TextBlock
                {
                    Text = u.Flavor, FontStyle = FontStyle.Italic, FontSize = 11,
                    Foreground = FlavorText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
                });
            mid.Children.Add(new TextBlock
            {
                Text = BranchLabel(u.Branch).ToLowerInvariant(),
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, accent.R, accent.G, accent.B)),
                FontSize = 10.5, FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 6, 0, 0)
            });
            Grid.SetColumn(mid, 1);
            grid.Children.Add(mid);

            // ---- right: ON badge + on/off toggle, or the Train buy button ----
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Width = 132 };
            if (owned)
            {
                if (on) right.Children.Add(StateBadge("ON"));
                var toggle = StepperButton(on ? "switch off" : "switch on", u.Id);
                ChaosOverlayWindow.ChaosTips.AttachCard(toggle, u.Name, on ? "switched on — shapes your next descent." : "switched off — sits out the descent.", accent: accent);   // WPF :462
                toggle.Click += HabitToggle_Click;
                right.Children.Add(toggle);
            }
            else if (ChaosLessons.IsLessonBlocked(u.Id))
                right.Children.Add(BuildLessonLockPanel(u.Id, accent));
            else
            {
                // WPF ChaosHubWindow.xaml.cs:463-482: lesson first, then rank.
                bool rankLocked = ChaosMeta.IsPurchaseRankLocked(u.Id);
                var train = BuyButton(Glyphed(13, "Train", IconKind.Sparkle, $"{u.Cost}"), u.Id, afford && !rankLocked, Buy_Click);
                if (rankLocked)
                {
                    ToolTip.SetTip(train, RankLockedTip + "\n" + ChaosRanks.RankSpecifics(ChaosRank.Devoted, ChaosMeta.State.RunsCompleted));
                    ToolTip.SetShowOnDisabled(train, true);
                }
                right.Children.Add(train);
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            return ShelfCard(grid, on, owned, accent);
        }

        /// <summary>WPF ChaosHubWindow.Lessons.cs:25-81: exact progress and mechanics,
        /// with no purchase button until the lesson is complete.</summary>
        private static Control BuildLessonLockPanel(string id, Color accent)
        {
            var def = ChaosLessons.ById(id);
            if (def == null) return new StackPanel();
            long target = Math.Max(1, def.Target);
            long progress = Math.Clamp(ChaosLessons.Progress(id), 0, target);
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            line.Children.Add(new IconGlyph { Kind = IconKind.LockClosed, Size = 13, Margin = new Thickness(0, 0, 5, 0) });
            var text = new TextBlock
            {
                Text = Loc.Get($"chaos_lesson_{id}_text"), FontSize = 10.5, FontStyle = FontStyle.Italic,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB0, accent.R, accent.G, accent.B)),
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right,
            };
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            panel.Children.Add(line);
            panel.Children.Add(new Border
            {
                Width = 120, Height = 7, CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x26, 0x4C)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 7, 0, 4),
                Child = new Border
                {
                    Width = progress <= 0 ? 0 : Math.Max(7, 120.0 * progress / target),
                    CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Left,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                        GradientStops = new GradientStops
                        {
                            new GradientStop(BoonAccent, 0),
                            new GradientStop(Color.FromRgb(0x8B, 0x5C, 0xF6), 1),
                        },
                    },
                },
            });
            panel.Children.Add(new TextBlock
            {
                Text = Loc.GetF("chaos_lesson_count", progress, target), FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xA0, 0xB8, 0xB8, 0xD0)),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            // WPF ChaosTips.cs:20-66, called by ChaosHubWindow.Lessons.cs:75-79.
            AttachLessonTip(panel, new StackPanel
            {
                MaxWidth = 260,
                Children =
                {
                    new TextBlock
                    {
                        Text = Loc.Get(progress <= 0 ? "chaos_lesson_title" : "chaos_lesson_started"),
                        FontWeight = FontWeight.Bold, FontSize = 13, Foreground = new SolidColorBrush(accent),
                    },
                    new TextBlock
                    {
                        Text = Loc.Get($"chaos_lesson_{id}_detail"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0), Foreground = new SolidColorBrush(Color.FromArgb(0xDD, 0xE0, 0xE0, 0xF0)),
                    },
                    new TextBlock
                    {
                        Text = Loc.GetF("chaos_lesson_progress", progress, target), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0), Foreground = GoldBrush,
                    },
                },
            });
            return panel;
        }

        // WPF ChaosTips.cs:54-66. Avalonia has no ShowDuration, so stop a one-shot
        // UI timer on close/detach and restart it for each opening.
        internal static DispatcherTimer AttachLessonTip(Control target, StackPanel content)
        {
            ToolTip.SetTip(target, new ToolTip
            {
                Content = content,
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x15, 0x12, 0x26)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0x69, 0xB4)),
                Foreground = Brushes.White, Padding = new Thickness(10, 8, 10, 8),
            });
            ToolTip.SetShowDelay(target, 250);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += (_, _) => { timer.Stop(); ToolTip.SetIsOpen(target, false); };
            target.GetObservable(ToolTip.IsOpenProperty).Subscribe(new AnonymousObserver<bool>(open =>
            {
                timer.Stop();
                if (open) timer.Start();
            }));
            target.DetachedFromVisualTree += (_, _) => { timer.Stop(); ToolTip.SetIsOpen(target, false); };
            return timer;
        }

        /// <summary>The card every shelf row sits in: gold edge while switched on, pink otherwise,
        /// dimmed while still locked.</summary>
        private static Border ShelfCard(Control body, bool on, bool owned, Color accent) => new()
        {
            Child = body,
            Background = CardBg,
            BorderBrush = on
                ? new SolidColorBrush(Color.FromArgb(180, Gold.R, Gold.G, Gold.B))
                : new SolidColorBrush(Color.FromArgb(owned ? (byte)90 : (byte)40, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(on ? 3 : 2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12)
        };

        /// <summary>WPF "ON ✓" / "EQUIPPED ✓": the tick is a Checkmark icon after the word.</summary>
        private static StackPanel StateBadge(string text)
        {
            var badge = Glyphed(11, text, IconKind.Checkmark);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.Margin = new Thickness(0, 0, 0, 4);
            badge[TextElement.ForegroundProperty] = GoldBrush;
            badge[TextElement.FontSizeProperty] = 11.0;
            badge[TextElement.FontWeightProperty] = FontWeight.Bold;
            return badge;
        }

        /// <summary>fluent-icons L8: a head-authored glyph beside a label ("Train  ✦40", "buy  🪙 12",
        /// "🧪 testing options ▸") as one row - each IconKind part is a filled icon, each string a TextBlock.</summary>
        internal static StackPanel Glyphed(double size, params object[] parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            foreach (var part in parts)
                row.Children.Add(part is IconKind k
                    ? new IconGlyph { Kind = k, Variant = IconVariant.Filled, Size = size, VerticalAlignment = VerticalAlignment.Center }
                    : new TextBlock { Text = part.ToString(), VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        private static IImage? UpgradeArt(SampleHabit u) => u.IconPath != null
            ? ChaosArt.TryLoad(u.IconPath) : ChaosArt.Resolve("upgrades", u.Id);

        // WPF xaml.cs:1434-1455: clip full-bleed art and draw the accent ring over it.
        private static Border ArtIcon(IImage? art, string glyph, double size, double radius, Color accent, double opacity, double ring = 3)
        {
            if (art == null) return GlyphIcon(glyph, size, radius, accent, opacity);
            var content = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, size, size)) { RadiusX = radius, RadiusY = radius } };
            content.Children.Add(new Image { Source = art, Stretch = Stretch.UniformToFill });
            content.Children.Add(new Border { CornerRadius = new CornerRadius(radius), BorderBrush = new SolidColorBrush(accent), BorderThickness = new Thickness(ring), IsHitTestVisible = false });
            return new Border { Width = size, Height = size, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, Opacity = opacity, Child = content };
        }

        /// <summary>Tinted glyph fallback when art is unavailable.</summary>
        private static Border GlyphIcon(string glyph, double size, double radius, Color accent, double opacity) => new()
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(radius),
            Background = new SolidColorBrush(Color.FromArgb(70, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(accent), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 12, 0),
            Opacity = opacity,
            Child = new TextBlock
            {
                Text = glyph, FontSize = size >= 60 ? 34 : 19, Foreground = White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };

        /// <summary>WPF xaml.cs:503: purchase, refresh, reveal and show the unlock card.</summary>
        private void Buy_Click(object? sender, RoutedEventArgs e)
        {
            var id = (sender as Button)?.Tag?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            if (!ChaosMeta.TryPurchase(id!)) { ChaosOverlayWindow.ChaosSfx.Play("ui_denied", 0.45f); return; }
            if (id == "extreme_tier") ApplyExtremeGate();
            BuildHabits();
            BuildLoadoutTiles();
            RefreshTopBar();
            RefreshStats();
            RevealService.Sync("purchase");
            ApplyReveals();   // WPF xaml.cs:516
            RunRevealFlashes();
            UnlockCards.Show(ChaosUnlockCardRules.ForHabit(id!));
        }

        private void HabitToggle_Click(object? sender, RoutedEventArgs e)
        {
            var id = (sender as Button)?.Tag?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            Shelf.ToggleHabit(id!);
            PlayCue(ChaosMeta.IsUpgradeActive(id!) ? "ui_equip" : "ui_unequip", 0.45f);
            BuildHabits();
            BuildLoadoutTiles();
        }

        // ===================== lifetime boons (toys / accessories / charms) =====================

        private void BuildLifetimeBoons()
        {
            BuildBoonShelf(_boonHostSkills, "Skill");
            BuildBoonShelf(_boonHostAccessories, "Accessory");
            // Utility charms train on the Habits shelf (BuildHabits) — they're habits in spirit.
        }

        private void BuildBoonShelf(Panel host, string category)
        {
            host.Children.Clear();
            var boons = Shelf.Boons.Where(b => b.Category == category).ToList();
            if (boons.Count == 0)
            {
                host.Children.Add(new Border
                {
                    Theme = this.FindResource("CardStyle") as ControlTheme,
                    Child = new TextBlock
                    {
                        Text = "something is being prepared for you.",
                        Foreground = MutedText, FontSize = 12, TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }
            foreach (var b in boons) host.Children.Add(BuildLifetimeBoonRow(b, habitVoice: false));
        }

        private Border BuildLifetimeBoonRow(SampleBoon b, bool habitVoice)
        {
            int level = b.Level;
            bool unlocked = level >= 1;
            bool active = b.Active;
            bool maxed = unlocked && level >= b.MaxLevel;
            // Rank-locked = below your depth tier: a MYSTERY. Hide the art, name and what it does —
            // only the rank gate shows, so the deeper toys stay a reveal instead of a spoiled preview.
            bool rankLocked = b.RankLocked;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var icon = ArtIcon(ChaosArt.Resolve(rankLocked ? "hub" : "boons", rankLocked ? "tile_unknown" : b.Id), rankLocked ? "?" : b.Glyph, 72, 14, BoonAccent,
                                 unlocked ? 1.0 : (rankLocked ? 0.6 : 0.5));
            // WPF :600-605: a rank-locked boon stays a mystery; an open one names its level, max line and flavour.
            if (rankLocked) ChaosOverlayWindow.ChaosTips.AttachCard(icon, "? ? ?", RankLockedTip, RankSpecifics(b.RankFloor));
            else ChaosOverlayWindow.ChaosTips.AttachCard(icon, unlocked ? $"{b.Name} · L{level}" : b.Name, b.Desc,
                string.IsNullOrEmpty(b.CapstoneDesc) ? null : "max: " + b.CapstoneDesc, flavor: b.Flavor);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            // ---- middle: name + desc + level pips + value ----
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = rankLocked ? "? ? ?" : b.Name, Foreground = White, FontSize = 14, FontWeight = FontWeight.SemiBold });
            if (rankLocked)
            {
                // No desc, no flavor — only the gate. The reveal is the reward for sinking deeper.
                mid.Children.Add(new TextBlock
                {
                    Text = RankLockedTip + " " + RankSpecifics(b.RankFloor),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x80, 0xA8)), FontStyle = FontStyle.Italic,
                    FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
                });
            }
            else
            {
                mid.Children.Add(new TextBlock { Text = b.Desc, Foreground = BodyText, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                if (!string.IsNullOrEmpty(b.Flavor))
                    mid.Children.Add(new TextBlock
                    {
                        Text = b.Flavor, FontStyle = FontStyle.Italic, FontSize = 11,
                        Foreground = FlavorText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
                    });
            }

            // Active-use toys carry their trigger: the keybind (when equipped) or a generic hint.
            if (b.IsActiveUse && !rankLocked)
            {
                string key = CoreSettings.Current.ChaosAccessoryKey1;
                string useHint = b.UseCooldownSec > 0 ? $"{b.UseCooldownSec:0}s cooldown" : "limited uses";
                mid.Children.Add(new TextBlock
                {
                    Text = active ? $"ACTIVE · fires on {key} mid-descent · {useHint}"
                                  : $"ACTIVE · fires on your toy key mid-descent · {useHint}",
                    Foreground = GoldBrush, FontSize = 10.5, FontWeight = FontWeight.Bold,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            // Capstone teaser: dim until the final rank is bought, gold once it's live.
            if (!string.IsNullOrEmpty(b.CapstoneDesc) && !rankLocked)
                mid.Children.Add(new TextBlock
                {
                    Text = Loc.GetF("chaos_capstone_prefix", b.CapstoneDesc),
                    Foreground = maxed ? GoldBrush : new SolidColorBrush(Color.FromArgb(0x90, 0x8A, 0x86, 0xB8)),
                    FontSize = 11,
                    FontStyle = maxed ? FontStyle.Normal : FontStyle.Italic,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });

            var pips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            for (int i = 1; i <= b.MaxLevel; i++)
                pips.Children.Add(new IconGlyph   // WPF ● / ○: the count of filled pips is the level
                {
                    Kind = IconKind.Circle, Variant = i <= level ? IconVariant.Filled : IconVariant.Regular,
                    Foreground = new SolidColorBrush(i <= level ? BoonAccent : Color.FromArgb(0x66, 0xB8, 0xB8, 0xD0)),
                    Size = 12, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center
                });
            pips.Children.Add(new TextBlock
            {
                Text = "   " + (unlocked ? b.ValueLabel : "locked"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6)),
                FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center
            });
            mid.Children.Add(pips);
            Grid.SetColumn(mid, 1);
            grid.Children.Add(mid);

            // ---- right: on/off toggle + unlock/upgrade ----
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Width = 132 };

            if (unlocked)
            {
                // Equip semantics instead of an ambiguous ON/OFF: the badge shows the STATE,
                // the button is always the ACTION. Pockets cap Toys/Accessories at 2 each.
                if (active) right.Children.Add(StateBadge(habitVoice ? "ON" : "EQUIPPED"));
                bool pocketFree = active || Shelf.HasFreePocket(b.Category);
                var equip = StepperButton(
                    active ? (habitVoice ? "switch off" : "Unequip")
                           : pocketFree ? (habitVoice ? "switch on" : "Equip") : "pockets full",
                    b.Id);
                equip.IsEnabled = pocketFree;
                equip.Margin = new Thickness(0, 0, 0, 8);
                equip.Click += BoonEquip_Click;
                right.Children.Add(equip);
            }

            if (!unlocked)
            {
                if (rankLocked)
                {
                    // Mystery: hide the cost too — show only the depth gate.
                    right.Children.Add(RankHeldButton(b.RankFloor, b.Id, BoonUnlock_Click));
                }
                else if (ChaosMeta.IsAccessoryScriptLocked(b.Id))
                {
                    // WPF ChaosHubWindow.xaml.cs:731-747: rank, her script, then lesson.
                    var held = BuyButton(Glyphed(13, "Unlock", IconKind.Sparkle, $"{b.UnlockCost}"), b.Id, false, BoonUnlock_Click);
                    ToolTip.SetTip(held, Loc.Get("chaos_accessory_script_lock"));
                    ToolTip.SetShowOnDisabled(held, true);
                    right.Children.Add(held);
                }
                else
                {
                    right.Children.Add(ChaosLessons.IsLessonBlocked(b.Id)
                        ? BuildLessonLockPanel(b.Id, BoonAccent)
                        : BuyButton(Glyphed(13, "Unlock", IconKind.Sparkle, $"{b.UnlockCost}"), b.Id, Live.Sparks >= b.UnlockCost, BoonUnlock_Click));
                }
            }
            else if (maxed)
                right.Children.Add(new ContentControl { Content = Glyphed(13, "MAX", IconKind.Checkmark), Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0xE0, 0x96)), FontSize = 13, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right });
            else
            {
                // WPF ChaosHubWindow.xaml.cs:753-767: the final deepen waits for Devoted.
                bool capLocked = ChaosMeta.IsCapstonePurchaseRankLocked(b.Id);
                var deepen = BuyButton(Glyphed(13, "deepen", IconKind.Sparkle, $"{b.UpgradeCost}"), b.Id, Live.Sparks >= b.UpgradeCost && !capLocked, BoonUpgrade_Click);
                if (capLocked)
                {
                    ToolTip.SetTip(deepen, ChaosRanks.CapstoneLockedTip + "\n" + ChaosRanks.RankSpecifics(ChaosRank.Devoted, ChaosMeta.State.RunsCompleted));
                    ToolTip.SetShowOnDisabled(deepen, true);
                }
                right.Children.Add(deepen);
            }

            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            return ShelfCard(grid, active, unlocked, BoonAccent);
        }

        /// <summary>WPF ChaosHubWindow.xaml.cs:728-731: a boon below the player's depth shows only the rank it
        /// waits for, disabled, and its hover names the gate even though the button is off.</summary>
        internal static Button RankHeldButton(string rankFloor, string id, EventHandler<RoutedEventArgs> onClick)
        {
            var held = BuyButton(Glyphed(13, IconKind.LockClosed, rankFloor), id, false, onClick);
            ToolTip.SetTip(held, RankLockedTip + "\n" + RankSpecifics(rankFloor));
            ToolTip.SetShowOnDisabled(held, true);
            return held;
        }

        private static Button BuyButton(Control label, string id, bool afford, EventHandler<RoutedEventArgs> onClick)
        {
            var btn = new Button
            {
                Content = label,   // a control, not a raw string: Avalonia reads "_" in Content as an access key
                Tag = id,
                Padding = new Thickness(20, 10, 20, 10),
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Background = afford ? new SolidColorBrush(BoonAccent) : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                Foreground = afford ? White : new SolidColorBrush(Color.FromRgb(0x88, 0xA0, 0xA0)),
                BorderThickness = new Thickness(0),
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Cursor = new Cursor(afford ? StandardCursorType.Hand : StandardCursorType.Arrow),
                IsEnabled = afford,
                CornerRadius = new CornerRadius(11),
            };
            btn.Click += onClick;
            return btn;
        }

        /// <summary>WPF built these from the keyed "Stepper" style and then rounded them with
        /// <c>Pillify</c>. Here the theme is applied and the radius set directly.</summary>
        private Button StepperButton(string text, string id) => new()
        {
            Theme = this.FindResource("Stepper") as ControlTheme,
            Content = new TextBlock { Text = text },
            Tag = id,
            Width = double.NaN, Height = double.NaN, MinWidth = 112,
            FontSize = 12.5,
            Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = new CornerRadius(11),
        };

        private void AccKey_Changed(object? sender, SelectionChangedEventArgs e)
        {
            var s = CoreSettings.Current;
            if (_cmbAccKey1.SelectedItem is string k1) s.ChaosAccessoryKey1 = k1;
            if (_cmbAccKey2.SelectedItem is string k2) s.ChaosAccessoryKey2 = k2;
            CoreSettings.Save();   // SaveToSettings never carried the binds; nothing else saves here
            // The shelf rows print the chosen key, so they are rebuilt — after the write, so they
            // read what was just persisted. Skipped while the ctor is loading.
            if (IsLoaded) BuildLifetimeBoons();
        }

        private void BoonEquip_Click(object? sender, RoutedEventArgs e)
        {
            var id = (sender as Button)?.Tag?.ToString();
            if (string.IsNullOrEmpty(id)) return;
            Shelf.ToggleBoon(id!);
            EquipCue(id!);   // WPF xaml.cs:827
            AfterBoonChange();
        }

        private static void EquipCue(string id) => PlayCue(ChaosMeta.IsBoonActive(id) ? "ui_equip" : "ui_unequip", 0.45f);

        /// <summary>WPF xaml.cs:832/846 (unlock / deepen): cards, ui_denied and ui_deepen cues.</summary>
        private void BoonUnlock_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string id) return;
            if (!ChaosMeta.TryUnlockBoon(id)) { ChaosOverlayWindow.ChaosSfx.Play("ui_denied", 0.45f); return; }
            AfterBoonChange();
            UnlockCards.Show(ChaosUnlockCardRules.ForBoonUnlock(id));   // after the unlock: reads auto-equip state
        }

        private void BoonUpgrade_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string id) return;
            if (!ChaosMeta.TryUpgradeBoon(id)) { ChaosOverlayWindow.ChaosSfx.Play("ui_denied", 0.45f); return; }
            AfterBoonChange();
            // Only the final level gets a card (it stings itself); mid levels keep the quiet deepen cue.
            var card = ChaosUnlockCardRules.ForUpgrade(id);
            if (card != null) UnlockCards.Show(card);
            else ChaosOverlayWindow.ChaosSfx.Play("ui_deepen", 0.5f);
        }

        /// <summary>WPF Bench.cs BenchBuy_Click: Core prices, gates, the gift and the save.</summary>
        private void BenchBuy(string id)
        {
            var item = ChaosBench.Items.FirstOrDefault(i => i.Id == id);
            if (item == null) return;
            var bought = ChaosBench.TryBuy(id);
            if (bought == ChaosBenchBuy.Denied)
            {
                if (!ChaosBench.IsOwned(item) && !ChaosBench.IsRankShort(item) && !ChaosBench.IsHazy(item))
                    ChaosOverlayWindow.ChaosSfx.Play("ui_denied", 0.45f);
                return;
            }
            if (bought == ChaosBenchBuy.Gift)
            {
                try { Platform.BarkHead.Engine?.Raise("ChaosGiftGiven"); } catch { }
            }
            var card = ChaosUnlockCardRules.ForBench(id);
            if (card == null) ChaosOverlayWindow.ChaosSfx.Play("ui_unlock", 0.55f);
            RevealService.Sync("purchase");
            ApplyUnlocks();   // WPF Bench.cs:223 ApplyReveals: the Diary / start-mantra buys show up now
            BuildBench();
            if (_herCornerCard.IsVisible) BuildHerCorner();
            BuildLifetimeBoons();
            BuildLoadoutTiles();
            RefreshTopBar();
            RefreshStats();
            RunRevealFlashes();   // WPF Bench.cs:231: the surface it just revealed flashes now
            UnlockCards.Show(card);   // pockets only; the card plays their cue (WPF Bench.cs:234)
        }

        private void AfterBoonChange()
        {
            BuildLifetimeBoons();
            BuildHabits();
            BuildLoadoutTiles();
            RefreshTopBar();
            RefreshStats();   // WPF xaml.cs:918
        }

        /// <summary>The loadout sidebar pushes unequips back in through here.</summary>
        public void RefreshAfterExternalLoadoutChange() => AfterBoonChange();

        // ============================ the BAG (glance page) ============================

        private enum TileState { Equipped, Owned, Locked, Empty }

        /// <summary>The whole glance page: pocket slots + accessory/toy/habit tile grids.</summary>
        private void BuildLoadoutTiles()
        {
            // ---- pocket slots (big tiles, one group per category; unsewn categories don't render) ----
            _pocketSlotsHost.Children.Clear();
            var toyGroup = PocketGroup("TOY", "Skill");
            if (toyGroup != null) _pocketSlotsHost.Children.Add(toyGroup);
            var accGroup = PocketGroup("ACCESSORY", "Accessory");
            if (accGroup != null) _pocketSlotsHost.Children.Add(accGroup);
            if (_pocketSlotsHost.Children.Count == 0)
            {
                var empty = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
                var art = ChaosArt.Resolve("hub", "pockets_empty");
                if (art != null) empty.Children.Add(new Image
                {
                    Source = art, Height = 96, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.8,
                    Margin = new Thickness(0, 0, 0, 6),
                });
                empty.Children.Add(new TextBlock { Text = "no pockets sewn yet.", Foreground = DimText, FontSize = 12 });
                _pocketSlotsHost.Children.Add(empty);
            }

            // ---- collections ----
            FillCategoryTiles(_tilesAccessories, "Accessory", padTo: 8);
            FillCategoryTiles(_tilesSkills, "Skill", padTo: 8);
            _txtAccCount.Text = $"{Shelf.EquippedCountIn("Accessory")}/{Shelf.SlotsFor("Accessory")} equipped";
            _txtSkillCount.Text = $"{Shelf.EquippedCountIn("Skill")}/{Shelf.SlotsFor("Skill")} equipped";

            // ---- habits 4x4 (trained = on/off toggle; click an untrained one to go train it) ----
            _tilesHabits.Children.Clear();
            int trained = 0, switchedOn = 0;
            foreach (var u in Shelf.Habits)
            {
                string id = u.Id;
                bool owned = u.Owned, on = owned && u.On;
                if (owned) trained++;
                if (on) switchedOn++;
                Action onClick = owned
                    ? () => { Shelf.ToggleHabit(id); BuildHabits(); BuildLoadoutTiles(); }
                    : () => JumpToTab("enhance");
                _tilesHabits.Children.Add(LoadoutTile(u.Glyph, u.Name, u.Desc,
                    on ? "click to switch off" : owned ? "click to switch on" : $"train for ✦{u.Cost} in the Toybox",
                    BranchColor(u.Branch),
                    on ? TileState.Equipped : owned ? TileState.Owned : TileState.Locked,
                    onClick,
                    cornerBadge: on ? IconKind.Checkmark : null,
                    art: UpgradeArt(u), flavor: u.Flavor));
            }
            // Charms live with the habits: leveled, always-on once worn, toggled like a habit.
            foreach (var b in Shelf.Charms)
            {
                string bid = b.Id;
                bool unlocked = b.Level >= 1, active = b.Active, charmRankLocked = b.RankLocked;
                if (unlocked) trained++;
                if (active) switchedOn++;
                Action onClick = unlocked
                    ? () => { Shelf.ToggleBoon(bid); EquipCue(bid); BuildHabits(); BuildLoadoutTiles(); }   // WPF xaml.cs:1027
                    : () => JumpToTab("enhance");
                _tilesHabits.Children.Add(LoadoutTile(charmRankLocked ? "?" : b.Glyph,
                    charmRankLocked ? "? ? ?" : unlocked ? $"{b.Name} · L{b.Level}" : b.Name,
                    charmRankLocked ? RankLockedTip : b.Desc,
                    active ? "click to switch off" : unlocked ? "click to switch on"
                        : charmRankLocked ? RankSpecifics(b.RankFloor) : $"unlock for ✦{b.UnlockCost} in the Toybox",
                    BoonAccent,
                    active ? TileState.Equipped : unlocked ? TileState.Owned : TileState.Locked,
                    onClick,
                    cornerBadge: active ? IconKind.Checkmark : null,
                    art: ChaosArt.Resolve(charmRankLocked ? "hub" : "boons", charmRankLocked ? "tile_unknown" : bid),
                    flavor: charmRankLocked ? null : b.Flavor));
            }
            int shown = Shelf.Habits.Count + Shelf.Charms.Count;
            int target = Math.Max(16, ((shown + 3) / 4) * 4);
            for (int i = shown; i < target; i++)
                _tilesHabits.Children.Add(LoadoutTile("+", "a habit not yet formed",
                    "more training arrives in a later fitting.", null,
                    Color.FromRgb(0xB8, 0xB8, 0xD0), TileState.Empty, null));
            _txtHabitCount.Text = $"{switchedOn} on · {trained}/{shown} trained";
        }

        /// <summary>One labelled pocket column: equipped boon as a big gold tile, plus + tiles for
        /// free slots. Null when the category has no pockets sewn (and nothing stale equipped).</summary>
        private Control? PocketGroup(string label, string category)
        {
            if (Shelf.SlotsFor(category) <= 0 && Shelf.EquippedCountIn(category) == 0) return null;
            var col = new StackPanel { Margin = new Thickness(0, 0, 30, 0) };
            col.Children.Add(new TextBlock
            {
                Text = label, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x86, 0xB8)),
                FontFamily = new FontFamily("Consolas, Courier New"), FontWeight = FontWeight.Bold, FontSize = 11,
                Margin = new Thickness(0, 0, 0, 6)
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var equipped = Shelf.Boons.Where(b => b.Category == category && b.Active).ToList();
            foreach (var b in equipped)
            {
                string id = b.Id;
                var cell = LoadoutTile(b.Glyph, $"{b.Name} · L{b.Level}", b.Desc,
                    "click to unequip", BoonAccent, TileState.Equipped,
                    () => { Shelf.ToggleBoon(id); EquipCue(id); AfterBoonChange(); },
                    size: 114, art: ChaosArt.Resolve("boons", id), flavor: b.Flavor);
                cell.Margin = new Thickness(0, 0, 24, 0);
                row.Children.Add(cell);
            }
            for (int i = equipped.Count; i < Shelf.SlotsFor(category); i++)
            {
                var emptyTitle = category == "Skill"
                    ? Loc.Get("chaos_sidebar_empty_toy")
                    : Loc.Get("chaos_sidebar_empty_accessory");
                var cell = LoadoutTile("+", emptyTitle,
                    "pick one from the shelf below, or go shopping in the Toybox.", null,
                    BoonAccent, TileState.Empty, () => JumpToTab("enhance"), size: 114, caption: "empty");
                cell.Margin = new Thickness(0, 0, 24, 0);
                row.Children.Add(cell);
            }
            col.Children.Add(row);
            return col;
        }

        /// <summary>A category's collection as tiles: equipped gold, owned pink (click = equip,
        /// swapping out the current occupant), locked dim (click = go shopping), padded with
        /// placeholder + tiles to full rows.</summary>
        private void FillCategoryTiles(Panel host, string category, int padTo)
        {
            host.Children.Clear();
            var boons = Shelf.Boons.Where(b => b.Category == category).ToList();
            foreach (var b in boons)
            {
                string id = b.Id;
                bool unlocked = b.Level >= 1, active = b.Active, rankLocked = b.RankLocked;
                var state = active ? TileState.Equipped : unlocked ? TileState.Owned : TileState.Locked;
                Action onClick = active ? () => { Shelf.ToggleBoon(id); EquipCue(id); AfterBoonChange(); }   // WPF xaml.cs:1104
                    // WPF xaml.cs:1136 plays ui_equip even when a pocketless category refuses the equip.
                    : unlocked ? () => { Shelf.EquipSwapping(id, category); PlayCue("ui_equip", 0.45f); AfterBoonChange(); }
                    : () => JumpToTab("enhance");
                // Rank-locked → mystery: "???" everywhere, the depth gate instead of a price.
                string extra = active ? "click to unequip"
                    : unlocked ? "click to equip"
                    : rankLocked ? RankSpecifics(b.RankFloor)
                    : $"unlock for ✦{b.UnlockCost} in the Toybox";
                host.Children.Add(LoadoutTile(rankLocked ? "?" : b.Glyph,
                    rankLocked ? "? ? ?" : unlocked ? $"{b.Name} · L{b.Level}" : b.Name,
                    rankLocked ? RankLockedTip : b.Desc, extra, BoonAccent, state, onClick,
                    cornerBadge: active ? IconKind.Star : null,
                    art: ChaosArt.Resolve(rankLocked ? "hub" : "boons", rankLocked ? "tile_unknown" : id),
                    flavor: rankLocked ? null : b.Flavor));
            }
            int target = Math.Max(padTo, ((boons.Count + 3) / 4) * 4);
            for (int i = boons.Count; i < target; i++)
                host.Children.Add(LoadoutTile("+",
                    category == "Skill" ? "another toy is being stitched" : "another accessory is being stitched",
                    "it'll hang here when it's ready.", null,
                    Color.FromRgb(0xB8, 0xB8, 0xD0), TileState.Empty, null));
        }

        private Control LoadoutTile(string glyph, string title, string? desc, string? extra, Color accent,
                                    TileState state, Action? onClick, IconKind? cornerBadge = null,
                                    double size = TILE, string? caption = null, IImage? art = null, string? flavor = null)
        {
            // Rounded clip so the square art can't poke past the ring corners (Border doesn't
            // clip children to its CornerRadius; the tile is fixed-size so a geometry works).
            var content = new Grid
            {
                Clip = new RectangleGeometry(new Rect(0, 0, size, size)) { RadiusX = 12, RadiusY = 12 }
            };
            var keyhole = state == TileState.Empty && caption == null ? ChaosArt.Resolve("hub", "tile_unknown") : null;
            if (art != null && state != TileState.Empty)
                content.Children.Add(new Image { Source = art, Stretch = Stretch.UniformToFill, Opacity = state == TileState.Locked ? 0.35 : 1.0 });
            else if (keyhole != null)
                content.Children.Add(new Image { Source = keyhole, Width = size * 0.5, Height = size * 0.5, Stretch = Stretch.Uniform, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else content.Children.Add(new TextBlock
            {
                Text = glyph,
                FontSize = size >= 114 ? 46 : 36,
                Foreground = White,
                Opacity = state switch { TileState.Locked => 0.35, TileState.Empty => 0.4, _ => 1.0 },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            var ringBrush = state switch
            {
                TileState.Equipped => new SolidColorBrush(Color.FromArgb(200, Gold.R, Gold.G, Gold.B)),
                TileState.Owned    => new SolidColorBrush(accent),
                TileState.Locked   => new SolidColorBrush(Color.FromArgb(60, accent.R, accent.G, accent.B)),
                _                  => new SolidColorBrush(Color.FromArgb(0x50, 0xB8, 0xB8, 0xD0)),
            };
            // The ring rides ABOVE the art and ABOVE the badge — always the tile's topmost layer.
            content.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderBrush = ringBrush,
                BorderThickness = new Thickness(state == TileState.Equipped ? 4 : 3.5),
                IsHitTestVisible = false,
            });
            if (cornerBadge is { } badgeKind)
                content.Children.Add(new IconGlyph
                {
                    Kind = badgeKind, Variant = IconVariant.Filled, Size = 15,
                    Foreground = GoldBrush,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 6, 3)
                });

            var tile = new Border
            {
                Width = size, Height = size,
                CornerRadius = new CornerRadius(12),
                Child = content,
                ClipToBounds = true,
                Background = state switch
                {
                    TileState.Equipped => new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)),
                    TileState.Owned    => new SolidColorBrush(Color.FromArgb(45, accent.R, accent.G, accent.B)),
                    TileState.Locked   => new SolidColorBrush(Color.FromRgb(0x22, 0x1F, 0x40)),
                    _                  => Brushes.Transparent,
                },
                BorderBrush = ringBrush,
                BorderThickness = new Thickness(0),
            };

            // Name under the tile — locked/placeholder tiles keep their mystery.
            caption ??= state is TileState.Locked or TileState.Empty ? "???" : title.Split(" · ")[0];
            var label = new TextBlock
            {
                Text = caption,
                FontSize = 12,
                FontWeight = state == TileState.Equipped ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = state switch
                {
                    TileState.Equipped => GoldBrush,
                    TileState.Owned    => White,
                    _                  => new SolidColorBrush(Color.FromArgb(0x80, 0xB8, 0xB8, 0xD0)),
                },
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = size + 36,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            var cell = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, 22),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = new Cursor(onClick != null ? StandardCursorType.Hand : StandardCursorType.Arrow),
                Background = Brushes.Transparent,
            };
            cell.Children.Add(tile);
            cell.Children.Add(label);
            if (onClick != null)
                cell.PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) onClick();
                };
            ChaosOverlayWindow.ChaosTips.AttachCard(cell, title, desc, extra, accent, flavor: flavor);   // WPF :1250
            return cell;
        }

        // ============================ the seamstress's bench ============================
        // WPF keeps this in ChaosHubWindow.Bench.cs. That partial is not part of this layer, so
        // the row builder is inlined here rather than splitting the port across two files.

        private void BuildBench()
        {
            _improvementsHost.Children.Clear();
            _improvementsHost.Children.Add(GoldBalanceLine());
            foreach (var item in ChaosBench.Items) _improvementsHost.Children.Add(BenchRow(item, BenchBuy));
            foreach (var name in ChaosBench.ReservedRows) _improvementsHost.Children.Add(HazyRow(name, RevealWallTip));
            if (ChaosMeta.AtLeast(ChaosRank.Devoted))
                foreach (var name in ChaosBench.ClaimedReservedRows) _improvementsHost.Children.Add(HazyRow(name, BottomTip));
        }

        /// <summary>Her corner inside the Toybox: just the two first-pocket rows, sold early.</summary>
        private void BuildHerCorner()
        {
            _herCornerHost.Children.Clear();
            _herCornerHost.Children.Add(GoldBalanceLine());
            foreach (var item in ChaosBench.Items.Take(2)) _herCornerHost.Children.Add(BenchRow(item, BenchBuy));
            // WPF (Reveals.cs:91) gates the card on RevealIds.HerCorner, retired in the v3 gold
            // cutover, so it never opens on a real save.
            _herCornerCard.IsVisible = RevealService.IsUnlocked(RevealIds.HerCorner);
        }

        private static readonly IBrush HazyBg = new ImmutableSolidColorBrush(Color.FromRgb(0x1E, 0x1B, 0x38));

        private const string DeeperTip = "she'll sell this to someone deeper.";
        private const string BottomTip = "the bottom is not where you think it is.";

        private static TextBlock GoldBalanceLine() => new()
        {
            Inlines = new InlineCollection
            {
                new Run("you're carrying "),
                new InlineUIContainer(new IconGlyph { Kind = IconKind.CoinMultiple, Variant = IconVariant.Filled, Size = 11 }) { BaselineAlignment = BaselineAlignment.Center },
                new Run($" {Live.Gold:N0}"),
            },
            Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xB4, 0x43)),
            FontSize = 11, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        };

        /// <summary>One bench row in its current state: hazy (reveal-gated), rank-locked,
        /// owned, or for sale.</summary>
        internal static Border BenchRow(ChaosBenchItem item, Action<string> buyItem)
        {
            if (ChaosBench.IsHazy(item)) return HazyRow("???", RevealWallTip);
            bool owned = ChaosBench.IsOwned(item), rankShort = ChaosBench.IsRankShort(item);

            var goldColor = Color.FromRgb(0xE8, 0xB4, 0x43);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var glyph = new TextBlock
            {
                Text = item.Glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0), Opacity = owned ? 1.0 : 0.7,
            };
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock
            {
                Text = item.Label,
                Foreground = owned ? White : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xE0)),
                FontSize = 12, FontWeight = FontWeight.SemiBold,
            });
            mid.Children.Add(new TextBlock
            {
                Text = item.Line,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xB8)),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
            });
            Grid.SetColumn(mid, 1);
            grid.Children.Add(mid);

            Control right;
            if (owned)
                right = new ContentControl
                {
                    Content = Glyphed(11, "sewn", IconKind.Checkmark),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0xE0, 0x96)),
                    FontSize = 11, FontWeight = FontWeight.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            else if (rankShort)
            {
                right = new IconGlyph { Kind = IconKind.LockClosed, Size = 13, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(right, DeeperTip);
                ToolTip.SetTip(right, DeeperTip);
            }
            else
            {
                bool afford = Live.Gold >= item.Cost;
                // Stays clickable when short — her one gift rides on a short first-pocket buy.
                var buy = new Button
                {
                    Content = Glyphed(13, "buy", IconKind.CoinMultiple, $"{item.Cost:N0}"),
                    Tag = item.Id,
                    Padding = new Thickness(14, 6, 14, 6),
                    Background = afford ? new SolidColorBrush(goldColor) : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                    Foreground = afford ? Brushes.Black : new SolidColorBrush(Color.FromRgb(0x88, 0xA0, 0xA0)),
                    BorderThickness = new Thickness(0),
                    FontSize = 12,   // WPF Bench.cs:142
                    FontWeight = FontWeight.Bold,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    CornerRadius = new CornerRadius(9),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                buy.Click += (_, _) => buyItem(item.Id);
                right = buy;
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            var card = new Border
            {
                Child = grid,
                Background = RowBg,
                // WPF Bench.cs:158-160: a 1 px gold rim, 45 alpha until sewn.
                BorderBrush = new SolidColorBrush(Color.FromArgb(owned ? (byte)70 : (byte)45, 0xE8, 0xB4, 0x43)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6),
                Opacity = rankShort ? 0.6 : 1.0,   // WPF Bench.cs:163
            };
            // WPF Bench.cs:168-170: short of the rank names the rank still owed; otherwise the line in gold.
            if (rankShort) ChaosOverlayWindow.ChaosTips.AttachCard(card, item.Label, DeeperTip,
                item.RankNeed.HasValue ? ChaosRanks.RankSpecifics(item.RankNeed.Value, Live.RunsCompleted) : null);
            else ChaosOverlayWindow.ChaosTips.AttachCard(card, item.Label, item.Line, accent: goldColor);
            return card;
        }

        /// <summary>A name on the bench with nothing behind it yet.</summary>
        internal static Border HazyRow(string name, string tip)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new IconGlyph { Kind = IconKind.CircleHint, Size = 14, Opacity = 0.5, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = name, Foreground = DimText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var border = new Border
            {
                Child = row,
                // WPF Bench.cs:181-190: a darker 1 px card, dimmer than a sellable row.
                Background = HazyBg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(20, 0xE8, 0x43, 0x93)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Opacity = 0.55,
            };
            ChaosOverlayWindow.ChaosTips.AttachCard(border, name, tip);   // WPF Bench.cs:196
            return border;
        }

        // ============================ mantras box ============================

        private void BuildMantras()
        {
            _mantrasHost.Children.Clear();
            foreach (var b in ChaosBoonPool.All) _mantrasHost.Children.Add(MantraRow(b));
        }

        /// <summary>One mantra/sin row: ??? until met in a draft; discovered mantras are clickable
        /// to set/clear the start mantra (gold ring + ★ on the whispered one). Sins are listed but
        /// can only be taken mid-fall, never chosen.</summary>
        private Border MantraRow(ChaosBoon b)
        {
            bool seen = ChaosMeta.IsDiscovered("boon:" + b.Id);
            bool isStart = ChaosMeta.State.EquippedStartBoon == b.Id;
            bool pickable = seen && !b.IsCurse;
            var accent = b.IsCurse ? Color.FromRgb(0xFF, 0x8A, 0x8A) : Color.FromRgb(0x9C, 0xE8, 0xA0);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            row.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var icon = new Border
            {
                Width = 39, Height = 39, CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(seen ? Color.FromArgb(60, accent.R, accent.G, accent.B) : Color.FromArgb(40, 120, 120, 140)),
                BorderBrush = new SolidColorBrush(seen ? accent : Color.FromRgb(90, 90, 110)), BorderThickness = new Thickness(1),
                Child = SlotGlyph(seen ? (b.IsCurse ? ChaosOverlayWindow.CurseIcon : IconKind.Diamond) : null,
                    new SolidColorBrush(seen ? accent : Color.FromRgb(0x88, 0x88, 0xA0)), 19),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = seen ? b.Name : "???", Foreground = seen ? White : DimText, FontSize = 12, FontWeight = FontWeight.SemiBold });
            mid.Children.Add(new TextBlock { Text = seen ? b.Desc : "hazy. go back down and look closer.", Foreground = BodyText, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (seen && !string.IsNullOrEmpty(b.Flavor))
                mid.Children.Add(new TextBlock
                {
                    Text = b.Flavor, FontStyle = FontStyle.Italic, FontSize = 11,
                    Foreground = FlavorText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
                });
            Grid.SetColumn(mid, 1);
            row.Children.Add(mid);

            if (seen)
            {
                var badge = new TextBlock
                {
                    Text = isStart ? null : b.IsCurse ? "taken, never chosen" : "set start",
                    Foreground = isStart ? GoldBrush : new SolidColorBrush(Color.FromArgb(0x90, 0xB8, 0xB8, 0xD0)),
                    FontSize = 10.5, FontWeight = isStart ? FontWeight.Bold : FontWeight.Normal,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
                };
                if (isStart)   // WPF "start ★": the star is a filled icon after the word
                    badge.Inlines = new InlineCollection
                    {
                        new Run("start "),
                        new InlineUIContainer(new IconGlyph { Kind = IconKind.Star, Variant = IconVariant.Filled, Size = 10.5 }) { BaselineAlignment = BaselineAlignment.Center },
                    };
                Grid.SetColumn(badge, 2);
                row.Children.Add(badge);
            }

            var card = new Border
            {
                Child = row,
                Background = RowBg,
                BorderBrush = isStart
                    ? new SolidColorBrush(Color.FromArgb(190, Gold.R, Gold.G, Gold.B))
                    : new SolidColorBrush(Color.FromArgb(seen ? (byte)70 : (byte)25, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(isStart ? 3 : 2),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = new Cursor(pickable ? StandardCursorType.Hand : StandardCursorType.Arrow)
            };
            if (seen)
                ChaosOverlayWindow.ChaosTips.AttachCard(card, b.Name, b.Desc,   // WPF :1333-1335
                    b.IsCurse ? "a sin. it can only be taken mid-fall."
                              : isStart ? "whispered on the way down. click to fall in bare."
                                        : "click to whisper it on the way down.",
                    accent, flavor: b.Flavor);
            if (pickable)
                card.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                    ChaosMeta.EquipStartBoon(isStart ? null : b.Id);
                    BuildMantras();
                };
            return card;
        }

        // ============================ diary (bubbles met) ============================

        private void BuildDiary()
        {
            _diaryHost.Children.Clear();
            FillDiaryRows(_diaryHost, 270);
        }

        /// <summary>The interaction sheet at the top of the diary: every core verb, always
        /// readable — the recall surface for all the one-time in-run teaches.</summary>
        private static readonly (string Glyph, string Name, string Desc)[] DiaryVerbs =
        {
            ("✋", "hold to snap", "press and HOLD a live (ringed) bubble about a second to defuse it — costs 30 focus. a quick click, or letting go early, TRIGGERS it instead."),
            ("○", "click the treats", "a tap pops a treat: its payload plays, the streak climbs, and +10 focus flows back (+15 from heavies and rabbits)."),
            ("🌊", "right-click · the ripple", "casts a wave from your cursor (near the bubbles): treats pop fully paid, trances snap clean, rabbits get flung. one charge, gathered back over time — READY on the sidebar means it's in your hand."),
            ("◌", "focus", "the defuse fuel: max 100, you fall in with 50, no regen on its own. when the bar runs red you can't afford a hold — farm treats before touching a live one (pressing one anyway triggers it in your grip)."),
            ("🔥", "lust", "the orange bar. climbs while you perform and pays up to x2 at full burn; an unblocked trigger cools it to zero."),
            ("💨", "never let treats rot", "a treat that fades unpopped HALVES your streak. chase the rewards too, not just the threats."),
            ("🐇", "catch the white rabbit", "everything slows to a crawl for six seconds. with the Spanker worn, you smack it into the field instead."),
            ("❄", "the pickups", "freeze ❄ holds the whole field 3.5 seconds (still poppable, and snaps cost no focus) · the lucky bubble 🍀 pays gold on the spot."),
            ("⏸", "your panic key", "one press holds the field mid-fall; pressing it again wakes you up to the recap."),
        };

        /// <summary>Every diary entry into <paramref name="host"/> — shared by the in-tab box
        /// (narrow wrap) and the pop-out reader (roomier).</summary>
        private void FillDiaryRows(Panel host, double maxWidth)
        {
            // How to play before what you've met — never discovery-gated.
            host.Children.Add(SubHeader("VERBS · how to play down there"));
            foreach (var v in DiaryVerbs) host.Children.Add(VerbRow(v.Glyph, v.Name, v.Desc, maxWidth));
            host.Children.Add(SubHeader("WHAT YOU'VE MET"));
            foreach (var v in ChaosBubbleVariants.All)
                host.Children.Add(CodexRow("bubble:" + v.Id, v.Name, ChaosBubbleVariants.DescriptionFor(v.Id), "●",
                    Color.FromRgb((byte)(v.Tint >> 16), (byte)(v.Tint >> 8), (byte)v.Tint), maxWidth));
            // Not part of the weighted pool table; listed explicitly (WPF xaml.cs:1381-1395).
            foreach (var (id, name, glyph, accent) in CodexExtras)
                host.Children.Add(CodexRow("bubble:" + id, name, ChaosBubbleVariants.DescriptionFor(id), glyph, accent, maxWidth));
        }

        private static readonly (string Id, string Name, string Glyph, Color Accent)[] CodexExtras =
        {
            ("darter", "White Rabbit", "✧", Color.FromRgb(0xFF, 0x4D, 0xC4)),
            ("golden", "Lucky Bubble", "🍀", Color.FromRgb(0xFF, 0xD7, 0x00)),
            ("echo", "The Echo", "◌", Color.FromRgb(0xC9, 0xC4, 0xE8)),
            ("chaperone", "The Chaperone", "💞", Color.FromRgb(0x9C, 0xE8, 0xFF)),
            ("tease", "The Tease", "✖", Color.FromRgb(0xB3, 0x0E, 0x2E)),
            ("bound", "The Bound", "⛓", Color.FromRgb(0xFF, 0x69, 0xB4)),
            ("brittle", "The Brittle", "◇", Color.FromRgb(0xD9, 0xEF, 0xFF)),
        };

        private Window? _diaryPopout;

        /// <summary>The diary box is a teaser — clicking it opens the full, scrollable reader.</summary>
        private void Diary_PopOut(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(_hdrDiary).Properties.IsLeftButtonPressed) return;
            if (_diaryPopout != null)
            {
                try { _diaryPopout.Activate(); } catch { /* already closing */ }
                return;
            }
            var host = new StackPanel { Margin = new Thickness(18, 14, 18, 18) };
            host.Children.Add(new TextBlock
            {
                Text = "DIARY · what you've met down there",
                Foreground = new SolidColorBrush(BoonAccent),
                FontFamily = new FontFamily("Consolas, Courier New"), FontWeight = FontWeight.Bold, FontSize = 13,
                Margin = new Thickness(0, 0, 0, 12)
            });
            FillDiaryRows(host, 440);
            _diaryPopout = new Window
            {
                Title = "Diary",
                Width = 580, Height = 680,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = new SolidColorBrush(Color.FromRgb(0x14, 0x11, 0x26)),
                Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = host },
            };
            _diaryPopout.Closed += (_, _) => _diaryPopout = null;
            _diaryPopout.Show(this);
        }

        private static TextBlock SubHeader(string text) => new()
        {
            Text = text, Foreground = new SolidColorBrush(BoonAccent),
            FontFamily = new FontFamily("Consolas, Courier New"), FontWeight = FontWeight.Bold, FontSize = 11,
            Margin = new Thickness(0, 12, 0, 6)
        };

        /// <summary>A diary verb row: the CodexRow look without the discovery gate — the
        /// how-to-play sheet is always legible.</summary>
        private static Border VerbRow(string glyph, string name, string desc, double maxWidth)
        {
            var accent = Color.FromRgb(0x7A, 0xE0, 0xFF);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 39, Height = 39, CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(45, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(accent), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                Child = new IconGlyph { Emoji = glyph, Foreground = new SolidColorBrush(accent), Size = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            // MaxWidth keeps descs wrapping inside their box (a StackPanel row otherwise
            // measures at infinite width and clips); the pop-out reader passes a roomier one.
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = maxWidth };
            mid.Children.Add(new TextBlock { Text = name, Foreground = White, FontSize = 12, FontWeight = FontWeight.SemiBold });
            mid.Children.Add(new TextBlock { Text = desc, Foreground = BodyText, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            row.Children.Add(mid);
            return new Border
            {
                Child = row,
                Background = RowBg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(55, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6),
            };
        }

        /// <summary>A seen entry's icon, or the plain "?" of one not met yet (fluent-icons L8).</summary>
        private static Control SlotGlyph(IconKind? kind, IBrush fg, double size) => kind is { } k
            ? new IconGlyph { Kind = k, Variant = IconVariant.Filled, Foreground = fg, Size = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            : new TextBlock { Text = "?", Foreground = fg, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        private static Border CodexRow(string codexId, string name, string desc, string glyph, Color accent, double maxWidth)
        {
            bool seen = ChaosMeta.IsDiscovered(codexId);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var art = seen ? ChaosArt.Resolve("bubbles", codexId.Substring("bubble:".Length)) : null;
            var icon = art != null ? ArtIcon(art, glyph, 39, 9, accent, 1, 2.5) : new Border
            {
                Width = 39, Height = 39, CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(seen ? Color.FromArgb(60, accent.R, accent.G, accent.B) : Color.FromArgb(40, 120, 120, 140)),
                BorderBrush = new SolidColorBrush(seen ? accent : Color.FromRgb(90, 90, 110)), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                Child = seen
                    ? new IconGlyph { Emoji = glyph, Foreground = new SolidColorBrush(accent), Size = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : SlotGlyph(null, new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0xA0)), 19)
            };
            icon.VerticalAlignment = VerticalAlignment.Center;
            if (seen) ChaosOverlayWindow.ChaosTips.AttachCard(icon, name, desc, accent: accent);   // WPF :1514
            row.Children.Add(icon);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = maxWidth };
            mid.Children.Add(new TextBlock { Text = seen ? name : "???", Foreground = seen ? White : DimText, FontSize = 12, FontWeight = FontWeight.SemiBold });
            mid.Children.Add(new TextBlock { Text = seen ? desc : "hazy. go back down and look closer.", Foreground = BodyText, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            row.Children.Add(mid);

            return new Border
            {
                Child = row,
                Background = RowBg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(seen ? (byte)70 : (byte)25, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        // ============================ run-setup load / save ============================

        private static readonly string[] KeyOptions = { "Q", "E", "R", "F", "Z", "X", "C", "V", "1", "2", "3", "4" };

        /// <summary>WPF read every knob off <c>App.Settings.Current</c>, falling back to
        /// <see cref="LoadDefaults"/> when the settings service was missing. Here it is
        /// <see cref="CoreSettings.Current"/>, which is never null — unseeded it is one shared
        /// default <c>AppSettings</c>, so a headless render reads the model's own defaults — and
        /// that fallback branch is gone. <see cref="LoadDefaults"/> is now what it is in WPF: the
        /// DEFAULTS button's path, nothing else.</summary>
        private void LoadFromSettings()
        {
            var s = CoreSettings.Current;

            SetSegment(_grpDifficulty, s.ChaosDifficulty);
            SetSegment(_grpLength, s.ChaosRunDurationSec.ToString());
            SetSegment(_grpMotion, s.ChaosMotionMode);
            _waves = s.ChaosWaveCount; _txtWaves.Text = _waves.ToString();

            var enabled = s.ChaosEnabledVariants;   // null = all
            foreach (var t in _grpPool.Children.OfType<ToggleButton>())
                t.IsChecked = enabled == null || enabled.Contains(t.Tag?.ToString() ?? "");

            _chkShake.IsChecked = s.ChaosScreenShakeEnabled;
            _sldShake.Value = s.ChaosShakeIntensity;
            _chkFlashes.IsChecked = s.ChaosColorFlashesEnabled;
            _chkSkiaFx.IsChecked = s.ChaosSkiaFxEnabled;
            _chkPinTop.IsChecked = s.ChaosPinOnTop;
            _chkSharedHost.IsChecked = s.ChaosBubbleSharedHost;
            _sldEffect.Value = s.ChaosEffectIntensity;
            _chkBoonDraft.IsChecked = s.ChaosBoonDraftEnabled;
            _chkCurses.IsChecked = s.ChaosAllowCurses;
            _chkDarters.IsChecked = s.ChaosDartersEnabled;
            _chkAnnouncer.IsChecked = s.ChaosAnnouncerEnabled;
            _chkNarrative.IsChecked = s.NarrativeModeEnabled;
            _chkBackdrop.IsChecked = s.BackdropEnabled;
            _sldBackdropOpacity.Value = s.BackdropOpacity;
            _chkTunnel.IsChecked = s.ChaosTunnelEnabled;

            // Accessory keybinds (future active-use; the binds persist now so loadouts feel real).
            _cmbAccKey1.ItemsSource = KeyOptions;
            _cmbAccKey2.ItemsSource = KeyOptions;
            _cmbAccKey1.SelectedItem = KeyOptions.Contains(s.ChaosAccessoryKey1) ? s.ChaosAccessoryKey1 : "Q";
            _cmbAccKey2.SelectedItem = KeyOptions.Contains(s.ChaosAccessoryKey2) ? s.ChaosAccessoryKey2 : "E";

            ApplyExtremeGate();
        }

        /// <summary>Lock/unlock the Extreme difficulty pill from meta state; fall back off it when locked.</summary>
        private void ApplyExtremeGate()
        {
            bool unlocked = Shelf.ExtremeUnlocked;
            _segExtreme.IsEnabled = unlocked;
            _segExtreme.Content = unlocked ? "Inescapable" : Glyphed(12, "Inescapable", IconKind.LockClosed);
            if (!unlocked)
            {
                // The lock keeps its mystery on the face; the hover gives the exact path (WPF xaml.cs:1585-1590).
                int cost = ChaosUpgrades.ById("extreme_tier")?.Cost ?? 0;
                ToolTip.SetTip(_segExtreme, Loc.GetF("chaos_inescapable_unlock_tip",
                    ChaosLessons.T_EXTREME_TIER, ChaosRanks.Thresholds[(int)ChaosRank.Devoted], cost));
                ToolTip.SetShowOnDisabled(_segExtreme, true);
            }
            ApplyDifficultyPillTips(extremeUnlocked: unlocked);
            if (!unlocked && _segExtreme.IsChecked == true)
            {
                // Shelf.ExtremeUnlocked now reads the real ChaosMeta, as WPF's gate does. The clamp
                // still shows on screen only and is never written over a saved "Extreme" (same
                // mechanism WPF uses for its reveal clamps, _diffAutoClamped); a real click clears it.
                SetSegment(_grpDifficulty, "Hard");
                _diffAutoClamped = true;
            }
        }

        /// <summary>The difficulty on screen was clamped by a gate rather than chosen:
        /// <see cref="SaveToSettings"/> must not persist it over the saved choice.</summary>
        private bool _diffAutoClamped;

        /// <summary>What each pill actually changes, on hover — pay multiplier, spawn pace, field
        /// size — so picking a difficulty is a choice instead of a mystery. The locked Inescapable
        /// pill keeps its unlock-path tooltip (set in <see cref="ApplyExtremeGate"/>).</summary>
        private void ApplyDifficultyPillTips(bool extremeUnlocked)
        {
            foreach (var pill in _grpDifficulty.Children.OfType<ToggleButton>())
            {
                string? tip = pill.Tag?.ToString() switch
                {
                    "Easy" => "x1.0 pay. the calmest fall: baseline spawn pace, the longest trances, and the strange bubbles roll half as often.",
                    "Medium" => "x1.3 on every payout. bubbles surface ~30% faster and the field holds ~14% more of them at once.",
                    "Hard" => "x1.7 on every payout. ~70% faster spawns, ~30% more on screen, shorter trances — and the Bound hunts here on any rank.",
                    "Extreme" => extremeUnlocked
                        ? "x2.2 on every payout. spawns at more than double pace, ~48% more on screen. the deepest the hole goes."
                        : null,   // the unlock-path tooltip owns the locked pill
                    _ => null,
                };
                if (tip != null) ToolTip.SetTip(pill, tip);
            }
        }

        private void LoadDefaults()
        {
            SetSegment(_grpDifficulty, "Easy");
            SetSegment(_grpLength, "180");
            SetSegment(_grpMotion, "Mixed");
            _waves = 5; _txtWaves.Text = "5";
            foreach (var t in _grpPool.Children.OfType<ToggleButton>()) t.IsChecked = true;
            _chkShake.IsChecked = true; _sldShake.Value = 0.8;
            _chkFlashes.IsChecked = true; _sldEffect.Value = 0.85;
            // Enhanced FX / keep-on-top / shared host are deliberately NOT reset here, as in WPF:
            // DEFAULTS restores the run setup, not the performance knobs. (The stub reset them
            // because it had no settings to load; it now does.)
            _chkBoonDraft.IsChecked = true; _chkCurses.IsChecked = true;
            _chkDarters.IsChecked = true;
            _chkAnnouncer.IsChecked = true;
            _chkNarrative.IsChecked = true;
            _chkBackdrop.IsChecked = true;
            _sldBackdropOpacity.Value = 0.55;
            _chkTunnel.IsChecked = false;
        }

        /// <summary>Every knob back onto <see cref="CoreSettings.Current"/> — called on FALL IN
        /// and on leaving the dollhouse, exactly where WPF called it. One addition: WPF left the
        /// write to disk to the app-level save, and nothing else saves settings on this head, so
        /// this asks for the debounced save itself.</summary>
        private void SaveToSettings()
        {
            var s = CoreSettings.Current;

            // Gate fallbacks are visual only — never persist them over the saved choice.
            if (!_diffAutoClamped) s.ChaosDifficulty = GetSegment(_grpDifficulty) ?? "Easy";
            if (int.TryParse(GetSegment(_grpLength), out var len)) s.ChaosRunDurationSec = len;
            s.ChaosMotionMode = GetSegment(_grpMotion) ?? "Mixed";
            s.ChaosWaveCount = _waves;

            var pool = _grpPool.Children.OfType<ToggleButton>().ToList();
            var checkd = pool.Where(t => t.IsChecked == true)
                             .Select(t => t.Tag?.ToString() ?? "").Where(x => x.Length > 0).ToList();
            s.ChaosEnabledVariants = (checkd.Count == 0 || checkd.Count == pool.Count) ? null : checkd;

            s.ChaosScreenShakeEnabled = _chkShake.IsChecked == true;
            s.ChaosShakeIntensity = _sldShake.Value;
            s.ChaosColorFlashesEnabled = _chkFlashes.IsChecked == true;
            s.ChaosSkiaFxEnabled = _chkSkiaFx.IsChecked == true;
            s.ChaosPinOnTop = _chkPinTop.IsChecked == true;
            s.ChaosBubbleSharedHost = _chkSharedHost.IsChecked == true;
            s.ChaosEffectIntensity = _sldEffect.Value;
            s.ChaosBoonDraftEnabled = _chkBoonDraft.IsChecked == true;
            s.ChaosAllowCurses = _chkCurses.IsChecked == true;
            s.ChaosDartersEnabled = _chkDarters.IsChecked == true;
            s.ChaosAnnouncerEnabled = _chkAnnouncer.IsChecked == true;
            s.NarrativeModeEnabled = _chkNarrative.IsChecked == true;
            s.BackdropEnabled = _chkBackdrop.IsChecked == true;
            s.BackdropOpacity = _sldBackdropOpacity.Value;
            s.ChaosTunnelEnabled = _chkTunnel.IsChecked == true;

            CoreSettings.Save();
        }

        // ============================ run-setup controls ============================

        private void Segment_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not ToggleButton btn) return;
            if (!btn.IsEnabled) { btn.IsChecked = false; return; }   // locked (Extreme)
            if (btn.Parent is not Panel grp) return;
            foreach (var t in grp.Children.OfType<ToggleButton>()) t.IsChecked = ReferenceEquals(t, btn);
            if (ReferenceEquals(grp, _grpDifficulty)) _diffAutoClamped = false;   // a real choice again
        }

        private void Stepper_Click(object? sender, RoutedEventArgs e)
        {
            switch ((sender as Button)?.Tag?.ToString())
            {
                case "waves-": _waves = Math.Max(1, _waves - 1); _txtWaves.Text = _waves.ToString(); break;
                case "waves+": _waves = Math.Min(12, _waves + 1); _txtWaves.Text = _waves.ToString(); break;
            }
        }

        /// <summary>WPF xaml.cs:1690: the bubble-pool presets come from Core.</summary>
        private void Preset_Click(object? sender, RoutedEventArgs e)
        {
            var name = (sender as Button)?.Tag?.ToString();
            var preset = ChaosBubbleVariants.Presets.FirstOrDefault(p => p.Name == name);
            if (preset == null) return;
            foreach (var t in _grpPool.Children.OfType<ToggleButton>())
                t.IsChecked = preset.VariantIds.Contains(t.Tag?.ToString() ?? "");
        }

        private void BtnRandomize_Click(object? sender, RoutedEventArgs e)
        {
            // Only difficulties whose pills are revealed can roll (the saved setting is untouched).
            var diffs = new List<string> { "Easy" };
            if (_segMedium.IsVisible) diffs.Add("Medium");
            if (_segHard.IsVisible) diffs.Add("Hard");
            if (Shelf.ExtremeUnlocked) diffs.Add("Extreme");
            SetSegment(_grpDifficulty, diffs[_rng.Next(diffs.Count)]);
            SetSegment(_grpLength, new[] { "120", "180", "300" }[_rng.Next(3)]);
            SetSegment(_grpMotion, new[] { "Mixed", "FloatUp", "RainDown", "RoamBounce" }[_rng.Next(4)]);
            var pool = _grpPool.Children.OfType<ToggleButton>().ToList();
            foreach (var t in pool) t.IsChecked = _rng.NextDouble() < 0.6;
            if (!pool.Any(t => t.IsChecked == true)) pool[0].IsChecked = true;
        }

        private void BtnDefaults_Click(object? sender, RoutedEventArgs e) { LoadDefaults(); ApplyExtremeGate(); }

        /// <summary>WPF BtnBegin_Click (ChaosHubWindow.xaml.cs:1718): save the setup, close the hub,
        /// build the run from the saved settings, stamp the mode and start it on the next turn.</summary>
        private void BtnBegin_Click(object? sender, RoutedEventArgs e)
        {
            var mode = (sender as Control)?.Tag?.ToString() == "FreeDesktop"
                ? ChaosPlayMode.FreeDesktop : ChaosPlayMode.Story;
            _fallingIn = true;
            SaveToSettings();
            Close();
            var cfg = ChaosRunConfig.FromSettings();
            cfg.PlayMode = mode;
            Dispatcher.UIThread.Post(() => ChaosRunHost.StartRun(cfg));
        }

        /// <summary>The loadout sidebar's FALL IN hero button lands here — same path as the
        /// footer button (no Tag ⇒ Story mode).</summary>
        public void FallIn() => BtnBegin_Click(this, new RoutedEventArgs());

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();

        // ============================ main menu / view swap ============================

        private void ShowMenuView()
        {
            _menuView.IsVisible = true;
            _dollhouseView.IsVisible = false;
            _menuLeftCol.IsVisible = true;
            _menuArtPanel.IsVisible = true;
            _menuOptions.IsVisible = false;
            StartMenuIntro();
            StartMenuArt();
            RefreshTopBar();   // keep the menu chips current
        }

        private void ShowDollhouseView()
        {
            StopMenuArt();
            _menuView.IsVisible = false;
            _dollhouseView.IsVisible = true;
        }

        private void Menu_FallIn_Click(object? sender, RoutedEventArgs e) { StopMenuMusic(); BeginCompanionHandoff(); FallIn(); }

        private void Menu_Dollhouse_Click(object? sender, RoutedEventArgs e)
        {
            EnterRunContext();
            ShowDollhouseView();
            ShowTab("loadout");
        }

        /// <summary>Story is greyed (BtnMenuStory.IsEnabled = StoryModeEnabled); this only ever
        /// fires if the flag flips true, at which point it would route into the story descent.</summary>
        private void Menu_Story_Click(object? sender, RoutedEventArgs e) { /* coming soon — disabled */ }

        private void Menu_Options_Click(object? sender, RoutedEventArgs e)
        {
            StopMenuArt();
            _optFullscreen.IsChecked = WindowState == WindowState.Maximized;
            _menuLeftCol.IsVisible = false;
            _menuArtPanel.IsVisible = false;
            _menuOptions.IsVisible = true;
        }

        private void Options_Back_Click(object? sender, RoutedEventArgs e)
        {
            _menuOptions.IsVisible = false;
            _menuLeftCol.IsVisible = true;
            _menuArtPanel.IsVisible = true;
            StartMenuArt();
        }

        private void Menu_Exit_Click(object? sender, RoutedEventArgs e) => Close();

        // ======================= HOW TO PLAY (card tutorial overlay) =======================

        private sealed record HowToLine(string Emoji, string EmojiColor, string Lead, string LeadColor, string Body);
        private sealed record HowToCard(string Title, string Image, HowToLine[] Lines);

        private static readonly HowToCard[] _howToCards =
        {
            new("What the Rabbit Hole is", "howto_1", new[]
            {
                new HowToLine("", "", "", "",
                    "Bubbles drift up the screen carrying flashes, videos and overlays. Pop the good ones, snap the dangerous ones before they go off, and ride it deeper. One descent is about **five minutes** — survive the waves, take what she offers, climb out a little more hers."),
            }),
            new("What you do", "howto_2", new[]
            {
                new HowToLine("🫧", "#FFFF9FD0", "Left-click", "#FFFF9FD0", "pop the treats — the soft pink bubbles. One click builds your streak and refills your focus."),
                new HowToLine("◉", "#FFFFD228", "Press & hold", "#FFFFD228", "the glowing bubbles are live. Keep pressing until they snap — let one finish and it goes off (a flash or video fires)."),
                new HowToLine("🌊", "#FF7AE0FF", "Right-click", "#FF7AE0FF", "the ripple. A wave near the bubbles pops treats, snaps live ones and scatters rabbits. Strong, but slow to gather again."),
                new HowToLine("🐇", "#FFFF69B4", "The rabbits", "#FFFF69B4", "chase them for little bonuses. Everything else down there is yours to find out."),
            }),
            new("The two bars", "howto_3", new[]
            {
                new HowToLine("", "", "FOCUS", "#FFFFFFFF", "your nerve. Snapping live bubbles spends it; popping treats refills it. Run dry and you can't snap — so keep feeding."),
                new HowToLine("", "", "HEAT", "#FFFFFFFF", "the burn. It climbs every time something triggers. Let it run high and the descent gets harder to resist."),
            }),
            new("A descent", "howto_4", new[]
            {
                new HowToLine("", "", "", "",
                    "Four waves, then it ends. Between waves she offers you a **mantra** — pick one and it bends the rules for that run only. Finish the whole descent for the full reward; slip out early and you forfeit it."),
            }),
            new("What you keep", "howto_5", new[]
            {
                new HowToLine("", "", "", "",
                    "Every descent earns **XP** toward your normal level, plus **Sparks** (gold) you carry back out."),
                new HowToLine("", "", "", "",
                    "Spend Sparks in **the dollhouse** — accessories at the table by the door, charms, active toys you trigger mid-descent, and the seamstress's bench for permanent upgrades."),
                new HowToLine("", "", "", "",
                    "The more descents you finish, the higher your **RANK** — curious, tempted, slipping, entranced, devoted… — and the more of the Rabbit Hole opens up to you."),
            }),
        };

        private int _howToIdx;

        private void Menu_HowTo_Click(object? sender, RoutedEventArgs e)
        {
            _howToIdx = 0;
            HowToShow();
            _menuHowTo.IsVisible = true;
        }

        private void HowTo_Close_Click(object? sender, RoutedEventArgs e) => _menuHowTo.IsVisible = false;

        // backdrop dismiss: only when the click lands on the dim backdrop itself, not the card
        private void HowTo_Backdrop_Click(object? sender, PointerPressedEventArgs e)
        {
            if (ReferenceEquals(e.Source, _menuHowTo)) _menuHowTo.IsVisible = false;
        }

        private void HowTo_Back_Click(object? sender, RoutedEventArgs e)
        {
            if (_howToIdx > 0) { _howToIdx--; HowToShow(); }
        }

        private void HowTo_Next_Click(object? sender, RoutedEventArgs e)
        {
            if (_howToIdx < _howToCards.Length - 1) { _howToIdx++; HowToShow(); }
            else _menuHowTo.IsVisible = false;   // last card: "DONE" closes
        }

        private void HowToShow()
        {
            var card = _howToCards[_howToIdx];

            _howToStep.Text = $"STEP {_howToIdx + 1} / {_howToCards.Length}";
            _howToTitle.Text = card.Title;

            var art = ChaosArt.Resolve("howto", card.Image);
            var imageLayer = (Border)((Grid)_howToImageBox.Child!).Children[0];
            ((ImageBrush)imageLayer.Background!).Source = art;
            _howToImageBox.IsVisible = art != null;

            // body lines
            _howToBody.Children.Clear();
            foreach (var line in card.Lines) _howToBody.Children.Add(BuildHowToLine(line));

            // dots
            _howToDots.Children.Clear();
            for (int i = 0; i < _howToCards.Length; i++)
                _howToDots.Children.Add(new Ellipse
                {
                    Width = 8, Height = 8, Margin = new Thickness(4, 0, 4, 0),
                    Fill = i == _howToIdx
                        ? this.FindResource("Pink") as IBrush
                        : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                });

            // nav state
            _howToBack.IsVisible = _howToIdx > 0;
            _howToNext.Content = _howToIdx < _howToCards.Length - 1 ? Glyphed(14, "NEXT", IconKind.ChevronRight) : "DONE";
        }

        private static Control BuildHowToLine(HowToLine line)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 21, Margin = new Thickness(0, 0, 0, 9) };
            var inlines = new InlineCollection();

            if (!string.IsNullOrEmpty(line.Lead))
                inlines.Add(new Run(line.Lead + "  ")
                {
                    FontWeight = FontWeight.Bold,
                    Foreground = BrushFromHex(line.LeadColor),
                });
            // body supports inline **bold** spans
            bool bold = false;
            foreach (var part in line.Body.Split("**"))
            {
                if (part.Length > 0)
                    inlines.Add(new Run(part)
                    {
                        Foreground = bold ? White : new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xDE)),
                        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
                    });
                bold = !bold;
            }
            tb.Inlines = inlines;

            if (string.IsNullOrEmpty(line.Emoji)) return tb;

            // emoji-led row: glyph in a fixed gutter, text beside it
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(34)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            var glyph = new IconGlyph { Emoji = line.Emoji, Size = 18, VerticalAlignment = VerticalAlignment.Top, Foreground = BrushFromHex(line.EmojiColor) };
            Grid.SetColumn(glyph, 0);
            Grid.SetColumn(tb, 1);
            grid.Children.Add(glyph);
            grid.Children.Add(tb);
            return grid;
        }

        private static IBrush BrushFromHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return White;
            try { return new SolidColorBrush(Color.Parse(hex)); }
            catch (FormatException) { return White; }
        }

        private void Back_To_Menu_Click(object? sender, RoutedEventArgs e)
        {
            SaveToSettings();    // keep any loadout/setup tweaks made in the dollhouse
            ShowMenuView();
        }

        // ============================ menu music ============================

        private void UpdateMuteIcon(bool muted)
        {
            _menuMuteIcon.Kind = muted ? IconKind.SpeakerMute : IconKind.Speaker2;
            InitializeMenuMusic();
        }

        private void BtnMenuMute_Click(object? sender, RoutedEventArgs e)
        {
            bool muted = !CoreSettings.Current.ChaosMenuMusicMuted;
            CoreSettings.Current.ChaosMenuMusicMuted = muted;
            CoreSettings.Save();
            UpdateMuteIcon(muted);
            FadeMenuMusic(muted ? 0 : 0.5, 12);
        }

        // ============================ window chrome (move / fullscreen) ============================

        private void DragWindow(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Visual v || !e.GetCurrentPoint(v).Properties.IsLeftButtonPressed) return;
            try { BeginMoveDrag(e); } catch { /* dragging can throw if not pressed */ }
        }

        private void BtnMin_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnFull_Click(object? sender, RoutedEventArgs e) => SetFullscreen(WindowState != WindowState.Maximized);

        private void OptFullscreen_Click(object? sender, RoutedEventArgs e) => SetFullscreen(_optFullscreen.IsChecked == true);

        private void SetFullscreen(bool on) => WindowState = on ? WindowState.Maximized : WindowState.Normal;

        private void OnHubStateChanged(WindowState state) { _optFullscreen.IsChecked = state == WindowState.Maximized; UpdateCompanionForHubState(state); }

        /// <summary>Re-open the spoiler-free rules card on demand, modal over the dollhouse
        /// (WPF ChaosHubWindow.xaml.cs:2942-2948). Never touches SeenIntroGuide.</summary>
        private async void BtnGuide_Click(object? sender, RoutedEventArgs e)
        {
            try { await new ChaosIntroWindow().ShowDialogSafe(this); }
            catch (Exception ex) { Log.Debug("Chaos guide reshow: {E}", ex.Message); }
        }

        // ============================ helpers ============================

        private static string? GetSegment(Panel grp) =>
            grp.Children.OfType<ToggleButton>().FirstOrDefault(t => t.IsChecked == true)?.Tag?.ToString();

        private static void SetSegment(Panel grp, string? tag)
        {
            foreach (var t in grp.Children.OfType<ToggleButton>()) t.IsChecked = t.Tag?.ToString() == tag;
        }

        /// <summary>The active save slot's meta: Core's <see cref="ChaosMeta.State"/>, reloaded
        /// (refunds + pocket sanitize, as WPF's startup Init) each time the hub opens.</summary>
        internal static ChaosMetaState Live => ChaosMeta.State;

        private static string LiveRank => ChaosRanks.Name(ChaosRanks.For(Live.RunsCompleted));

        private const string RankLockedTip = ChaosRanks.RankLockedTip;

        /// <summary><c>SampleBoon.RankFloor</c> carries the capitalized rank word; Core takes the enum.</summary>
        private static string RankSpecifics(string rank) =>
            ChaosRanks.RankSpecifics(Enum.TryParse<ChaosRank>(rank, true, out var r) ? r : ChaosRank.Curious,
                                     Live.RunsCompleted);

        // ============================ the real shelves ============================
        /// <summary>Habits, toys, accessories and charms of the active save, projected from Core's
        /// <see cref="ChaosMeta"/> into the row records the builders take; every mutation goes
        /// through ChaosMeta, which prices, gates and persists exactly as the WPF hub does.</summary>
        private static class Shelf
        {
            // WPF ChaosHubWindow.xaml.cs:365 "happy path" starter view (after run 1, before run 2).
            private static readonly string[] StarterShelfIds = { "start_resistance", "blank_eyes", "slow_fuses" };

            private static bool OnShelfNow(string id) =>
                ChaosMeta.State.RunsCompleted >= 2 || Array.IndexOf(StarterShelfIds, id) >= 0;

            public static bool ExtremeUnlocked => ChaosMeta.State.ExtremeUnlocked;

            public static List<SampleHabit> Habits => ChaosUpgrades.All.Where(u => OnShelfNow(u.Id))
                .Select(u => new SampleHabit(u.Id, u.Glyph, u.Name, u.Desc, u.Flavor, u.Branch.ToString(), u.Cost,
                                             ChaosMeta.IsOwned(u.Id), ChaosMeta.IsUpgradeActive(u.Id), u.IconPath)).ToList();

            public static List<SampleBoon> Boons => ChaosLifetimeBoons.LegacyAll
                .Where(b => b.Category != ChaosBoonCategory.Utility).Select(Row).ToList();

            public static List<SampleBoon> Charms => ChaosLifetimeBoons.LegacyInCategory(ChaosBoonCategory.Utility)
                .Where(b => OnShelfNow(b.Id)).Select(Row).ToList();

            private static SampleBoon Row(ChaosLifetimeBoon b)
            {
                int level = ChaosMeta.BoonLevel(b.Id);
                // WPF xaml.cs:669 formats the label with the value at the current level.
                string value = level >= 1 ? string.Format(b.ValueLabel, b.ValueAt(level)) : "";
                return new SampleBoon(b.Id, b.Glyph, b.Name, b.Desc, b.Flavor, b.Category.ToString(), value,
                    level, b.MaxLevel, ChaosMeta.IsBoonActive(b.Id), b.UnlockCost, ChaosMeta.NextUpgradeCostOf(b.Id) ?? 0,
                    ChaosMeta.IsBoonRankLocked(b.Id), b.RankFloor.ToString(), b.CapstoneDesc, b.IsActiveUse, b.UseCooldownSec);
            }

            private static ChaosBoonCategory Cat(string category) =>
                Enum.TryParse<ChaosBoonCategory>(category, out var c) ? c : ChaosBoonCategory.Utility;

            public static int SlotsFor(string category) => ChaosMeta.SlotsFor(Cat(category));
            public static int EquippedCountIn(string category) => ChaosMeta.EquippedCountIn(Cat(category));
            public static bool HasFreePocket(string category) => ChaosMeta.HasFreePocket(Cat(category));

            public static void ToggleHabit(string id) => ChaosMeta.SetUpgradeActive(id, !ChaosMeta.IsUpgradeActive(id));
            public static void ToggleBoon(string id) => ChaosMeta.SetBoonActive(id, !ChaosMeta.IsBoonActive(id));

            /// <summary>WPF xaml.cs:1127: equip into a full pocket by swapping the occupant out.</summary>
            public static void EquipSwapping(string id, string category)
            {
                var cat = Cat(category);
                if (!ChaosMeta.HasFreePocket(cat))
                {
                    var current = ChaosLifetimeBoons.LegacyInCategory(cat).FirstOrDefault(b => ChaosMeta.IsBoonActive(b.Id));
                    if (current != null) ChaosMeta.SetBoonActive(current.Id, false);
                }
                ChaosMeta.SetBoonActive(id, true);
            }
        }

        // ============================ shelf row snapshots ============================

        private sealed record SampleHabit(string Id, string Glyph, string Name, string Desc, string Flavor,
                                          string Branch, int Cost, bool Owned, bool On, string? IconPath);

        private sealed record SampleBoon(string Id, string Glyph, string Name, string Desc, string Flavor,
                                         string Category, string ValueLabel, int Level, int MaxLevel,
                                         bool Active, int UnlockCost, int UpgradeCost, bool RankLocked,
                                         string RankFloor, string CapstoneDesc, bool IsActiveUse,
                                         double UseCooldownSec);
    }
}
