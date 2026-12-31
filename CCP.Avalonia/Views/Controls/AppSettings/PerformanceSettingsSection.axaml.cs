using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Serilog;
using ConditioningControlPanel.Services.Safety;
using WpfPlacement = ConditioningControlPanel.Avalonia.Controls.WpfPlacement;
using WpfPlacementMode = ConditioningControlPanel.Avalonia.Controls.WpfPlacementMode;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings
{
    /// <summary>
    /// SETTINGS ▸ PERFORMANCE, ported from the WPF head, settings logic restored against
    /// <see cref="CoreSettings"/>. Five forwards that on WPF hop through MainWindow only to write
    /// a setting write it here directly; the do-not-disturb rows are the same live editors they
    /// were. The <c>_isLoading</c> seed guard is kept: Avalonia raises IsCheckedChanged on a
    /// programmatic set exactly as WPF raised Checked, and a seed without it saves defaults over
    /// the user's file.
    ///
    /// A motion-level change re-evaluates the loaded ambient loops through
    /// <see cref="global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.MotionGateChanged"/>, as WPF's
    /// MainWindow.CmbMotionLevel_SelectionChanged did. The DND app picker and the guard read
    /// Platform/Win32Windows on Windows and X11 window owners elsewhere; the guard itself is Core DndGuard.
    /// </summary>
    public partial class PerformanceSettingsSection : UserControl, IAppSettingsSection
    {
        private bool _isLoading = true;

        public PerformanceSettingsSection()
        {
            // InitializeComponent, not AvaloniaXamlLoader.Load: only the generated one assigns the
            // x:Name fields, and the seed below reads them.
            InitializeComponent();
            FillGentleChoices();
            SyncFromSettings();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnCurrentReplaced;
            HookSettings();
            SyncFromSettings();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnCurrentReplaced;
            UnhookSettings();
            base.OnDetachedFromVisualTree(e);
        }

        // A cloud restore or a factory reset swaps the instance; repaint from it, on the UI thread.
        private void OnCurrentReplaced() => Dispatcher.UIThread.Post(() => { HookSettings(); SyncFromSettings(); });

        private Models.AppSettings? _hooked;

        private void HookSettings()
        {
            UnhookSettings();
            _hooked = CoreSettings.Current;
            _hooked.PropertyChanged += OnSettingsPropertyChanged;
        }

        private void UnhookSettings()
        {
            if (_hooked != null) _hooked.PropertyChanged -= OnSettingsPropertyChanged;
            _hooked = null;
        }

        /// <summary>WPF :68 (7.1.5 review fix): Settings is one scrolling page, and
        /// VideoForceHardwareDecoding has a second live editor on it (Monitors). This box follows
        /// that one the way Monitors follows this box.</summary>
        private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(Models.AppSettings.VideoForceHardwareDecoding) or nameof(Models.AppSettings.LighterEffects))
                Dispatcher.UIThread.Post(SyncFromSettings);
        }

        // WPF IsVisibleChanged re-seeds on every Settings-door open.
        public void OnSectionShown() => SyncFromSettings();

        internal void SyncFromSettings()
        {
            var s = CoreSettings.Current;
            _isLoading = true;
            try
            {
                ChkPerformanceMode.IsChecked = s.PerformanceMode;
                ChkAutoPerformance.IsChecked = s.AutoPerformanceMode;
                ChkUnifiedOverlay.IsChecked = s.UnifiedOverlayHost;
                ChkVideoHwDecode.IsChecked = s.VideoForceHardwareDecoding;
                ChkGentleVisuals.IsChecked = s.GentleVisuals;
                PnlGentleChoices.IsVisible = s.GentleVisuals;
                CmbGentleFade.SelectedIndex = NearestIndex(GentleVisuals.FadeChoices, s.GentleFadeSeconds);
                CmbGentleSpeed.SelectedIndex = NearestIndex(GentleVisuals.SpeedChoices, s.GentleSpeed);
                ChkPinkComfortLimit.IsChecked = s.PinkComfortLimitOn;
                PnlPinkComfortLimit.IsVisible = s.PinkComfortLimitOn;
                SliderPinkComfortLimit.Value = s.PinkComfortLimitPct;
                TxtPinkComfortLimit.Text = $"{s.PinkComfortLimitPct}%";
                // MotionLevel's ordinal IS the item index (Full=0, Reduced=1, Off=2). Clamped rather
                // than trusted so a settings file from a future build cannot throw here.
                var index = (int)s.MotionLevel;
                CmbMotionLevel.SelectedIndex = index >= 0 && index < CmbMotionLevel.ItemCount ? index : 0;
                // Lighter effects (Linux only; WPF has no such row): ordinal IS the item index (Auto=0, On=1, Off=2).
                RowLighterEffects.IsVisible = global::ConditioningControlPanel.Avalonia.Platform.SoftwareRender.LinuxTier;
                var lighter = (int)s.LighterEffects;
                CmbLighterEffects.SelectedIndex = lighter >= 0 && lighter < CmbLighterEffects.ItemCount ? lighter : 0;
                // Back Room effects intensity: ordinal IS the item index (Calm=0, Normal=1, Full=2).
                var fx = (int)s.BackRoomFxIntensity;
                CmbBackRoomFxIntensity.SelectedIndex = fx >= 0 && fx < CmbBackRoomFxIntensity.ItemCount ? fx : 1;
                // The textbox is a VIEW of the normalised list, repainted from settings rather than
                // left holding whatever was last typed.
                TxtDndProcesses.Text = DndProcessList.Format(s.DndProcessList);
                ChkDndSuppressVideos.IsChecked = s.DndSuppressVideos;
                ChkDndSuppressFlashes.IsChecked = s.DndSuppressFlashes;
            }
            finally { _isLoading = false; }
        }

        private void FillGentleChoices()
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            foreach (var f in GentleVisuals.FadeChoices)
                CmbGentleFade.Items.Add(f.ToString("0.##", culture) + " s");
            foreach (var v in GentleVisuals.SpeedChoices)
                CmbGentleSpeed.Items.Add(v.ToString("0.##", culture) + "x");
        }

        internal static int NearestIndex(double[] choices, double value)
        {
            var best = 0;
            for (var i = 1; i < choices.Length; i++)
                if (Math.Abs(choices[i] - value) < Math.Abs(choices[best] - value)) best = i;
            return best;
        }

        private void ChkGentleVisuals_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (s == null) return;
            s.GentleVisuals = ChkGentleVisuals.IsChecked == true;
            PnlGentleChoices.IsVisible = s.GentleVisuals;
            Log.Information("Gentle visuals set to {On}", s.GentleVisuals);
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            CoreSettings.Save();
        }

        private void CmbGentle_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (s == null) return;
            if (CmbGentleFade.SelectedIndex >= 0)
                s.GentleFadeSeconds = GentleVisuals.FadeChoices[CmbGentleFade.SelectedIndex];
            if (CmbGentleSpeed.SelectedIndex >= 0)
                s.GentleSpeed = GentleVisuals.SpeedChoices[CmbGentleSpeed.SelectedIndex];
            CoreSettings.Save();
        }

        /// <summary>
        /// Accessibility, "Limit pink filter to" (WPF 91938be4d0). The Super fog picks a change up on
        /// its next tick by itself; the tint windows are steady, so they are repainted here.
        /// </summary>
        private void ChkPinkComfortLimit_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (s == null) return;
            s.PinkComfortLimitOn = ChkPinkComfortLimit.IsChecked == true;
            PnlPinkComfortLimit.IsVisible = s.PinkComfortLimitOn;
            Log.Information("Pink filter limit set to {On} at {Pct}%", s.PinkComfortLimitOn, s.PinkComfortLimitPct);
            CoreSettings.Save();
            RepaintPinkTint();
        }

        private void SliderPinkComfortLimit_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            int v = ConditioningControlPanel.Looks.PinkComfort.ClampPct((int)Math.Round(e.NewValue));
            if (TxtPinkComfortLimit != null) TxtPinkComfortLimit.Text = $"{v}%";
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (s == null || s.PinkComfortLimitPct == v) return;
            s.PinkComfortLimitPct = v;
            CoreSettings.Save();
            RepaintPinkTint();
        }

        private void RepaintPinkTint()
        {
            try { global::ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Refresh(this); }
            catch (Exception ex) { Log.Debug("Pink filter limit: repaint failed: {Error}", ex.Message); }
        }

        private void ChkPerformanceMode_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.PerformanceMode = ChkPerformanceMode.IsChecked ?? false;
            Log.Information("Performance mode set to {Enabled}", CoreSettings.Current.PerformanceMode);
            CoreSettings.Save();
            // The tier feeds Env.AllowAmbientLoops/AllowGlow, so running loops re-read it now
            // (improvement: WPF re-evaluated only on the next activation).
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        }

        private void ChkAutoPerformance_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.AutoPerformanceMode = ChkAutoPerformance.IsChecked ?? true;
            Log.Information("Auto performance mode set to {Enabled}", CoreSettings.Current.AutoPerformanceMode);
            CoreSettings.Save();
            // The tier feeds Env.AllowAmbientLoops, so running loops re-read it now (WPF MainWindow.UiUpdates.cs:2350
            // MotionFx.RaiseAmbientChanged). The snow follows through that one raise, as WPF's WinterSeason follows
            // MotionFx.AmbientChanged (App.SeedWinter hooks MotionGateChanged), never a second direct raise.
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        }

        private void ChkUnifiedOverlay_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.UnifiedOverlayHost = ChkUnifiedOverlay.IsChecked ?? true;
            Log.Information("Unified overlay renderer set to {Enabled}", CoreSettings.Current.UnifiedOverlayHost);
            CoreSettings.Save();
        }

        private void ChkVideoHwDecode_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.VideoForceHardwareDecoding = ChkVideoHwDecode.IsChecked ?? false;
            Log.Information("Force video hardware decoding set to {Enabled}", CoreSettings.Current.VideoForceHardwareDecoding);
            CoreSettings.Save();
        }

        private void CmbMotionLevel_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            var level = CmbMotionLevel.SelectedIndex switch
            {
                1 => MotionLevel.Reduced,
                2 => MotionLevel.Off,
                _ => MotionLevel.Full,
            };
            CoreSettings.Current.MotionLevel = level;
            Log.Information("Motion level set to {Level}", level);
            CoreSettings.Save();
            // WPF stops the running ambient loops here (Reduced/Off) and re-arms them on Full.
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        }

        /// <summary>
        /// Settings ▸ Performance ▸ Lighter effects (Avalonia only; lane perf). The tier, the marquee's beat,
        /// the tube's bob and the launcher edge all re-read it through the motion gate, live.
        /// </summary>
        private void CmbLighterEffects_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            int i = CmbLighterEffects.SelectedIndex;
            if (i < 0) return;
            var mode = (LighterEffectsMode)i;
            if (CoreSettings.Current.LighterEffects == mode) return;
            CoreSettings.Current.LighterEffects = mode;
            Log.Information("Lighter effects set to {Mode} (applied {Applied})", mode,
                global::ConditioningControlPanel.Avalonia.Platform.SoftwareRender.FloorActive);
            CoreSettings.Save();
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
        }

        /// <summary>No shell twin on WPF either: the Back Room reads it off settings on every fire.</summary>
        private void CmbBackRoomFxIntensity_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            int i = CmbBackRoomFxIntensity.SelectedIndex;
            if (i < 0) return;
            CoreSettings.Current.BackRoomFxIntensity = (global::ConditioningControlPanel.Services.BackRoom.BackRoomFxIntensity)i;
            CoreSettings.Save();
        }

        private void TxtDndProcesses_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            var parsed = DndProcessList.Parse(TxtDndProcesses.Text);
            CoreSettings.Current.DndProcessList = parsed;
            CoreSettings.Save();
            _isLoading = true;
            try { TxtDndProcesses.Text = DndProcessList.Format(parsed); }
            finally { _isLoading = false; }
        }

        private void ChkDndSuppressVideos_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.DndSuppressVideos = ChkDndSuppressVideos.IsChecked == true;
            CoreSettings.Save();
        }

        private void ChkDndSuppressFlashes_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.DndSuppressFlashes = ChkDndSuppressFlashes.IsChecked == true;
            CoreSettings.Save();
        }

        /// <summary>The picker's source (user32 main windows on Windows, X11 window owners elsewhere).
        /// A seam so tests never read the desktop.</summary>
        internal static Func<List<string>> RunningApps = Platform.Win32Windows.RunningAppsSource;

        private bool _dndPickerLoading;

        /// <summary>The latest in-flight DND app-picker scan (tests await it).</summary>
        internal Task DndPickerTask { get; private set; } = Task.CompletedTask;

        /// <summary>
        /// WPF BtnDndPickApp_Click (:172): a menu of every process that owns a window; already-listed
        /// ones are ticked and inert, a pick appends to the list. Enumerated off the UI thread so
        /// X11/Wayland compositor IPC never freezes Settings.
        /// </summary>
        private void BtnDndPickApp_Click(object? sender, RoutedEventArgs e) =>
            DndPickerTask = OpenDndPickerAsync();

        private async Task OpenDndPickerAsync()
        {
            if (_dndPickerLoading) return;
            _dndPickerLoading = true;
            try
            {
                var source = RunningApps;
                var running = await Task.Run(source);
                if (VisualRoot == null) return;
                Log.Information("[DND] app picker opened: {Apps}", string.Join(", ", running));
                var menu = WpfPlacement.Apply(new ContextMenu { MaxHeight = 420 }, WpfPlacementMode.Bottom);   // WPF Bottom: left edges level
                if (running.Count == 0)
                {
                    menu.Items.Add(new MenuItem { Header = Loc.Get("set2_dnd_pick_empty"), IsEnabled = false });
                }
                else
                {
                    var already = CoreSettings.Current.DndProcessList ?? new List<string>();
                    foreach (var name in running)
                    {
                        // A TextBlock header: a bare string would lose its first '_' as an access key.
                        var item = new MenuItem { Header = new TextBlock { Text = name } };
                        if (already.Contains(name, StringComparer.OrdinalIgnoreCase))
                        {
                            item.ToggleType = MenuItemToggleType.CheckBox;
                            item.IsChecked = true;
                            item.IsEnabled = false;
                        }
                        else
                        {
                            var picked = name;
                            item.Click += (_, _) => AddDndProcess(picked);
                        }
                        menu.Items.Add(item);
                    }
                }
                PickerMenu = menu;
                menu.Open(BtnDndPickApp);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[DND] app picker failed to open");
            }
            finally
            {
                _dndPickerLoading = false;
            }
        }

        /// <summary>The last menu the picker opened (tests read it).</summary>
        internal ContextMenu? PickerMenu { get; private set; }

        /// <summary>Appends one picked process and repaints the box. Re-parses the BOX, not the stored
        /// list, so an edit not yet blurred out of is kept (WPF AddDndProcess :223).</summary>
        private void AddDndProcess(string processName)
        {
            var list = DndProcessList.Parse(TxtDndProcesses.Text);
            var name = DndProcessList.Normalize(processName);
            if (name.Length == 0) return;
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
            CoreSettings.Current.DndProcessList = list;
            CoreSettings.Save();
            _isLoading = true;
            try { TxtDndProcesses.Text = DndProcessList.Format(list); }
            finally { _isLoading = false; }
        }
    }
}
