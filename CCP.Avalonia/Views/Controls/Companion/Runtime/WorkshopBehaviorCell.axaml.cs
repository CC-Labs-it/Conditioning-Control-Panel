using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime
{
    /// <summary>
    /// Z8 · BEHAVIOR, ported from the WPF head with its settings logic restored against
    /// <see cref="CoreSettings"/>.
    ///
    /// <para>On WPF the cell forwards to MainWindow, which writes App.Settings. Four of those
    /// forwards are pure settings writes (MainWindow.Patreon.cs:1176/1188/1834/1870) and happen
    /// here directly; the seed they need came from MainWindow.Patreon.cs:1031-1040, which this head
    /// has no equivalent of, so it is folded into <see cref="SyncFromSettings"/>.</para>
    ///
    /// <para>What stays an event: the two shortcut pills (their real editor is MainWindow's
    /// ChatShortcutCaptureDialog flow, which also re-arms Win32 hotkeys). Browser pause forwards
    /// to the shell's live Home browser, without changing saved settings.</para>
    /// </summary>
    public partial class WorkshopBehaviorCell : UserControl
    {
        private bool _isLoading = true;

        public event EventHandler? ChatShortcutRequested;
        public event EventHandler? CameraShortcutRequested;

        public WorkshopBehaviorCell()
        {
            // InitializeComponent, not AvaloniaXamlLoader.Load: only the generated one assigns the
            // x:Name fields, and the seed below reads them.
            InitializeComponent();

            SliderIdleIntervalCompanion.ValueChanged += SliderIdleInterval_ValueChanged;
            SliderBubbleDurationCompanion.ValueChanged += SliderBubbleDuration_ValueChanged;
            SliderVoiceLevelCompanion.ValueChanged += SliderVoiceLevel_ValueChanged;

            BtnChatShortcut.Click += (_, _) => ChatShortcutRequested?.Invoke(this, EventArgs.Empty);
            BtnCameraShortcut.Click += (_, _) => CameraShortcutRequested?.Invoke(this, EventArgs.Empty);

            // WPF wired Checked/Unchecked separately; Avalonia has one event for both.
            ChkMuteWhispersCompanion.IsCheckedChanged += ChkMuteWhispers_Changed;
            ChkVoiceLinesCompanion.IsCheckedChanged += ChkVoiceLines_Changed;
            ChkTubeMidnightGlass.IsCheckedChanged += ChkTubeMidnightGlass_Changed;
            ChkTubeNeonGlass.IsCheckedChanged += ChkTubeNeonGlass_Changed;
            ChkPauseBrowserCompanion.IsCheckedChanged +=
                async (_, _) =>
                {
                    if (_isLoading) return;
                    var paused = ChkPauseBrowserCompanion.IsChecked == true;
                    if (TopLevel.GetTopLevel(this) is Windows.MainShellWindow shell)
                    {
                        await shell.SetBrowserPausedFromWorkshopAsync(paused);
                        shell.Tube?.SetBrowserPaused(paused);
                    }
                };

            ChkIdleVoiceEngineOffCompanion.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.CompanionSpeaksIdleWhenEngineOff = ChkIdleVoiceEngineOffCompanion.IsChecked == true;
                CoreSettings.Save();
            };
            SyncFromSettings();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnCurrentReplaced;
            // The midnight glass is the one row here whose ENABLED state can change while the app is
            // running (the player buys it at the Prize Counter in another window), so the whole cell
            // is re-read on every reveal rather than seeded once at startup.
            SyncFromSettings();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnCurrentReplaced;
            base.OnDetachedFromVisualTree(e);
        }

        // A cloud restore or a factory reset swaps the instance; repaint from it, on the UI thread.
        private void OnCurrentReplaced() => Dispatcher.UIThread.Post(SyncFromSettings);

        internal void SyncFromSettings()
        {
            _isLoading = true;
            try
            {
                var s = CoreSettings.Current;

                // "Muted" is its own flag, not the inverse of the enable (AppSettings.SubAudioMuted).
                ChkMuteWhispersCompanion.IsChecked = s.SubAudioMuted;
                ChkVoiceLinesCompanion.IsChecked = s.CompanionVoiceLinesMuted;
                ChkIdleVoiceEngineOffCompanion.IsChecked = s.CompanionSpeaksIdleWhenEngineOff;

                // Labels set explicitly rather than left to ValueChanged, which _isLoading blocks.
                SliderIdleIntervalCompanion.Value = s.IdleGiggleIntervalSeconds;
                TxtIdleIntervalCompanion.Text = $"{s.IdleGiggleIntervalSeconds}s";
                SliderBubbleDurationCompanion.Value = s.BubbleDurationSeconds;
                TxtBubbleDurationCompanion.Text = $"{(int)s.BubbleDurationSeconds}s";
                SliderVoiceLevelCompanion.Value = s.CompanionVoiceLevel;
                TxtVoiceLevelCompanion.Text = s.CompanionVoiceLevel.ToString();

                // The chat pill's label. WPF's RefreshChatShortcutLabel writes THIS TextBlock and
                // the Devices one from the same combo (MainWindow.SessionIO.cs:1326/1332); the
                // markup's "Ctrl+T" is only the design-time placeholder, and leaving it there once
                // the cell is on screen would show every user the default whatever they had bound.
                RefreshChatShortcutLabel();

                // WPF MainWindow.SessionIO.cs:1381: the camera pill reports the saved combo too.
                TxtCameraShortcutLabel.Text = Windows.MainShellWindow.CameraShortcutChord;

                // ChkPauseBrowserCompanion is deliberately NOT seeded: WPF restores it only from a
                // session snapshot (MainWindow.Patreon.cs:1923), never from settings.

                // Paint the midnight-glass row from the two facts that govern it: does the player own
                // tube_midnight, and did they ask for it. Ownership failing to read answers "no",
                // which greys the row - the honest state for a prize we cannot prove was sold.
                // WPF WorkshopBehaviorCell.xaml.cs:32 WalletOwnsSku: the open Arcademy's live wallet, else the saved file.
                bool owned = global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.ArcademyWalletOwnsSku(
                    global::ConditioningControlPanel.Services.Arcademy.ArcademyEconomy.SkuTubeMidnight);
                ChkTubeMidnightGlass.IsEnabled = owned;
                ChkTubeMidnightGlass.IsChecked = owned && s.TubeMidnightGlass;
                // WPF 7.4.7 WorkshopBehaviorCell.xaml.cs:39: the neon glass is free, so its row is always enabled;
                // it only mirrors the pick.
                ChkTubeNeonGlass.IsChecked = s.TubeNeonGlass;
            }
            catch (Exception ex)
            {
                // A cosmetic row never gets to break the Workshop.
                Log.Debug(ex, "WorkshopBehaviorCell.SyncFromSettings failed");
            }
            finally { _isLoading = false; }
        }

        // WPF MainWindow.Patreon.cs:2179: mirror without dispatching a second pause.
        internal void SetPauseBrowserChecked(bool paused)
        {
            var loading = _isLoading;
            _isLoading = true;
            try { ChkPauseBrowserCompanion.IsChecked = paused; }
            finally { _isLoading = loading; }
        }

        // WPF MainWindow.Patreon.cs:2243 SyncWhispersUI: the mute box re-reads SubAudioMuted without
        // writing it back (the caller already saved it).
        internal void SetMuteWhispersChecked(bool muted)
        {
            var loading = _isLoading;
            _isLoading = true;
            try { ChkMuteWhispersCompanion.IsChecked = muted; }
            finally { _isLoading = loading; }
        }

        /// <summary>
        /// Repaints the chat pill from the saved combo. Called on every sync and again by the host
        /// after a rebind — WPF's MainWindow.SessionIO.cs:1326 does exactly this to the same
        /// TextBlock. The literal in the markup is a placeholder, not a binding, so assigning
        /// .Text here is safe (nothing on this control carries {loc:Str}).
        /// </summary>
        internal void RefreshChatShortcutLabel() =>
            TxtChatShortcutLabel.Text = AvatarTube.AvatarTubeWindow.FormatChatShortcut();

        private void SliderIdleInterval_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var value = (int)SliderIdleIntervalCompanion.Value;
            TxtIdleIntervalCompanion.Text = $"{value}s";
            CoreSettings.Current.IdleGiggleIntervalSeconds = value;
            Views.AvatarTube.AvatarTubeWindow.Live?.RestartIdleTimer();
            CoreSettings.Save();

        }

        private void SliderBubbleDuration_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var value = SliderBubbleDurationCompanion.Value;
            TxtBubbleDurationCompanion.Text = $"{(int)value}s";
            CoreSettings.Current.BubbleDurationSeconds = value;
            CoreSettings.Save();
        }

        private void SliderVoiceLevel_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var value = (int)Math.Round(SliderVoiceLevelCompanion.Value);
            TxtVoiceLevelCompanion.Text = value.ToString();
            CoreSettings.Current.CompanionVoiceLevel = value;
            CoreSettings.Save();
        }

        private void ChkMuteWhispers_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            // Flips the dedicated MUTE, not SubAudioEnabled - see AppSettings.SubAudioMuted. Mute is
            // a comfort/safety reflex and stays available during a session; the whispers ENABLE is
            // part of the prescribed dose and is locked while one runs.
            CoreSettings.Current.SubAudioMuted = ChkMuteWhispersCompanion.IsChecked == true;
            CoreSettings.Save();
            // WPF MainWindow.Patreon.cs:2119: refresh the open tube's whisper mute item.
            (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.Tube?.UpdateQuickMenuState();
        }

        // #846: mute only the spoken voicelines - the bubble, its text and the giggle cues stay.
        private void ChkVoiceLines_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.CompanionVoiceLinesMuted = ChkVoiceLinesCompanion.IsChecked == true;
            CoreSettings.Save();
        }

        private void ChkTubeMidnightGlass_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            bool on = ChkTubeMidnightGlass.IsChecked == true;
            CoreSettings.Current.TubeMidnightGlass = on;
            if (on) TurnOtherGlassOff(neon: true);
            CoreSettings.Save();
            // Repaint the open tube's glass now, as WPF does. Live is null on a headless render
            // and before the shell builds a tube, which is exactly "nothing to refresh".
            AvatarTube.AvatarTubeWindow.Live?.RefreshTubeGlass();
        }

        /// <summary>TUBE GLASS: NEON (WPF 7.4.7 WorkshopBehaviorCell.xaml.cs:69). The original tube art, free for
        /// everyone; saved like the midnight pick and repainted at once. Switching it on switches midnight off.</summary>
        private void ChkTubeNeonGlass_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            bool on = ChkTubeNeonGlass.IsChecked == true;
            CoreSettings.Current.TubeNeonGlass = on;
            if (on) TurnOtherGlassOff(neon: false);
            CoreSettings.Save();
            AvatarTube.AvatarTubeWindow.Live?.RefreshTubeGlass();
        }

        /// <summary>One glass at a time (WPF TurnOtherGlassOff): clear the other pick and its toggle without
        /// re-entering its handler (the loading guard swallows the change it raises).</summary>
        private void TurnOtherGlassOff(bool neon)
        {
            var s = CoreSettings.Current;
            var was = _isLoading;
            _isLoading = true;
            try
            {
                if (neon) { s.TubeNeonGlass = false; ChkTubeNeonGlass.IsChecked = false; }
                else { s.TubeMidnightGlass = false; ChkTubeMidnightGlass.IsChecked = false; }
            }
            finally { _isLoading = was; }
        }
    }
}
