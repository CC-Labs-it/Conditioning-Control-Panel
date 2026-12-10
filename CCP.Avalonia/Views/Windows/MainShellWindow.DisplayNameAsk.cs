using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Startup;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private string? _nameAskedForUid;
    private int _nameAskGeneration;
    private bool _nameAskClosed;
    internal Task? NameAskTask;

    // WPF MainWindow.xaml.cs:726 OnProfileLoaded; DisplayNameAsk.cs:34-52.
    private void HookDisplayNameAsk()
    {
        AccountSeed.ProfileLoaded += OnNameProfileLoaded;
        Opened += (_, _) => QueueDisplayNameAskIfNeeded();
        Closed += (_, _) =>
        {
            _nameAskClosed = true;
            _nameAskGeneration++;
            StartupLadder.CancelModal(NameAskModalKey);
            AccountSeed.ProfileLoaded -= OnNameProfileLoaded;
        };
    }

    private void OnNameProfileLoaded() => Dispatcher.UIThread.Post(() =>
    {
        if (_nameAskClosed) return;
        RepaintLoadedProfile();
        QueueDisplayNameAskIfNeeded();
    }, DispatcherPriority.Normal);

    private void QueueDisplayNameAskIfNeeded()
    {
        var uid = CoreSettings.Current.UnifiedId;
        if (_nameAskClosed || string.IsNullOrEmpty(uid) || _nameAskedForUid == uid
            || AccountSeed.LoadedProfileUid != uid
            || !NeedsDisplayNameRule.ShouldAsk(true, CoreSettings.Current.UserDisplayName, null)) return;
        _nameAskedForUid = uid;
        Serilog.Log.Information("Display name: account has none, queueing the ask");
        var generation = ++_nameAskGeneration;
        var turn = new TaskCompletionSource();
        NameAskTask = turn.Task;
        // WPF DisplayNameAsk.cs:45-50: on the startup ladder at priority 40, behind the failed-update report (10),
        // the wizard (20), What's New and welcome-back (30), ahead of the update offer (80).
        StartupLadder.EnqueueModal(NameAskModalKey, 40, async () =>
        {
            try
            {
                if (_nameAskClosed || generation != _nameAskGeneration || CoreSettings.Current.UnifiedId != uid) return;
                // WPF DisplayNameAsk.cs:48: release the latch for a later profile load, not a timer retry.
                if (FriendsLanding.World().Holding) { _nameAskedForUid = null; return; }
                await ShowDisplayNameAsk(this, null);
            }
            finally { turn.TrySetResult(); }
        }, () => turn.TrySetResult());
    }

    internal const string NameAskModalKey = "display-name";

    // WPF MainWindow.DisplayNameAsk.cs:25-30,56-75.
    internal async Task AskDisplayNameAfterSignIn(Window owner, string? name, bool? serverSaysNeeded)
    {
        if (!NeedsDisplayNameRule.ShouldAsk(!string.IsNullOrEmpty(CoreSettings.Current.UnifiedId), name, serverSaysNeeded)) return;
        _nameAskedForUid = CoreSettings.Current.UnifiedId;
        _nameAskGeneration++; // a sign-in already answered the pending restored-profile offer
        await ShowDisplayNameAsk(owner.IsVisible ? owner : this, serverSaysNeeded);
    }

    private async Task ShowDisplayNameAsk(Window owner, bool? serverSaysNeeded)
    {
        // A save never lands on an account that changed while the dialog was up (#3828).
        var uid = CoreSettings.Current.UnifiedId;
        if (!NeedsDisplayNameRule.ShouldAsk(!string.IsNullOrEmpty(uid),
                CoreSettings.Current.UserDisplayName, serverSaysNeeded)) return;
        try
        {
            var suggestion = NeedsDisplayNameRule.Suggest(AccountSeed.Discord?.Username, AccountSeed.Discord?.DisplayName);
            var dialog = new DisplayNameDialog(suggestion, n => SaveRequiredDisplayNameAsync(n, uid));
            await dialog.ShowDialogSafe<bool>(owner.IsVisible ? owner : this);
        }
        catch (System.Exception ex) { Serilog.Log.Warning(ex, "Display name: ask failed"); }
    }

    // WPF MainWindow.DisplayNameAsk.cs:78-108: change first, check only a refusal.
    /// <param name="uid">The account the dialog opened for; null skips the check (tests).</param>
    internal async Task<string?> SaveRequiredDisplayNameAsync(string name, string? uid = null)
    {
        if (uid != null && CoreSettings.Current.UnifiedId != uid) return Loc.Get("msg_failed_to_change_display_name");
        var (error, saved) = await ChangeRequiredDisplayNameAsync(name);
        if (error != null) return error;
        if (uid != null && CoreSettings.Current.UnifiedId != uid) return Loc.Get("msg_failed_to_change_display_name");
        CoreSettings.Current.UserDisplayName = saved;
        CoreSettings.Save();
        UpdateQuickLoginUI();
        UpdateBannerWelcomeMessage();
        if (ProfilePageIfCreated?.FindControl<TextBlock>("TxtProfileViewerName") is { } label
            && label.Text == Loc.Get("account_name_not_set")) label.Text = saved;
        return null;
    }

    // Kept separate from repainting so the change/check ordering can be tested without fonts.
    internal static async Task<(string? Error, string? Name)> ChangeRequiredDisplayNameAsync(string name)
    {
        var (ok, error, saved) = await CoreAccount.ChangeDisplayNameAsync(name);
        if (!ok)
        {
            if (await AccountSeed.NewV2().IsDisplayNameAvailableAsync(name) == false)
                return (Loc.GetF("login_name_already_taken", name), null);
            return (error ?? Loc.Get("msg_failed_to_change_display_name"), null);
        }
        return (null, saved ?? name);
    }
}
