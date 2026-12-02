using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel
{
    /// <summary>
    /// Phase 2 of the Profile redesign ("Own It"): paints an equipped loadout onto the Trainer
    /// Card and opens the Customize dialog.
    ///
    /// One rule runs through all of it — a cosmetic can never cost someone their card. Every
    /// unknown id, missing asset and null service falls back to the Phase 1 look instead of
    /// throwing, and every apply is total: it always writes BOTH the "on" and the "off" state, so
    /// switching from a decorated profile to a bare one leaves nothing of the previous card behind.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The hero border at rest, i.e. no accent equipped (matches DiscordTabView.xaml).</summary>
        private static readonly Color DefaultHeroBorderColor =
            (Color)ColorConverter.ConvertFromString("#FF69B4");

        // ============================== apply ==============================

        /// <summary>
        /// Paints the viewer's own loadout, straight from settings. Used by every own-card render
        /// path so the card looks the same whether it arrived via My Profile, the me-first open or
        /// a search that happened to land on yourself.
        /// </summary>
        internal void ApplyOwnProfileCosmetics()
        {
            try
            {
                // The own frame and picture come through the one seam: the DEBUG shop preview shows its own there.
                ApplyProfileCosmetics(OwnProfileLook.Overlay(CosmeticsCatalog.SanitizeOwn(App.Settings?.Current?.ProfileCosmetics)));
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyOwnProfileCosmetics: {E}", ex.Message); }
        }

        /// <summary>
        /// Paints someone else's loadout as it arrived from /user/lookup. Their unlock list is not
        /// knowable, so pins/titles are validated against the achievement catalogue only.
        /// </summary>
        internal void ApplyViewedProfileCosmetics(ProfileCosmetics? cosmetics)
        {
            try
            {
                ApplyProfileCosmetics(CosmeticsCatalog.SanitizeViewed(cosmetics));
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyViewedProfileCosmetics: {E}", ex.Message); }
        }

        /// <summary>
        /// The single render path. <paramref name="cosmetics"/> must already be sanitized; pass an
        /// empty object (never null) to strip the card back to its Phase 1 look.
        /// </summary>
        private void ApplyProfileCosmetics(ProfileCosmetics cosmetics)
        {
            if (DiscordTab == null) return;

            ApplyProfileBanner(cosmetics.BannerId);
            ApplyProfileAvatarPreset(cosmetics.AvatarId);
            ApplyProfileAccent(cosmetics.Accent);
            ApplyProfileTitle(cosmetics.TitleId);
            ApplyProfilePins(cosmetics.PinnedAchievements);
            // Phase 3: the worn decoration and the two card charms (MainWindow.ProfileWardrobe),
            // with the wearer's saved editor transforms.
            ApplyProfileWardrobe(cosmetics);
        }

        /// <summary>
        /// The preset image THIS method last put into the avatar bubble. Lets a later apply tell
        /// "slot holds our preset" apart from "slot holds a real Discord picture" - a real picture
        /// always wins and is never overwritten or cleared from here. Cleared by
        /// <see cref="SetProfilePictureLoad"/>, because every load-path write to the bubble
        /// replaces whatever was in the slot and so ends any claim we had on it.
        /// </summary>
        private ImageSource? _appliedPresetAvatar;

        /// <summary>
        /// Where the real profile picture stands for the card currently on screen. Set by the load
        /// paths in MainWindow.Browser.cs; read only by <see cref="ApplyProfileAvatarPreset"/>.
        /// </summary>
        private ProfilePictureLoad _profilePictureLoad = ProfilePictureLoad.None;

        /// <summary>
        /// Records what the profile-picture load path just wrote into the avatar bubble. Call it
        /// immediately AFTER writing <c>ProfileViewerAvatar.ImageSource</c>, never before - the two
        /// are one update, and the preset avatar reads them together.
        /// </summary>
        internal void SetProfilePictureLoad(ProfilePictureLoad load)
        {
            // The load path owns the slot the moment it writes it, so any preset we had painted
            // there is gone. Dropping the claim here is what lets a picture that lands late beat a
            // preset that was applied while the slot looked empty (#847).
            _appliedPresetAvatar = null;
            _profilePictureLoad = load;
        }

        /// <summary>
        /// Preset avatar for the bubble (resolution order: shared Discord picture, then preset,
        /// then blank circle). The picture and the preset share ONE slot, and the contract is
        /// tri-state, not "is it null":
        ///
        /// <list type="bullet">
        /// <item>the slot holds our own previous preset - ours to swap or clear;</item>
        /// <item>the slot holds anything else - a real picture, left alone;</item>
        /// <item>the slot is empty - ours ONLY when the picture load has definitively finished
        /// with nothing (no avatar, sharing off, lookup failed). While the load is
        /// <see cref="ProfilePictureLoad.Pending"/> the empty circle belongs to it.</item>
        /// </list>
        ///
        /// The last clause is bug #847: DisplayProfileEntry empties the bubble and starts an async
        /// /user/lookup, then applies cosmetics synchronously - so on that path "empty" means "not
        /// here yet", and a null check alone painted a preset bust over everyone's Discord avatar.
        /// </summary>
        /// <summary>The picture the own profile card shows now (the account's picture or a preset), for a surface
        /// that frames the player's own face, such as the Year One card. Null when there is none.</summary>
        internal System.Windows.Media.ImageSource? OwnAvatarImage
        {
            get { try { return DiscordTab?.ProfileViewerAvatar?.ImageSource; } catch { return null; } }
        }

        private void ApplyProfileAvatarPreset(string? avatarId)
        {
            try
            {
                var bubble = DiscordTab?.ProfileViewerAvatar;
                if (bubble == null) return;

                var current = bubble.ImageSource;
                var slotHoldsOurPreset = _appliedPresetAvatar != null &&
                                         ReferenceEquals(current, _appliedPresetAvatar);
                if (!ProfileAvatarSlot.PresetMayClaim(slotHoldsOurPreset, current != null, _profilePictureLoad))
                    return;

                var art = CosmeticsCatalog.GetAvatarImage(avatarId);
                bubble.ImageSource = art;
                _appliedPresetAvatar = art;
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyProfileAvatarPreset: {E}", ex.Message); }
        }

        /// <summary>
        /// Banner art behind the hero. A null id or an asset that failed to load clears the layer,
        /// revealing the gradient Border the layout keeps painted underneath — so "no banner" and
        /// "broken banner" look identical and neither looks broken.
        ///
        /// Painted as an <see cref="ImageBrush"/> on a Border rather than assigned to an Image:
        /// the hero lives in a StackPanel inside a ScrollViewer, where an unconstrained
        /// UniformToFill Image reports its own aspect as DesiredSize and drives the card height
        /// (most of the banners shipped before this pool stretched the card past a full screen).
        /// A brush paints into the arranged bounds and contributes nothing to measure.
        ///
        /// The vertical alignment is Top, not Center, and the art is authored for it: the twelve
        /// scenes are 2400x620 with every subject in the upper portion and the bottom of the frame
        /// left as plain floor and falloff. The band is always shorter than 620 scales to, so
        /// UniformToFill crops - and Top means it only ever crops the deliberately empty bottom,
        /// never the subject. Flipping this back to Center silently cuts the top off all twelve.
        /// </summary>
        private void ApplyProfileBanner(string? bannerId)
        {
            try
            {
                var layer = DiscordTab?.ProfileHeroBanner;
                if (layer == null) return;

                var art = CosmeticsCatalog.GetBannerImage(bannerId);
                if (art == null)
                {
                    layer.Background = null;
                    return;
                }

                var brush = new ImageBrush(art)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    // Top-anchored: banner art tends to put its subject in the upper
                    // half, and a center crop on the wide hero band cut it off. The
                    // 2400x620 plates are composed against this anchor - their bottom
                    // third is deliberately plain falloff - so flipping it back to
                    // Center would crop every one of them at both ends.
                    AlignmentY = AlignmentY.Top
                };
                if (brush.CanFreeze) brush.Freeze();
                layer.Background = brush;
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyProfileBanner: {E}", ex.Message); }
        }

        /// <summary>
        /// Tints the hero border/glow and the three shelf column headers. The OG ring is NOT
        /// touched: it sits behind the card in its own container and stays earned-only gold.
        /// </summary>
        private void ApplyProfileAccent(string? accent)
        {
            try
            {
                if (DiscordTab == null) return;

                var hasAccent = CosmeticsCatalog.TryGetAccentColor(accent, out var color);
                var accentColor = hasAccent ? color : DefaultHeroBorderColor;

                if (DiscordTab.ProfileHeroCard != null)
                {
                    var border = new SolidColorBrush(Color.FromArgb(0x99, accentColor.R, accentColor.G, accentColor.B));
                    if (border.CanFreeze) border.Freeze();
                    DiscordTab.ProfileHeroCard.BorderBrush = border;

                    // Glow only when something is actually equipped — the default card is flat.
                    DiscordTab.ProfileHeroCard.Effect = hasAccent
                        ? new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = accentColor,
                            BlurRadius = 22,
                            ShadowDepth = 0,
                            Opacity = 0.5
                        }
                        : null;
                }

                var headerBrush = new SolidColorBrush(hasAccent ? accentColor : Colors.White);
                if (headerBrush.CanFreeze) headerBrush.Freeze();
                foreach (var header in new[]
                         {
                             DiscordTab.TxtProfileRecordHeader,
                             DiscordTab.TxtProfileShowcaseHeader,
                             DiscordTab.TxtProfileCommunityHeader
                         })
                {
                    if (header != null) header.Foreground = headerBrush;
                }
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyProfileAccent: {E}", ex.Message); }
        }

        /// <summary>
        /// The gold line under the badges. Titles reuse the achievement's existing localized name
        /// (<c>achievement_&lt;id&gt;_name</c>), so no title needs a language-file key of its own.
        /// </summary>
        private void ApplyProfileTitle(string? titleId)
        {
            try
            {
                var block = DiscordTab?.TxtProfileEquippedTitle;
                if (block == null) return;

                var name = ResolveAchievementTitle(titleId);
                if (string.IsNullOrEmpty(name))
                {
                    block.Text = string.Empty;
                    block.Visibility = Visibility.Collapsed;
                    return;
                }

                block.Text = name;
                block.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyProfileTitle: {E}", ex.Message); }
        }

        /// <summary>
        /// An achievement id rendered as a wearable title, or null when the id is unknown.
        /// Falls back to the achievement's built-in English name if its localization key is
        /// missing (LocalizationManager echoes the key back in that case, which would put a raw
        /// <c>achievement_x_name</c> on someone's profile).
        /// </summary>
        internal static string? ResolveAchievementTitle(string? achievementId)
        {
            if (string.IsNullOrWhiteSpace(achievementId)) return null;
            if (!Achievement.All.TryGetValue(achievementId!, out var achievement)) return null;

            var localized = achievement.LocalizedName;
            var name = string.IsNullOrWhiteSpace(localized) || localized == $"achievement_{achievement.Id}_name"
                ? achievement.Name
                : localized;

            return App.Mods?.MakeModAware(name) ?? name;
        }

        /// <summary>
        /// Fills the Showcase's four featured slots. The empty ☆ plates step aside as soon as
        /// anything is pinned and come back when the last pin is removed — that toggle lives here
        /// as well as in UpdateProfileShowcase because the two run in either order depending on
        /// which render path got there first.
        /// </summary>
        private void ApplyProfilePins(List<string> pinnedIds)
        {
            try
            {
                var showcase = DiscordTab?.ProfilePinnedShowcase;
                if (showcase == null) return;

                var items = new List<object>();
                foreach (var id in pinnedIds ?? new List<string>())
                {
                    if (!Achievement.All.TryGetValue(id, out var achievement)) continue;
                    var image = LoadAchievementImage(achievement.ImageName);
                    if (image == null) continue;   // art missing => the slot simply is not shown
                    items.Add(new ProfileAchievementTile
                    {
                        Id = id,
                        Name = ResolveAchievementTitle(id) ?? achievement.Name,
                        Image = image
                    });
                }

                showcase.ItemsSource = items.Count > 0 ? items : null;

                if (DiscordTab?.ProfilePinnedPlaceholders != null)
                {
                    // Self-gated: the plates read "Pin your four proudest unlocks here from
                    // Customize", which is nonsense over a stranger's card — and DisplayProfileEntry
                    // renders every searched profile with an empty loadout first, before the
                    // /user/lookup round-trip lands, so an ungated row would flash on every search.
                    DiscordTab.ProfilePinnedPlaceholders.Visibility =
                        PinPlaceholderVisibility(items.Count > 0);
                }
            }
            catch (Exception ex) { App.Logger?.Debug("ApplyProfilePins: {E}", ex.Message); }
        }

        /// <summary>
        /// Re-resolves the Showcase's featured tiles through <see cref="ModResourceResolver"/> after
        /// a mod switch. Called by the sweep in MainWindow.UiUpdates.cs.
        ///
        /// <para>It re-derives the pinned ids from the tiles that are ALREADY on the shelf rather
        /// than re-reading your own loadout, because the card on screen is not always yours: a
        /// searched profile renders someone else's pins, and repainting those from settings would
        /// quietly show them your loadout. Re-running <see cref="ApplyProfilePins"/> with the ids it
        /// last rendered repaints art and mod-aware titles for whichever card is up, and is a no-op
        /// on an empty shelf.</para>
        /// </summary>
        internal void RefreshShowcasePinArt()
        {
            try
            {
                if (DiscordTab?.ProfilePinnedShowcase?.ItemsSource is not System.Collections.IEnumerable source)
                    return;

                var ids = source.OfType<ProfileAchievementTile>().Select(t => t.Id).ToList();
                if (ids.Count == 0) return;

                ApplyProfilePins(ids);
            }
            catch (Exception ex) { App.Logger?.Debug("RefreshShowcasePinArt: {E}", ex.Message); }
        }

        // ============================== customize dialog ==============================

        /// <summary>
        /// Opens the customization kit. Only ever edits YOUR loadout — the button lives on the
        /// hero, so a searched profile can be on screen; the dialog therefore always reads and
        /// writes settings, then repaints your own card and pushes the change.
        /// </summary>
        internal void OpenProfileCustomizeDialog()
        {
            try
            {
                var real = CosmeticsCatalog.SanitizeOwn(App.Settings?.Current?.ProfileCosmetics);
                // The dialog shows the frame and picture the own surfaces wear (the preview's, in the DEBUG shop preview).
                var current = OwnProfileLook.Overlay(real);
                var unlocked = App.Achievements?.Progress?.UnlockedAchievements;

                // The wardrobe editor's stage shows your avatar - but only when YOUR card is on
                // screen; a searched profile's picture is not yours to arrange hats on.
                var avatar = _profileViewingSelf ? DiscordTab?.ProfileViewerAvatar?.ImageSource : null;

                // The wardrobe stage mocks the card at ITS aspect ratio: charm placement is stored
                // as a fraction of card width/height, so a preview drawn at any other shape shows a
                // composition no viewer will ever see. Zero (card never arranged) is handled by
                // WardrobeStageGeometry.
                var card = DiscordTab?.ProfileHeroCard;

                var dialog = new ProfileCustomizeDialog(
                    current, unlocked, avatar, card?.ActualWidth ?? 0, card?.ActualHeight ?? 0)
                { Owner = this };
                if (dialog.ShowDialog() != true) return;

                var result = dialog.Result;
                // Preview: frame and picture go to the preview file only; the account keeps its own two.
                if (OwnProfileLook.SaveToPreview(result.FrameId, result.AvatarId))
                {
                    result = result.Clone();
                    result.FrameId = real.FrameId;
                    result.AvatarId = real.AvatarId;
                }
                PersistOwnCosmetics(CosmeticsCatalog.SanitizeOwn(result));
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "OpenProfileCustomizeDialog failed");
            }
        }

        /// <summary>
        /// The Prize Counter's Wear on an owned profile frame or avatar: the Customize dialog's own save
        /// (sanitized against the grants, settings first, then the cosmetics push), with one slot changed.
        /// False when the id is not a shop frame/avatar or the sanitize refused it (not owned).
        /// </summary>
        internal bool WearProfileItemFromCounter(string itemId)
        {
            var item = ShopCosmetics.Find(itemId);
            if (item == null || (!item.IsFrame && !item.IsAvatar)) return false;
            var next = (App.Settings?.Current?.ProfileCosmetics ?? new ProfileCosmetics()).Clone();
            if (item.IsFrame) next.FrameId = item.Id; else next.AvatarId = item.Id;
            var clean = CosmeticsCatalog.SanitizeOwn(next);
            if ((item.IsFrame ? clean.FrameId : clean.AvatarId) != item.Id) return false;
            PersistOwnCosmetics(clean);
            return true;
        }

        /// <summary>
        /// The single "this is my loadout now" path: saves to settings, repaints the card and
        /// pushes the change. Used by the Customize dialog and by the Showcase's click-to-pin.
        /// <paramref name="chosen"/> must already be sanitized.
        /// </summary>
        private void PersistOwnCosmetics(ProfileCosmetics chosen)
        {
            // Sanitized like chosen, so a slot the grants strip is not read as the player clearing it.
            var slotsBefore = ProfileSlots.Of(CosmeticsCatalog.SanitizeOwn(App.Settings?.Current?.ProfileCosmetics));
            if (App.Settings?.Current != null)
            {
                App.Settings.Current.ProfileCosmetics = chosen;
                App.Settings.Save();
            }

            // Frame and avatar live in /v2/equip: local first, PUT behind, fail soft.
            ProfileEquipSync.Saved(slotsBefore, chosen);

            App.Logger?.Information(
                "Profile cosmetics saved: banner={Banner}, accent={Accent}, title={Title}, pins={Pins}, deco={Deco}, charms={Charms}",
                chosen.BannerId ?? "none", chosen.Accent ?? "none", chosen.TitleId ?? "none",
                chosen.PinnedAchievements.Count, chosen.AvatarDeco ?? "none", chosen.Charms.Count);

            // Repaint immediately; the card on screen is the point.
            ApplyOwnProfileCosmetics();
            // ...and every other own surface (account chip, friends chip and drawer).
            OwnProfileLook.Raise();

            // An empty loadout normally rides as null ("no change") so a fresh machine cannot
            // wipe the account before it has read it — but an explicit save of an empty loadout
            // IS the unequip-everything gesture, so flag this one push as an explicit clear.
            if (chosen.IsEmpty && App.ProfileSync != null) App.ProfileSync.PendingCosmeticsClear = true;

            // And push it, so other people see it. Fire-and-forget: a failed sync is not worth
            // blocking the UI over — the next periodic sync carries the same payload.
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    if (App.ProfileSync != null) await App.ProfileSync.SyncProfileAsync();
                }
                catch (Exception ex) { App.Logger?.Debug("Cosmetics sync push failed: {E}", ex.Message); }
            });
        }

        // ============================== frame and avatar from other platforms ==============================

        /// <summary>
        /// Reads the equip copy once per account per launch, after the profile has landed: the sync before
        /// that has made a plain legacy loadout equal to the server, so a difference is a real pick elsewhere.
        /// </summary>
        private void InitializeProfileEquip()
        {
            ProfileEquipSync.Adopted += OnProfileEquipAdopted;
            OwnProfileLook.Changed += OnOwnLookChanged;
            if (App.ProfileSync != null) App.ProfileSync.ProfileLoaded += OnProfileEquipProfileLoaded;
            Closed += (_, _) =>
            {
                ProfileEquipSync.Adopted -= OnProfileEquipAdopted;
                OwnProfileLook.Changed -= OnOwnLookChanged;
                if (App.ProfileSync != null) App.ProfileSync.ProfileLoaded -= OnProfileEquipProfileLoaded;
            };
            // A launcher-first boot can load the profile before this window exists.
            if (App.ProfileSync?.HasLoadedProfile == true) OnProfileEquipProfileLoaded(this, EventArgs.Empty);
        }

        private void OnProfileEquipProfileLoaded(object? sender, EventArgs e)
            => Dispatcher.BeginInvoke(new Action(() =>
            {
                _ = ProfileEquipSync.PullOnceAsync();
                // The screen effect looks follow the account the same way (once per account per launch).
                if (Services.Prizes.AccountLookStore.ForRelay() is { } looks) _ = looks.PullOnceAsync();
            }));

        private void OnProfileEquipAdopted() => OwnProfileLook.Raise();

        /// <summary>The Prize Counter's "See it on your profile": once the page has settled, one highlight ring round
        /// your avatar (OwnAvatarPulse: none with motion Off, softer with Gentle visuals).</summary>
        internal void PulseOwnAvatarSoon()
        {
            var plan = OwnAvatarPulse.For(App.Settings?.Current?.MotionLevel ?? MotionLevel.Full, Services.Safety.GentleVisuals.On);
            if (plan is not { } p) return;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(OwnAvatarPulse.DelayMs) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try { if (_profileViewingSelf && DiscordTab?.IsVisible == true) DiscordTab.ProfileHeroAvatar?.Pulse(p); }
                catch (Exception ex) { App.Logger?.Debug("PulseOwnAvatarSoon: {E}", ex.Message); }
            };
            timer.Start();
        }

        /// <summary>The own frame or picture changed (a counter Wear, the dialog, another device, the preview):
        /// the card when it is yours, and the account chip.</summary>
        private void OnOwnLookChanged()
        {
            try
            {
                if (_profileViewingSelf) ApplyOwnProfileCosmetics();
                RefreshProfileBubble();
            }
            catch (Exception ex) { App.Logger?.Debug("OnOwnLookChanged: {E}", ex.Message); }
        }

        // ============================== click-to-pin ==============================

        /// <summary>
        /// Left-click on a Showcase tile (a featured pin, or any achievement in the "All
        /// achievements" grid) toggles that achievement's pin - the quick path beside the
        /// Customize dialog's pin picker. Own card only: the grid is only ever populated for the
        /// viewer's own profile, and the guard makes the rule explicit anyway.
        /// </summary>
        internal void ToggleOwnAchievementPin(string? achievementId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(achievementId)) return;
                if (!_profileViewingSelf) return;

                // Only unlocked achievements are pinnable (same rule as the dialog).
                var unlocked = App.Achievements?.Progress?.UnlockedAchievements;
                if (unlocked == null || !unlocked.Contains(achievementId!)) return;

                var current = CosmeticsCatalog.SanitizeOwn(App.Settings?.Current?.ProfileCosmetics);

                if (current.PinnedAchievements.Contains(achievementId!))
                {
                    current.PinnedAchievements.Remove(achievementId!);
                }
                else
                {
                    if (current.PinnedAchievements.Count >= ProfileCosmetics.MaxPinnedAchievements)
                    {
                        FlashPinCapNotice();
                        return;
                    }
                    current.PinnedAchievements.Add(achievementId!);
                }

                PersistOwnCosmetics(current);
            }
            catch (Exception ex) { App.Logger?.Debug("ToggleOwnAchievementPin: {E}", ex.Message); }
        }

        private DispatcherTimer? _pinCapNoticeTimer;

        /// <summary>
        /// A dead click at the pin cap reads as a broken tile (same lesson as the dialog), so the
        /// unlock-summary line briefly says why before restoring itself.
        /// </summary>
        private void FlashPinCapNotice()
        {
            try
            {
                var summary = DiscordTab?.TxtProfileUnlockSummary;
                if (summary == null) return;

                _pinCapNoticeTimer?.Stop();
                var original = summary.Text;
                var originalBrush = summary.Foreground;

                summary.Text = Localization.Loc.GetF(
                    "profile_customize_pins_full", ProfileCosmetics.MaxPinnedAchievements);
                summary.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF5C7A"));

                _pinCapNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                _pinCapNoticeTimer.Tick += (_, _) =>
                {
                    _pinCapNoticeTimer?.Stop();
                    try
                    {
                        summary.Text = original;
                        summary.Foreground = originalBrush;
                    }
                    catch { /* card may have re-rendered meanwhile - its own update wins */ }
                };
                _pinCapNoticeTimer.Start();
            }
            catch (Exception ex) { App.Logger?.Debug("FlashPinCapNotice: {E}", ex.Message); }
        }
    }

    /// <summary>
    /// Where the real profile picture stands for the card on screen. The preset avatar and the
    /// picture share one slot, so "no picture" and "no picture YET" have to be distinguishable -
    /// an empty bubble on its own means neither (#847).
    /// </summary>
    internal enum ProfilePictureLoad
    {
        /// <summary>A load is in flight; the empty slot belongs to it and nothing else may take it.</summary>
        Pending,
        /// <summary>A real picture is in the slot.</summary>
        Loaded,
        /// <summary>The load finished with nothing: no avatar, sharing off, or a lookup that failed.</summary>
        None
    }

    /// <summary>
    /// The avatar slot's claim rule, kept as a pure function so it can be reasoned about (and
    /// tested) without standing a Window up. See MainWindow.ApplyProfileAvatarPreset.
    /// </summary>
    internal static class ProfileAvatarSlot
    {
        /// <summary>Whether the preset avatar may write the shared avatar slot right now.</summary>
        internal static bool PresetMayClaim(bool slotHoldsOurPreset, bool slotHasPicture, ProfilePictureLoad load)
        {
            // Already ours: swapping one preset for another, or clearing back to the blank circle.
            if (slotHoldsOurPreset) return true;
            // Someone's real picture is in there. It always wins.
            if (slotHasPicture) return false;
            // Empty - but only a load that has DEFINITIVELY come back with nothing hands it over.
            return load == ProfilePictureLoad.None;
        }
    }
}
