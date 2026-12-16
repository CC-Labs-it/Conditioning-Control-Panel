using System;
using System.Windows;
using System.Windows.Data;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Season;
using Serilog;

namespace ConditioningControlPanel.Launcher;

/// <summary>
/// The speaker button in the title bar. It is a door to THE one mute, <see cref="WinterAudio.Muted"/>
/// (handoff-1201/WINTER-SFX-DESIGN.md section 9): the radio, every winter sound and the launcher's own cues
/// (hover melody, clicks, open and exit stings) all follow it. A session or a game keeps its voice, and the
/// master volume lives behind the Media button.
///
/// <para>WinterAudio.Muted is the single truth. A click here flips it, and only a click: nothing re-syncs it
/// from <c>AppSettings.LauncherSoundEnabled</c> on load. The icon reads WinterAudio.Muted and repaints on
/// <see cref="WinterAudio.MutedChanged"/>, so a mute from the radio pill or the Settings row shows here too,
/// and <c>LauncherSoundEnabled</c> (read by <see cref="LauncherSfx"/> before any cue) follows the mute.</para>
/// </summary>
public partial class LauncherWindow
{
    /// <summary>Called from the constructor: paint the button to match the mute and follow it from now on.</summary>
    private void SetUpSoundButton()
    {
        try
        {
            PaintSoundButton();
            WinterAudio.MutedChanged += OnWinterMutedChanged;
            Closed += (_, _) => WinterAudio.MutedChanged -= OnWinterMutedChanged;
        }
        catch (Exception ex) { Log.Debug(ex, "[Launcher] sound button not painted"); }
    }

    private void BtnSound_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = App.Settings?.Current;
            if (settings == null) return;

            bool mute = !WinterAudio.Muted;
            settings.LauncherSoundEnabled = !mute;
            WinterAudio.Muted = mute;   // saves itself; MutedChanged repaints this button and the radio pill

            // Unmuting answers with one note, so the button proves itself: in the season that is the winter
            // sounds' quiet tink (played on MutedChanged), otherwise the launcher click. Muting stays quiet.
            if (!mute && !WinterSeason.IsOn) LauncherSfx.Click();
        }
        catch (Exception ex) { Log.Debug(ex, "[Launcher] sound not toggled"); }
    }

    private void OnWinterMutedChanged()
    {
        void Apply()
        {
            try
            {
                var settings = App.Settings?.Current;
                if (settings != null) settings.LauncherSoundEnabled = !WinterAudio.Muted;   // the launcher cues follow the one mute
                PaintSoundButton();
            }
            catch (Exception ex) { Log.Debug(ex, "[Launcher] sound button not repainted"); }
        }
        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke((Action)Apply);
    }

    private void PaintSoundButton()
    {
        var on = !WinterAudio.Muted;

        SoundWaves.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SoundSlash.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        SoundCone.Opacity = on ? 1.0 : 0.45;
        BindSoundTooltip();
    }

    /// <summary>
    /// The tooltip for the state the button is in. BOUND, not assigned: the launcher can send you
    /// to the panel where the language picker lives and take you back without being rebuilt, and
    /// LocalizationManager raises PropertyChanged("Item[]") on a switch, so an indexer binding
    /// follows the new language by itself. Assigning the string would freeze it in the old one.
    /// </summary>
    private void BindSoundTooltip()
    {
        var key = !WinterAudio.Muted
            ? "launcher_sound_mute"
            : "launcher_sound_unmute";

        BindingOperations.SetBinding(BtnSound, FrameworkElement.ToolTipProperty,
            new Binding($"[{key}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
    }
}
