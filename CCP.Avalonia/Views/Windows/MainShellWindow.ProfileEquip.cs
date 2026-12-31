using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private void InitializeProfileEquip()
    {
        ProfileEquipSync.Adopted += OnProfileEquipAdopted;
        ProfileEquipSync.StudioConflict += OnProfileStudioConflict;
        AccountSeed.ProfileLoaded += OnProfileEquipLoaded;
        var sync = AccountSeed.Sync; if (sync != null) sync.CosmeticsReady += OnProfileEquipLoaded;
        Closed += (_, _) =>
        {
            ProfileEquipSync.Adopted -= OnProfileEquipAdopted;
            ProfileEquipSync.StudioConflict -= OnProfileStudioConflict;
            AccountSeed.ProfileLoaded -= OnProfileEquipLoaded;
            if (sync != null) sync.CosmeticsReady -= OnProfileEquipLoaded;
        };
        if (AccountSeed.Sync?.Loaded == true) OnProfileEquipLoaded();
    }

    // WPF MainWindow.ProfileCosmetics OnProfileEquipProfileLoaded: the screen effect looks follow the account the same
    // way as the frame (once per account per launch).
    private void OnProfileEquipLoaded() => Dispatcher.UIThread.Post(() => { OnProfileEquipAdopted(); _ = ProfileEquipSync.PullOnceAsync(); _ = LookWardrobe.PullOnceAsync(); });

    private void OnProfileEquipAdopted()
    {
        if (_profileViewingSelf) ApplyOwnProfileWardrobe();
        RefreshProfileBubble();
    }

    private void OnProfileStudioConflict() =>
        _ = Dialogs.MessageDialog.ShowAsync(this, Loc.Get("profile_studio_heading"),
            Loc.Get("profile_studio_changed"), Dialogs.MessageIcon.Warning);
}
