using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Controls/AppSettings/WinterSettingsCard.xaml.cs.
    /// Visible only while the season runs. Each switch saves and calls <see cref="WinterSeason.RaiseChanged"/>;
    /// the sounds switch is the inverse of <see cref="WinterAudio.Muted"/>.
    /// </summary>
    public partial class WinterSettingsCard : UserControl
    {
        // True while the XAML builds: IsChecked="True" fires IsCheckedChanged before later switches exist (30a8e20b7a).
        private bool _loading = true;

        public WinterSettingsCard()
        {
            InitializeComponent();
            Refresh();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            WinterSeason.Changed += OnExternal;
            WinterAudio.MutedChanged += OnExternal;
            Refresh();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            WinterSeason.Changed -= OnExternal;
            WinterAudio.MutedChanged -= OnExternal;
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && IsVisible && !_loading)
                Refresh();
        }

        private void OnExternal()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Refresh); return; }
            Refresh();
        }

        internal void Refresh()
        {
            _loading = true;
            try
            {
                IsVisible = WinterSeason.SeasonActive;
                var s = CoreSettings.Current;
                ChkWinterLook.IsChecked = s.WinterLook;
                ChkWinterSnowfall.IsChecked = s.WinterSnowfall;
                ChkWinterHeavy.IsChecked = s.WinterHeavySnow;
                ChkWinterSounds.IsChecked = !WinterAudio.Muted;
            }
            catch (Exception ex) { Diag.Swallowed(ex, "WinterSettingsCard.Refresh"); }
            finally { _loading = false; }
        }

        private void Chk_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading || ChkWinterLook == null || ChkWinterSnowfall == null || ChkWinterHeavy == null || ChkWinterSounds == null) return;
            var s = CoreSettings.Current;
            if (ReferenceEquals(sender, ChkWinterSounds))
            {
                WinterAudio.Muted = ChkWinterSounds.IsChecked != true; // saves itself
            }
            else
            {
                s.WinterLook = ChkWinterLook.IsChecked == true;
                s.WinterSnowfall = ChkWinterSnowfall.IsChecked == true;
                s.WinterHeavySnow = ChkWinterHeavy.IsChecked == true;
                CoreSettings.Save();
            }
            WinterSeason.RaiseChanged();
        }
    }
}
