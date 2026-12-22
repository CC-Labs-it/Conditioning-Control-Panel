using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Tabs/LeaderboardTabView.xaml.cs.
    ///
    /// What survived unchanged: the Level-column relabel for the All-Time board. The season
    /// countdown is gone, as on WPF (feda9c907): the header names the board instead.
    ///
    /// What is restored: everything the toolbar does to rows already in hand.
    /// <see cref="RebuildLeaderboardView"/> is MainWindow.Leaderboard.cs's method of the same
    /// name - filter, search, sort, podium, tier bands, empty state - and the search box, the four
    /// filter chips, the six legend headers, the Monthly/All-Time pill and "jump to me" are wired
    /// to it. None of that needed a service on WPF either: it is view logic over
    /// <c>_leaderboardRanked</c>, which here is the fetched board (<see cref="RefreshLeaderboardAsync"/>, read-only).
    ///
    /// The row Discord chip opens the subject's Discord profile and a row double-click opens their card, as on WPF.
    ///
    /// The wheel walks the roster three measured rows a notch (WPF LstLeaderboard_PreviewMouseWheel,
    /// LeaderboardTabView.xaml.cs:185-242, <see cref="OnRosterWheel"/>): WPF's pixel scrolling would
    /// otherwise give 48 DIP a notch, barely one row, and so does this head's plain wheel step
    /// (Controls/WpfWheelStep), so the handler is ported, not dropped.
    ///
    /// LeaderboardItemTemplateSelector has no port: Avalonia picks a DataTemplate by DataType, so
    /// the two typed templates in the .axaml do the selector's whole job.
    /// </summary>
    public partial class LeaderboardTabView : UserControl
    {
        private readonly TextBlock _txtSeason;
        private readonly TextBlock _txtSubtitle;
        private readonly TextBlock _hdrLevelSeasonal;
        private readonly TextBlock _hdrLevelPeak;
        private readonly ListBox _roster;
        private readonly ItemsControl _podium;
        private readonly TextBlock _empty;

        /// <summary>The board in canonical rank order. Rank is never re-assigned by an alternate
        /// sort - a row's Rank has to keep meaning "standing" or the bands and arrows start lying.</summary>
        private readonly List<LeaderboardRow> _ranked = new();

        /// <summary>Display sort: rank | name | level | xp | achievements | streak.</summary>
        private string _sortKey = "rank";

        /// <summary>Client-side roster filter: all | online | patrons | og.</summary>
        private string _filter = "all";

        /// <summary>Client-side roster search over display names.</summary>
        private string _searchText = "";

        /// <summary>The Tags the legend headers carry; the same six MainWindow sorts on.</summary>
        private static readonly HashSet<string> SortKeys =
            new() { "rank", "name", "level", "xp", "achievements", "streak" };

        public LeaderboardTabView()
        {
            AvaloniaXamlLoader.Load(this);

            _txtSeason = this.FindControl<TextBlock>("TxtLeaderboardSeason")!;
            _txtSubtitle = this.FindControl<TextBlock>("TxtLeaderboardSubtitle")!;
            _hdrLevelSeasonal = this.FindControl<TextBlock>("HdrLevelSeasonal")!;
            _hdrLevelPeak = this.FindControl<TextBlock>("HdrLevelPeak")!;
            _roster = this.FindControl<ListBox>("LstLeaderboard")!;
            // WPF MainWindow.Leaderboard.cs:899: tier bands are inert separators.
            // Containers can be recycled, so restore both properties for rows too.
            _roster.ContainerPrepared += (_, e) =>
            {
                var isBand = _roster.Items[e.Index] is LeaderboardTierBand;
                e.Container.Focusable = !isBand;
                e.Container.IsHitTestVisible = !isBand;
            };
            // WPF LeaderboardTabView.xaml:964 PreviewMouseWheel: on the way down, before the list's own viewer.
            _roster.AddHandler(global::Avalonia.Input.InputElement.PointerWheelChangedEvent, OnRosterWheel, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _podium = this.FindControl<ItemsControl>("PodiumHost")!;
            _empty = this.FindControl<TextBlock>("TxtLeaderboardEmpty")!;

            // Toolbar. On WPF these hang off MainWindow only because the markup did; every one of
            // them ends in RebuildLeaderboardView, which is right here.
            var search = this.FindControl<TextBox>("TxtLeaderboardSearch")!;
            // WPF :811-812: the placeholder at full strength is Controls.PlaceholderLook, for every box.
            // PropertyChanged, not TextChanged: TextChanged does not fire for a Text set from code
            // (proved by instrumenting this ctor), which would have made every future programmatic
            // "clear the search" a silent no-op. The property feed catches both.
            search.PropertyChanged += (_, ev) =>
            {
                if (ev.Property != TextBox.TextProperty) return;
                _searchText = search.Text ?? "";
                RebuildLeaderboardView();
            };

            foreach (var name in new[] { "ChipFilterAll", "ChipFilterOnline", "ChipFilterPatrons", "ChipFilterOg" })
                this.FindControl<RadioButton>(name)!.IsCheckedChanged += (s, _) =>
                {
                    if (s is RadioButton { IsChecked: true, Tag: string tag }) { _filter = tag; RebuildLeaderboardView(); }
                };

            // The legend headers carry a Tag and no x:Name, exactly as WPF's do, so they are
            // matched on the Tag rather than named one by one.
            foreach (var header in this.GetLogicalDescendants().OfType<Button>())
                if (header.Tag is string key && SortKeys.Contains(key))
                    header.Click += (_, _) => { _sortKey = key; RebuildLeaderboardView(); };

            this.FindControl<Button>("BtnLeaderboardMonthly")!.Click += (_, _) => _ = SetLeaderboardMode(false);
            this.FindControl<Button>("BtnLeaderboardAllTime")!.Click += (_, _) => _ = SetLeaderboardMode(true);
            this.FindControl<Button>("BtnJumpToMe")!.Click += BtnJumpToMe_Click;
            // BtnViewSeasonRecap stays in the markup collapsed inside its collapsed host, as WPF's: in 7.4.5 nothing
            // shows it (its only reveal, AchievementsTab.cs:115, is wired to nothing) and seasons are retired.

            this.FindControl<Button>("BtnRefreshLeaderboard")!.Click += (_, _) => _ = RefreshLeaderboardAsync();

            RefreshTrophyStats();
            // WPF MainWindow.Leaderboard.cs:1439, MainWindow.Enhancements.cs:1979.
            // RestoreFrom/Reset replace the settings object; observe the current profile.
            Models.AppSettings? watched = null;
            void Watch()
            {
                if (watched != null) watched.PropertyChanged -= OnTrophySettingsChanged;
                watched = CoreSettings.Current;
                watched.PropertyChanged += OnTrophySettingsChanged;
                Dispatcher.UIThread.Post(RefreshTrophyStats);
            }
            AttachedToVisualTree += (_, _) =>
            {
                Watch();
                RefreshTrophyStats();
                if (CoreSettings.Service is { } svc) svc.CurrentReplaced += Watch;
            };
            DetachedFromVisualTree += (_, _) =>
            {
                if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= Watch;
                if (watched != null) watched.PropertyChanged -= OnTrophySettingsChanged;
                watched = null;
            };

            UpdateLeaderboardTheme();
            InitializeLeaderboardFx();
            AttachedToVisualTree += (_, _) => { CoreMods.ModChanged += OnLeaderboardModChanged; UpdateLeaderboardTheme(); UpdateModeButtons(); };
            DetachedFromVisualTree += (_, _) => CoreMods.ModChanged -= OnLeaderboardModChanged;
            Loaded += OnLeaderboardTabLoaded;
            PropertyChanged += OnLeaderboardTabPropertyChanged;

            RefreshSeasonHeader();
            ApplyModeLabels();
            RebuildLeaderboardView();
        }

        private void RefreshTrophyStats() => ShowTrophyStats = Models.SkillTreeRules.HasSkill(CoreSettings.Current, "trophy_case");

        private void OnTrophySettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Models.AppSettings.UnlockedSkills))
                Dispatcher.UIThread.Post(RefreshTrophyStats);
        }

        /// <summary>
        /// Whether the viewer has the trophy_case skill. Gates the Streak column and the Best
        /// Session line in the row tooltip - the same gate the old GridView columns used, just
        /// expressed as a bindable property so the DataTemplates can read it through
        /// $parent[LeaderboardTabView]. Set by MainWindow.UpdateTrophyCaseColumns() on WPF.
        /// </summary>
        public static readonly StyledProperty<bool> ShowTrophyStatsProperty =
            AvaloniaProperty.Register<LeaderboardTabView, bool>(nameof(ShowTrophyStats));

        public bool ShowTrophyStats
        {
            get => GetValue(ShowTrophyStatsProperty);
            set => SetValue(ShowTrophyStatsProperty, value);
        }

        /// <summary>True while the All-Time board is showing. Seasons are retired (owner, 2026-09-24),
        /// so a fresh panel opens on All-Time; Monthly stays one click away (WPF LeaderboardDefaultMode).</summary>
        internal bool IsAllTimeMode { get; private set; } = true;

        /// <summary>
        /// Switch boards and re-fetch (the two boards are different server slices), resetting the sort to rank so the
        /// podium and the bands line up with the ranks (MainWindow.Leaderboard.cs:785-797 BtnLeaderboardMode_Click).
        /// The click repaints the pill, the theme, the header title and the Level/Peak label (UpdateLeaderboardModeButtons
        /// :809-846, which calls the tab's SetLeaderboardMode); the roster is NOT touched until the fetch succeeds
        /// (:997-1005), so a failed fetch leaves the last board's rows, columns and order up, as WPF does.
        /// </summary>
        internal Task SetLeaderboardMode(bool isAllTime)
        {
            if (IsAllTimeMode == isAllTime) return Task.CompletedTask;
            IsAllTimeMode = isAllTime;
            _sortKey = "rank";
            UpdateModeButtons();
            UpdateLeaderboardTheme();
            RefreshSeasonHeader();
            ApplyModeLabels();
            return RefreshLeaderboardAsync();
        }

        /// <summary>
        /// Repaints the segmented Monthly/All-Time pill, as UpdateLeaderboardModeButtons does.
        /// Gold for the active All-Time half is a literal there too.
        ///
        /// </summary>
        private void UpdateModeButtons()
        {
            var monthly = this.FindControl<Button>("BtnLeaderboardMonthly");
            var allTime = this.FindControl<Button>("BtnLeaderboardAllTime");
            if (monthly == null || allTime == null) return;

            var pink = new SolidColorBrush(Color.TryParse(CoreMods.AccentColorHex, out var accent) ? accent : Color.Parse("#FF69B4"));
            var inactive = Res("AccentTintedBgBrush");
            var gold = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00));

            Set(monthly, IsAllTimeMode ? inactive : pink, IsAllTimeMode ? pink : Brushes.White);
            Set(allTime, IsAllTimeMode ? gold : inactive, IsAllTimeMode ? Res("DarkerBgBrush") : pink);
            monthly.BorderBrush = pink;
            allTime.BorderBrush = IsAllTimeMode ? gold : pink;

            // A missing resource leaves the markup's own brush alone; blanking a button's
            // foreground would hide its label, which is worse than the wrong half looking active.
            static void Set(Button b, IBrush? bg, IBrush? fg)
            {
                if (bg != null) b.Background = bg;
                if (fg != null) b.Foreground = fg;
            }

            IBrush? Res(string key) => this.TryFindResource(key, out var v) ? v as IBrush : null;
        }

        private void OnLeaderboardModChanged(object? sender, ModPackage mod) =>
            Dispatcher.UIThread.Post(() => { if (VisualRoot != null) { UpdateLeaderboardTheme(); UpdateModeButtons(); } });

        // WPF MainWindow.Leaderboard.cs:858: repaint existing containers without fetching data
        // (accent, tints, hover 0x22 and selected 0x3C, as the WPF row style does).
        private void UpdateLeaderboardTheme()
        {
            var accent = IsAllTimeMode ? Color.FromRgb(255, 215, 0)
                : Color.TryParse(CoreMods.AccentColorHex, out var color) ? color : Color.Parse("#FF69B4");
            Resources["LeaderboardAccentBrush"] = new SolidColorBrush(accent);
            Resources["LeaderboardTint20Brush"] = Tint(0x20);
            Resources["LeaderboardTint40Brush"] = Tint(0x40);
            Resources["LeaderboardHoverBrush"] = Tint(0x22);
            Resources["LeaderboardSelectedBrush"] = Tint(0x3C);
            SolidColorBrush Tint(byte alpha) => new(Color.FromArgb(alpha, accent.R, accent.G, accent.B));
        }

        /// <summary>
        /// Retitle the Level column for the active board.
        ///
        /// The All-Time board ranks by cumulative XP while the Level column shows
        /// HighestLevelEver, so a lower-ranked player can legitimately show a HIGHER level
        /// (rank 4 at 300, rank 7 at 309) and under a "Level" header that reads as a sorting
        /// bug. The number is genuinely interesting, so it is relabelled "Peak" instead of
        /// thrown away. Row tooltips and the podium pill follow through LeaderboardRow.LevelLabel.
        ///
        /// Two pre-localized TextBlocks rather than the WPF assignment to Content: Avalonia keeps
        /// a {loc:Str} binding alive under a local value, so setting the text from code here would
        /// be undone by the next language change (CLAUDE.md, "setting text from code").
        /// </summary>
        private void ApplyModeLabels()
        {
            _hdrLevelSeasonal.IsVisible = !IsAllTimeMode;
            _hdrLevelPeak.IsVisible = IsAllTimeMode;
        }

        // ------------------------------------------------------------------
        // Header title (seasons are retired, owner 2026-09-24, WPF feda9c907:
        // no season name, no countdown, no recap button; the board says which board it is)
        // ------------------------------------------------------------------

        private void OnLeaderboardTabLoaded(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
        {
            UpdateModeButtons();
            RefreshSeasonHeader();
            ApplyModeLabels();
        }

        /// <summary>WPF's IsVisibleChanged; Avalonia reports it through the property-changed feed.</summary>
        private void OnLeaderboardTabPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty && IsVisible) RefreshSeasonHeader();
        }

        /// <summary>The two header lines for the board that is showing (WPF LeaderboardTabView.HeaderText).</summary>
        internal static (string Title, string Sub) HeaderText(bool isAllTime) => isAllTime
            ? (Loc.Get("lb_all_time_title"), Loc.Get("lb_all_time_sub"))
            : (Loc.Get("social_lb_month_title"), Loc.Get("social_lb_month_sub"));

        /// <summary>Repaints the header title for the active board. The name is kept for its
        /// callers; there is no season left in it.</summary>
        internal void RefreshSeasonHeader()
        {
            var (title, sub) = HeaderText(IsAllTimeMode);
            _txtSeason.Text = title;
            _txtSubtitle.Text = sub;
        }

        // ------------------------------------------------------------------
        // The board (read-only)
        // ------------------------------------------------------------------

        /// <summary>Tests only: the client every refresh uses. A new wire starts from an empty app board, as a new run
        /// of the app does (<see cref="Platform.LeaderboardCache"/>).</summary>
        internal static Func<LeaderboardClient> NewClient
        {
            get => _newClient;
            set { _newClient = value; Platform.LeaderboardCache.ResetForTests(); }
        }
        private static Func<LeaderboardClient> _newClient = () => new LeaderboardClient();

        private LeaderboardPage<LeaderboardRow>? _page;

        /// <summary>The last fetched board in rank order (the Trainer Card's offline search, as WPF's shared cache).</summary>
        internal LeaderboardPage<LeaderboardRow>? RankedPage => _page == null ? null
            : new() { Entries = _ranked.ToList(), YourRank = _page.YourRank, YourTotal = _page.YourTotal };

        /// <summary>
        /// MainWindow.Leaderboard.cs:953 RefreshLeaderboardAsync + RankLeaderboardEntries. Offline or a failed fetch leaves
        /// the board empty and says so in the status line, as WPF does. Never throws.
        /// Before the fetch the player's own stats go up first, under "Syncing...", so the board shows their latest
        /// standing (WPF :972-994, <see cref="SyncBeforeRefresh"/>).
        /// </summary>
        internal async Task RefreshLeaderboardAsync()
        {
            if (_fetching) return; // WPF LeaderboardService.IsRefreshing
            _fetching = true;
            var allTime = IsAllTimeMode;
            var stale = false;
            var status = this.FindControl<TextBlock>("TxtLeaderboardStatus")!;
            var button = this.FindControl<Button>("BtnRefreshLeaderboard")!;
            status.Text = Loc.Get("label_syncing");
            button.IsEnabled = false;
            try
            {
                // WPF :976-990: sync local stats to the cloud first so the board shows the latest data. A fault here
                // lands in the catch below, as it does on WPF (the push itself never throws on the wire).
                await SyncBeforeRefresh();
                status.Text = Loc.Get("label_loading_2");
                // WPF App.Leaderboard.RefreshAsync(sortBy, _leaderboardMode): the app's one board, which the
                // Profile tab's search and the header pills read too. Offline returns false and leaves the error alone.
                var mode = allTime ? "all-time" : "monthly";
                var success = await Platform.LeaderboardCache.RefreshAsync(mode);
                // The board was switched mid-fetch, or a refresh already running fetched the other board: fetch again below.
                if (IsAllTimeMode != allTime || (success && Platform.LeaderboardCache.CurrentMode != mode)) { stale = true; return; }
                if (!success || Platform.LeaderboardCache.Page is not { } page)
                {
                    // WPF MainWindow.Leaderboard.cs:1021: "Request timed out", the exception's message, "Server
                    // returned X" or "Invalid response from server"; offline keeps whatever the last refresh said.
                    status.Text = Platform.LeaderboardCache.LastRefreshError ?? Loc.Get("label_failed_to_load");
                    return;
                }
                _page = page;
                // The header stat pills read the last page (WPF App.Leaderboard, MainWindow.UiUpdates.cs:570-607).
                (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.UpdateStatPills();
                _ranked.Clear();
                _ranked.AddRange(LeaderboardClient.Rank(page.Entries!, allTime));
                // Materialize every delta before recording: otherwise virtualized rows read their own new ranks.
                foreach (var row in _ranked)
                    row.ApplyRankDelta(string.IsNullOrEmpty(row.UnifiedId) ? null
                        : LeaderboardRankSnapshotService.GetPreviousRank(mode, row.UnifiedId),
                        !string.IsNullOrEmpty(row.UnifiedId));
                // MainWindow.Leaderboard.cs:1078-1083: your own previous rank, also read before the write.
                var myId = CoreAccount.UnifiedUserId;
                _youPreviousRankKnown = !string.IsNullOrEmpty(myId);
                _youPreviousRank = _youPreviousRankKnown ? LeaderboardRankSnapshotService.GetPreviousRank(mode, myId!) : null;
                LeaderboardRankSnapshotService.RecordIfDue(mode, _ranked);
                _rankFlashPending = true;
                _sortKey = "rank";
                RebuildLeaderboardView();
                status.Text = Loc.GetF("lb_online_and_total", page.OnlineUsers, page.TotalUsers);
                // MainWindow.Leaderboard.cs:1017: the companion reacts to your standing once the board has loaded.
                CoreBark.NotifyLeaderboardViewed(page.YourRank ?? 0, page.TotalUsers);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error refreshing leaderboard");
                status.Text = Loc.Get("label_error_loading_leaderboard");
            }
            finally
            {
                button.IsEnabled = true;
                _fetching = false;
                if (stale) await RefreshLeaderboardAsync();
            }
        }

        /// <summary>WPF :976-990: when sync is on (signed in, the profile read this session) save pending achievements and
        /// push the profile (ProfileSync.SyncProfileAsync = <c>SyncPush.PushAsync</c> here). Settable for tests.</summary>
        internal static Func<Task> SyncBeforeRefresh = async () =>
        {
            var sync = Platform.AccountSeed.Sync;
            var enabled = sync is { Loaded: true } && CoreAccount.IsLoggedIn;
            Log.Information("Leaderboard refresh: IsSyncEnabled={SyncEnabled}, ProfileSync={HasProfileSync}", enabled, sync != null);
            if (!enabled) return;
            Log.Information("Syncing profile before leaderboard refresh...");
            App.Achievements?.Save();
            // The board can still be fetched while the upload is cooling down or backed off.
            if (await sync!.PushAsync("leaderboard"))
                Log.Information("Profile sync completed");
            else
                Log.Information("Leaderboard refresh without a confirmed profile upload (failures={Failures})", sync.ConsecutiveSyncFailures);
        };

        private bool _fetching;
        private int? _youPreviousRank;
        private bool _youPreviousRankKnown;

        /// <summary>MainWindow.Leaderboard.cs:930: double-clicking a row opens that trainer's card on the Profile tab.</summary>
        private void LstLeaderboard_DoubleTapped(object? sender, global::Avalonia.Input.TappedEventArgs e)
        {
            // The tapped row's own item, not SelectedItem (WPF's read): a band header or empty space opens nothing.
            if ((e.Source as Control)?.DataContext is not LeaderboardRow { DisplayName.Length: > 0 } row) return;
            if (TopLevel.GetTopLevel(this) is not Windows.MainShellWindow shell) return;
            Log.Information("Leaderboard double-click: opening profile for rank {Rank}", row.Rank);
            shell.ShowTab("discord");
            _ = shell.ProfilePage?.OpenProfileAsync(row.DisplayName);
        }

        /// <summary>MainWindow.Leaderboard.cs:749 UpdateYourRankDisplay: the server rank only, never a row's Rank (#693).</summary>
        private void UpdateYourRankDisplay()
        {
            var txt = this.FindControl<TextBlock>("TxtYourRank")!;
            var rank = _page?.YourRank is > 0 ? _page.YourRank.Value : 0;
            txt.IsVisible = rank > 0;
            if (rank > 0)
                txt.Text = _page!.YourTotal is > 0
                    ? Loc.GetF("label_your_rank_0_of_1", rank, _page.YourTotal.Value)
                    : Loc.GetF("label_your_rank_0", rank);
        }

        /// <summary>
        /// MainWindow.Leaderboard.cs:1263 UpdateYouBar. Reads the ranked board, not the filtered view, so a filter that
        /// hides you does not blank it. Off the board the achievements read your own shelf (WPF :1373) and the
        /// percentile is WPF's whole GetPlayerPercentile (:1409): the server rank first, then your place in the fetched
        /// board by unified id, Discord id or display name.
        /// </summary>
        /// <summary>WPF AchievementService.GetUnlockedCount() (no argument, the whole shelf). Settable for tests.</summary>
        internal static Func<int> UnlockedAchievementCount = () => App.Achievements?.Progress?.UnlockedAchievements?.Count ?? 0;

        private void UpdateYouBar()
        {
            T F<T>(string n) where T : Control => this.FindControl<T>(n)!;
            var rank = _page?.YourRank is > 0 ? _page.YourRank.Value : 0;
            var name = CoreAccount.DisplayName;
            F<Border>("YouBar").IsVisible = rank > 0 || !string.IsNullOrWhiteSpace(name);

            var myId = CoreAccount.UnifiedUserId;
            var myIndex = string.IsNullOrEmpty(myId) ? -1 : _ranked.FindIndex(r => r.UnifiedId == myId);
            var me = myIndex >= 0 ? _ranked[myIndex] : null;
            var s = CoreSettings.Current;

            F<TextBlock>("TxtYouRankNumber").Text = rank > 0 ? rank.ToString(CultureInfo.InvariantCulture) : "\u2013";
            // MainWindow.Leaderboard.cs:1304-1333.
            // MainWindow.Leaderboard.cs:1304-1333, same rules as a row's delta, so reuse the Core formatter.
            var delta = new LeaderboardEntryData { Rank = rank };
            delta.ApplyRankDelta(_youPreviousRank, _youPreviousRankKnown && rank > 0);
            var youDelta = F<TextBlock>("TxtYouDelta");
            youDelta.Text = delta.DeltaText;
            var deltaBrush = delta.DeltaState switch
            {
                "new" => "PinkSoftBrush", "up" => "SuccessGreenBrush", "down" => "DangerBrush", _ => "TextDimBrush",
            };
            if (this.TryFindResource(deltaBrush, out var db) && db is IBrush b) youDelta.Foreground = b;
            F<TextBlock>("TxtYouName").Text = name ?? "";
            F<TextBlock>("TxtYouInitials").Text = LeaderboardEntryData.BuildInitials(name);
            F<Ellipse>("EllYouAvatar").Fill = LeaderboardRow.BuildAvatarBrush(name);

            var level = me?.LevelColumnValue ?? (IsAllTimeMode ? s.HighestLevelEver : s.PlayerLevel);
            F<TextBlock>("TxtYouLevel").Text = level > 0 ? level.ToString(CultureInfo.InvariantCulture) : "\u2013";
            F<TextBlock>("TxtYouXp").Text = me?.XpColumnDisplay
                ?? (IsAllTimeMode ? "\u2013" : FormatCompact(XpCurve.GetTotalXP(s.PlayerLevel, s.PlayerXP, s.DescentEpoch)));

            var earned = me?.AchievementsCount ?? UnlockedAchievementCount();
            var earnable = Math.Max(1, ConditioningControlPanel.Models.Achievement.All.Values.Count(a => !a.IsHidden));
            F<TextBlock>("TxtYouAchievements").Text = $"{earned} / {earnable}";
            var bar = F<ProgressBar>("BarYouAchievements");
            bar.Maximum = earnable;
            bar.Value = Math.Min(earned, earnable);

            string? gap = null;
            if (me != null)
            {
                if (me.Rank <= 1 || myIndex <= 0) gap = Loc.Get("lb_gap_leader");
                else
                {
                    var above = _ranked[myIndex - 1];
                    var diff = above.XpColumnValue - me.XpColumnValue;
                    gap = diff > 0 ? Loc.GetF("lb_gap_to_next", diff.ToString("N0"), above.DisplayName, above.Rank) : Loc.Get("lb_gap_unknown");
                }
            }
            F<TextBlock>("TxtYouGap").Text = gap ?? "";
            F<TextBlock>("TxtYouGap").IsVisible = !string.IsNullOrEmpty(gap);

            var pct = _page == null ? 0 : LeaderboardClient.PlayerPercentile(_page.YourRank, _page.YourTotal,
                (IReadOnlyList<LeaderboardRow>?)_page.Entries ?? Array.Empty<LeaderboardRow>(), _page.TotalUsers,
                CoreAccount.UnifiedUserId, Platform.AccountSeed.Discord?.UserId, CoreAccount.DisplayName);
            F<TextBlock>("TxtYouPercent").Text = pct > 0 ? Loc.GetF("lb_top_percent", pct) : "";
            F<TextBlock>("TxtYouPercent").IsVisible = pct > 0;
        }

        /// <summary>
        /// Apply filter + search + sort, build the podium, inject tier bands and push the
        /// heterogeneous ItemsSource at the roster. Ported whole from
        /// MainWindow.Leaderboard.cs:RebuildLeaderboardView.
        ///
        /// The FX pass lives in LeaderboardTabView.Fx.cs, beside the data and generated containers it decorates.
        /// </summary>
        private void RebuildLeaderboardView()
        {
            try
            {
                ClearRankFlashes();
                IEnumerable<LeaderboardRow> query = _ranked;
                switch (_filter)
                {
                    case "online": query = query.Where(x => x.IsOnline); break;
                    case "patrons": query = query.Where(x => x.EffectivePatreonTier > 0); break;
                    case "og": query = query.Where(x => x.IsSeason0Og); break;
                }

                var search = _searchText.Trim();
                if (search.Length > 0)
                    query = query.Where(x => x.DisplayName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0);

                var view = _sortKey switch
                {
                    "name" => query.OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList(),
                    "level" => query.OrderByDescending(x => x.LevelColumnValue).ThenBy(x => x.Rank).ToList(),
                    "achievements" => query.OrderByDescending(x => x.AchievementsCount).ThenBy(x => x.Rank).ToList(),
                    "streak" => query.OrderByDescending(x => x.HighestStreak).ThenBy(x => x.Rank).ToList(),
                    _ => query.OrderBy(x => x.Rank).ToList(),
                };

                // Podium + tier bands only make sense on the untouched, rank-ordered board.
                var isCanonical = _filter == "all" && search.Length == 0 && (_sortKey is "rank" or "xp");
                var showPodium = isCanonical && view.Count >= 3;

                if (showPodium)
                {
                    // Silver, gold, bronze - #1 sits in the middle.
                    _podium.ItemsSource = new List<LeaderboardRow> { view[1], view[0], view[2] };
                    _podium.IsVisible = true;
                }
                else
                {
                    _podium.ItemsSource = null;
                    _podium.IsVisible = false;
                }

                var display = new List<object>(view.Count + 8);
                var lastBand = -1;

                for (int i = showPodium ? 3 : 0; i < view.Count; i++)
                {
                    if (isCanonical)
                    {
                        var band = TierIndexForRank(view[i].Rank);
                        // Band 0 (ranks 1-3) never gets a divider - the podium is the divider.
                        if (band != lastBand)
                        {
                            if (band > 0) display.Add(Band(band));
                            lastBand = band;
                        }
                    }

                    display.Add(view[i]);
                }

                _roster.ItemsSource = display;
                _empty.IsVisible = view.Count == 0 && _ranked.Count > 0;
                UpdateYourRankDisplay();
                UpdateYouBar();
                var moved = _rankFlashPending
                    ? display.OfType<LeaderboardRow>().Where(r => r.DeltaState is "up" or "down").Take(12).ToList()
                    : null;
                _rankFlashPending = false;
                RunLeaderboardFxPass(moved);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to rebuild leaderboard view");
            }
        }

        // "Jump to me" (BtnJumpToMe_Click) lives in LeaderboardTabView.JumpToMe.cs, as WPF MainWindow.Leaderboard.cs:108-712.

        /// <summary>WPF LeaderboardTabView.xaml.cs:185-201: three measured rows a notch (Delta / 120 there, one
        /// notch = 1 here); a held modifier is left alone (Ctrl+wheel and Shift+wheel are not ours to eat).</summary>
        private void OnRosterWheel(object? sender, global::Avalonia.Input.PointerWheelEventArgs e)
        {
            try
            {
                if (e.Handled || e.Delta.Y == 0) return;
                if (e.KeyModifiers != global::Avalonia.Input.KeyModifiers.None) return;
                if (global::Avalonia.VisualTree.VisualExtensions.FindDescendantOfType<ScrollViewer>(_roster) is not { } scroller) return;
                var step = e.Delta.Y * 3.0 * RosterRowPitch();
                scroller.Offset = scroller.Offset.WithY(scroller.Offset.Y - step);   // coerced into the scrollable range
                e.Handled = true;
            }
            catch (Exception ex)
            {
                // Never let a wheel notch take the tab down; the worst case is the plain step.
                Log.Debug(ex, "Leaderboard wheel scroll failed");
            }
        }

        /// <summary>WPF LeaderboardTabView.xaml.cs:222-242: the tallest of the first twelve realised rows, 52 when
        /// none is realised or all are slivers.</summary>
        internal double RosterRowPitch()
        {
            double pitch = 0;
            var scan = Math.Min(_roster.ItemCount, 12);
            for (int i = 0; i < scan; i++)
                if (_roster.ContainerFromIndex(i) is { } c && c.Bounds.Height > pitch) pitch = c.Bounds.Height;
            return pitch > 12 ? pitch : 52;
        }

        /// <summary>MainWindow.Leaderboard.cs:1412.</summary>
        private static string FormatCompact(double value) =>
            value >= 1_000_000 ? $"{value / 1_000_000.0:F1}M" : value >= 1_000 ? $"{value / 1_000.0:F1}k" : ((int)value).ToString();

        /// <summary>0 = 1-3, 1 = 4-10, 2 = 11-25, 3 = 26-50, 4 = 51-100, 5 = 101-200, 6 = 201+.</summary>
        private static int TierIndexForRank(int rank)
        {
            if (rank <= 3) return 0;
            if (rank <= 10) return 1;
            if (rank <= 25) return 2;
            if (rank <= 50) return 3;
            if (rank <= 100) return 4;
            if (rank <= 200) return 5;
            return 6;
        }

        /// <summary>
        /// A tier band, built the way MainWindow.Leaderboard.cs BuildTierBand does: the tier name
        /// and its rank range, joined by the same separator, with the flavour line underneath.
        /// </summary>
        private static LeaderboardTierBand Band(int index)
        {
            string[] nameKeys = { "lb_tier_dissolved", "lb_tier_hollowed", "lb_tier_spiralbound",
                                  "lb_tier_sunken", "lb_tier_pliant", "lb_tier_drifting", "lb_tier_blinking" };
            string[] subKeys = { "lb_tier_dissolved_sub", "lb_tier_hollowed_sub", "lb_tier_spiralbound_sub",
                                 "lb_tier_sunken_sub", "lb_tier_pliant_sub", "lb_tier_drifting_sub", "lb_tier_blinking_sub" };
            int[] lower = { 1, 4, 11, 26, 51, 101, 201 };
            int[] upper = { 3, 10, 25, 50, 100, 200, 0 };

            index = Math.Clamp(index, 0, nameKeys.Length - 1);
            var range = upper[index] > 0
                ? Loc.GetF("lb_tier_range", lower[index], upper[index])
                : Loc.GetF("lb_tier_range_open", lower[index]);

            return new LeaderboardTierBand
            {
                HeaderText = $"{Loc.Get(nameKeys[index])}   ·   {range}",
                Subtitle = Loc.Get(subKeys[index])
            };
        }

        // ------------------------------------------------------------------
        // The row Discord chip (WPF MainWindow.Leaderboard.cs:916-935)
        // ------------------------------------------------------------------

        /// <summary>Tests: where the profile link goes (the one external opener, which also refuses sandboxed launches).</summary>
        internal static Func<string, bool> OpenDiscordProfile = url => Platform.ExternalOpener.Open(url);

        /// <summary>The chip's link: <c>https://discord.com/users/&lt;id&gt;</c> as <c>uri.AbsoluteUri</c>; null for an empty id
        /// or one carrying a quote, whitespace or a control character (a link handed to the browser never carries those).</summary>
        internal static string? DiscordProfileUrl(string? discordId)
        {
            if (string.IsNullOrWhiteSpace(discordId)) return null;
            if (discordId.Any(c => c == '"' || c == '\'' || char.IsControl(c) || char.IsWhiteSpace(c))) return null;
            return Uri.TryCreate($"https://discord.com/users/{discordId}", UriKind.Absolute, out var uri)
                   && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "discord.com"
                ? uri.AbsoluteUri : null;
        }

        /// <summary>WPF BtnLeaderboardDiscord_Click: the chip opens the subject's Discord profile in the default browser.</summary>
        private void BtnLeaderboardDiscord_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string discordId }) return;
            var url = DiscordProfileUrl(discordId);
            if (url == null) return;
            try { OpenDiscordProfile(url); }
            catch (Exception ex) { Log.Warning(ex, "Failed to open Discord profile for a leaderboard entry"); }
        }
    }

    /// <summary>
    /// Non-selectable separator injected between rank groups in the roster. It is a distinct type
    /// so Avalonia's DataTemplate matching picks the band template for it; on WPF the same job
    /// needed a DataTemplateSelector.
    /// </summary>
    public sealed class LeaderboardTierBand
    {
        /// <summary>e.g. "HOLLOWED  ·  ranks 4-10".</summary>
        public string HeaderText { get; set; } = "";

        public string Subtitle { get; set; } = "";
    }

    /// <summary>
    /// One roster row: Core's <see cref="LeaderboardEntryData"/> (the wire model WPF's LeaderboardEntry also derives
    /// from) plus this head's avatar brush and the flags Avalonia's templates bind instead of WPF DataTriggers.
    /// </summary>
    public sealed class LeaderboardRow : LeaderboardEntryData
    {
        public bool IsPatreonTier2 => EffectivePatreonTier == 2;
        public bool IsPatreonTier3 => EffectivePatreonTier == 3;
        public bool IsRank1 => Rank == 1;
        public bool IsRank2 => Rank == 2;
        public bool IsRank3 => Rank == 3;
        public bool IsDeltaUp => DeltaState == "up";
        public bool IsDeltaDown => DeltaState == "down";
        public bool IsDeltaNew => DeltaState == "new";

        private IBrush? _avatarBrush;

        /// <summary>
        /// Deterministic two-stop gradient for the initials avatar. The leaderboard payload carries
        /// no avatar URL, so the circle is generated from a stable hash of the display name: the
        /// same subject always gets the same colours. The stops come from Core AvatarGradient, as WPF's.
        /// </summary>
        public IBrush AvatarBrush => _avatarBrush ??= BuildAvatarBrush(DisplayName);

        /// <summary>
        /// Frozen two-stop gradient derived from a stable hash of the name. Hues are clamped to
        /// 200-345 deg (blue - indigo - violet - magenta - pink) so the generated avatars stay
        /// inside the app's palette instead of turning the roster into a rainbow.
        /// </summary>
        public static IBrush BuildAvatarBrush(string? name)
        {
            var ((r1, g1, b1), (r2, g2, b2)) = AvatarGradient(name);

            var brush = new LinearGradientBrush
            {
                // Relative, not absolute: an Avalonia gradient point is device pixels by default,
                // so the WPF "0.15,0" form would collapse the gradient into the top-left pixel.
                StartPoint = new RelativePoint(0.15, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 1, RelativeUnit.Relative),
            };
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(r1, g1, b1), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(r2, g2, b2), 1));
            return brush;
        }
    }
}
