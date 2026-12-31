using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Tabs/DiscordTabView.xaml.cs — the Profile tab's
    /// "Trainer Card".
    ///
    /// The tab owns no logic of its own on WPF either — each handler is a one-line forward to
    /// <c>Window.GetWindow(this) is MainWindow mw</c>. The Avalonia twin of that lookup is
    /// <see cref="Host"/>, and the host is <see cref="MainShellWindow"/>, so a handler whose WPF
    /// target has been restored on the shell is now a forward again rather than a no-op: Privacy
    /// and Clear. The card itself (own card, search, lookup) lives on this tab, not the shell, so it
    /// reaches its controls through the generated fields.
    ///
    /// THE CTOR CALLS <c>InitializeComponent()</c>, NOT <c>AvaloniaXamlLoader.Load(this)</c>, and
    /// that is not cosmetic: the loader never assigns the generated <c>x:Name</c> fields, so under
    /// it all 85 of this view's named controls were permanently null and any <c>SomeControl?.X</c>
    /// on this type was a silent no-op. The generated method assigns them. <see cref="Find{T}"/>
    /// works either way and is kept — MainShellWindow.ProfileCard.cs reaches in with the same
    /// FindControl call and must keep working whatever this ctor does.
    ///
    /// Dropped: the thirteen <c>ChkDiscordTab*</c> passthrough properties and the two
    /// <c>ProfileViewerAvatar</c>/<c>ProfileOnlineIndicator</c> ones. They exist solely so
    /// MainWindow's partials can write <c>DiscordTab.X</c> without knowing the control moved into
    /// <see cref="ProfilePrivacyPanel"/>/<see cref="AdornedAvatar"/>; nothing on this head calls
    /// them, and both hosts already expose the same members under the same names, so the
    /// passthroughs are a one-line re-add each once a host exists.
    /// ponytail: needs MainWindow, wired when the profile partials move to Core.
    ///
    /// KEPT: the PrivacyPanel instance. It is created here and lives for the life of the tab
    /// exactly as on WPF — the Privacy dialog borrows the panel while it is on screen and hands it
    /// back, so the checkbox state survives the dialog being closed.
    ///
    /// The XP and unlock meters are two star-width columns, as on WPF; a ColumnDefinition cannot
    /// carry an x:Name in Avalonia (AVLN2000: not a StyledElement), so the grid is named instead
    /// and <see cref="SetMeter"/> writes <c>ColumnDefinitions[0]/[1]</c> — the same two GridLengths
    /// MainWindow.ProfileCard.cs assigns today.
    /// </summary>
    public partial class DiscordTabView : UserControl
    {
        /// <summary>
        /// The sharing controls that used to occupy this tab's right-hand column. They now live in
        /// the Privacy &amp; Sharing dialog, but the instance is created here and kept for the life
        /// of the tab: MainWindow writes into these checkboxes from ~25 places (login state changes,
        /// settings loads, cross-tab toggle mirroring) and must never depend on a dialog being open.
        /// </summary>
        internal ProfilePrivacyPanel PrivacyPanel { get; }

        /// <summary>The shell that hosts this tab, or null when it is rendered on its own (the
        /// --render-view harness). The Avalonia twin of WPF's <c>Window.GetWindow(this)</c>.</summary>
        private Windows.MainShellWindow? Host => TopLevel.GetTopLevel(this) as Windows.MainShellWindow;

        public DiscordTabView()
        {
            InitializeComponent();
            PrivacyPanel = new ProfilePrivacyPanel();
            PrivacyPanel.PrivacyChanged += RefreshPrivacyActions;
            // WPF Browser.cs:1501/1525/1545: a link, a failed link or a Discord sign-out that leaves an account repaints
            // the tab and your own card; a sign-out that ends the account has already cleared the card (ClearAccountData).
            PrivacyPanel.DiscordActionFinished += () =>
            {
                if (CoreAccount.IsLoggedIn) UpdateDiscordTabUI();
                else RefreshPrivacyActions();
            };
            AttachedToVisualTree += (_, _) => { RefreshPrivacyActions(); CoreMods.ModChanged += OnArtModChanged; PaintStatBadges(); };
            DetachedFromVisualTree += (_, _) => CoreMods.ModChanged -= OnArtModChanged;
            PaintStatBadges();
            ProfileAllAchievementsExpander.PropertyChanged += (_, e) =>
            {
                if (e.Property == Expander.IsExpandedProperty && ProfileAllAchievementsExpander.IsExpanded)
                    PopulateAchievements();
            };
        }

        // ------------------------------------------------------------------
        // The card (read-only): WPF MainWindow.Browser.cs BtnViewMyProfile_Click, SearchAndDisplayProfile,
        // DisplayOwnProfile, DisplayProfileEntry and RefreshProfileViewerAsync, on the tab itself.
        // ------------------------------------------------------------------

        private void OnArtModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(PaintStatBadges);

        private void PaintStatBadges()
        {
            foreach (var (image, path) in new[] {
                (ImgStatXp, "lv_10.png"), (ImgStatBubbles, "pop_the_Thought.png"),
                (ImgStatVideos, "10_hours_pink.png"), (ImgStatGifs, "retinal_burn.png"),
                (ImgStatLockCards, "total_lockdown.png"), (ImgStatAchievements, "spiral_eyes.png") })
                if (ModArt.TryLoad("achievements/" + path, 96, downscaleOnly: true) is { } art) image.Source = art;
        }

        private void ApplyPatreon(int tier, bool access)
        {
            var badge = access ? ModArt.TryLoadBuiltIn($"Patreon tier{(tier is >= 1 and <= 3 ? tier : 1)}.png") : null;
            ProfilePatreonBadge.Source = badge;
            ProfilePatreonBadge.IsVisible = access && tier > 0;
            ProfilePatreonTierBadge.Source = badge;
            ProfilePatreonTierBadge.IsVisible = access;
            ImgPatreonTierBanner.Source = access ? ModArt.TryLoadBuiltIn(tier >= 3 ? "prime subject.webp" : "Pink filter.webp") : null;
            ProfilePatreonTierBanner.IsVisible = access && ImgPatreonTierBanner.Source != null;
        }

        private int _cardRequest;   // newest request wins; an older one finishing late draws nothing
        internal void InvalidateProfileRequests() => _cardRequest++;
        private bool _meFirstDone;

        /// <summary>WPF MainWindow.ProfileCard.cs:61: the first show opens on your own card, never over one already up.</summary>
        internal void EnsureProfileMeFirst()
        {
            if (_meFirstDone) return;
            _meFirstDone = true;
            if (!ProfileCardWrapper.IsVisible) _ = ViewMyProfileAsync();
        }

        /// <summary>WPF MainWindow.Browser.cs:1556 UpdateDiscordTabUI, run on every Profile tab show, after a sign-in,
        /// a Discord link or a Discord sign-out that leaves an account, and after the share prompt's Yes: the link
        /// prompts and sharing switches repaint, your own name goes in the search box, and your own card is drawn
        /// again from local stats (a search still in flight is dropped, so it cannot land over it).</summary>
        internal void UpdateDiscordTabUI()
        {
            RefreshPrivacyActions();
            PrivacyPanel.RefreshPrivacy();
            Host?.RefreshProfileShareButton();
            // WPF Browser.cs:1638-1644: pre-fill the search bar with your own name.
            if (OwnDisplayName() is { Length: > 0 } name) TxtProfileSearch.Text = name;
            InvalidateProfileRequests();
            DisplayOwnProfile();
        }

        /// <summary>WPF Browser.cs:1639-1640, 1668-1669, 2546-2549, 2589-2592: the unified name, else Discord's custom
        /// name, else Discord's name, else Patreon's. A null-only fallback, as WPF's <c>??</c> chain.</summary>
        internal static string? OwnDisplayName() =>
            CoreSettings.Current.UserDisplayName
            ?? Platform.AccountSeed.Discord?.CustomDisplayName
            ?? Platform.AccountSeed.Discord?.DisplayName
            ?? Platform.AccountSeed.Patreon?.DisplayName;

        /// <summary>WPF BtnViewMyProfile_Click (Browser.cs:1665-1682): your board row when you are on it, else the local
        /// card. On an empty board WPF's search answers false at once (:1924-1931), so your own card is drawn straight
        /// away and the fetch then swaps in your row. When the fetched board does not hold you (rank above 200) WPF
        /// replaces your own card with the "search for a user" plate (:1977-1985); that is a WPF defect, not ported:
        /// your own card stays (docs/avalonia-decisions.html, 2026-12-10 "My Profile keeps your own card").</summary>
        internal async Task ViewMyProfileAsync()
        {
            var req = ++_cardRequest;
            var name = OwnDisplayName();
            if (string.IsNullOrEmpty(name)) { DisplayOwnProfile(); return; }
            if (Platform.LeaderboardCache.Entries.Count == 0) DisplayOwnProfile();
            var entry = await FindOnBoardAsync(name);
            if (req != _cardRequest) return;
            if (entry != null) DisplayProfileEntry(entry); else DisplayOwnProfile();
        }

        /// <summary>WPF MainWindow.Leaderboard.cs:930 (row double-click): the name goes into the search box, then the search.</summary>
        internal Task OpenProfileAsync(string name)
        {
            TxtProfileSearch.Text = name;
            return SearchAsync(name);
        }

        /// <summary>WPF SearchAndDisplayProfile: found shows the card, not found puts the "search for a user" plate up.</summary>
        internal async Task SearchAsync(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var req = ++_cardRequest;
            var entry = await FindOnBoardAsync(name);
            if (req != _cardRequest) return;
            if (entry != null) { DisplayProfileEntry(entry); return; }
            NoProfileSelected.IsVisible = true;
            ProfileCardWrapper.IsVisible = false;
        }

        /// <summary>WPF Browser.cs:1914-1987 SearchAndDisplayProfile / RefreshAndSearchAsync: the app's one board
        /// (<see cref="Platform.LeaderboardCache"/>, All-Time by default or the board last fetched), fetched only when
        /// it holds no rows yet; offline searches whatever it holds. On an empty board WPF leaves the screen as it is
        /// while the fetch runs and then draws the card or the plate (:1958-1986); offline the refresh returns at once,
        /// so the plate is at once there and here. One difference, stricter: a search made while a board fetch is
        /// already running waits for it (<see cref="Platform.LeaderboardCache.RefreshAsync"/>) instead of showing the
        /// plate for a trainer who is on the board.</summary>
        private static async Task<LeaderboardRow?> FindOnBoardAsync(string name)
        {
            if (Platform.LeaderboardCache.Entries.Count == 0) await Platform.LeaderboardCache.RefreshAsync();
            return TrainerCardText.Find(Platform.LeaderboardCache.Entries, name);
        }

        private static LeaderboardPage<LeaderboardRow>? Board => Platform.LeaderboardCache.Page;

        /// <summary>WPF DisplayOwnProfile: local settings and achievement progress, rank from the last board.</summary>
        internal void DisplayOwnProfile()
        {
            var s = CoreSettings.Current;
            var progress = App.Achievements?.Progress;
            ShowCard(s.IsSeason0Og);
            ApplyIdentityBadges(AccountSeed.Discord?.IsStaff == true, AccountSeed.Discord?.StaffRole, CoreAccount.IsWhitelisted);
            ApplyPatreon(s.PatreonTier, s.PatreonTier >= 1 || CoreAccount.IsWhitelisted);
            // WPF MainWindow.Browser.cs:2014-2017: the signed-in no-name placeholder.
            TxtProfileViewerName.Text = NeedsDisplayNameRule.FirstName(s.UserDisplayName, AccountSeed.Discord?.CustomDisplayName, AccountSeed.Patreon?.DisplayName)
                ?? (string.IsNullOrEmpty(s.UnifiedId) ? "You" : Loc.Get("account_name_not_set"));
            ShowOwnActions(true);
            SetOnline(true, Loc.Get("label_online"));
            TxtProfileViewerLevel.Text = s.PlayerLevel.ToString();
            // WPF Browser.cs:1963-1981: the server rank, else your row by unified id, else by display name.
            var board = Board;
            var rows = board?.Entries;
            TxtProfileViewerRank.Text = TrainerCardText.Rank(board?.YourRank is > 0 ? board.YourRank
                : (rows?.FirstOrDefault(e => e.IsCurrentUser)
                   ?? (string.IsNullOrEmpty(s.UserDisplayName) ? null
                       : rows?.FirstOrDefault(e => string.Equals(e.DisplayName, s.UserDisplayName, StringComparison.OrdinalIgnoreCase))))?.Rank);
            TxtProfileViewerXp.Text = TrainerCardText.Number(XpCurve.GetTotalXP(s.PlayerLevel, s.PlayerXP, s.DescentEpoch));
            TxtProfileViewerBubbles.Text = TrainerCardText.Number(progress?.TotalBubblesPopped ?? 0);
            TxtProfileViewerVideos.Text = TrainerCardText.Video(progress?.TotalVideoMinutes ?? 0);
            TxtProfileViewerGifs.Text = TrainerCardText.Number(progress?.TotalFlashImages ?? 0);
            TxtProfileViewerLockCards.Text = TrainerCardText.Number(progress?.TotalLockCardsCompleted ?? 0);
            var unlocked = App.Achievements?.GetUnlockedCount(exclusive: false) ?? 0;
            var total = FreeTotal();
            TxtProfileViewerAchievements.Text = $"{unlocked} / {total}";
            Host?.SetProfileViewingSelf(true);
            // WPF Browser.cs:1974: your Discord picture, only with ShareProfilePicture on.
            Host?.LoadProfilePicture(OwnPictureUrl());
            Host?.ApplyOwnProfileWardrobe();
            SetXpMeter(s.PlayerLevel, s.PlayerXP);
            Host?.UpdateProfileShowcase(unlocked, total, progress?.UnlockedAchievements);
            ShowAchievements(progress?.UnlockedAchievements, Loc.Get("label_no_achievements_yet"));
        }

        /// <summary>WPF DisplayProfileEntry: the board row now, then the fresh lookup (online, badges, achievements).</summary>
        internal void DisplayProfileEntry(LeaderboardRow entry)
        {
            var s = CoreSettings.Current;
            ShowCard(entry.IsSeason0Og);
            var isOwn = string.Equals(entry.DisplayName, s.UserDisplayName, StringComparison.OrdinalIgnoreCase);
            ApplyIdentityBadges(isOwn && AccountSeed.Discord?.IsStaff == true, isOwn ? AccountSeed.Discord?.StaffRole : null, isOwn && CoreAccount.IsWhitelisted);
            ApplyPatreon(isOwn ? s.PatreonTier : entry.PatreonTier,
                isOwn ? s.PatreonTier >= 1 || CoreAccount.IsWhitelisted : entry.IsPatreon && entry.PatreonTier >= 1);
            // WPF Browser.cs:2280: a row whose display_name came back null reads "Unknown" (WPF's literal).
            TxtProfileViewerName.Text = entry.DisplayName ?? "Unknown";
            ShowOwnActions(isOwn, entry);
            // WPF MainWindow.Browser.cs:2263 uses the server identity for every leaderboard card.
            ShowDiscordAction(entry.DiscordId, entry.DisplayName);
            SetOnline(entry.IsOnline, entry.IsOnline ? "Online" : "Offline"); // WPF's literals
            TxtProfileViewerLevel.Text = entry.Level.ToString();
            TxtProfileViewerRank.Text = TrainerCardText.Rank(entry.Rank);
            TxtProfileViewerXp.Text = entry.XpDisplay;
            TxtProfileViewerBubbles.Text = entry.BubblesPoppedDisplay;
            TxtProfileViewerVideos.Text = TrainerCardText.Video(entry.VideoMinutes);
            TxtProfileViewerGifs.Text = entry.GifsSpawnedDisplay;
            TxtProfileViewerLockCards.Text = entry.LockCardsCompleted.ToString();
            TxtProfileViewerAchievements.Text = entry.AchievementsDisplay;
            ShowAchievements(null, $"{entry.AchievementsCount} achievements unlocked");
            // entry.Xp is lifetime; the meter wants progress inside the level.
            Host?.SetProfileViewingSelf(isOwn);
            // WPF Browser.cs:2237: the picture rides on the lookup below, so the empty slot is Pending (#847).
            Host?.LoadProfilePicture(null, pending: !string.IsNullOrEmpty(entry.DisplayName) && !s.OfflineMode);
            // WPF Browser.cs:2290: the board row carries no cosmetics - yours from settings, theirs stripped until the lookup.
            if (isOwn) Host?.ApplyOwnProfileWardrobe();
            else Host?.ApplyViewedProfileWardrobe(null);
            SetXpMeter(entry.Level, XpCurve.GetCurrentLevelXP(entry.Level, entry.Xp, s.DescentEpoch));
            Host?.UpdateProfileShowcase(entry.AchievementsCount, FreeTotal(),
                isOwn ? App.Achievements?.Progress?.UnlockedAchievements : null);
            if (!string.IsNullOrEmpty(entry.DisplayName) && !s.OfflineMode) _ = RefreshProfileViewerAsync(entry.DisplayName);
        }

        /// <summary>WPF RefreshProfileViewerAsync: GET /user/lookup, drawn only while the same user is still on screen.</summary>
        private async Task RefreshProfileViewerAsync(string name)
        {
            var req = _cardRequest;
            UserLookupResult? lookup = null;
            try { lookup = await LeaderboardTabView.NewClient().LookupUserAsync(name); }
            catch (Exception ex) { Log.Warning(ex, "Failed to refresh profile viewer for {Name}", name); }
            // A logout or a newer card request since the lookup started owns the card now.
            if (req != _cardRequest || TxtProfileViewerName.Text != name) return;
            // WPF ResolveProfilePictureUnavailable: a failed lookup must not leave the slot Pending forever.
            if (lookup == null) { Host?.ResolveProfilePictureUnavailable(); return; }
            SetOnline(lookup.IsOnline, lookup.IsOnline ? "Online" : "Offline");
            // WPF Browser.cs:2546-2550, 2589-2594: "this card is me" reads the whole own-name chain.
            var own = OwnDisplayName() is { Length: > 0 } me && string.Equals(name, me, StringComparison.OrdinalIgnoreCase);
            // WPF Browser.cs:2504: the server's picture, else your own Discord one on your own card.
            Host?.LoadProfilePicture(!string.IsNullOrEmpty(lookup.AvatarUrl) ? lookup.AvatarUrl : own ? OwnPictureUrl() : null);
            if (own)
            {
                ApplyIdentityBadges(AccountSeed.Discord?.IsStaff == true, AccountSeed.Discord?.StaffRole, CoreAccount.IsWhitelisted);
                Host?.ApplyOwnProfileWardrobe();
            }
            else
            {
                ApplyIdentityBadges(lookup.IsStaff, lookup.StaffRole, lookup.IsWhitelisted);
                Host?.ApplyViewedProfileWardrobe(lookup.Cosmetics);   // WPF Browser.cs:2437
            }
            if (lookup.Achievements is { Count: > 0 }) ShowAchievements(lookup.Achievements, "");
            else if (lookup.AchievementsCount > 0) ShowAchievements(null, $"{lookup.AchievementsCount} achievements unlocked");
        }

        private static string? OwnPictureUrl() =>
            CoreSettings.Current.ShareProfilePicture && Platform.AccountSeed.Discord?.IsAuthenticated == true
                ? Platform.AccountSeed.Discord.GetAvatarUrl(256) : null;

        private void ShowCard(bool og)
        {
            ProfileCardWrapper.IsVisible = true;
            NoProfileSelected.IsVisible = false;
            OgBorderContainer.IsVisible = og;
            OgBannerBadge.IsVisible = og;
        }

        private void SetOnline(bool online, string text)
        {
            var brush = SolidColorBrush.Parse(online ? "#43B581" : "#747F8D");
            TxtProfileViewerOnline.Text = text;
            TxtProfileViewerOnline.Foreground = brush;
            ProfileHeroAvatar.PresenceDot.Fill = brush;
        }

        /// <summary>WPF ApplyProfileIdentityBadges: the staff pill's border encodes the role.</summary>
        private void ApplyIdentityBadges(bool isStaff, string? staffRole, bool isWhitelisted)
        {
            StaffBadge.IsVisible = isStaff || !string.IsNullOrEmpty(staffRole);
            if (StaffBadge.IsVisible)
            {
                var (from, to, text) = (staffRole ?? "admin") switch
                {
                    "owner" => ("#8A2BE2", "#C77DFF", "#D9B8FF"),
                    "support" => ("#2F86FF", "#6FC3FF", "#B8D9FF"),
                    _ => ("#DC143C", "#FF6B85", "#FFB3C2"),
                };
                StaffBadge.BorderBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse(from), 0), new GradientStop(Color.Parse(to), 1) },
                };
                StaffBadgeLabel.Foreground = SolidColorBrush.Parse(text);
            }
            WhitelistBadge.IsVisible = isWhitelisted;
        }

        // Keep the folded gallery as data. ItemsControl creates containers even while its
        // ancestor expander is closed; assigning ItemsSource on first show paid for every unlock.
        private string[]? _achievementIds;
        private string _achievementEmptyText = "";
        private bool _achievementsDirty;

        internal void ShowAchievements(IEnumerable<string>? ids, string emptyText)
        {
            _achievementIds = ids?.ToArray();
            _achievementEmptyText = emptyText;
            TxtNoAchievements.Text = emptyText;
            _achievementsDirty = true;
            if (ProfileAllAchievementsExpander.IsExpanded) PopulateAchievements();
            else ProfileAchievementGrid.ItemsSource = null; // do not retain a previous user's gallery
        }

        private void PopulateAchievements()
        {
            if (!_achievementsDirty) return;
            _achievementsDirty = false;
            var tiles = _achievementIds?.Select(id => id != null && Achievement.All.TryGetValue(id, out var a) ? a : null)
                .OfType<Achievement>()
                .Select(a => new ProfileAchievementTile(a.Id, CoreMods.MakeModAware(a.Name), ModArt.TryLoad("achievements/" + a.ImageName, 128, downscaleOnly: true)))
                .Where(tile => tile.Image != null).ToList();
            var any = tiles is { Count: > 0 };
            ProfileAchievementGrid.ItemsSource = any ? tiles : null;
            TxtNoAchievements.Text = _achievementEmptyText;
            TxtNoAchievements.IsVisible = !any;
        }

        /// <summary>Free achievements only, so the patron set never folds into the count (WPF DisplayOwnProfile).</summary>
        private static int FreeTotal() => App.Achievements?.GetTotalCount(exclusive: false)
            ?? Achievement.All.Values.Count(a => !a.IsExclusive && !a.IsHidden && !(a.IsPremiumFeature && !CoreEntitlement.HasPremium));

        /// <summary>WPF MainWindow.ProfileCard.cs UpdateProfileXpMeter, minus the descent-bonus suffix (receipt not ported).</summary>
        private void SetXpMeter(int level, double levelXp)
        {
            var needed = XpCurve.GetXPForLevel(Math.Max(1, level), CoreSettings.Current.DescentEpoch);
            var have = Math.Max(0, levelXp);
            if (needed > 0 && have > needed) have = needed;
            var fraction = needed > 0 ? have / needed : 0;
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) fraction = 0;
            SetMeter("ProfileXpBar", Math.Clamp(fraction, 0, 1));
            // WPF UpdateProfileXpMeter: the migration bonus rides the readout, own card only (same kind as the chip).
            var kind = Host?.OwnDescentReceiptKind() ?? ConditioningControlPanel.Services.Descent.DescentReceiptKind.None;
            var bonus = ConditioningControlPanel.Services.Descent.DescentCycleXp.XpBonusFor(CoreSettings.Current);
            TxtProfileXpProgress.Text = ConditioningControlPanel.Services.Descent.DescentReceipt.ShowsXpMultiplier(kind, bonus)
                ? Loc.GetF("profile_xp_progress_boosted", $"{have:N0}", $"{needed:N0}", ConditioningControlPanel.Services.Descent.DescentReceipt.BonusPercentText(bonus))
                : Loc.GetF("profile_xp_progress", $"{have:N0}", $"{needed:N0}");
        }

        private void SetMeter(string gridName, double fraction)
        {
            var grid = Find<Grid>(gridName);
            grid.ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
            grid.ColumnDefinitions[1].Width = new GridLength(1 - fraction, GridUnitType.Star);
        }

        private T Find<T>(string name) where T : Control => this.FindControl<T>(name)!;

        // ------------------------------------------------------------------
        // Handlers — every one forwards to MainWindow on WPF, and to Host here.
        // ------------------------------------------------------------------

        private void BtnChangeDisplayName_Click(object? sender, RoutedEventArgs e) => _ = Host?.ChangeDisplayNameAsync();

        /// <summary>WPF forwards to MainWindow.Browser.cs:ClearProfileViewer; a search still in flight is dropped.</summary>
        private void BtnClearProfile_Click(object? sender, RoutedEventArgs e)
        {
            Host?.BtnClearProfile_Click(sender, e);
        }

        private void BtnDeleteProfile_Click(object? sender, RoutedEventArgs e) => _ = Host?.DeleteProfileAsync();

        /// <summary>WPF Browser.cs:1934-1942 / 2215-2223: rename and delete show on your own card only, and only
        /// with a unified id to act on.</summary>
        private void ShowOwnActions(bool own, LeaderboardRow? entry = null)
        {
            _viewingOwn = own;
            _profileEntry = entry;
            ShowDiscordAction(null, null);
            RefreshPrivacyActions();
            var show = own && !string.IsNullOrEmpty(CoreSettings.Current.UnifiedId);
            BtnChangeDisplayName.IsVisible = show;
            BtnDeleteProfile.IsVisible = show;
        }
        private async void BtnProfileDiscord_Click(object? sender, RoutedEventArgs e) => await OpenProfileDiscordAsync();

        // WPF MainWindow.Browser.cs:1709,1735: failed launch copies the id, then restores the label after 1500 ms.
        internal async Task OpenProfileDiscordAsync()
        {
            if (BtnProfileDiscord.Tag is not string { Length: > 0 } id) return;
            try
            {
                if (await OpenDiscordProfile($"https://discord.com/users/{id}")) return;
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to open Discord profile"); }
            try
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(id);
                var original = TxtProfileDiscordId.Text;
                TxtProfileDiscordId.Text = Loc.Get("label_id_copied");
                await CopyFeedbackDelay(TimeSpan.FromMilliseconds(1500));
                // A different card or a consent repaint must keep its own label.
                if (Equals(BtnProfileDiscord.Tag, id) && TxtProfileDiscordId.Text == Loc.Get("label_id_copied"))
                    TxtProfileDiscordId.Text = original;
            }
            catch (Exception ex) { Log.Debug(ex, "Discord id clipboard fallback failed"); }
        }

        internal Func<string, Task<bool>> OpenDiscordProfile = url => Platform.ExternalOpener.OpenAsync(null, url);
        internal Func<TimeSpan, Task> CopyFeedbackDelay = Task.Delay;
        private bool _viewingOwn;
        private LeaderboardRow? _profileEntry;

        // WPF MainWindow.Browser.cs:1552,2041 and MainWindow.Patreon.cs:935.
        internal void RefreshPrivacyActions()
        {
            ProfileLinkNotice.IsVisible = !CoreSettings.Current.HasLinkedDiscord;
            // WPF MainWindow.ProfileCard.cs:86-96 RefreshProfileLinkDiscord.
            BtnProfileLinkDiscord.IsVisible = _viewingOwn && CoreAccount.IsLoggedIn && Platform.AccountSeed.Discord?.IsAuthenticated != true;
            if (_viewingOwn)
                ShowDiscordAction(CoreSettings.Current.AllowDiscordDm
                    ? (_profileEntry != null ? _profileEntry.DiscordId : Platform.AccountSeed.Discord?.UserId) : null,
                    // WPF Browser.cs:2086-2087: your unified name, else Discord's custom name, else the raw Discord id.
                    _profileEntry != null ? _profileEntry.DisplayName
                        : CoreSettings.Current.UserDisplayName ?? Platform.AccountSeed.Discord?.CustomDisplayName
                          ?? Platform.AccountSeed.Discord?.UserId);
        }

        private void ShowDiscordAction(string? id, string? label)
        {
            BtnProfileDiscord.IsVisible = !string.IsNullOrEmpty(id);
            BtnProfileDiscord.Tag = id;
            // WPF MainWindow.Browser.cs:2268: a card without a display name says "Message on Discord", never the raw id.
            TxtProfileDiscordId.Text = string.IsNullOrEmpty(label) ? ConditioningControlPanel.Localization.Loc.Get("label_message_on_discord") : label;
        }

        private void BtnProfileSearch_Click(object? sender, RoutedEventArgs e) => _ = SearchAsync(TxtProfileSearch.Text);
        private void BtnViewMyProfile_Click(object? sender, RoutedEventArgs e) => _ = ViewMyProfileAsync();

        /// <summary>The link-notice button reuses the Privacy panel's login/link flow verbatim on
        /// WPF — that handler drives BtnDiscordTabLogin on the long-lived panel instance.</summary>
        private async void BtnDiscordTabLogin_Click(object? sender, RoutedEventArgs e)
        {
            // The panel's DiscordActionFinished repaints the tab afterwards (WPF Browser.cs:1545 UpdateDiscordTabUI).
            await PrivacyPanel.LoginAsync(Host);
        }

        /// <summary>Opens the relocated sharing controls, exactly as the WPF handler does
        /// (<c>mw.OpenProfilePrivacyDialog()</c>). The dialog borrows <see cref="PrivacyPanel"/>,
        /// so the toggles inside it are the very controls the shell keeps writing to.</summary>
        private void BtnProfilePrivacy_Click(object? sender, RoutedEventArgs e) =>
            Host?.OpenProfilePrivacyDialog();

        /// <summary>WPF: <c>mw.OpenProfileCustomizeDialog()</c> (MainShellWindow.ProfileWardrobe.cs).</summary>
        private void BtnProfileCustomize_Click(object? sender, RoutedEventArgs e) =>
            Host?.OpenProfileCustomizeDialog();

        private async void BtnProfileShare_Click(object? sender, RoutedEventArgs e)
        {
            if (Host is not { } shell || !CoreAccount.IsLoggedIn) return;
            try
            {
                var account = CoreSettings.Current;
                var stage = App.Descent?.Current;
                var export = new Dialogs.ProfileCardExport(Windows.MainShellWindow.SanitizeOwnWardrobe(account.ProfileCosmetics),
                    CoreAccount.DisplayName ?? account.UserDisplayName ?? "", account.PlayerLevel.ToString(),
                    stage?.Stage?.BankedDays ?? stage?.DevotionDays ?? -1);
                if (await export.ShowDialogSafe<bool>(shell)) shell.OpenPublicProfilePage();
            }
            catch (Exception ex) { Log.Warning(ex, "Unable to open profile card export"); }
        }

        private void TxtProfileSearch_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) _ = SearchAsync(TxtProfileSearch.Text);
        }

        /// <summary>The Trainer Card's spiral plate. Opens the Spiral Room, the same door
        /// the nav rail's miniature uses (MainWindow.ProfileSpiral.cs).</summary>
        private void ProfileSpiralPlate_Click(object? sender, PointerReleasedEventArgs e)
        {
            // WPF DiscordTabView.xaml:763 uses MouseLeftButtonUp.
            if (e.InitialPressMouseButton == MouseButton.Left)
                (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.OpenSpiralMapFromProfile();
        }

        /// <summary>Left-click on a badge pins or unpins it (own card only). The tile is reached
        /// through the sender's DataContext exactly as the WPF handler reads it.</summary>
        private void ProfileAchievementTile_Click(object? sender, PointerReleasedEventArgs e)
        {
            // WPF MouseLeftButtonUp (DiscordTabView.xaml:981/1048): right and middle clicks do nothing.
            if (e is { InitialPressMouseButton: not MouseButton.Left }) return;
            if (sender is Control { DataContext: ProfileAchievementTile tile }) Host?.ToggleOwnAchievementPin(tile.Id);
        }
    }

    /// <summary>
    /// The Showcase's item model, ported from <c>MainWindow.ProfileCard.cs:ProfileAchievementTile</c>
    /// (internal to the WPF head, so it cannot be referenced from here). Same three members, so the
    /// two DataTemplates bind by the same names.
    /// </summary>
    public sealed class ProfileAchievementTile
    {
        public ProfileAchievementTile(string id, string name, IImage? image = null)
        {
            Id = id;
            Name = name;
            Image = image;
        }

        public string Id { get; }
        public string Name { get; }
        public IImage? Image { get; }
    }
}
