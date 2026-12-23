// PORTED from ConditioningControlPanel/MainWindow/MainWindow.xaml.cs:539-605 - the first-launch
// branch of InitializeUI, which is the ONLY thing that ever opens the first-run wizard.
//
// WHY THIS PARTIAL EXISTS AT ALL: FirstRunWizard was a finished, rendered, fully ported view that
// nothing in this head constructed. `--render-all` drew it every build and no user could ever
// reach it, because the one line that opens it lives in the shell's constructor and had not been
// written. This file is that line plus the wait it needs.
//
// WHAT IS FAITHFUL:
//   * The gate is claimed in the CONSTRUCTOR (HookFirstRun runs from MainShellWindow's ctor),
//     exactly where WPF claims it, so the Welcomed / FirstRunAssetsPromptShown / LastSeenVersion
//     latch happens at the same instant relative to everything else on the launch path.
//   * The wizard opens LATER, once the window is loaded (StartupPresenter.cs:402-409 reads IsLoaded,
//     true in the tray), and hands the first run back if it never gets there: five minutes,
//     matching StartupPresenter's wait and hand-back.
//   * EMI's `firstLaunchEver` HOLD (WPF MainWindow.xaml.cs:569-571,593-599,609): armed with the claim,
//     released on the far side of the wizard (in a finally) or when the ladder gives the run back.
//   * The post is at DispatcherPriority.Normal, never Loaded. WPF's comment on that line is
//     load-bearing: this app keeps the dispatcher busy enough that Loaded-priority work is starved
//     and the first-launch tour silently never started.
//
// WHAT IS DELIBERATELY NOT PORTED:
//   * `QueueEmiKnock(knockSeenVersion)`: WPF 7.4.5 defines it (MainWindow.xaml.cs:4318) but nothing
//     calls it, so no WPF player sees the knock; dead code is not ported.
//   * The automatic season recap modal is retired; silent bookkeeping runs below.

