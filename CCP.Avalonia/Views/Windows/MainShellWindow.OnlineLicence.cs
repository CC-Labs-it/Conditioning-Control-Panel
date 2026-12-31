using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Services.Fyp.Online;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>
/// The one-time licence card (WPF MainWindow.OnlineMeter.cs OfferOnlineLicenceCard / OnlineOfficialNice, #2503).
/// Queued on the startup ladder at priority 40 (after What's New at 30, before later modals).
/// A card that never got its turn is offered again next launch.
/// <para>The ladder's modal pump does NOT wait for a session or a Lockdown, and the flag can flip mid-run, so the
/// card asks the same hold the spent notice does: while it holds nothing is queued, and the minute clock offers it
/// again once the hold ends. A card queued before a session started steps aside at show time.</para>
/// </summary>
public partial class MainShellWindow
{
    private const string OnlineLicenceModalKey = "online-licence";
    private bool _onlineLicenceCardQueued;
    private bool _onlineLicenceCancelled;
    private bool _onlineLicenceCloseHooked;
    private OnlineLicenceCard? _onlineLicenceCard;
    private TaskCompletionSource? _onlineLicenceTurn;
    internal Task? OnlineLicenceTask => _onlineLicenceTurn?.Task;

    /// <summary>Called on every meter refresh (WPF RefreshOnlineMeter :163).</summary>
    internal void OfferOnlineLicenceCard(OnlineMeterState st)
    {
        if (!st.ShowOfficialNote || _onlineLicenceCardQueued || FriendsLanding.World().Holding) return;
        if (_onlineLicenceCancelled || PlatformImpl == null || _windowClosed || CoreSettings.Current.OfflineMode) return;
        _onlineLicenceCardQueued = true;
        if (!_onlineLicenceCloseHooked)
        {
            _onlineLicenceCloseHooked = true;
            Closing += (_, e) => { if (!e.Cancel) _onlineLicenceCancelled = true; };
            Closed += (_, _) => CloseOnlineLicenceCardForPanic(this);
        }
        var turn = _onlineLicenceTurn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // WPF MainWindow.OnlineMeter.cs:468: priority 40, after What's New (30).
        // An abandoned turn (five busy minutes) stays unspent, owed next launch.
        StartupLadder.EnqueueModal(OnlineLicenceModalKey, 40, ShowOnlineLicenceCardAsync, () => turn.TrySetResult());
    }

    private async Task ShowOnlineLicenceCardAsync()
    {
        try
        {
            // Stricter than WPF (same guard as UpgradeIntro): never over an unaccepted age gate or closed/panicked shell.
            if (_onlineLicenceCancelled || PlatformImpl == null || _windowClosed || !CoreSettings.Current.HasAcceptedAgeVerification) return;
            if (CoreSettings.Current.OfflineMode) { _onlineLicenceCardQueued = false; return; }

            // The flag or the source may have changed while it waited for its turn.
            var now = OnlineMeterHead.Now();
            if (!now.ShowOfficialNote) return;
            if (FriendsLanding.World().Holding) { _onlineLicenceCardQueued = false; return; }

            _onlineLicenceCard = new OnlineLicenceCard(now.Plan);
            await _onlineLicenceCard.ShowDialogSafe(this);
            if (_onlineLicenceCancelled || PlatformImpl == null || _windowClosed) return; // panic or teardown closed it: offered again next launch
            OnlineOfficialNice();
        }
        catch (Exception ex) { Log.Warning(ex, "Online licence card failed"); }
        finally
        {
            _onlineLicenceCard = null;
            _onlineLicenceTurn?.TrySetResult();
        }
    }

    /// <summary>"Nice": the note folds away for good on this PC; the stamped line stays (WPF OnlineOfficialNice :480).</summary>
    private void OnlineOfficialNice()
    {
        try
        {
            CoreSettings.Current.ScrolllerOfficialNoteSeen = true;
            CoreSettings.Save();
            OnlineMeterHead.Poke();
        }
        catch (Exception ex) { Log.Debug("Official note Nice: {E}", ex.Message); }
    }

    /// <summary>Panic (stricter than WPF, like the What's New modal): the card closes unseen and is owed next launch.</summary>
    internal static void CloseOnlineLicenceCardForPanic(MainShellWindow? shell)
    {
        var owner = shell ?? Current;
        if (owner != null) owner._onlineLicenceCancelled = true;
        StartupLadder.CancelModal(OnlineLicenceModalKey);
        try { owner?._onlineLicenceCard?.Close(); }
        finally { owner?._onlineLicenceTurn?.TrySetResult(); }
    }
}
