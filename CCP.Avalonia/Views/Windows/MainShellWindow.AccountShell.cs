// PORTED from ConditioningControlPanel/MainWindow/MainWindow.AccountShell.cs.
// Account navigation lives in Settings/TabNavigation, Rich Presence in SettingsTabView and
// ProfilePrivacyPanel, and notifications in App startup. The legacy quick-provider buttons and
// shell check-updates handler have no live WPF caller (ledger row shell-account-shell, docs/avalonia-parity.html).

using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // WPF MainWindow.AccountShell.cs:261: the dashboard's Discord button opens the invite.
        internal async void BtnDiscord_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (await Platform.ExternalOpener.OpenAsync(this, ConditioningControlPanel.Services.DiscordLinks.Invite))
                    Serilog.Log.Information("Opened Discord invite link");
            }
            catch (Exception ex) { Serilog.Log.Error(ex, "Failed to open Discord link"); }
        }

        // WPF MainWindow.AccountShell.cs:96.
        private void BtnAwareness_Click(object? sender, RoutedEventArgs e) => ShowTab("awareness");

        // WPF MainWindow.AccountShell.cs:37: a plain tab button.
        internal void BtnPatreonExclusives_Click(object? sender, RoutedEventArgs e) => ShowTab("exclusives");

        /// <summary>WPF MainWindow.AccountShell.cs:482-505: a server banner's URL opens first (MainShellWindow.ServerBanners.cs);
        /// only when there is none, or it would not open, does the pill run the updater.</summary>
        internal async void BtnUpdateAvailable_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(ServerUpdateUrl) && await Platform.ExternalOpener.OpenAsync(this, ServerUpdateUrl)) return;
            await Platform.AppUpdater.PillClickedAsync(this);
        }

        /// <summary>WPF App.xaml.cs:5601-5610 lights the pill on the background find: Tag "UpdateAvailable",
        /// "UPDATE" (btn_update_now, whose English is WPF's literal) and tooltip_update_available_install. On
        /// Linux the updater only notifies (decisions row 84), so the tooltip keeps the download wording. A
        /// server banner's "UrgentUpdate" tag and look (ApplyServerUpdateBanner) are never downgraded by an
        /// ordinary find. Bound, so a language change keeps it.</summary>
        internal void ShowUpdatePill(string version)
        {
            if (Named<Button>("BtnUpdateAvailable") is not { } b) return;
            if (b.Tag?.ToString() == "UrgentUpdate") return;
            b.Tag = "UpdateAvailable";
            b.Bind(ContentControl.ContentProperty, LocF("btn_update_now", null));
            b.Bind(ToolTip.TipProperty, OperatingSystem.IsWindows()
                ? LocF("tooltip_update_available_install", null)
                : LocF("tooltip_update_to_version_download", version));
        }

        /// <summary>WPF MainWindow.AccountShell.cs:509: status notifications may arrive off-thread;
        /// paint the tag, caption and tooltip together before returning, as Dispatcher.Invoke does there.</summary>
        internal void ShowUpdateAvailableButton(bool updateAvailable) => Dispatcher.UIThread.Invoke(() =>
        {
            if (Named<Button>("BtnUpdateAvailable") is not { } b) return;
            b.Tag = updateAvailable ? "UpdateAvailable" : "NoUpdate";
            b.Bind(ContentControl.ContentProperty, LocF(updateAvailable ? "btn_update_now" : "btn_update_up_to_date", null));
            b.Bind(ToolTip.TipProperty, LocF(updateAvailable ? "tooltip_update_now" : "tooltip_update_up_to_date", null));
        });

        private static Binding LocF(string key, string? arg) => new($"[{key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
            Converter = new FuncValueConverter<string?, string>(f => arg is null ? f ?? key : string.Format(f ?? key, arg)),
        };

        private bool _syncingLanguageSelectors;

        /// <summary>Populates the chrome pill after the saved language has been loaded.</summary>
        private void InitializeLanguageSelector()
        {
            PopulateLanguageCombo(Named<ComboBox>("CmbLanguagePill"), shortLabels: true);
            SyncLanguageSelectors(CoreSettings.Current.Language);
        }

        private void PopulateLanguageCombo(ComboBox? combo, bool shortLabels)
        {
            if (combo is null) return;

            _syncingLanguageSelectors = true;
            try { FillLanguageCombo(combo, shortLabels); }
            finally
            {
                _syncingLanguageSelectors = false;
            }
        }

        /// <summary>
        /// WPF MainWindow.FillLanguageCombo: the language list itself, and the only copy of it.
        /// Shared with the first-run wizard's Welcome step, which offers the same languages in the
        /// same order before the shell has a Settings page to offer them from. Static and unguarded
        /// on purpose: the re-entrancy flag belongs to the shell's surfaces, not to the list.
        /// </summary>
        internal static void FillLanguageCombo(ComboBox? combo, bool shortLabels)
        {
            if (combo is null) return;

            combo.Items.Clear();
            var current = CoreSettings.Current.Language;
            var selectedIndex = 0;

            for (var i = 0; i < LocalizationManager.AvailableLanguages.Length; i++)
            {
                var (code, displayName, shortName) = LocalizationManager.AvailableLanguages[i];
                var item = new ComboBoxItem
                {
                    Tag = code,
                };
                LanguageFlag.Dress(combo, item, code, shortLabels ? shortName : displayName);
                ToolTip.SetTip(item, displayName);
                combo.Items.Add(item);
                if (code == current) selectedIndex = i;
            }

            combo.SelectedIndex = selectedIndex;
        }

        /// <summary>
        /// WPF MainWindow.SetApplicationLanguage: the language write with no shell chrome attached -
        /// the setting, the live LocalizationManager switch and the save. True when it changed.
        /// The first-run wizard takes this path before it has an owner; everything else goes
        /// through <see cref="ApplyLanguageSelection"/>, which wraps it.
        /// </summary>
        internal static bool SetApplicationLanguage(string? langCode)
        {
            var code = string.IsNullOrWhiteSpace(langCode) ? "en" : langCode!;
            var settings = CoreSettings.Current;
            if (settings.Language == code) return false;

            settings.Language = code;
            LocalizationManager.Instance.SetLanguage(code);
            CoreSettings.Save();
            return true;
        }

        private void CmbLanguagePill_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_syncingLanguageSelectors) return;
            if (Named<ComboBox>("CmbLanguagePill")?.SelectedItem is not ComboBoxItem selected) return;
            ApplyLanguageSelection(selected.Tag as string);
        }

        /// <summary>
        /// The single writer of the saved language. Both selectors call this method, then both are
        /// re-selected under the guard so Avalonia's SelectionChanged event cannot save an echo.
        /// </summary>
        internal void ApplyLanguageSelection(string? langCode)
        {
            if (_syncingLanguageSelectors) return;
            var code = string.IsNullOrWhiteSpace(langCode) ? "en" : langCode!;

            if (SetApplicationLanguage(code))
            {
                // Match WPF: the live bindings update now, while code-behind strings finish on a
                // restart. This control is absent on the headless view paths, so the notification
                // remains safe before a Window has been shown. The header banner is Home only, so
                // the notice goes through the announcement path, which shows it on every page
                // (Settings is where the language was changed). It runs after SetApplicationLanguage,
                // so the LanguageChanged handler cannot wipe it.
                var banner = Named<TextBlock>("TxtBannerSecondary");
                if (banner is not null)
                {
                    SetBannerAnnouncement(Loc.Get("msg_restart_to_apply"));
                    banner.Opacity = 1;
                    banner.IsHitTestVisible = true;
                }
            }

            SyncLanguageSelectors(code);
        }

        private void SyncLanguageSelectors(string langCode)
        {
            _syncingLanguageSelectors = true;
            try
            {
                SelectLanguageOption(Named<ComboBox>("CmbLanguagePill"), langCode);
                if (AppSettingsPageIfCreated is { } appSettings)
                    SyncGeneralLanguageSelector(appSettings, langCode);
            }
            finally
            {
                _syncingLanguageSelectors = false;
            }
        }

        private void SyncGeneralLanguageSelector(Tabs.AppSettingsTabView appSettings, string langCode)
        {
            var wasSyncing = _syncingLanguageSelectors;
            _syncingLanguageSelectors = true;
            try
            {
                var general = appSettings.FindControl<GeneralSettingsSection>("SectionGeneral");
                SelectLanguageOption(general?.LanguageSelector, langCode);
            }
            finally { _syncingLanguageSelectors = wasSyncing; }
        }

        private static void SelectLanguageOption(ComboBox? combo, string langCode)
        {
            if (combo is null) return;
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem cbi && (cbi.Tag as string) == langCode)
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
        }
    }
}
