using ConditioningControlPanel.Services;
using ConditioningControlPanel.Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia;

public partial class App
{
    // WPF App.xaml.cs:3262. Keep Core's stricter gate: only executed commands earn credit.
    // Wire the app-lifetime relay once at creation, independent of tab/window subscriptions.
    internal static RemoteRelay WireRemoteQuestProgress(RemoteRelay relay)
    {
        // WPF StopAllRemoteEffects -> App.KillAllAudio: Core's RemoteCommands.StopEffects runs the pass on the panic,
        // session-end and leash-cut paths, in step with its own stops.
        RemoteStopPass.Install();
        relay.SessionStarted += (_, _) => global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Achievements?.RemoteSessionStarted());
        relay.CommandReceived += (_, action) =>
        {
            if (action == "trigger_panic")
            {
                // Stricter than WPF (RemoteControlService.cs StopAllRemoteEffects): only a controller panic closes the promo
                // card, not a session end or disconnect, since the holiday card is stamped seen when it opens.
                // CancelDeferred first: a card held behind the promo card goes to the Inbox, not on screen after the panic.
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { Platform.StartupLadder.CancelDeferred(); Views.Windows.AnnouncementPopup.CloseForPanic(); Views.Windows.PromoCardWindow.CloseForPanic(); });
            }
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Achievements?.TrackRemoteCommand());
            try { Quests?.TrackRemoteCommand(); }
            catch (System.Exception ex) { Serilog.Log.Warning(ex, "Remote quest credit failed"); }
        };
        relay.CommandIssued += (_, e) =>
        {
            try { Quests?.TrackRemoteCommandIssued(e.TargetUnifiedId); }
            catch (System.Exception ex) { Serilog.Log.Warning(ex, "Remote quest credit failed"); }
        };
        relay.SessionEnded += (_, _) => global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Achievements?.RemoteSessionEnded());
        relay.ControllerConnectedChanged += (_, _) =>
        {
            // Stricter than WPF StopRemoteTriggeredEffects (RemoteControlService.cs:1152), which never calls KillAllAudio:
            // with the opt-in on and no run of the wearer's own, a leaving controller's sounds (player, radio, chant) stop too.
            if (relay.IsActive && !relay.ControllerConnected && CoreSettings.Current.StopEffectsOnRemoteDisconnect && !CoreEngine.IsRunning)
                RemoteStopPass.Post();
        };
        return relay;
    }
}
