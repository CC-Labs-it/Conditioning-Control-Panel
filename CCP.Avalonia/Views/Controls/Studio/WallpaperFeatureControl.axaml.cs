using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using SettingsModel = ConditioningControlPanel.Models.AppSettings;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Studio
{
    /// <summary>
    /// PORTED from WPF <c>Views/Controls/Studio/WallpaperFeatureControl.xaml.cs</c> (7.4.5), lane W of the parity
    /// push (2026-12-09). STUDIO RACK · WALLPAPER: master toggle, a mutually exclusive Static / Dynamic / Own image
    /// mode (three buttons, the selected one filled), Rotate and the 10-300 s interval (Static and Dynamic only),
    /// Fit (Static and Own image), Run with CCP behind its warning window, and Save this wallpaper. Same Collage*
    /// settings keys as WPF; every write saves at once.
    ///
    /// <para><b>No engine on this head.</b> WPF hands every change to <c>App.Wallpaper</c> (WallpaperService:
    /// the collage composer, the Static/Own SPI writes with their restore, the run-with-CCP policy) and
    /// <c>App.DynamicWallpaper</c> (DirectComposition behind the icons). None of that exists on Avalonia, on
    /// Windows or Linux: <c>Platform/WallpaperHead</c> is the Takeover writer only, and the owner keeps this
    /// feature off the head (2026-11-01 "no door on this head", 2026-11-11 "the Wallpaper feature itself stays
    /// off Linux"). So the page writes the settings and nothing else: no call here can touch the real desktop,
    /// and the Studio rack lists the page only when <c>SettingsPaletteIndex.WallpaperDoorAvailableProvider</c>
    /// says yes (false on this head). Dynamic shows WPF's own "unavailable on this PC" hint, because it is.
    /// Save stays greyed: with no wallpaper of ours up there is nothing to copy (WPF's idle state).</para>
    /// </summary>
    public partial class WallpaperFeatureControl : UserControl
    {
        private const string FeatureArtPath = "features/wallpaper.png";

        private bool _isLoading = true;
        private bool _syncingInterval;
        private WallpaperMode _mode;
        private SettingsModel? _hooked;

        private readonly CheckBox _enable, _rotate, _runWithCcp;
        private readonly Button _btnStatic, _btnDynamic, _btnOwn, _btnBrowse;
        private readonly TextBlock _hint, _ownImage, _saveDynamic;
        private readonly Grid _rowOwnImage, _rowRotate, _rowInterval, _rowFit;
        private readonly Slider _interval;
        private readonly TextBox _intervalBox;
        private readonly RowValue _intervalPretty;
        private readonly ComboBox _fit;

        /// <summary>Test seam for the Own image picker (WPF OpenFileDialog). Returns the picked path or null.</summary>
        internal Func<Task<string?>>? PickOwnImageOverride;

        /// <summary>Test seam for the Run with CCP warning window. Returns true when confirmed.</summary>
        internal Func<Task<bool>>? ConfirmRunWithCcpOverride;

        public WallpaperFeatureControl()
        {
            AvaloniaXamlLoader.Load(this);
            _enable = this.FindControl<CheckBox>("ChkEnable")!;
            _rotate = this.FindControl<CheckBox>("ChkWpRotate")!;
            _runWithCcp = this.FindControl<CheckBox>("ChkWpRunWithCcp")!;
            _btnStatic = this.FindControl<Button>("BtnWpStatic")!;
            _btnDynamic = this.FindControl<Button>("BtnWpDynamic")!;
            _btnOwn = this.FindControl<Button>("BtnWpOwn")!;
            _btnBrowse = this.FindControl<Button>("BtnWpOwnBrowse")!;
            _hint = this.FindControl<TextBlock>("TxtWpHint")!;
            _ownImage = this.FindControl<TextBlock>("TxtWpOwnImage")!;
            _saveDynamic = this.FindControl<TextBlock>("TxtWpSaveDynamic")!;
            _rowOwnImage = this.FindControl<Grid>("RowWpOwnImage")!;
            _rowRotate = this.FindControl<Grid>("RowWpRotate")!;
            _rowInterval = this.FindControl<Grid>("RowWpInterval")!;
            _rowFit = this.FindControl<Grid>("RowWpFit")!;
            _interval = this.FindControl<Slider>("SliderWpInterval")!;
            _intervalBox = this.FindControl<TextBox>("TxtWpInterval")!;
            _intervalPretty = this.FindControl<RowValue>("TxtWpIntervalPretty")!;
            _fit = this.FindControl<ComboBox>("CmbWpFit")!;

            ModArt.BindFeaturePlates(this, FeatureArtPath, this.FindControl<Border>("HeroArt"), null, 480);

            _enable.IsCheckedChanged += (_, _) => ChkEnable_Changed();
            _btnStatic.Click += (s, e) => _ = BtnWpMode_Click(s);
            _btnDynamic.Click += (s, e) => _ = BtnWpMode_Click(s);
            _btnOwn.Click += (s, e) => _ = BtnWpMode_Click(s);
            _btnBrowse.Click += (_, _) => _ = BtnWpOwnBrowse_Click();
            _rotate.IsCheckedChanged += (_, _) => ChkWpRotate_Changed();
            _runWithCcp.IsCheckedChanged += (_, _) => _ = ChkWpRunWithCcp_Changed();
            _fit.SelectionChanged += (_, _) => CmbWpFit_SelectionChanged();
            _interval.ValueChanged += (_, e) => SliderWpInterval_Changed(e.NewValue);
            _intervalBox.LostFocus += (_, _) => CommitTypedInterval();
            _intervalBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitTypedInterval(); e.Handled = true; } };

            LoadFromSettings();
        }

        // WPF OnLoaded / RebindToCurrentSettings / OnUnloaded: the rack keeps this page mounted, so a reset or a
        // cloud restore (CurrentReplaced) swaps the instance under it.
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += Rehook;
            Rehook();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= Rehook;
            if (_hooked != null) _hooked.PropertyChanged -= OnSettingsPropertyChanged;
            _hooked = null;
            base.OnDetachedFromVisualTree(e);
        }

        private void Rehook()
        {
            if (_hooked != null) _hooked.PropertyChanged -= OnSettingsPropertyChanged;
            _hooked = CoreSettings.Current;
            _hooked.PropertyChanged += OnSettingsPropertyChanged;
            LoadFromSettings();
        }

        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SettingsModel.CollageWallpaperEnabled) or nameof(SettingsModel.CollageMode)
                or nameof(SettingsModel.CollageOwnImagePath) or nameof(SettingsModel.CollageWallpaperRotate)
                or nameof(SettingsModel.CollageWallpaperIntervalSeconds) or nameof(SettingsModel.CollageWallpaperFit)
                or nameof(SettingsModel.CollageRunWithCcp))
                Dispatcher.UIThread.Post(() => { if (ReferenceEquals(sender, _hooked)) LoadFromSettings(); });
        }

        /// <summary>
        /// WPF SwitchOffFromRack: the rack's right-click is OFF ONLY. Switching this on can put pictures on the
        /// desktop at once (Run with CCP, or a running session), so on is the panel's own toggle and nothing else.
        /// Writes the setting rather than flipping the box; a box greyed by the session lock refuses here too.
        /// </summary>
        internal void SwitchOffFromRack()
        {
            var s = CoreSettings.Current;
            if (!s.CollageWallpaperEnabled || !_enable.IsEnabled) return;
            s.CollageWallpaperEnabled = false;
            CoreSettings.Save();
            LoadFromSettings();
            ApplyWallpaperEngine();
        }

        internal void LoadFromSettings()
        {
            var s = CoreSettings.Current;
            _isLoading = true;
            try
            {
                _enable.IsChecked = s.CollageWallpaperEnabled;
                _mode = s.CollageMode;
                UpdateModeButtons();
                UpdateOwnImageLabel(s);
                _rotate.IsChecked = s.CollageWallpaperRotate;
                _runWithCcp.IsChecked = s.CollageRunWithCcp;
                ApplyIntervalToUi(s.CollageWallpaperIntervalSeconds);
                _fit.SelectedIndex = (int)s.CollageWallpaperFit;
                UpdateVisibility();
            }
            finally { _isLoading = false; }
            RefreshHint();
        }

        /// <summary>WPF RefreshHint: say why the wallpaper will not run as picked. Dynamic has no engine on this
        /// head, which is WPF's "this PC refused Dynamic" case. The desktop-kept and too-few-images checks belong
        /// to WallpaperService and CollageSources, which this head does not have (held with the engine).</summary>
        private void RefreshHint()
        {
            var s = CoreSettings.Current;
            if (!s.CollageWallpaperEnabled) { ShowHint(null); return; }
            if (s.CollageMode == WallpaperMode.Dynamic) { ShowHint(Loc.Get("hint_wallpaper_dynamic_unavailable")); return; }
            ShowHint(null);
        }

        private void ShowHint(string? text)
        {
            _hint.Text = text ?? "";
            _hint.IsVisible = !string.IsNullOrEmpty(text);
        }

        private void ChkEnable_Changed()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            s.CollageWallpaperEnabled = _enable.IsChecked ?? false;
            CoreSettings.Save();
            UpdateVisibility();
            ApplyWallpaperEngine();
        }

        private async Task BtnWpMode_Click(object? sender)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            var mode = ReferenceEquals(sender, _btnDynamic) ? WallpaperMode.Dynamic
                     : ReferenceEquals(sender, _btnOwn) ? WallpaperMode.OwnImage
                     : WallpaperMode.Static;
            if (mode == _mode) return;

            // Dynamic is not available in performance mode: the hint says why; the highlight stays.
            if (mode == WallpaperMode.Dynamic && s.PerformanceMode)
            {
                ShowHint(Loc.Get("hint_wallpaper_dynamic_perf"));
                return;
            }

            // Own image with nothing (usable) picked yet: the picker opens straight away; cancel keeps the mode.
            if (mode == WallpaperMode.OwnImage && !File.Exists(s.CollageOwnImagePath) && !await PickOwnImage(s)) return;

            s.CollageMode = mode;
            CoreSettings.Save();
            _mode = mode;
            UpdateModeButtons();
            UpdateVisibility();
            ApplyWallpaperEngine();
        }

        private async Task BtnWpOwnBrowse_Click()
        {
            if (_isLoading) return;
            // WPF then calls App.Wallpaper.ApplyOwnImageNow() while the wallpaper is up; no engine here.
            await PickOwnImage(CoreSettings.Current);
        }

        /// <summary>WPF PickOwnImage: jpg / png / bmp, what Windows sets reliably. Saves the path; false when
        /// cancelled.</summary>
        private async Task<bool> PickOwnImage(SettingsModel s)
        {
            string? picked;
            if (PickOwnImageOverride != null) picked = await PickOwnImageOverride();
            else
            {
                picked = null;
                var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (provider == null) return false;
                var options = new FilePickerOpenOptions
                {
                    Title = Loc.Get("title_wallpaper_own_pick"),
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType(Loc.Get("filter_wallpaper_own_images")) { Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp" } },
                    },
                };
                try
                {
                    var dir = Path.GetDirectoryName(s.CollageOwnImagePath);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        options.SuggestedStartLocation = await provider.TryGetFolderFromPathAsync(dir);
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "own image start folder"); }

                var files = await provider.OpenFilePickerAsync(options);
                if (files.Count == 1) picked = files[0].TryGetLocalPath();
            }
            if (string.IsNullOrEmpty(picked)) return false;

            s.CollageOwnImagePath = picked;
            CoreSettings.Save();
            UpdateOwnImageLabel(s);
            return true;
        }

        /// <summary>The selected mode's button is filled pink, the other two outlined (SmallPinkButton /
        /// OutlineButton), as WPF.</summary>
        private void UpdateModeButtons()
        {
            if (!this.TryFindResource("SmallPinkButton", out var a) || a is not ControlTheme selected ||
                !this.TryFindResource("OutlineButton", out var b) || b is not ControlTheme other) return;
            _btnStatic.Theme = _mode == WallpaperMode.Static ? selected : other;
            _btnDynamic.Theme = _mode == WallpaperMode.Dynamic ? selected : other;
            _btnOwn.Theme = _mode == WallpaperMode.OwnImage ? selected : other;
        }

        private void UpdateOwnImageLabel(SettingsModel s)
        {
            var path = s.CollageOwnImagePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                _ownImage.Text = Loc.Get("setting_wallpaper_own_none");
                ToolTip.SetTip(_ownImage, null);
                return;
            }
            var name = Path.GetFileName(path);
            _ownImage.Text = File.Exists(path) ? name : string.Format(Loc.Get("setting_wallpaper_own_missing"), name);
            ToolTip.SetTip(_ownImage, path);
        }

        /// <summary>WPF ChkWpRunWithCcp_Changed: ON needs the warning window; Cancel snaps the toggle back OFF and
        /// nothing is saved. OFF needs no dialog. (WPF then calls App.Wallpaper.ApplyRunPolicy(); no engine here.)</summary>
        private async Task ChkWpRunWithCcp_Changed()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            bool on = _runWithCcp.IsChecked == true;

            if (on && !s.CollageRunWithCcp)
            {
                bool confirmed;
                if (ConfirmRunWithCcpOverride != null) confirmed = await ConfirmRunWithCcpOverride();
                else
                {
                    var feature = Loc.Get("warning_wallpaper_run_with_ccp_feature");
                    var dlg = new WarningDialog(
                        IconLabel.ForKey("warning_enable_feature_title", feature).Source,
                        Loc.Get("warning_wallpaper_run_with_ccp_body"),
                        Loc.GetF("warning_enable_feature_confirm", feature))
                    { Topmost = true };
                    var owner = TopLevel.GetTopLevel(this) as Window;
                    confirmed = await dlg.ShowDialogSafe<bool?>(owner) == true && dlg.Confirmed;
                }
                if (!confirmed)
                {
                    // Deferred so the toggle animation does not stick ON (WPF same).
                    Dispatcher.UIThread.Post(() =>
                    {
                        _isLoading = true;
                        _runWithCcp.IsChecked = false;
                        _isLoading = false;
                    });
                    return;
                }
            }

            s.CollageRunWithCcp = on;
            CoreSettings.Save();
        }

        /// <summary>WPF CmbWpFit_SelectionChanged (#1544). WPF restarts the wallpaper while it is up; no engine here.</summary>
        private void CmbWpFit_SelectionChanged()
        {
            if (_isLoading || _fit.SelectedIndex < 0) return;
            var s = CoreSettings.Current;
            var fit = (WallpaperFit)_fit.SelectedIndex;
            if (fit == s.CollageWallpaperFit) return;
            s.CollageWallpaperFit = fit;
            CoreSettings.Save();
        }

        private void ChkWpRotate_Changed()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            s.CollageWallpaperRotate = _rotate.IsChecked ?? true;
            CoreSettings.Save();
            UpdateVisibility();
        }

        private void SliderWpInterval_Changed(double value)
        {
            if (_isLoading || _syncingInterval) return;
            var s = CoreSettings.Current;
            s.CollageWallpaperIntervalSeconds = (int)Math.Round(value);
            _syncingInterval = true;
            try
            {
                _intervalBox.Text = s.CollageWallpaperIntervalSeconds.ToString();
                _intervalPretty.Text = FormatInterval(s.CollageWallpaperIntervalSeconds);
            }
            finally { _syncingInterval = false; }
            CoreSettings.Save();
        }

        private void CommitTypedInterval()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (int.TryParse(_intervalBox.Text?.Trim(), out var typed))
                s.CollageWallpaperIntervalSeconds = typed;   // setter clamps to [10, 86400]
            ApplyIntervalToUi(s.CollageWallpaperIntervalSeconds);
            CoreSettings.Save();
        }

        private void ApplyIntervalToUi(int seconds)
        {
            _syncingInterval = true;
            try
            {
                _interval.Value = Math.Clamp(seconds, 10, 300);   // slider spans 10-300; the box can go higher
                _intervalBox.Text = seconds.ToString();
                _intervalPretty.Text = FormatInterval(seconds);
            }
            finally { _syncingInterval = false; }
        }

        private void UpdateVisibility()
        {
            bool own = _mode == WallpaperMode.OwnImage;
            bool rotate = _rotate.IsChecked == true;

            // Own image: just the picked file + Browse - no collage, so none of the collage rows.
            _rowOwnImage.IsVisible = own;
            _rowRotate.IsVisible = !own;
            _rowInterval.IsVisible = !own && rotate;
            // Dynamic draws each monitor at its own size, so a fit has nothing to do there.
            _rowFit.IsVisible = _mode != WallpaperMode.Dynamic;
            // Dynamic is drawn live, so Save stays greyed: say why on screen (ccp-bugs #1775).
            _saveDynamic.IsVisible = _mode == WallpaperMode.Dynamic;
        }

        /// <summary>WPF ApplyWallpaperEngine calls App.Wallpaper.RestartCollage(), then refreshes the hint. This
        /// head has no collage engine (held: lane W, 2026-12-09), so only the hint moves.</summary>
        private void ApplyWallpaperEngine() => RefreshHint();

        internal static string FormatInterval(int seconds)
        {
            if (seconds < 60) return seconds + "s";
            if (seconds < 3600)
            {
                int m = seconds / 60, sec = seconds % 60;
                return sec == 0 ? m + "m" : m + "m " + sec + "s";
            }
            int h = seconds / 3600, mm = (seconds % 3600) / 60;
            return mm == 0 ? h + "h" : h + "h " + mm + "m";
        }
    }
}
