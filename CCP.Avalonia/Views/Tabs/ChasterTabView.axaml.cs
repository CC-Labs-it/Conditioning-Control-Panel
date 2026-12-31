// PORTED (first read-only slice) from ConditioningControlPanel/Views/Tabs/ChasterTabView.xaml.cs
// (1,379 lines) and ChasterTabView.Mood.cs. Real: OnTabShown / Refresh / RefreshHero (:119-260),
// the live hero clock (:301), the ends line (:277), the pills (:372), the account chip (:871),
// the link flow (:830-863) on the Core loopback OAuth, the lock pick (:962-1053) and the fact cap.
// Circe's mood is the CircesMoodMeter heat row and her lines land in PageSays (WPF ChasterTabView.Mood.cs).
// The ground (spiral, glow, ambient) is Ground.cs, the hero art drift and title letters Trailer.cs, the Fx the Fx partials.
// The numbers + receipt (Numbers.cs), calendar (Calendar.cs), keys (Keys.cs),
// menu (Menu.cs), how-it-works/hint/reset (Help.cs), the price box (PriceEdit.cs) and the limits (Limits.cs) are partials.
// The heads-up clock, raffle card and ladder scrap are ChasterTabView.Ladder.cs; switch, consent, key and row bursts are ChasterTabView.Bursts.cs. Unlink, the switch + consent and pause are real (slice 2).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaster;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    public partial class ChasterTabView : UserControl
    {
        private static readonly Color EarnColour = Color.FromRgb(0x5F, 0xFF, 0xD0);
        private static readonly Color IceColour = Color.FromRgb(0x9F, 0xD8, 0xFF);
        private static readonly Color AmberColour = Color.FromRgb(0xFF, 0xC9, 0x8A);
        private static readonly Color MutedColour = Color.FromRgb(0xA8, 0xA2, 0xB8);
        private static readonly Color CostColour = Color.FromRgb(0xFF, 0x6B, 0x8A);
        private static readonly Color PauseGold = Color.FromRgb(0xE0, 0xB0, 0x52);
        private static readonly FontFamily Display = new("Fredoka, Segoe UI");

        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
        // WPF's slow page tick (:53, :89): the hero, so the calendar rolls over at midnight.
        internal readonly DispatcherTimer SlowTick = new() { Interval = TimeSpan.FromSeconds(30) };
        internal bool ClockTicking => _tick.IsEnabled;
        private ChasterService? _subscribed;
        private bool _attached;
        private string _clockShape = "";
        private readonly List<TextBlock> _clockNumbers = new();
        private (TextBlock Block, int Value)? _clockLead;
        private bool _loading;

        public ChasterTabView()
        {
            InitializeComponent();
            HookLinkComet();
            InitializeCalendarFx();
            // WPF :96-97: the second tick rewrites the clock's digits only; the account chip repaints with the hero
            // (RefreshHero on the page tick, which itself runs each second while a safety hold counts down).
            _tick.Tick += (_, _) => PaintHeroClock();
            SlowTick.Tick += (_, _) => PageTick();
            // WPF (:99) only listens and ticks while the page is on screen; the shell hides tabs with IsVisible.
            AttachedToVisualTree += (_, _) => { _attached = true; Subscribe(IsVisible); };
            DetachedFromVisualTree += (_, _) => { _attached = false; Subscribe(false); };
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Subscribe(_attached && IsVisible); };
            InitializeHeroSheen();
            InitArrival();
            InitPressFeedback();
            // WPF :102: a long lock name shrinks to the hero's inner width instead of clipping.
            HeroCard.SizeChanged += (_, _) => HeroTitle.FitWidth = Math.Max(0, HeroCard.Bounds.Width - 52);
            LadderInit();
            NumbersInit();
            TagInit();
            MenuInit();
            KeysInit();
            TrailerInit();
            NudgeInit();
            FxInit();
            Refresh();
            LadderRenderSample();
        }

        /// <summary>ShowTab calls this on every visit. Cheap parts now; the lock list and the lock
        /// are network calls and fill in when they land.</summary>
        public void OnTabShown()
        {
            Refresh();
            TrailerWeb.Start();
            LadderOnShown();
            RefreshHeroSheen();
            GlowDigits();
            // WPF FxOnShown (Fx.cs:159-161): the word lands, then idles, and the lead digit counts up.
            HeroTitle.PlayEntry();
            HeroTitle.Start();
            StartClockCountUp();
            _ = LoadLocksAsync();
            _ = ChasterHead.Service?.RefreshLockAsync();
        }

        internal void Subscribe(bool on)
        {
            // Back on screen: a RaffleChanged missed while hidden may have dropped the card (another
            // account), so it repaints from PageRaffleCard, as WPF's OpenLadder does before it opens.
            if (on) PaintLadder();
            if (!on) StopCalendarFx();
            else RefreshCalendarLoops();
            if (!on) HeroTitle.Stop(); // WPF Fx.cs:262 on hide, linked or not
            if (on && _subscribed == null && ChasterHead.Service is { } c)
            {
                _subscribed = c;
                c.LinkChanged += OnLinkChanged;
                c.LockChanged += OnLockChanged;
                c.Booked += OnBooked;
                c.RaffleChanged += OnRaffleChanged;
                _tick.Start();
                SlowTick.Start();
            }
            else if (!on && _subscribed is { } s)
            {
                s.LinkChanged -= OnLinkChanged;
                s.LockChanged -= OnLockChanged;
                s.Booked -= OnBooked;
                s.RaffleChanged -= OnRaffleChanged;
                _subscribed = null;
                _tick.Stop();
                SlowTick.Stop();
            }
        }

        // All three arrive on whatever thread found out.
        private void OnRaffleChanged() => Dispatcher.UIThread.Post(() =>
        {
            if (_raffleCard != null && PageRaffleCard == null)
            {
                _raffleCard = null;
                PaintLadder();
            }
            RefreshCalendarRaffle();
        });
        private void OnLinkChanged()
        {
            var generation = Volatile.Read(ref _fxBurstGeneration);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached) return;
                if (generation != Volatile.Read(ref _fxBurstGeneration)) { var panicked = _linkCometPanicked; Refresh(); if (panicked) StopFxForPanic(); else StopTransientFx(); return; }
                OnTabShown();
                if (ChasterHead.Service?.IsLinked == true) FxLinked(); // WPF :169
            });
        }
        private void OnLockChanged() => Dispatcher.UIThread.Post(RepaintForLock);

        // WPF :173: stamps repaint when the lock changes, not on the 30 s tick (P07).
        internal void RepaintForLock() { RefreshHero(); RefreshDay(false); if (ChasterHead.Service?.IsLinked == true) RefreshNumbers(animate: false); PaintStamps(); }

        // WPF xaml.cs:93: the page tick also refreshes today and its cap.
        internal void PageTick() { RefreshHero(); RefreshDay(false); }
        private void OnBooked(string eventId, TabBooking booking)
        {
            var generation = Volatile.Read(ref _fxBurstGeneration);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached) return;
                var stale = generation != Volatile.Read(ref _fxBurstGeneration);
                RefreshHero(); RefreshAdded(); RefreshNumbers(animate: !stale);
                if (!stale && booking.AppliedSeconds != 0) FxBooked(booking.AppliedSeconds, eventId); // WPF :163
            });
        }

        internal void Refresh()
        {
            var chaster = ChasterHead.Service;
            var linked = chaster?.IsLinked == true;
            ApplyPriceToggles();
            RefreshLimits();
            UnlinkedPanel.IsVisible = !linked;
            FactRow.IsVisible = !linked;
            AccountStrip.IsVisible = linked;
            AddedRow.IsVisible = linked;
            PaperTag.IsVisible = linked;
            NumbersPanel.IsVisible = linked;
            MenuPanel.IsVisible = linked; // WPF: the menu and limits sit inside LinkedPanel (ChasterTabView.xaml:642)
            if (linked) { RefreshNumbers(animate: false); RefreshPresets(); } // WPF :220 snaps on show
            if (linked) RefreshAdded(); else { HideLadder(); HideTrailer(); }
            SwitchPill.IsVisible = linked;
            PausePill.IsVisible = linked;
            PaintPause(CoreSettings.Current.ChasterPaused);
            BtnLink.IsEnabled = chaster != null;
            ShowLinking(chaster?.IsLinking == true);
            TxtFactCap1.Text = TxtFactCap2.Text = CircesTab.Format((chaster?.Caps ?? TabLimits.Default).DailySeconds, signed: false);
            if (!linked) LockRow.IsVisible = false;
            RepaintForLock();
            ConsentCard.IsVisible = false;
            SyncHoverStates();
            if (!linked) return;
            var on = CoreSettings.Current.ChasterTabEnabled;
            _loading = true;
            try { ChkTab.IsChecked = on; }
            finally { _loading = false; }
            PaintSwitch(on);
        }

        // ---- the switch, and the one consent (WPF :910-958) ----

        private void PaintSwitch(bool on)
        {
            TxtSwitchState.Text = Loc.Get(on ? "chaster_switch_on" : "chaster_switch_off");
            TxtSwitchState.Foreground = on ? new SolidColorBrush(CostColour) : Brush("TextMutedBrush");
            SwitchPill.BorderBrush = on ? new SolidColorBrush(CostColour) : Brush("GlassBorderBrush");
        }

        private void ChkTab_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var wanted = ChkTab.IsChecked == true;
            PaintSwitch(wanted);
            var settings = CoreSettings.Current;
            // The first time anyone switches this on, the four facts come first. Inline, not a modal.
            if (wanted && !settings.ChasterConsentSeen)
            {
                _loading = true;
                try { ChkTab.IsChecked = false; }
                finally { _loading = false; }
                ConsentCard.IsVisible = true;
                FxConsentShown();
                return;
            }
            ConsentCard.IsVisible = false;
            settings.ChasterTabEnabled = wanted;
            CoreSettings.Save();
            RefreshHero();
            FxSwitch(wanted);
        }

        private void BtnConsentOk_Click(object? sender, RoutedEventArgs e)
        {
            var settings = CoreSettings.Current;
            settings.ChasterConsentSeen = true;
            settings.ChasterTabEnabled = true;
            CoreSettings.Save();
            _loading = true;
            try { ChkTab.IsChecked = true; }
            finally { _loading = false; }
            PaintSwitch(true);
            RefreshHero();
            FxConsentOk();
            ConsentCard.IsVisible = false;
        }

        // ---- pause (WPF :1053-1072) ----

        private void PaintPause(bool paused)
        {
            TxtPause.Text = Loc.Get(paused ? "chaster_paused" : "chaster_pause");
            PauseGlyph.Kind = paused ? IconKind.Play : IconKind.Pause;
            TxtPause.Foreground = PauseGlyph.Foreground = paused ? new SolidColorBrush(PauseGold) : Brush("TextLightBrush");
            PausePill.BorderBrush = paused ? new SolidColorBrush(PauseGold) : Brush("GlassBorderBrush");
            ToolTip.SetTip(PausePill, Loc.Get(paused ? "chaster_paused_tip" : "chaster_pause_tip"));
        }

        private void BtnPause_Click(object? sender, RoutedEventArgs e)
        {
            var settings = CoreSettings.Current;
            settings.ChasterPaused = !settings.ChasterPaused;
            CoreSettings.Save();
            PaintPause(settings.ChasterPaused);
            ChasterHead.Service?.NoteChoiceChanged();
            RefreshHero();
        }

        // ---- unlink (WPF :865, ConfirmAndUnlinkAsync :896) ----

        private async void BtnUnlink_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is Window owner) await ConfirmAndUnlinkAsync(owner);
        }

        /// <summary>One way out, asked once. The service revokes the grant and clears the stored
        /// token (SecretChasterTokenStore); LinkChanged repaints the page.</summary>
        internal static async Task<bool> ConfirmAndUnlinkAsync(Window owner, Func<Window, string, string, Task<bool>>? ask = null)
        {
            var chaster = ChasterHead.Service;
            if (chaster == null || !chaster.IsLinked) return false;
            ask ??= (o, title, body) => Dialogs.MessageDialog.AskYesNoAsync(o, title, body, Dialogs.MessageIcon.Question);   // WPF ChasterTabView.xaml.cs:981
            if (!await ask(owner, Loc.Get("chaster_unlink_confirm_title"), Loc.Get("chaster_unlink_confirm_body"))) return false;
            try { await chaster.UnlinkAsync(); return true; }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] unlink"); return false; }
        }

        internal void RefreshHero()
        {
            var chaster = ChasterHead.Service;
            var snapshot = chaster?.Lock;
            var linked = chaster?.IsLinked == true;
            PaintChasterChip(chaster);
            RefreshMood(chaster);
            HeroTitle.IsVisible = linked;
            if (linked) HeroTitle.Text = Loc.Get("chaster_hero_title"); // WPF :253
            HeroPills.Children.Clear();
            if (!linked)
            {
                SetupHint.IsVisible = false;
                NudgeKeys(false);
                HeroClockRow.IsVisible = false;
                TxtHeroEnds.IsVisible = false;
                HeroPills.IsVisible = false;
                BuildCalendar(null);
                return;
            }
            RefreshSetupHint();
            PaintHeroClock();
            PaintHeroEnds(snapshot, chaster!.BalanceSeconds);
            RefreshPills(chaster.LockLookup, snapshot, chaster.SafetyHoldRemaining);
            BuildCalendar(snapshot);
            RefreshTag(chaster.BalanceSeconds);
        }

        // WPF ChasterTabView.xaml.cs:307: distinguish Chaster's end from the pending add.
        internal void PaintHeroEnds(LockSnapshot? snapshot, int balance)
        {
            var ends = LiveLockClock.EndsAt(snapshot, balance, DateTime.UtcNow)?.ToLocalTime();
            TxtHeroEnds.Text = ends is { } when ? Loc.GetF("chaster_hero_ends", when.ToString("ddd d MMM HH:mm")) : "";
            TxtHeroEnds.IsVisible = ends != null;
            var pending = LiveLockClock.PendingAdd(balance);
            ToolTip.SetTip(TxtHeroEnds, ends != null && pending > 0 && snapshot?.EndsAtUtc is { } own
                ? Loc.GetF("chaster_hero_ends_tip", own.ToLocalTime().ToString("ddd d MMM HH:mm"), CircesTab.Format(pending))
                : null);
        }

        private void RefreshSetupHint()
        {
            var chaster = ChasterHead.Service;
            var key = TabPageText.SetupHint(chaster?.IsLinked == true, chaster?.LockLookup ?? LockLookup.Unlinked,
                chaster?.Lock != null, CoreSettings.Current.ChasterTabEnabled, addsBlocked: chaster?.AddsBlocked == true,
                anyRowOn: TabPageText.AnyRowOn(CoreSettings.Current.ChasterPrices));
            SetupHint.Text = key == null ? "" : Loc.Get(key);
            SetupHint.IsVisible = key != null;
            NudgeKeys(key == "chaster_setup_nothing");
        }

        /// <summary>WPF PaintHeroClock (:331): d h m s off the last snapshot, tracking the lead digit for count-up on show.</summary>
        internal void PaintHeroClock()
        {
            var chaster = ChasterHead.Service;
            var snapshot = chaster?.IsLinked == true ? chaster.Lock : null;
            if (LiveLockClock.Remaining(snapshot, chaster?.BalanceSeconds ?? 0, DateTime.UtcNow) is not { } remaining)
            {
                StopClockCountUp(snap: false);
                HeroClock.Children.Clear();
                _clockNumbers.Clear();
                _clockShape = "";
                _clockLead = null;
                HeroClockRow.IsVisible = false;
                return;
            }
            HeroClockRow.IsVisible = true;
            if (remaining <= TimeSpan.Zero)
            {
                if (_clockShape == "ready") return;
                StopClockCountUp(snap: false);
                HeroClock.Children.Clear();
                _clockNumbers.Clear();
                _clockShape = "ready";
                _clockLead = null;
                HeroClock.Children.Add(new TextBlock
                {
                    Text = Loc.Get("chaster_clock_ready"), FontFamily = Display, FontSize = 44, FontWeight = FontWeight.Bold,
                    Foreground = new SolidColorBrush(EarnColour), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4),
                });
                return;
            }
            var parts = LiveLockClock.Parts(remaining);
            var shape = string.Concat(parts.Select(p => p.Unit));
            if (shape != _clockShape)
            {
                StopClockCountUp(snap: false);
                HeroClock.Children.Clear();
                _clockNumbers.Clear();
                _clockShape = shape;
                _clockLead = null;
                foreach (var part in parts)
                {
                    var number = new TextBlock
                    {
                        Text = part.Value, FontFamily = Display, FontSize = 62, FontWeight = FontWeight.Bold,
                        Foreground = Brush("TextLightBrush"), VerticalAlignment = VerticalAlignment.Bottom,
                    };
                    HeroClock.Children.Add(number);
                    HeroClock.Children.Add(new TextBlock
                    {
                        Text = Loc.Get("chaster_unit_" + part.Unit), FontFamily = Display, FontSize = 22, FontWeight = FontWeight.SemiBold,
                        Foreground = Brush("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 14, 11),
                    });
                    _clockNumbers.Add(number);
                    if (_clockLead == null && int.TryParse(part.Value, out var lead)) _clockLead = (number, lead);
                }
                return;
            }
            for (var i = 0; i < parts.Count && i < _clockNumbers.Count; i++)
            {
                if (i == 0 && IsClockLeadHeld()) continue;
                if (_clockNumbers[i].Text != parts[i].Value) _clockNumbers[i].Text = parts[i].Value;
                if (i == 0 && int.TryParse(parts[i].Value, out var lead)) _clockLead = (_clockNumbers[i], lead);
            }
        }

        private IBrush? Brush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.White;

        internal string HeroClockText => string.Concat(HeroClock.Children.OfType<TextBlock>().Select(t => t.Text));

        private void RefreshPills(LockLookup lookup, LockSnapshot? snapshot, TimeSpan hold)
        {
            var state = TabPageText.HeroState(lookup, snapshot);
            switch (state)
            {
                case "chaster_state_frozen": HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_frozen"), IceColour)); break;
                case "chaster_state_hidden": HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_hidden"), MutedColour)); break;
                case "chaster_state_no_lock": HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_nolock"), AmberColour, "chaster_state_no_lock")); break;
                case "chaster_state_pick": HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_pick"), AmberColour, "chaster_state_pick")); break;
                case "chaster_state_away": HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_away"), AmberColour, "chaster_state_away")); break;
            }
            if (lookup == LockLookup.Chosen && ChasterHead.Service?.AddsBlocked == true)   // WPF :396 (61a331c1d)
                HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_blocked"), AmberColour, "chaster_state_keyholder_blocked"));
            if (snapshot?.IsTestLock == true || state == "chaster_state_test")
                HeroPills.Children.Add(Pill(Loc.Get("chaster_pill_test"), MutedColour));
            if (snapshot != null)
                HeroPills.Children.Insert(0, Pill(string.IsNullOrWhiteSpace(snapshot.Title) ? Loc.Get("chaster_lock_untitled") : snapshot.Title!, MutedColour));
            if (hold > TimeSpan.Zero)
                HeroPills.Children.Add(Pill(Loc.Get("chaster_stat_hold") + " " + $"{(int)hold.TotalMinutes}:{hold.Seconds:00}", MutedColour, "chaster_hold"));
            HeroPills.IsVisible = HeroPills.Children.Count > 0;
        }

        private static Border Pill(string text, Color colour, string? tipKey = null)
        {
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x26, colour.R, colour.G, colour.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, colour.R, colour.G, colour.B)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 8, 6),
                Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(colour) },
            };
            if (tipKey != null) ToolTip.SetTip(pill, Loc.Get(tipKey));
            return pill;
        }

        internal IEnumerable<string> PillTexts => HeroPills.Children.OfType<Border>().Select(b => (b.Child as TextBlock)?.Text ?? "");

        /// <summary>Circe's mood (null with the heat row off, which hides the meter).</summary>
        private void RefreshMood(ChasterService? chaster)
        {
            try { MoodMeter.Apply(chaster?.Mood); }
            catch (Exception ex) { Serilog.Log.Debug("[Chaster] mood meter: {E}", ex.Message); }
        }

        /// <summary>Circe says a line on the page (Core CirceLines, picked by the shell).</summary>
        internal void SayLine(string text)
        {
            try { PageSays.Say(text); }
            catch (Exception ex) { Serilog.Log.Debug("[Chaster] page line: {E}", ex.Message); }
        }


        private void PaintChasterChip(ChasterService? chaster)
        {
            var snapshot = chaster?.Lock;
            TxtAccountLock.Text = snapshot == null ? Loc.Get("chaster_account_nolock")
                : string.IsNullOrWhiteSpace(snapshot.Title) ? Loc.Get("chaster_lock_untitled") : snapshot.Title!;
            var left = chaster?.IsLinked == true ? snapshot?.Remaining(DateTime.UtcNow) : null;
            TxtAccountLeft.Text = left is { } l ? ChasterWebLinks.Short(l) : "";
            AccountFrozen.IsVisible = left is not null && snapshot!.IsFrozen;
            TxtAccountLeft.IsVisible = left is not null;
            ToolTip.SetTip(BtnChasterSite, Loc.Get(snapshot == null ? "chaster_site_make_tip" : "chaster_site_open_tip"));
        }

        private void BtnChasterSite_Click(object? sender, RoutedEventArgs e)
        {
            var chaster = ChasterHead.Service;
            // A sandbox never opens the real chaster.app: the same rule as the consent page.
            if (ChasterHead.BrowserUrl(ChasterWebLinks.For(chaster?.IsLinked == true ? chaster.Lock : null)) is { } url) _ = OpenAsync(url, "Chaster");   // WPF :963
        }

        /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt: on failure the link goes to the clipboard and a box says
        /// where it went (msg_browser_no_default_for + msg_browser_link_copied).</summary>
        internal Task OpenAsync(string url, string purpose) =>
            Dialogs.MessageDialog.OpenUrlOrPromptAsync(TopLevel.GetTopLevel(this), url, purpose);

        // ---- link ----

        private void ShowLinking(bool linking)
        {
            BtnLink.IsVisible = !linking;
            LinkingRow.IsVisible = linking;
            FxLinking(linking); // WPF :912
        }

        private async void BtnLink_Click(object? sender, RoutedEventArgs e)
        {
            var chaster = ChasterHead.Service;
            if (chaster == null || chaster.IsLinking) return;
            TxtLinkNote.IsVisible = false;
            ShowLinking(true);
            try
            {
                var outcome = await chaster.LinkAsync(url =>
                {
                    // A sandbox never opens the real consent page: only its loopback stand-in.
                    if (ChasterHead.BrowserUrl(url) is { } open) Dispatcher.UIThread.Post(() => _ = OpenAsync(open, "link Chaster"));   // WPF :923
                    else Serilog.Log.Information("[Chaster] sandboxed profile without a loopback {Var}: consent page not opened", ChasterHead.EnvVar);
                });
                var note = outcome switch
                {
                    LinkOutcome.Denied => "chaster_link_denied",
                    LinkOutcome.TimedOut => "chaster_link_timeout",
                    LinkOutcome.Failed => "chaster_link_failed",
                    _ => null,
                };
                if (note != null)
                {
                    TxtLinkNote.Text = Loc.Get(note);
                    TxtLinkNote.IsVisible = true;
                }
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] link from the page"); }
            finally { ShowLinking(false); }
        }

        private void BtnCancelLink_Click(object? sender, RoutedEventArgs e) => ChasterHead.Service?.CancelLink();

        // ---- the pick: nothing is pushed to a lock the player did not pick ----

        internal async Task LoadLocksAsync()
        {
            var chaster = ChasterHead.Service;
            if (chaster?.IsLinked != true) return;
            try
            {
                var locks = await chaster.GetLocksAsync();
                if (ChasterHead.Service != chaster || !chaster.IsLinked) return;
                var chosen = CoreSettings.Current.ChasterLockId;
                if (locks == null || locks.Count == 0 || (locks.Count == 1 && locks[0].Id == chosen))
                {
                    LockRow.IsVisible = false;
                    return;
                }
                LockRow.IsVisible = true;
                var oneTap = locks.Count == 1;
                CmbLock.IsVisible = !oneTap;
                BtnUseLock.IsVisible = oneTap;
                if (oneTap)
                {
                    TxtUseLock.Text = Loc.GetF("chaster_lock_use", TitleOf(locks[0]));
                    BtnUseLock.Tag = locks[0].Id;
                    return;
                }
                _loading = true;
                try
                {
                    CmbLock.Items.Clear();
                    if (locks.All(l => l.Id != chosen))
                        CmbLock.Items.Add(new ComboBoxItem { Foreground = Brushes.Black, Content = Loc.Get("chaster_lock_pick"), IsSelected = true });
                    foreach (var l in locks)
                        CmbLock.Items.Add(new ComboBoxItem { Foreground = Brushes.Black, Content = TitleOf(l), Tag = l.Id, IsSelected = l.Id == chosen });
                    // WPF selects the row whose IsSelected is set as it is added; an unrealized row here does not
                    // reach the selection, which left the closed box blank. Select it by hand.
                    CmbLock.SelectedItem = CmbLock.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.IsSelected);
                }
                finally { _loading = false; }
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] lock list for the page"); }
        }

        private static string TitleOf(ChasterLock l) => string.IsNullOrWhiteSpace(l.Title) ? Loc.Get("chaster_lock_untitled") : l.Title!;

        private void CmbLock_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!_loading && (CmbLock.SelectedItem as ComboBoxItem)?.Tag is string id) PickLock(id);
        }

        private void BtnUseLock_Click(object? sender, RoutedEventArgs e)
        {
            if (BtnUseLock.Tag is string id) PickLock(id);
        }

        internal void PickLock(string id)
        {
            // The demo picks its fake lock for itself (WPF 2b7d742d0, ChasterService.IsDemo).
            if (ChasterHead.Service?.IsDemo != true)
            {
                CoreSettings.Current.ChasterLockId = id;
                CoreSettings.Save();
            }
            BtnUseLock.IsVisible = false;
            _ = RepickAsync();
        }

        private async Task RepickAsync()
        {
            var chaster = ChasterHead.Service;
            if (chaster == null) return;
            try
            {
                await chaster.RefreshLockAsync();
                chaster.NoteChoiceChanged();
                await Dispatcher.UIThread.InvokeAsync(() => { _ = LoadLocksAsync(); RefreshHero(); });
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] lock pick"); }
        }
    }
}
