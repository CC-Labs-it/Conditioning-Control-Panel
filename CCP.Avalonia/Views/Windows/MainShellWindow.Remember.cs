// Ported from ConditioningControlPanel/MainWindow/MainWindow.Remember.cs: the bottom bar's one-slot
// "Remember" button. Click snapshots the current setup into AppSettings.RememberedConfigJson when the
// slot is empty and recalls it when filled; right-click re-saves over the slot. Both directions are
// refused mid-session (WPF Remember.cs:33/44).
//
// Differences, all deliberate:
//   * Browser mute: the recalled flag goes to the live page and the header glyph repaints, as WPF
//     (Remember.cs:77-78); a page held muted by the Workshop pause stays muted (ApplyBrowserMute).
//   * Tooltips are localized (WPF hardcodes English, same text in en.json) and re-applied on a language change.
//   * After a recall, WPF only calls RefreshDashboardRail. This head also calls CoreEngine.ReconcileStopOnly,
//     so a running feature the recalled setup turns off is stopped at once (WPF leaves it running until the
//     next reconcile); it never starts one (decisions row 2026-12-10-remember-recall-reconcile).

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ConditioningControlPanel.Localization;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF MainWindow.xaml.cs:3508 (SyncRememberButton at startup).</summary>
        private void InitializeRememberButton()
        {
            SyncRememberButton();
        }

        internal void BtnRemember_Click(object? sender, RoutedEventArgs e)
        {
            if (RefuseActionIfSessionLocked("remember")) return;
            if (string.IsNullOrEmpty(CoreSettings.Current.RememberedConfigJson)) SnapshotRememberedConfig();
            else RecallRememberedConfig();
        }

        /// <summary>Right-click re-saves the current setup over the slot (overwrite).</summary>
        internal void BtnRemember_RightClick(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            if (RefuseActionIfSessionLocked("remember-overwrite")) return;
            SnapshotRememberedConfig();
        }

        private void SnapshotRememberedConfig()
        {
            var s = CoreSettings.Current;
            var rc = new RememberedConfig
            {
                Preset = Models.Preset.FromSettings(s, "Remembered"),
                Takeover = Named<Tabs.BambiTakeoverTabView>("BambiTakeoverTab")?.ChkAutonomyEnabled.IsChecked == true,
                Awareness = Named<Tabs.AwarenessTabView>("AwarenessTab")?.ChkAwarenessMaster.IsChecked == true,
                Haptics = StudioRack?.PanelHaptics.ChkHapticsEnabled.IsChecked == true,
                BrowserMuted = s.BrowserVideoMuted
            };
            s.RememberedConfigJson = JsonConvert.SerializeObject(rc);
            CoreSettings.Save();
            SyncRememberButton();
        }

        private void RecallRememberedConfig()
        {
            var s = CoreSettings.Current;
            var json = s.RememberedConfigJson;
            if (string.IsNullOrEmpty(json)) return;

            RememberedConfig? rc;
            try { rc = JsonConvert.DeserializeObject<RememberedConfig>(json); }
            catch (Exception ex) { Log.Debug("Remember slot unreadable: {Error}", ex.Message); return; }
            if (rc == null) return;

            // Conditioning config (Preset.ApplyTo touches only config, never progression).
            if (rc.Preset != null)
            {
                // Mid-Lockdown the strict flags stay on (#1282).
                bool strictBefore = s.StrictLockEnabled, bubbleStrictBefore = s.BubbleCountStrictLock;
                bool panicBefore = s.PanicKeyEnabled;   // WPF 769373c28: Lockdown owns the panic key
                rc.Preset.ApplyTo(s);
                ConditioningControlPanel.Services.LockdownStrictHold.RestoreAfterApply(s, strictBefore, bubbleStrictBefore);
                ConditioningControlPanel.Services.LockdownPanicHold.RestoreAfterApply(s, panicBefore);
            }

            // Browser mute (WPF Remember.cs:76-78): the live page and the header glyph follow the slot.
            s.BrowserVideoMuted = rc.BrowserMuted;
            BrowserPage?.ApplyBrowserMute();
            BrowserPage?.SyncBrowserMuteIcon();

            // Premium toggles go through the tab checkboxes so consent / gating / service start run
            // exactly as a manual toggle would (WPF SetPremiumFeature).
            SetRememberedToggle(Named<Tabs.BambiTakeoverTabView>("BambiTakeoverTab")?.ChkAutonomyEnabled, rc.Takeover);
            SetRememberedToggle(Named<Tabs.AwarenessTabView>("AwarenessTab")?.ChkAwarenessMaster, rc.Awareness);
            SetRememberedToggle(StudioRack?.PanelHaptics.ChkHapticsEnabled, rc.Haptics);

            CoreSettings.Save();
            CoreEngine.ReconcileStopOnly();
            RefreshFavoritesRail();   // WPF Remember.cs:87 RefreshDashboardRail
        }

        private static void SetRememberedToggle(CheckBox? cb, bool target)
        {
            if (cb != null && (cb.IsChecked == true) != target) cb.IsChecked = target;
        }

        /// <summary>Remember button glyph/tooltip reflect a filled slot (WPF SyncRememberButton).</summary>
        internal void SyncRememberButton()
        {
            var filled = !string.IsNullOrEmpty(CoreSettings.Current.RememberedConfigJson);
            if (Named<TextBlock>("TxtRememberIcon") is { } icon) icon.Text = filled ? "★" : "☆";
            if (Named<Button>("BtnRemember") is { } btn)
            {
                var key = filled ? "tooltip_remember_recall" : "tooltip_remember_save";
                btn.Bind(ToolTip.TipProperty, (global::Avalonia.Data.Binding)new Localization.StrExtension(key).ProvideValue(null!));
                btn.Bind(global::Avalonia.Automation.AutomationProperties.NameProperty,
                    (global::Avalonia.Data.Binding)new Localization.StrExtension(key).ProvideValue(null!));
            }
        }
    }
}
