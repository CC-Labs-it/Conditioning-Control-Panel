using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private bool _launchSettingsApplied;

        internal static MainShellWindow CreateForLaunch(SessionManager? sessions = null)
        {
            // General settings reads the registration during XAML construction.
            var enabled = CoreSettings.Current.RunOnStartup;
            if (SessionAutostart.IsRegistered() != enabled)
                SessionAutostart.SetStartupState(enabled);
            else if (enabled) SessionAutostart.RepairMissingTarget();
            var shell = sessions is null ? new MainShellWindow() : new MainShellWindow(sessions);
            // The Chaster service starts while the splash can still be the main window (#1951).
            if (ChasterHead.Service is { } chaster) shell.InitializeChasterFlash(chaster);
            shell._launchSettingsApplied = true;
            return shell;
        }

        private void StartLaunchEngine()
        {
            // WPF MainWindow.xaml.cs:3861-3866: "Run with CCP" brings the wallpaper up with CCP, not with the engine,
            // and only once 18+ is accepted.
            if (CoreSettings.Current.CollageRunWithCcp && CoreSettings.Current.HasAcceptedAgeVerification)
            {
                try { WallpaperHead.Service?.StartCollage(); }
                catch (System.Exception ex) { Serilog.Log.Warning("[Wallpaper] start with CCP failed: {E}", ex.Message); }
            }
            if (_launchSettingsApplied && CoreSettings.Current.AutoStartEngine)
                StartEngine(systemInitiated: false);
        }
    }
}
