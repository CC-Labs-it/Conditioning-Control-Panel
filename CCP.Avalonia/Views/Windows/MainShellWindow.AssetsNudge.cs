// PORTED from ConditioningControlPanel/MainWindow/MainWindow.AssetsNudge.cs (WPF 7.4.5).
using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// The assets nudge (2026-11-25): three small cards, each with a moving arrow on the real
    /// control. 1) the Library source bar, 2) the Folders zone (and drag and drop), 3) the Start
    /// button on Home.
    ///
    /// <para>Offered once per profile through the passive path (open on a calm screen, an Inbox
    /// row otherwise): on a fresh install when the Start here card closes, on an upgrade at launch
    /// only when the library is still empty. The flag is spent when the cards OPEN. Replay lives
    /// in Help and counts nothing. Lockdown and Strict Lock never see it.</para>
    /// </summary>
    public partial class MainShellWindow
    {
        private AssetsNudgeCard? _assetsNudgeCard;
        private bool _assetsNudgeOffered;

        /// <summary>The card on screen, if any (tests).</summary>
        internal AssetsNudgeCard? AssetsNudgeCardOpen => _assetsNudgeCard;

        /// <summary>Fresh install: called when Start here closes. Upgrade: called at launch.</summary>
        internal void OfferAssetsNudgeIfNeeded(bool freshInstall)
        {
            try
            {
                if (CoreSettings.Service == null) return;   // render / nav-check: no profile
                var s = CoreSettings.Current;
                if (!AssetsNudgePlan.ShouldOffer(s.AssetsNudgeShown, s.HasAcceptedAgeVerification, freshInstall,
                        EmiOffers.LibraryIsEmpty(), LockdownActive, s.StrictLockEnabled))
                    return;

                Platform.StartupLadder.PostOffer(AssetsNudgeItem(), DispatcherPriority.Normal);
            }
            catch (Exception ex)
            {
                Log.Debug("Assets nudge offer failed: {E}", ex.Message);
            }
        }

        /// <summary>The offer's Inbox row: opening it waits for the dressing room, spends the flag and opens the cards.</summary>
        private Services.Startup.InboxItem AssetsNudgeItem()
        {
            Services.Startup.InboxItem? item = null;
            item = new Services.Startup.InboxItem
            {
                Key = "intro:assetsnudge",
                Glyph = "🖼️",
                Title = Loc.Get("assetsnudge_inbox_title"),
                Summary = Loc.Get("assetsnudge_inbox_summary"),
                Open = () =>
                {
                    // Owner 2026-12-11: never over the open dressing room. The cards walk the panel to Library >
                    // Assets behind the room and float over it, so they wait for the room to close.
                    if (WaitForDressingRoom(item!)) return;
                    var live = CoreSettings.Current;
                    if (!live.AssetsNudgeShown)
                    {
                        live.AssetsNudgeShown = true;
                        CoreSettings.Save();
                    }
                    ShowAssetsNudge(offered: true);
                },
            };
            return item;
        }

        /// <summary>The room opened while the cards were up (desk747x: on a calm launch the cards open with the panel,
        /// before anyone can reach the hanger): the cards step aside and come back once the room closes.</summary>
        private void OnDressingRoomOpenedOverAssetsNudge()
        {
            if (_assetsNudgeCard is not { } card) return;
            Log.Information("Assets nudge steps aside for the dressing room");
            _assetsNudgeCard = null;
            try { card.Close(); } catch (Exception ex) { Log.Debug("Assets nudge close: {E}", ex.Message); }
            WaitForDressingRoom(AssetsNudgeItem());
        }

        /// <summary>The offer waiting on the dressing room, if any (tests).</summary>
        internal Services.Startup.InboxItem? AssetsNudgeWaitingOnRoom { get; private set; }

        /// <summary>True while the dressing room is down: the offer is held (nothing spent, the panel left where it is)
        /// and handed back to the startup ladder once the room closes, so it opens then, or becomes an Inbox row when
        /// something else owns the screen by that time. A panic close files it in the Inbox: nothing pops after a panic.</summary>
        private bool WaitForDressingRoom(Services.Startup.InboxItem item)
        {
            if (!Games.DressingRoomHost.IsOpen) return false;
            if (AssetsNudgeWaitingOnRoom != null) return true;   // one wait per offer
            AssetsNudgeWaitingOnRoom = item;
            Log.Information("Assets nudge waits for the dressing room to close");
            void OnClosed(string reason)
            {
                Games.DressingRoomHost.Closed -= OnClosed;
                if (!ReferenceEquals(AssetsNudgeWaitingOnRoom, item)) return;
                AssetsNudgeWaitingOnRoom = null;
                if (reason == Games.DressingRoomHost.ClosePanic) { Platform.StartupLadder.Inbox.File(item); return; }
                Platform.StartupLadder.PostOffer(item, DispatcherPriority.Normal);
            }
            Games.DressingRoomHost.Closed += OnClosed;
            Closed += (_, _) => { Games.DressingRoomHost.Closed -= OnClosed; AssetsNudgeWaitingOnRoom = null; };
            return true;
        }

        /// <summary>Opens the cards (owned, non-modal, never activated). One at a time.</summary>
        internal void ShowAssetsNudge(bool offered = false)
        {
            try
            {
                if (LockdownActive || CoreSettings.Current.StrictLockEnabled) return;
                _assetsNudgeCard?.Close();
                var card = new AssetsNudgeCard(AssetsNudgePlan.Steps, ResolveAssetsNudgeTarget,
                    AssetsNudgePlan.ArrowMoves(CoreSettings.Current.MotionLevel, Platform.UiMotionPreference.AnimationsEnabled));
                Action stepAside = OnDressingRoomOpenedOverAssetsNudge;
                Games.DressingRoomHost.Opened += stepAside;
                card.Closed += (_, _) =>
                {
                    Games.DressingRoomHost.Opened -= stepAside;
                    if (ReferenceEquals(_assetsNudgeCard, card)) _assetsNudgeCard = null;
                };
                card.WentHidden += () => LeaveAssetsNudge(card);
                _assetsNudgeCard = card;
                _assetsNudgeOffered = offered;
                // Owned, so it closes with its owner and never holds the app open at shutdown. Avalonia
                // refuses a hidden owner (the panel sits behind the launcher at boot) where WPF shows
                // the card anyway, centred and without an arrow: fall back to the launcher as Start here does.
                Window? owner = IsVisible ? this : LauncherWindow.Instance is { IsVisible: true } l ? l : null;
                if (owner != null) card.Show(owner); else card.Show();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Assets nudge failed to open");
            }
        }

        /// <summary>The card belongs to its step's page, so it closes when that page goes instead of pointing at nothing
        /// over the next one. Pages, not keys: the Folders pill shows the Assets page too. An offer left halfway waits
        /// in the Inbox. On the last card, clicking a tile is what it asks for, so that is done; so is a replay.</summary>
        private void AssetsNudgePageChanged(string tab)
        {
            if (_assetsNudgeCard is not { } card || TabPanels[card.StepTab] == TabPanels[tab]) return;
            LeaveAssetsNudge(card);
        }

        private void LeaveAssetsNudge(AssetsNudgeCard card)
        {
            card.Close();
            if (_assetsNudgeOffered && card.Index < AssetsNudgePlan.Steps.Count - 1) Platform.StartupLadder.Inbox.File(AssetsNudgeItem());
        }

        /// <summary>Goes to the step's tab and hands back the control the arrow points at.</summary>
        private Control? ResolveAssetsNudgeTarget(AssetsNudgeStep step)
        {
            // A Lockdown that started while the cards were up ends them: nothing navigates under it.
            if (LockdownActive)
            {
                _assetsNudgeCard?.Close();
                return null;
            }
            ShowTab(step.Tab);
            var assets = Named<Tabs.AssetsTabView>("AssetsTab");
            return step.Target switch
            {
                AssetsNudgePlan.TargetSourceBar => assets?.FindControl<Control>("RemoteSourceChips"),
                AssetsNudgePlan.TargetFolders => assets?.FindControl<Control>("ZoneFolders"),
                AssetsNudgePlan.TargetStart => Named<Button>("BtnStart"),
                _ => null,
            };
        }

        /// <summary>Help overlay: "Getting pictures in".</summary>
        private void BtnAssetsNudgeReplay_Click(object? sender, RoutedEventArgs e)
        {
            CloseTutorialOverlay();
            ShowAssetsNudge();
        }
    }
}
