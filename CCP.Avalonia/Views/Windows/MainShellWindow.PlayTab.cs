// PARTLY PORTED from ConditioningControlPanel/MainWindow/MainWindow.PlayTab.cs.
//
//   RefreshPlayCards / RefreshPlayFreeStamps / RefreshPlayIntakeCard / SetLockband
//                         PORTED into Views/Tabs/PlayTabView.axaml.cs (the view paints itself on
//                         attach, on IsVisible, on IntakePass.PassStateChanged and from
//                         MainShellWindow.Patreon.cs, which is WPF's three call sites).
//   StartMantraSession    PORTED below. Its one caller is the Programs Mantra-task door.
//   LaunchPlayBreakoutDemo / LaunchPlayChess reuse the launcher's existing GameWindow hosts.
//   LaunchPlayBreakout uses the shared game host and its Lab gate.

using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // WPF MainWindow.PlayTab.cs:55-59: demo and Chess are free; full Breakout uses its host gate.
        internal void LaunchPlayBreakoutDemo() => Games.GameWindow.Launch("breakoutdemo");

        internal void LaunchPlayBreakout() => Games.GameWindow.Launch("breakout");

        internal void LaunchPlayChess() => Games.GameWindow.Launch("piecebypiece");

        // WPF MainWindow.PlayTab.cs:65-69: Goon asks for an account first and ducks the panel.
        internal void LaunchPlayGoon()
        {
            if (!CoreAccount.IsLoggedIn) { _ = OpenUnifiedLoginDialog(); return; }
            Tabs.PlayTabView.LaunchFromPanel("goon", this);
        }

        // WPF MainWindow.Lab.cs:302-313: Back Room is free and reports launch failures.
        internal void LaunchPlayBackRoom()
        {
            try { Tabs.PlayTabView.LaunchGame("backroom"); }
            catch (System.Exception ex)
            {
                Serilog.Log.Error(ex, "BtnStartBackRoom_Click failed");
                _ = Dialogs.MessageDialog.ShowAsync(this, Loc.Get("launcher_game_backroom_title"),
                    Loc.GetF("play_backroom_open_failed_body", ex.Message));
            }
        }

        // WPF MainWindow.Exclusives.cs:217-222: sign-in precedes the game's own gate.
        internal void LaunchPlayLauncherGame(string id)
        {
            if (!CoreAccount.IsLoggedIn) { _ = OpenUnifiedLoginDialog(); return; }
            // WPF GlassroadHostService.cs:82 checks even before focusing an existing host.
            if (id == "race" && !TierGate.DemandLab(Loc.Get("launcher_game_race_title"))) return;
            // WPF LauncherCatalogue.cs:243-248: DtRH's gate runs before Launch can focus a live host.
            if (id == Games.GameWindow.DtrhId && !Games.GameWindow.DtrhGate()) return;
            if (id == "arcademy") { _ = LaunchPlayArcademyAsync(); return; }
            // WPF LauncherCatalogue.cs:235-238: Racing Thoughts is now Glassroad.
            Tabs.PlayTabView.LaunchGame(id == "race" ? Games.GameWindow.GlassroadId : id);
        }

        /// <summary>WPF MainWindow.Lab.cs:279-283: the "try again?" question after the last boot failed. Tests answer it.</summary>
        internal static System.Func<global::Avalonia.Controls.Window, System.Threading.Tasks.Task<bool>> AskArcademyRetry = owner =>
            Dialogs.MessageDialog.ConfirmAsync(owner, Loc.Get("launcher_game_arcademy_title"),
                Loc.Get("arcademy_boot_failed_this_session"), okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"));

        /// <summary>WPF MainWindow.Lab.cs:292-296: opening threw. Tests capture the body.</summary>
        internal static System.Func<global::Avalonia.Controls.Window, string, System.Threading.Tasks.Task> ShowArcademyOpenFailed = (owner, body) =>
            Dialogs.MessageDialog.ShowAsync(owner, Loc.Get("launcher_game_arcademy_title"), body);

        /// <summary>
        /// WPF BtnStartArcademy_Click (MainWindow.Lab.cs:266-297), the panel's Arcademy door. When the page's LAST
        /// boot failed (no ready before the 45 s deadline, or a boot-error) and no Arcademy is open, ask before a
        /// second black window: half of what fails a boot is transient, so the user chooses. A boot that reaches
        /// ready clears the memory. The launcher and EMI doors open it without asking, as on WPF.
        /// </summary>
        internal async System.Threading.Tasks.Task LaunchPlayArcademyAsync()
        {
            try
            {
                if (Games.GameWindow.ArcademyBootFailedThisSession && !Games.GameWindow.IsArcademyOpen())
                {
                    var again = await AskArcademyRetry(this);
                    Serilog.Log.Information("Arcademy: previous boot failed; user chose {Choice}", again ? "retry" : "not now");
                    if (!again) return;
                }
                Tabs.PlayTabView.LaunchGame("arcademy");
            }
            catch (System.Exception ex)
            {
                Serilog.Log.Error(ex, "BtnStartArcademy_Click failed");
                await ShowArcademyOpenFailed(this, Loc.GetF("arcademy_open_failed_body", ex.Message));
            }
        }

        /// <summary>Builds the Mantra Lab. Tests swap it to make the open fail.</summary>
        internal static System.Func<MantraWindow> NewMantraWindow = () => new MantraWindow();

        /// <summary>
        /// WPF MainWindow.PlayTab.cs StartMantraSession: focus a running MantraWindow rather than
        /// restart it (a second StartSession would wipe the run), else start the session THEN open the
        /// window, whose Loaded reads CurrentMantra and TargetCount. A failure is logged and shown in
        /// WPF's warning text.
        /// </summary>
        internal void StartMantraSession(int targetReps)
        {
            try
            {
                if (global::Avalonia.Application.Current?.ApplicationLifetime is
                        global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    foreach (var w in desktop.Windows)
                        if (w is MantraWindow live) { live.Activate(); live.Focus(); return; }

                App.Mantra.StartSession(targetReps);
                NewMantraWindow().Show(this);
            }
            catch (System.Exception ex)
            {
                Serilog.Log.Error(ex, "StartMantraSession failed");
                // WPF's MessageBox (hardcoded English there too; no loc key exists).
                _ = Dialogs.MessageDialog.ShowAsync(this, "Mantras", "Couldn't start the mantra session:\n\n" + ex.Message);
            }
        }
    }
}
