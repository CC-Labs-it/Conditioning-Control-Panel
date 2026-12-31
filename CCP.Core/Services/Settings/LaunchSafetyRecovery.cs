using System;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Row B146: the launch's safety recoveries in their one order, callable so a test can run the real sequence.
    /// Lockdown's record first (a killed Lockdown's panic key and Strict Lock), then the Lockdown dose, then the remote
    /// hand-back record, which can take back a controller's Strict Lock that an older Lockdown record put back first.
    /// </summary>
    public static class LaunchSafetyRecovery
    {
        public static void Run()
        {
            // WPF App.xaml.cs:3088: a run killed mid-lockdown gets its real panic key and Strict
            // Lock back from lockdown_recovery.json before anything reads them.
            LockdownService.RecoverIfNeeded();
            Services.Haptics.LockdownDoseRecovery.RecoverIfNeeded(); // WPF App.xaml.cs:3479
            // WPF App.xaml.cs (main 4adc4c476): a Remote Control session the app died in hands the
            // controller's strict lock (and any held value) back to the wearer's own. After Lockdown's
            // recovery: a Lockdown record written by an older build can still put a controller's strict lock back
            // first (this build records the member's own, row B145), and this heal takes it back (RemoteHoldings).
            try { ConditioningControlPanel.Services.Remote.RemoteWearer.HealOnLaunch(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Remote holdings heal failed (non-fatal)"); }
        }
    }
}
