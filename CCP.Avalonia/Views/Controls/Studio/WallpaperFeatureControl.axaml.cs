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
    /// <para>Every change goes to the engine exactly where WPF hands it to <c>App.Wallpaper</c> /
    /// <c>App.DynamicWallpaper</c>: here that is <c>global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.Service</c> (Core <c>WallpaperHost</c>,
    /// the collage composer and the Static / Own writes with their restore, over the Win32 desktop on Windows and the
    /// desktop's own setter on Linux) and its <c>Dynamic</c>. The page itself never writes a wallpaper. A Linux
    /// desktop with no wallpaper interface CCP can write and put back is named in the hint (owner 2026-12-09).</para>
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
        private readonly TextBlock _hint, _ownImage, _saveDynamic, _saveHint;
        private readonly Button _btnSave, _btnOpenSaved;
        private string? _lastSavedFolder;
        private int _hintGen;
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
            _saveHint = this.FindControl<TextBlock>("TxtWpSaveHint")!;
            _btnSave = this.FindControl<Button>("BtnWpSave")!;
            _btnOpenSaved = this.FindControl<Button>("BtnWpOpenSaved")!;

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
            _btnSave.Click += (_, _) => BtnWpSave_Click();
            _btnOpenSaved.Click += (_, _) => _ = BtnWpOpenSaved_Click();
            // WPF IsVisibleChanged: the rack keeps this mounted, so "too few images" can go stale while it sits hidden.
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && IsVisible) { RefreshHint(); RefreshSaveButton(); }
            };

            LoadFromSettings();
        }

        // WPF OnLoaded / RebindToCurrentSettings / OnUnloaded: the rack keeps this page mounted, so a reset or a
        // cloud restore (CurrentReplaced) swaps the instance under it.
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += Rehook;
            Rehook();
            if (Engine is { } host)
            {
                host.SavableWallpaperChanged -= OnSavableWallpaperChanged;
                host.SavableWallpaperChanged += OnSavableWallpaperChanged;
            }
            RefreshSaveButton();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= Rehook;
            if (Engine is { } host) host.SavableWallpaperChanged -= OnSavableWallpaperChanged;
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

        /// <summary>The engine on this head (WPF App.Wallpaper); null in a sandbox run or a test, where nothing runs.</summary>
        private static global::ConditioningControlPanel.Services.WallpaperHost? Engine => global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.Service;

        /// <summary>WPF RefreshHint: say why the wallpaper will not run as picked, instead of it silently doing
        /// nothing. The desktop check and the folder scan run off the UI thread (a desktop query is a process on
        /// Linux, and an assets folder can sit on a slow drive). On Linux a desktop CCP cannot write is named first.</summary>
        private void RefreshHint()
        {
            var s = CoreSettings.Current;
            var gen = ++_hintGen;
            var mode = s.CollageMode;
            // WPF RefreshHint :201: nothing is said while the wallpaper is off; every reason shows once it is on.
            if (!s.CollageWallpaperEnabled) { ShowHint(null); return; }

            var engine = Engine;
            var fallback = mode == WallpaperMode.Dynamic && (engine == null || engine.DynamicUnavailable);
            if (fallback && engine == null)
            {
                ShowHint(Loc.Get("hint_wallpaper_dynamic_unavailable"));
                return;
            }
            // Linux only (Windows never sets it): the desktop has no setter CCP can write and put back, so this is
            // the same place WPF says "desktop kept" for a slideshow.
            if ((mode != WallpaperMode.Dynamic || fallback) && global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.UnsupportedDesktop is { } desktop)
            {
                ShowHint(Loc.GetF("hint_wallpaper_desktop_unsupported", desktop));
                return;
            }
            if (engine == null) { ShowHint(null); return; }   // a sandbox run: nothing to check against
            var selection = global::ConditioningControlPanel.Services.WallpaperEngine.CollageSources.Snapshot();
            _ = Task.Run(() =>
            {
                string? text = null;
                try
                {
                    if ((mode != WallpaperMode.Dynamic || fallback) && engine.WhyDesktopKept() != null) text = Loc.Get("hint_wallpaper_desktop_kept");
                    else if (mode != WallpaperMode.OwnImage
                             && !global::ConditioningControlPanel.Services.WallpaperEngine.CollageSources.HasEnough(selection))
                        text = Loc.Get("hint_wallpaper_needs_images");
                    else if (fallback) text = Loc.Get("hint_wallpaper_dynamic_unavailable");
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "wallpaper hint scan"); }
                Dispatcher.UIThread.Post(() => { if (gen == _hintGen) ShowHint(text); });
            });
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
            var s = CoreSettings.Current;
            if (!await PickOwnImage(s)) return;
            // Picked while the wallpaper is up (a session, or "Run with CCP") in Own image mode: it shows straight away.
            if (global::ConditioningControlPanel.Services.WallpaperHost.ShouldBeUp(s, CoreSession.IsEngineRunning))
                Engine?.ApplyOwnImageNow();   // no-op unless Own image is the mode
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
        /// nothing is saved. OFF needs no dialog. Applies right away either way.</summary>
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
            try { Engine?.ApplyRunPolicy(); }
            catch (Exception ex) { Serilog.Log.Warning("[Wallpaper] run-with-CCP apply failed: {E}", ex.Message); }
        }

        /// <summary>WPF CmbWpFit_SelectionChanged (#1544): applied by a restart while the wallpaper is up; the stop puts
        /// the user's own fit back first, so the next start captures theirs and never ours.</summary>
        private void CmbWpFit_SelectionChanged()
        {
            if (_isLoading || _fit.SelectedIndex < 0) return;
            var s = CoreSettings.Current;
            var fit = (WallpaperFit)_fit.SelectedIndex;
            if (fit == s.CollageWallpaperFit) return;
            s.CollageWallpaperFit = fit;
            CoreSettings.Save();
            if (global::ConditioningControlPanel.Services.WallpaperHost.ShouldBeUp(s, CoreSession.IsEngineRunning)) ApplyWallpaperEngine();
        }

        private void ChkWpRotate_Changed()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            s.CollageWallpaperRotate = _rotate.IsChecked ?? true;
            CoreSettings.Save();
            UpdateVisibility();
            Engine?.RefreshCollageSchedule();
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
            Engine?.RefreshCollageSchedule();
        }

        private void CommitTypedInterval()
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            if (int.TryParse(_intervalBox.Text?.Trim(), out var typed))
                s.CollageWallpaperIntervalSeconds = typed;   // setter clamps to [10, 86400]
            ApplyIntervalToUi(s.CollageWallpaperIntervalSeconds);
            CoreSettings.Save();
            Engine?.RefreshCollageSchedule();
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

        /// <summary>WPF ApplyWallpaperEngine: apply an on/off, mode or fit change. Outside a session (and without "Run
        /// with CCP") nothing runs; the next session start picks the setting up.</summary>
        private void ApplyWallpaperEngine()
        {
            try { Engine?.RestartCollage(); }
            catch (Exception ex) { Serilog.Log.Warning("[Wallpaper] engine apply failed: {E}", ex.Message); }
            RefreshHint();
        }

        // ---------------------------------------------------------------- Save this wallpaper (#1542)

        // A compose lands off the UI thread.
        private void OnSavableWallpaperChanged(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(() => { ResetSaveHint(); RefreshSaveButton(); });

        private void RefreshSaveButton()
        {
            string? current = null;
            try { current = Engine?.CurrentSavableWallpaper(); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "wallpaper save state"); }
            _btnSave.IsEnabled = current != null;
        }

        /// <summary>Back to the plain hint once the picture it named is gone. Rebinds rather than sets, so a language
        /// switch still repaints it.</summary>
        private void ResetSaveHint() =>
            _saveHint.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding("[hint_wallpaper_save]") { Source = LocalizationManager.Instance });

        private void BtnWpSave_Click()
        {
            var source = Engine?.CurrentSavableWallpaper();
            if (source == null) { RefreshSaveButton(); return; }

            _btnSave.IsEnabled = false;
            var folder = global::ConditioningControlPanel.Services.WallpaperEngine.WallpaperSaver.DefaultFolder();
            var now = DateTime.Now;
            // Off the UI thread: the assets folder can sit on a slow or synced drive. The collage may rotate away
            // mid-copy; that lands as the quiet failure line.
            _ = Task.Run(() =>
            {
                string? saved = null;
                try { saved = global::ConditioningControlPanel.Services.WallpaperEngine.WallpaperSaver.SaveCopy(source, folder, now); }
                catch (Exception ex) { Serilog.Log.Warning("[Wallpaper] Save copy failed: {E}", ex.Message); }

                Dispatcher.UIThread.Post(() =>
                {
                    _saveHint.Text = saved != null ? Loc.GetF("wallpaper_saved", Path.GetFileName(saved)) : Loc.Get("wallpaper_save_failed");
                    if (saved != null)
                    {
                        Serilog.Log.Information("[Wallpaper] Saved a copy to {Path}", saved);
                        _lastSavedFolder = folder;
                        _btnOpenSaved.IsVisible = true;
                    }
                    RefreshSaveButton();
                });
            });
        }

        private async Task BtnWpOpenSaved_Click()
        {
            try
            {
                var folder = _lastSavedFolder ?? global::ConditioningControlPanel.Services.WallpaperEngine.WallpaperSaver.DefaultFolder();
                Directory.CreateDirectory(folder);
                // WPF WallpaperFeatureControl: the folder in the file manager; every launch on this head goes through the opener.
                Platform.ExternalOpener.Reveal(folder);
                await Task.CompletedTask;
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Wallpaper: open saved folder failed"); }
        }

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
