// PORTED from ConditioningControlPanel/MainWindow/MainWindow.ProfileWardrobe.cs (Phase 3 of the
// Profile redesign): the equipped avatar decoration and the two card charms, with the wearer's saved
// editor transforms. Art and ids are Core WardrobeCatalog (decoded by Helpers.ModArt.Wardrobe),
// geometry is Core WardrobeStageGeometry - the same call the editor stage makes.
//
// Entry points differ from WPF only in who calls them: WPF routes through ApplyProfileCosmetics,
// whose banner, accent, title and pin paint now lives in MainShellWindow.ProfileCosmetics.cs.
// The same own/viewed entry points paint those fields beside the wardrobe:
// ApplyOwnProfileWardrobe / ApplyViewedProfileWardrobe are the wardrobe slice of WPF's
// ApplyOwnProfileCosmetics / ApplyViewedProfileCosmetics, sanitized with the same sets
// CosmeticsCatalog.SanitizeOwn/SanitizeViewed pass for the wardrobe fields.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>The charm loadout currently painted, kept for re-layout on card resize.</summary>
        private List<string>? _appliedCharmIds;
        private string? _bannerForCharms;
        private Dictionary<string, CosmeticTransform>? _appliedCharmTransforms;
        private bool _charmResizeHooked;

        /// <summary>WPF CosmeticsCatalog.SanitizeOwn, wardrobe fields: registry slots + achievement gates
        /// against YOUR unlocks, plus the Core CosmeticsPool banner/avatar ids, so nothing unknown is saved or pushed.</summary>
        internal static ProfileCosmetics SanitizeOwnWardrobe(ProfileCosmetics? raw)
        {
            var progress = App.Achievements?.Progress?.UnlockedAchievements;
            var unlocked = progress != null ? new HashSet<string>(progress, StringComparer.Ordinal) : null;
            return ProfileCosmetics.Sanitize(raw, CosmeticsPool.BannerIds, new HashSet<string>(Achievement.All.Keys, StringComparer.Ordinal),
                unlocked, WardrobeCatalog.DecoIds(), WardrobeCatalog.CharmIds(), ShopCosmeticsRegistry.AllAvatarIds(), WardrobeCatalog.AchievementGates(),
                ShopCosmeticsRegistry.FrameIds(), ShopCosmeticsRegistry.Grants(), Platform.PrizeOwnership.KnownGrants());
        }

        // An own-card apply that ran before the cold DiscordTab existed is replayed when it materializes.
        private bool _ownWardrobeApplied;

        /// <summary>Your own loadout, straight from settings (WPF ApplyOwnProfileCosmetics, wardrobe half).</summary>
        internal void ApplyOwnProfileWardrobe()
        {
            _ownWardrobeApplied = true;
            try
            {
                var cosmetics = SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics);
                ApplyProfileWardrobe(cosmetics);
                ApplyProfileCosmeticsPaint(cosmetics);
            }
            catch (Exception ex) { Log.Debug("ApplyOwnProfileWardrobe: {E}", ex.Message); }
        }

        /// <summary>Someone else's loadout from /user/lookup, or null to strip the card
        /// (WPF ApplyViewedProfileCosmetics, wardrobe half).</summary>
        internal void ApplyViewedProfileWardrobe(ProfileCosmetics? cosmetics)
        {
            try
            {
                var clean = ProfileCosmetics.Sanitize(cosmetics, CosmeticsPool.BannerIds,
                    new HashSet<string>(Achievement.All.Keys, StringComparer.Ordinal), null,
                    WardrobeCatalog.DecoIds(), WardrobeCatalog.CharmIds(), ShopCosmeticsRegistry.AllAvatarIds(), null, ShopCosmeticsRegistry.FrameIds());
                ApplyProfileWardrobe(clean);
                ApplyProfileCosmeticsPaint(clean);
            }
            catch (Exception ex) { Log.Debug("ApplyViewedProfileWardrobe: {E}", ex.Message); }
        }

        /// <summary>Applies a sanitized wardrobe loadout - identical for your card and a viewed one.</summary>
        private void ApplyProfileWardrobe(ProfileCosmetics cosmetics)
        {
            // WPF MainWindow.ProfileWardrobe.cs: the frame only. The preset avatar shares the picture slot
            // and reaches it through ApplyProfileAvatarPreset alone (#847: never over a pending picture).
            if (ProfilePageIfCreated?.ProfileHeroAvatar is { } avatar) avatar.FrameId = cosmetics.FrameId;
            ApplyProfileAvatarDecoration(cosmetics.AvatarDeco, cosmetics.DecoTransform);
            _bannerForCharms = cosmetics.BannerId;
            ApplyProfileCharms(cosmetics.Charms, cosmetics.CharmTransforms);
        }

        /// <summary>
        /// The decoration worn over the hero avatar. Writing both properties on every apply is what
        /// makes taking a decoration off really take it off.
        /// </summary>
        internal void ApplyProfileAvatarDecoration(string? decorationId, CosmeticTransform? transform)
        {
            try
            {
                var avatar = ProfilePageIfCreated?.ProfileHeroAvatar;
                if (avatar == null) return;
                avatar.DecorationId = decorationId;
                avatar.DecorationTransform = transform;
            }
            catch (Exception ex) { Log.Debug("ApplyProfileAvatarDecoration: {E}", ex.Message); }
        }

        /// <summary>The two card charms. A charm whose art is missing leaves its slot empty.</summary>
        private void ApplyProfileCharms(List<string>? charmIds, Dictionary<string, CosmeticTransform>? transforms)
        {
            try
            {
                var page = ProfilePageIfCreated;
                if (page == null) return;

                _appliedCharmIds = charmIds != null ? new List<string>(charmIds) : null;
                _appliedCharmTransforms = transforms;

                if (!_charmResizeHooked)
                {
                    _charmResizeHooked = true;
                    page.ProfileHeroCard.SizeChanged += (_, _) => LayoutProfileCharms();
                }

                var slots = new[] { page.ProfileCharmSlot1, page.ProfileCharmSlot2 };
                var ids = _appliedCharmIds ?? new List<string>();
                for (var i = 0; i < slots.Length; i++)
                {
                    var slot = slots[i];
                    var id = i < ids.Count ? ids[i] : null;
                    var art = Helpers.ModArt.Wardrobe(id);
                    slot.Source = art;
                    // Registry names are plain English, not localized.
                    ToolTip.SetTip(slot, art == null ? null : WardrobeCatalog.Find(id)?.Name);
                    slot.IsVisible = art != null;
                }

                LayoutProfileCharms();
            }
            catch (Exception ex) { Log.Debug("ApplyProfileCharms: {E}", ex.Message); }
        }

        /// <summary>Places the visible charms from their normalized transforms and the card's size.</summary>
        private void LayoutProfileCharms()
        {
            try
            {
                var page = ProfilePageIfCreated;
                if (page == null) return;
                var width = page.ProfileHeroCard.Bounds.Width;
                var height = page.ProfileHeroCard.Bounds.Height;
                if (width <= 0 || height <= 0) return;

                var slots = new[] { page.ProfileCharmSlot1, page.ProfileCharmSlot2 };
                var ids = _appliedCharmIds ?? new List<string>();
                for (var i = 0; i < slots.Length; i++)
                {
                    var slot = slots[i];
                    if (!slot.IsVisible) continue;

                    var id = i < ids.Count ? ids[i] : null;
                    CosmeticTransform? t = null;
                    if (id != null) _appliedCharmTransforms?.TryGetValue(id, out t);

                    var anchor = Controls.ProfilePlate.Anchor(_bannerForCharms, id, i);
                    var (left, top, size) = WardrobeStageGeometry.CharmRect(
                        width, height, t?.X ?? anchor.X, t?.Y ?? anchor.Y, t?.Scale ?? 0.8);

                    slot.Width = size;
                    slot.Height = size;
                    Canvas.SetLeft(slot, left);
                    Canvas.SetTop(slot, top);

                    if (t != null && (t.Flip || Math.Abs(t.Rotation) > 0.05))
                    {
                        var group = new TransformGroup();
                        group.Children.Add(new ScaleTransform(t.Flip ? -1 : 1, 1));
                        group.Children.Add(new RotateTransform(t.Rotation));
                        slot.RenderTransform = group;
                    }
                    else slot.RenderTransform = null;
                }
            }
            catch (Exception ex) { Log.Debug("LayoutProfileCharms: {E}", ex.Message); }
        }

        /// <summary>
        /// WPF OpenProfileCustomizeDialog: edits YOUR loadout only, then <see cref="PersistOwnCosmetics"/>.
        /// </summary>
        internal async void OpenProfileCustomizeDialog()
        {
            try
            {
                var page = ProfilePageIfCreated;
                var current = SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics);
                // Declaration order, as WPF (Achievement.All.Values filtered by your unlocks).
                var unlockedSet = new HashSet<string>(App.Achievements?.Progress?.UnlockedAchievements ?? new(), StringComparer.Ordinal);
                var unlocked = Achievement.All.Values
                    .Where(a => unlockedSet.Contains(a.Id))
                    .Select(a => (a.Id, CoreMods.MakeModAware(a.TitleName))); // WPF ResolveAchievementTitle
                // The stage shows your avatar only while YOUR card is on screen.
                var avatar = _profileViewingSelf && _profilePictureLoad == ProfilePictureLoad.Loaded
                    ? page?.ProfileHeroAvatar.AvatarBrush.Source : null;
                var card = page?.ProfileHeroCard.Bounds;

                var session = Platform.AccountSeed.CaptureSession();
                var account = Platform.ProfileEquipSync.StudioAccount;
                // A reply can advance the revision while leaving the look unchanged,
                // or replace the legacy look without advancing it. Compare the card itself.
                var opening = Newtonsoft.Json.Linq.JObject.FromObject(current);
                bool StillCurrent() => session() && account == Platform.ProfileEquipSync.StudioAccount
                    && Newtonsoft.Json.Linq.JToken.DeepEquals(opening,
                        Newtonsoft.Json.Linq.JObject.FromObject(SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics)));
                var dialog = new ProfileCustomizeDialog(current, unlocked, avatar, card?.Width ?? 0, card?.Height ?? 0,
                    CoreAccount.DisplayName ?? CoreSettings.Current.UserDisplayName, CoreSettings.Current.PlayerLevel.ToString(),
                    ProfileStudioDraft.FileFor(CorePaths.UserData, account)) { StillCurrent = StillCurrent };
                if (!await dialog.ShowDialogSafe<bool>(this) || !StillCurrent()) return;

                PersistOwnCosmetics(SanitizeOwnWardrobe(dialog.Result));
            }
            catch (Exception ex) { Log.Error(ex, "OpenProfileCustomizeDialog failed"); }
        }

        /// <summary>WPF MainWindow.ProfileCosmetics.cs:385: apply an owned profile item from the counter.</summary>
        internal bool WearProfileItemFromCounter(string itemId)
        {
            var item = ShopCosmeticsRegistry.Find(itemId);
            if (item == null || (!item.IsFrame && !item.IsAvatar)) return false;
            var next = (CoreSettings.Current.ProfileCosmetics ?? new ProfileCosmetics()).Clone();
            if (item.IsFrame) next.FrameId = item.Id; else next.AvatarId = item.Id;
            var clean = SanitizeOwnWardrobe(next);
            if ((item.IsFrame ? clean.FrameId : clean.AvatarId) != item.Id) return false;
            PersistOwnCosmetics(clean);
            return true;
        }

        /// <summary>WPF PersistOwnCosmetics: save, repaint and push a sanitized loadout.</summary>
        internal void PersistOwnCosmetics(ProfileCosmetics chosen)
        {
            var before = SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics);
            Platform.ProfileEquipSync.SavedLook(before, chosen);
            Log.Information(
                "Profile cosmetics saved: banner={Banner}, accent={Accent}, title={Title}, pins={Pins}, deco={Deco}, charms={Charms}",
                chosen.BannerId ?? "none", chosen.Accent ?? "none", chosen.TitleId ?? "none",
                chosen.PinnedAchievements.Count, chosen.AvatarDeco ?? "none", chosen.Charms.Count);
            ApplyOwnProfileWardrobe();
            RefreshProfileBubble();   // WPF OnOwnLookChanged (MainWindow.ProfileCosmetics.cs:509-517): the account chip too
            if (Platform.AccountSeed.Sync is { } sync) _ = sync.PushCosmeticsAsync(chosen);
        }
    }
}
