// PORTED from ConditioningControlPanel/MainWindow/MainWindow.CloudBackup.cs (285 lines), but not into this
// window. WPF carried the Settings door inline in MainWindow.xaml, so these handlers hung off the shell; the port
// moved the buttons WITH their markup to CCP.Avalonia/Views/Controls/AppSettings/AccountSettingsSection.axaml(.cs),
// and every member lives there (cloud settings backup decision 2026-10-22: Core CloudSettingsBackup, absolute
// paths machine-local).
//
// Where each WPF member went:
//   internal void ReloadSettingsUiAfterRestore()
//       The manual restore repaints through CurrentReplaced + AppSettingsTabView.RefreshSections.
//       The startup welcome-back restore is wired in Platform/WelcomeBackOffer.cs (WPF App.xaml.cs:4885-5319).
//   internal async void BtnBackupSettingsNow_Click(…) / BtnRestoreSettings_Click(…)
//       AccountSettingsSection.BackupNowAsync / RestoreAsync (the local-wins list is
//       CloudSettingsBackup.KeepLocal); the repaint is CurrentReplaced + RefreshSections.
//   internal async void BtnExportData_Click(…)
//       AccountSettingsSection.ExportDataAsync: Core ExportDataAsync, then the StorageProvider save picker
//       (Avalonia's twin of Microsoft.Win32.SaveFileDialog).
//   internal void BtnPrivacyPolicy_Click(…)
//       AccountSettingsSection.BtnPrivacyPolicy_Click opens the privacy-policy URL through OpenUrl.
//   private async Task UpdateBackupStatus()
//       AccountSettingsSection.UpdateBackupStatusAsync writes TxtCloudBackupStatus.

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // Nothing here on purpose - every member of the WPF twin lives in
        // CCP.Avalonia/Views/Controls/AppSettings/AccountSettingsSection.axaml.cs on this head.
    }
}