using System;
using Avalonia.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>
        /// Called once from the constructor. Claims the first-run flags if this is a fresh
        /// install, and queues the wizard until the shell is on screen.
        ///
        /// <para>On a render, a --nav-check or any other head that seeded no settings service,
        /// <see cref="FirstRunWizard.ShouldRunAndClaim"/> returns false and nothing is armed -
        /// which is what keeps a modal out of a headless run and keeps CI off a real profile.</para>
        /// </summary>
        private void HookFirstRun()
        {
            ProfileAdopt.SeasonAdvanced += OnSeasonAdvanced;
            Closed += (_, _) => { _seasonBookkeepingClosed = true; ProfileAdopt.SeasonAdvanced -= OnSeasonAdvanced; };
            try
            {
                bool fresh = FirstRunWizard.ShouldRunAndClaim();
                if (!fresh) UpdateSeasonBookkeeping();

                // Nav rework (WPF MainWindow.xaml.cs:537/589): the one-time What moved card, upgrades only.
                if (!fresh) ArmUpgradeIntro();
                OfferWhatMovedIfNeeded(freshInstall: fresh);
                // WPF MainWindow.xaml.cs:620-621: the assets nudge, upgrades only when the library is still empty.
                if (!fresh) OfferAssetsNudgeIfNeeded(freshInstall: false);
                OfferNeonNudgeIfNeeded(freshInstall: fresh);
                if (fresh)
                {
                    // WPF MainWindow.xaml.cs:569-571: a HOLD, never a line; she does not talk over the wizard.
                    EmiDesk.EmiDeskService.Instance.Fire("firstLaunchEver");
                    StartupLadder.EnqueueModal("first-run-wizard", 20, async () =>
                    {
                        // WPF :573-575 runs the wizard over the loaded shell even in the tray (ShowDialogSafe keeps it reachable).
                        // WPF :593-599: the far side of the modal wizard, in a finally so a throw never mutes her.
                        try { await FirstRunWizard.Run(this); }
                        finally { ReleaseFirstRunHold(); }
                        if (CoreSettings.Current.HasAcceptedAgeVerification && !_windowClosed)
                            StartupLadder.EnqueueModal("first-show", 25, () => { OfferWelcomeShowAfterFirstRun(); return Task.CompletedTask; });
                    }, () => AbandonFirstRun("the ladder gave up on the wizard"));
                }
                // WPF's else branch (MainWindow.xaml.cs:602-612) no longer opens a mod picker:
                // mods are offered by the first-run wizard and the Mod Manager only.
                else if (CoreSettings.Service != null && CoreSettings.Current.Welcomed
                         && !CoreSettings.Current.HasAcceptedAgeVerification)
                    StartupLadder.EnqueueModal("age-gate", 5, RunAgeGateAsync,
                        () => Dispatcher.UIThread.Post(() => _ = RunAgeGateAsync(), DispatcherPriority.Normal));
            }
            catch (Exception ex)
            {
                // A first-run screen must never be the reason a fresh install fails to start.
                Log.Warning(ex, "[FirstRun] Could not arm the first-run wizard");
            }
        }

        private bool _seasonBookkeepingClosed;

        // WPF ProfileSyncService.cs:894,1029,2158 posts the nudge to the shell dispatcher.
        private void OnSeasonAdvanced(AppSettings settings)
        {
            var account = settings.UnifiedId;
            try
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_seasonBookkeepingClosed && ReferenceEquals(CoreSettings.Service?.Current, settings)
                        && settings.UnifiedId == account)
                        UpdateSeasonBookkeeping();
                }, DispatcherPriority.Normal);
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to queue monthly bookkeeping"); }
        }

        private void UpdateSeasonBookkeeping()
        {
            try
            {
                if (CoreSettings.Service != null && SeasonRollover.UpdateBookkeeping(CoreSettings.Current,
                    handle: CoreAccount.DisplayName, isSupporter: CoreAccount.HasPremiumAccess,
                    lifetimePointsSpent: App.Achievements?.Progress?.LifetimeSkillPointsSpent ?? 0,
                    fallbackPercentile: _lbPercentile))
                    CoreSettings.Save();
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to update monthly bookkeeping"); }
        }

        /// <summary>
        /// WPF App.xaml.cs:3622-3664: an install already Welcomed but never accepted (a kill
        /// mid-wizard, or a WPF settings file in that state) is asked before anything else.
        /// WPF's text verbatim (App.xaml.cs:4353-4360) over WPF's Yes / No, No the default.
        /// </summary>
        internal const string AgeGateBody =
            "This application contains adult content intended for users aged 18 and older.\n\n" +
            "By clicking \"Yes\", you confirm that you are at least 18 years old and that viewing adult content is legal in your jurisdiction.\n\n" +
            "Do you wish to continue?";

        private static void ReleaseFirstRunHold()
        {
            try { EmiDesk.EmiDeskService.Instance.LineEngine.ReleaseHold("firstLaunchEver"); }
            catch (Exception ex) { Log.Debug(ex, "[FirstRun] EMI hold release failed"); }
        }

        private void AbandonFirstRun(string why)
        {
            ReleaseFirstRunHold();   // WPF :609: nothing was shown, so nothing is owed the screen
            FirstRunWizard.HandBackFirstRun(why);
            FirstRunWizard.AbortUngatedLaunch(this, why);
        }

        /// <summary>WPF App.xaml.cs:4353-4360: the title, the body verbatim, Yes before No, Enter answers No.</summary>
        internal static Dialogs.MessageDialog BuildAgeGateDialog()
        {
            // WPF App.xaml.cs:4353 YesNo + Warning, default No; Escape answers No as well.
            var dialog = new Dialogs.MessageDialog("Age Verification", AgeGateBody, showCancel: true, defaultToCancel: true,
                okText: ConditioningControlPanel.Localization.Loc.Get("btn_yes"),
                cancelText: ConditioningControlPanel.Localization.Loc.Get("btn_no"),
                icon: Dialogs.MessageIcon.Warning);
            dialog.UseStyledYesNoOrder();
            var no = global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Button>(dialog, "BtnCancel")!;
            no.IsDefault = true;
            no.IsCancel = true;
            return dialog;
        }

        private async Task RunAgeGateAsync()
        {
            // WPF MessageBoxButton.YesNo (Yes, then No) with MessageBoxResult.No as the default.
            var ok = IsVisible && await BuildAgeGateDialog().ShowDialogSafe<bool?>(this) == true;
            if (!ok) { ExitWithoutBill(); return; }   // WPF App.xaml.cs:3835 Shutdown, no bill
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Save();
        }

        /// <summary>Test seam: stands in for <see cref="WelcomeShow.FirstShowService.Open"/>.</summary>
        private Action? _firstShowEnded;
        internal Func<MainShellWindow, bool> OpenWelcomeShow = shell => WelcomeShow.FirstShowService.Open(shell, onEnded: shell._firstShowEnded);

        /// <summary>WPF MainWindow.xaml.cs:546-553: the far side of the first-run wizard opens EMI's welcome
        /// show, only once the age gate was accepted and the shell is still up. Once per install: the wizard
        /// only runs when <see cref="FirstRunWizard.ShouldRunAndClaim"/> latches the Welcomed flag.</summary>
        internal void OfferWelcomeShowAfterFirstRun()
        {
            if (CoreSettings.Service == null || !CoreSettings.Current.HasAcceptedAgeVerification || _windowClosed) return;
            var ended = false;
            void OnEnded() { if (ended) return; ended = true; OfferStartHereIfNeeded(); }
            try
            {
                _firstShowEnded = OnEnded;
                if (!OpenWelcomeShow(this)) OnEnded();
            }
            catch (Exception ex) { Log.Warning(ex, "[FirstShow] first-run show failed to open"); OnEnded(); }
            finally { _firstShowEnded = null; }
        }

    }
}
