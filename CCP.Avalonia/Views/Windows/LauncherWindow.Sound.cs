// PORTED from WPF LauncherWindow.Sound.cs:25-94 (74054f1a8f): speaker button flips WinterAudio.Muted
// and repaints on WinterAudio.MutedChanged so radio pill, settings card, and launcher cues stay in sync.
using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Season;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class LauncherWindow
    {
        private void SetUpSoundButton()
        {
            PaintSoundButton();
            WinterAudio.MutedChanged += OnWinterMutedChanged;
            Closed += (_, _) => WinterAudio.MutedChanged -= OnWinterMutedChanged;
        }

        private void BtnSound_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                bool mute = !WinterAudio.Muted;
                CoreSettings.Current.LauncherSoundEnabled = !mute;
                WinterAudio.Muted = mute;
            }
            catch (Exception ex) { Log.Warning(ex, "[Launcher] toggling WinterAudio.Muted failed"); }
        }

        private void OnWinterMutedChanged()
        {
            void Apply()
            {
                CoreSettings.Current.LauncherSoundEnabled = !WinterAudio.Muted;
                PaintSoundButton();
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }

        /// <summary>WPF PaintSoundButton; the tooltip is bound so a language switch follows it.</summary>
        private void PaintSoundButton()
        {
            var on = !WinterAudio.Muted;
            SoundWaves.IsVisible = on;
            SoundSlash.IsVisible = !on;
            SoundCone.Opacity = on ? 1.0 : 0.45;
            BtnSound.Bind(ToolTip.TipProperty, new Binding($"[{(on ? "launcher_sound_mute" : "launcher_sound_unmute")}]")
                { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        }
    }
}
