using System;
using System.Windows;
using System.Windows.Controls;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Views.Controls.AppSettingsSections
{
    /// <summary>
    /// Settings card for the winter dressing (brief handoff-1201/WINTER-BRIEF.md, ownership addenda: lane 1).
    /// Visible only while the season runs. Each switch saves and calls <see cref="WinterSeason.RaiseChanged"/>;
    /// the sounds switch is the inverse of <see cref="WinterAudio.Muted"/>.
    /// </summary>
    public partial class WinterSettingsCard : UserControl
    {
        // True while the XAML builds: IsChecked="True" fires Checked before the later switches exist.
        private bool _loading = true;

        public WinterSettingsCard()
        {
            InitializeComponent();
            _loading = false;
            Loaded += (_, _) => { WinterSeason.Changed += OnExternal; WinterAudio.MutedChanged += OnExternal; Refresh(); };
            Unloaded += (_, _) => { WinterSeason.Changed -= OnExternal; WinterAudio.MutedChanged -= OnExternal; };
            IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        }

        private void OnExternal()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Refresh)); return; }
            Refresh();
        }

        private void Refresh()
        {
            _loading = true;
            try
            {
                Visibility = WinterSeason.SeasonActive ? Visibility.Visible : Visibility.Collapsed;
                var s = App.Settings?.Current;
                ChkWinterLook.IsChecked = s?.WinterLook ?? true;
                ChkWinterSnowfall.IsChecked = s?.WinterSnowfall ?? true;
                ChkWinterHeavy.IsChecked = s?.WinterHeavySnow ?? false;
                ChkWinterSounds.IsChecked = !WinterAudio.Muted;
            }
            catch { }
            finally { _loading = false; }
        }

        private void Chk_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || ChkWinterLook == null || ChkWinterSnowfall == null || ChkWinterHeavy == null || ChkWinterSounds == null) return;
            var s = App.Settings?.Current;
            if (s == null) return;
            if (ReferenceEquals(sender, ChkWinterSounds))
            {
                WinterAudio.Muted = ChkWinterSounds.IsChecked != true; // saves itself
            }
            else
            {
                s.WinterLook = ChkWinterLook.IsChecked == true;
                s.WinterSnowfall = ChkWinterSnowfall.IsChecked == true;
                s.WinterHeavySnow = ChkWinterHeavy.IsChecked == true;
                App.Settings?.Save();
            }
            WinterSeason.RaiseChanged();
        }
    }
}
