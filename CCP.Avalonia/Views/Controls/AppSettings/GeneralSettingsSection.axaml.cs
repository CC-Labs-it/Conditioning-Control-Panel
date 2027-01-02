using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings
{
    /// <summary>
    /// SETTINGS ▸ GENERAL, ported from the WPF head. Language, startup, window/tray, Deeper switch.
    ///
    /// The language combo is populated for real from <see cref="LocalizationManager.AvailableLanguages"/>
    /// (Core). The settings logic is restored against <see cref="CoreSettings"/>: the live editors
    /// compare before writing, as on WPF, because the section is seeded from outside and an echo
    /// must not save. Run-on-startup is <see cref="SessionAutostart"/> (WPF's Startup-folder shortcut on Windows,
    /// the XDG autostart entry elsewhere), with WPF's start-hidden warning; the Deeper switch drives the
    /// shell's rail door. The startup-video
    /// picker is wired to Avalonia's native <c>StorageProvider</c>; choosing a file only stores
    /// the path, playback of it stays with the video engine.
    /// <see cref="OnSectionShown"/> also runs on every Settings-door open, even while the
    /// section remains attached, as on WPF.
    /// </summary>
    public partial class GeneralSettingsSection : UserControl, IAppSettingsSection
    {
        public GeneralSettingsSection()
        {
            InitializeComponent();

            var current = LocalizationManager.Instance.CurrentLanguage;
            for (int i = 0; i < LocalizationManager.AvailableLanguages.Length; i++)
            {
                var (code, displayName, _) = LocalizationManager.AvailableLanguages[i];
                var item = new ComboBoxItem { Tag = code };
                LanguageFlag.Dress(CmbLanguageSetting, item, code, displayName);
                ToolTip.SetTip(item, displayName);
                CmbLanguageSetting.Items.Add(item);
                if (code == current) CmbLanguageSetting.SelectedIndex = i;
            }
            if (CmbLanguageSetting.SelectedIndex < 0) CmbLanguageSetting.SelectedIndex = 0; // WPF PopulateLanguageCombo falls back to the first entry

            CmbLanguageSetting.SelectionChanged += CmbLanguageSetting_SelectionChanged;
            if (SessionAutostart.UsesLoginItems) MacLoginItem.ShowPendingPosition(ChkWinStart);
            ChkWinStart.Click += ChkWinStart_Click;
            ChkStartHidden.Click += ChkStartHidden_Click;
            ChkAutoRun.IsCheckedChanged += ChkAutoRun_Changed;
            ChkVidLaunch.IsCheckedChanged += ChkVidLaunch_Changed;
            ChkShowSessionCountdown.IsCheckedChanged += ChkShowSessionCountdown_Changed;
            ChkEnableDeeper.IsCheckedChanged += ChkEnableDeeper_Changed;
            ChkNeonIcons.IsCheckedChanged += (_, _) => Services.UI.NeonIcons.Set(ChkNeonIcons.IsChecked == true);
            ChkDiscoveriesOnHome.IsCheckedChanged += (_, _) =>
            {
                if (OwnShell is { DiscoveriesOnHome: not null } shell) shell.DiscoveriesOnHome = ChkDiscoveriesOnHome.IsChecked == true;
            };
            BtnSelectStartupVideo.Click += BtnSelectStartupVideo_Click;
            BtnClearStartupVideo.Click += BtnClearStartupVideo_Click;

            OnSectionShown();   // seed from settings; every handler above compares before writing
        }

        private Windows.MainShellWindow? OwnShell =>
            TopLevel.GetTopLevel(this) as Windows.MainShellWindow ?? Windows.MainShellWindow.Current;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
            Services.UI.NeonIcons.Changed += OnNeonIconsChanged;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            Services.UI.NeonIcons.Changed -= OnNeonIconsChanged;
            base.OnDetachedFromVisualTree(e);
        }

        // A mod switch moves the switch too: each mod opens on its own pictures.
        private void OnNeonIconsChanged() =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => ChkNeonIcons.IsChecked = Services.UI.NeonIcons.IsOn);

        private void OnLanguageChanged(object? sender, EventArgs e) =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(RelabelStartupVideo);

        /// <summary>
        /// The startup-video line in the current language (WPF 7.4.7 GeneralSettingsSection.StartupVideoText): the file's
        /// name, "(random)" when none is chosen, or a "not found, pick it again" note when the chosen file is gone
        /// (ccp-bugs #1821). Every place that writes the line goes through here.
        /// </summary>
        internal static string StartupVideoText(string? path)
            => ConditioningControlPanel.Services.Video.StartupVideoChoice.Decide(path, File.Exists) switch
            {
                ConditioningControlPanel.Services.Video.StartupVideoPick.Chosen => Path.GetFileName(path!),
                ConditioningControlPanel.Services.Video.StartupVideoPick.ChosenMissing =>
                    Loc.GetF("startup_video_missing", Path.GetFileName(path!)),
                _ => Loc.Get("label_random"),
            };

        internal void RelabelStartupVideo()
        {
            try { TxtStartupVideo.Text = StartupVideoText(CoreSettings.Current.StartupVideoPath); }
            catch (Exception ex) { Log.Debug("GeneralSettingsSection.RelabelStartupVideo: {E}", ex.Message); }
        }

        /// <summary>The General language surface, owned by the shell's shared language path.</summary>
        internal ComboBox LanguageSelector => CmbLanguageSetting;

        /// <summary>Re-reads the OS startup registration and the startup-video filename.</summary>
        public void OnSectionShown()
        {
            try
            {
                var s = CoreSettings.Current;
                // WPF reconciles RunOnStartup against the OS registration; settings stay the
                // authority: stored ON + entry missing is re-created, an externally added entry adopted.
                var login = SessionAutostart.UsesLoginItems ? MacLoginItem.Status : MacLoginItem.State.Unavailable;
                var registered = SessionAutostart.UsesLoginItems
                    ? login == MacLoginItem.State.Enabled : SessionAutostart.IsRegistered();
                // Login Items can be disabled by the user outside CCP. Opening settings must
                // never register again, including while macOS is waiting for approval.
                if (SessionAutostart.UsesLoginItems)
                {
                    if (s.RunOnStartup != registered && login != MacLoginItem.State.Unavailable)
                    {
                        s.RunOnStartup = registered;
                        CoreSettings.Save();
                    }
                }
                else if (s.RunOnStartup && !registered)
                {
                    if (SessionAutostart.SetStartupState(true)) registered = true;
                    else
                    {
                        s.RunOnStartup = false;
                        CoreSettings.Save();
                        Log.Warning("Settings/General: could not re-create the autostart entry - RunOnStartup cleared");
                        if (TopLevel.GetTopLevel(this) is Window owner)
                            _ = AskAsync(owner, "title_startup_error", "msg_failed_to_update_startup", confirm: false);
                    }
                }
                else if (!s.RunOnStartup && registered)
                {
                    s.RunOnStartup = true;
                    CoreSettings.Save();
                    Log.Information("Settings/General: RunOnStartup adopted from an externally added autostart entry");
                }
                if (SessionAutostart.UsesLoginItems) ChkWinStart.IsChecked = MacLoginItem.Checked(login);
                else Set(ChkWinStart, registered);
                // Assign only on a real difference: these raise IsCheckedChanged, and their
                // handlers are live editors.
                Set(ChkStartHidden, s.StartMinimized);
                Set(ChkAutoRun, s.AutoStartEngine);
                Set(ChkVidLaunch, s.ForceVideoOnLaunch);
                Set(ChkEnableDeeper, s.EnableDeeper);
                Set(ChkShowSessionCountdown, s.ShowSessionCountdown);
                Set(ChkNeonIcons, Services.UI.NeonIcons.IsOn);
                var onHome = OwnShell?.DiscoveriesOnHome;
                RowDiscoveriesOnHome.IsVisible = onHome != null;
                Set(ChkDiscoveriesOnHome, onHome == true);
                TxtStartupVideo.Text = StartupVideoText(s.StartupVideoPath);
                WinterCard.Refresh();
            }
            catch (Exception ex)
            {
                Log.Debug("GeneralSettingsSection.OnSectionShown: {E}", ex.Message);
            }

            static void Set(CheckBox box, bool value)
            {
                if ((box.IsChecked ?? false) != value) box.IsChecked = value;
            }
        }

        private void CmbLanguageSetting_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (CmbLanguageSetting.SelectedItem is not ComboBoxItem selected) return;
            var code = string.IsNullOrWhiteSpace(selected.Tag as string) ? "en" : (string)selected.Tag!;

            // The shell owns the shared writer and re-selects the chrome pill. Keep the direct
            // path for a standalone/headless section, where no shell exists to receive the event.
            if (Shell() is { } shell)
            {
                shell.ApplyLanguageSelection(code);
                return;
            }

            var s = CoreSettings.Current;
            if (s.Language == code) return;
            s.Language = code;
            LocalizationManager.Instance.SetLanguage(code);
            CoreSettings.Save();
        }

        /// <summary>Tests replace the modal (title, message, confirm) -> answer; production shows MessageDialog.</summary>
        internal static Func<string, string, bool, Task<bool>>? DialogOverride { get; set; }

        private static Task<bool> AskAsync(Window? owner, string titleKey, string messageKey, bool confirm)
        {
            var title = Loc.Get(titleKey);
            var message = Loc.Get(messageKey);
            if (DialogOverride is { } o) return o(title, message, confirm);
            if (owner is null) return Task.FromResult(false);
            // WPF MainWindow.UiUpdates.cs:2685-2705: the hidden-start warning is YesNo, the failure OK, both Warning.
            return confirm
                ? Dialogs.MessageDialog.AskYesNoAsync(owner, title, message, Dialogs.MessageIcon.Warning)
                : Dialogs.MessageDialog.ShowAsync(owner, title, message, Dialogs.MessageIcon.Warning);
        }

        private async void ChkWinStart_Click(object? sender, RoutedEventArgs e) => await ApplyWinStartAsync();

        /// <summary>WPF MainWindow.ChkWinStart_Click: warn when hidden is on, register, revert on failure.</summary>
        internal async Task ApplyWinStartAsync()
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var isEnabled = SessionAutostart.UsesLoginItems
                ? MacLoginItem.Requested(MacLoginItem.Status, ChkWinStart.IsChecked)
                : ChkWinStart.IsChecked ?? false;
            if (isEnabled && (ChkStartHidden.IsChecked ?? false)
                && !await AskAsync(owner, "title_startup_warning", "msg_startup_hidden_warning", confirm: true))
            {
                ChkWinStart.IsChecked = false;
                return;
            }

            var s = CoreSettings.Current;
            if (!SessionAutostart.SetFromPreferences(isEnabled))
            {
                if (SessionAutostart.UsesLoginItems && MacLoginItem.Status == MacLoginItem.State.RequiresApproval)
                {
                    if (!isEnabled)
                        await AskAsync(owner, "title_startup_error", "msg_failed_to_update_startup", confirm: false);
                    ChkWinStart.IsChecked = null;
                    s.RunOnStartup = false;
                    CoreSettings.Save();
                    return;
                }
                await AskAsync(owner, "title_startup_error", "msg_failed_to_update_startup", confirm: false);
                ChkWinStart.IsChecked = SessionAutostart.IsRegistered();
                s.RunOnStartup = ChkWinStart.IsChecked ?? false;
                CoreSettings.Save();
                return;
            }
            if (SessionAutostart.UsesLoginItems) ChkWinStart.IsChecked = isEnabled;
            s.RunOnStartup = isEnabled;
            CoreSettings.Save();
        }

        private async void ChkStartHidden_Click(object? sender, RoutedEventArgs e) => await ApplyStartHiddenAsync();

        /// <summary>WPF ChkStartHidden_Click: warn when startup is on (may revert), then persist.</summary>
        internal async Task ApplyStartHiddenAsync()
        {
            var startup = SessionAutostart.UsesLoginItems
                ? MacLoginItem.WarnForHiddenStartup(MacLoginItem.Status, ChkWinStart.IsChecked)
                : ChkWinStart.IsChecked ?? false;
            if (startup && (ChkStartHidden.IsChecked ?? false)
                && !await AskAsync(TopLevel.GetTopLevel(this) as Window, "title_startup_warning", "msg_startup_hidden_warning", confirm: true))
                ChkStartHidden.IsChecked = false;

            var s = CoreSettings.Current;
            var want = ChkStartHidden.IsChecked ?? false;
            if (s.StartMinimized == want) return;
            s.StartMinimized = want;
            CoreSettings.Save();
            Log.Information("Start minimized set to {Enabled} (Settings/General)", want);
        }

        /// <summary>Folder the picker opens in — <c>&lt;effective assets&gt;/videos</c>, as on WPF.</summary>
        internal static string StartupVideoFolder() => Path.Combine(CorePaths.EffectiveAssets, "videos");

        /// <summary>WPF's OpenFileDialog title and filter, as Avalonia picker options.</summary>
        internal static FilePickerOpenOptions BuildStartupVideoPickerOptions() => new()
        {
            Title = Loc.Get("title_select_startup_video"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Video Files")
                {
                    Patterns = new[] { "*.mp4", "*.mov", "*.avi", "*.wmv", "*.mkv", "*.webm" },
                },
                new FilePickerFileType("All Files") { Patterns = new[] { "*" } },
            },
        };

        /// <summary>
        /// Commits a picked file. <paramref name="localPath"/> is null when the user cancelled or
        /// when the pick has no local path (a non-local storage provider - this head can only store
        /// a filesystem path), and then settings and the label are left exactly as they were.
        /// </summary>
        internal void ApplyPickedStartupVideo(string? localPath)
        {
            if (string.IsNullOrWhiteSpace(localPath)) return;
            CoreSettings.Current.StartupVideoPath = localPath;
            TxtStartupVideo.Text = Path.GetFileName(localPath);
            CoreSettings.Save();
            StartupLadder.Inbox.Remove(ConditioningControlPanel.Services.Video.StartupVideoChoice.InboxKey);
            // Filename only: the full path is the user's private library layout.
            Log.Information("Startup video set to {File} (Settings/General)", Path.GetFileName(localPath));
        }

        // Tests replace this only while driving the real button handler; production uses the
        // existing MessageDialog below. Keeping the seam here avoids inventing a second picker API.
        internal static Func<Window, string, string, Task>? PickerFeedbackOverride { get; set; }

        private async void BtnSelectStartupVideo_Click(object? sender, RoutedEventArgs e)
        {
            var top = TopLevel.GetTopLevel(this);
            await SelectStartupVideoAsync(top?.StorageProvider, top as Window);
        }

        /// <summary>Runs the native picker flow used by the button handler.</summary>
        internal async Task SelectStartupVideoAsync(IStorageProvider? provider, Window? owner)
        {
            if (provider is not { CanOpen: true })
            {
                Log.Warning("Startup video picker unavailable: this window has no file-opening storage provider");
                if (owner is not null)
                    await ShowPickerFeedbackAsync(owner, "msg_startup_video_picker_unavailable");
                return;
            }

            IReadOnlyList<IStorageFile> files;
            try
            {
                var options = BuildStartupVideoPickerOptions();
                options.SuggestedStartLocation = await TryGetStartFolderAsync(provider);
                files = await provider.OpenFilePickerAsync(options);
            }
            catch (Exception ex)
            {
                // A failed picker must leave the stored startup video alone, but the user needs to
                // know why the button did not change it.
                Log.Warning("Startup video picker failed: {E}", ex.Message);
                if (owner is not null)
                    await ShowPickerFeedbackAsync(owner, "msg_startup_video_picker_failed");
                return;
            }

            if (files.Count != 1) return;   // genuine cancellation

            string? local;
            try
            {
                local = files[0].TryGetLocalPath();
            }
            catch (Exception ex)
            {
                Log.Warning("Startup video pick path could not be read: {E}", ex.Message);
                if (owner is not null)
                    await ShowPickerFeedbackAsync(owner, "msg_startup_video_picker_failed");
                return;
            }

            if (string.IsNullOrWhiteSpace(local))
            {
                Log.Warning("Startup video pick has no local path; keeping the previous selection");
                if (owner is not null)
                    await ShowPickerFeedbackAsync(owner, "msg_startup_video_requires_local_file");
                return;
            }

            ApplyPickedStartupVideo(local);
        }

        private static Task ShowPickerFeedbackAsync(Window owner, string messageKey)
        {
            var title = Loc.Get("title_select_startup_video");
            var message = Loc.Get(messageKey);
            return PickerFeedbackOverride?.Invoke(owner, title, message)
                ?? Dialogs.MessageDialog.ShowAsync(owner, title, message);
        }

        private static async Task<IStorageFolder?> TryGetStartFolderAsync(IStorageProvider provider)
        {
            try
            {
                var folder = StartupVideoFolder();
                if (!Directory.Exists(folder)) return null;
                return await provider.TryGetFolderFromPathAsync(folder);
            }
            catch (Exception ex)
            {
                Log.Debug("Startup video start folder unavailable: {E}", ex.Message);
                return null;
            }
        }

        private void BtnClearStartupVideo_Click(object? sender, RoutedEventArgs e)
        {
            CoreSettings.Current.StartupVideoPath = null;
            TxtStartupVideo.Text = Loc.Get("label_random");
            CoreSettings.Save();
            StartupLadder.Inbox.Remove(ConditioningControlPanel.Services.Video.StartupVideoChoice.InboxKey);
            Log.Information("Startup video cleared - will use random");
        }

        private void ChkAutoRun_Changed(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            var want = ChkAutoRun.IsChecked ?? false;
            if (s.AutoStartEngine == want) return;   // seeding echo, not a user edit
            s.AutoStartEngine = want;
            CoreSettings.Save();
            Log.Information("Auto-start engine set to {Enabled} (Settings/General)", want);
        }

        private void ChkShowSessionCountdown_Changed(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            var want = ChkShowSessionCountdown.IsChecked ?? false;
            if (s.ShowSessionCountdown == want) return;   // seeding echo, not a user edit
            s.ShowSessionCountdown = want;
            CoreSettings.Save();
            Log.Information("Session countdown set to {Enabled} (Settings/General)", want);
        }

        private void ChkVidLaunch_Changed(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            var want = ChkVidLaunch.IsChecked ?? false;
            if (s.ForceVideoOnLaunch == want) return;
            s.ForceVideoOnLaunch = want;
            CoreSettings.Save();
            Log.Information("Force video on launch set to {Enabled} (Settings/General)", want);
        }

        private void ChkEnableDeeper_Changed(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            var enabled = ChkEnableDeeper.IsChecked ?? true;
            if (s.EnableDeeper == enabled) return;
            s.EnableDeeper = enabled;
            CoreSettings.Save();
            Shell()?.ApplyEnableDeeper();   // the rail door + tab fallback (MainWindow.DeeperTab.cs:132)
        }

        // Logical, not visual: a section on a hidden Settings tab may not be in the visual tree.
        private MainShellWindow? Shell() => this.FindLogicalAncestorOfType<MainShellWindow>()
            ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
                ?.MainWindow as MainShellWindow;
    }
}
