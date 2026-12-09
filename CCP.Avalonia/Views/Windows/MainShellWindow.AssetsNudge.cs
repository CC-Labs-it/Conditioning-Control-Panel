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

                Dispatcher.UIThread.Post(() => Platform.StartupLadder.PresentOrInbox(new Services.Startup.InboxItem
                {
                    Key = "intro:assetsnudge",
                    Glyph = "🖼️",
                    Title = Loc.Get("assetsnudge_inbox_title"),
                    Summary = Loc.Get("assetsnudge_inbox_summary"),
                    Open = () =>
                    {
                        var live = CoreSettings.Current;
                        if (!live.AssetsNudgeShown)
                        {
                            live.AssetsNudgeShown = true;
                            CoreSettings.Save();
                        }
                        ShowAssetsNudge();
                    },
                }), DispatcherPriority.Normal);
            }
            catch (Exception ex)
            {
                Log.Debug("Assets nudge offer failed: {E}", ex.Message);
            }
        }

        /// <summary>Opens the cards (owned, non-modal, never activated). One at a time.</summary>
        internal void ShowAssetsNudge()
        {
            try
            {
                if (LockdownActive || CoreSettings.Current.StrictLockEnabled) return;
                _assetsNudgeCard?.Close();
                var card = new AssetsNudgeCard(AssetsNudgePlan.Steps, ResolveAssetsNudgeTarget,
                    AssetsNudgePlan.ArrowMoves(CoreSettings.Current.MotionLevel, Platform.UiMotionPreference.AnimationsEnabled));
                card.Closed += (_, _) => { if (ReferenceEquals(_assetsNudgeCard, card)) _assetsNudgeCard = null; };
                _assetsNudgeCard = card;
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
