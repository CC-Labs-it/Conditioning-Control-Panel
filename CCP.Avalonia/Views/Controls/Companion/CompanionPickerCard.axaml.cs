using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Animation;
using ConditioningControlPanel.Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion
{
    /// <summary>
    /// WPF CompanionPickerCard: avatar + personality side by side with a live preview. It owns no
    /// switching logic: the personality goes through <see cref="MainShellWindow.ActivatePersonalityPresetAsync"/>
    /// (the explicit-content gate), the on switch through <see cref="MainShellWindow.SetAvatarEnabled"/>,
    /// the fit through <see cref="TubeFitDialog"/>, the perk through <see cref="PerkPicker"/>.
    /// </summary>
    public partial class CompanionPickerCard : UserControl
    {
        private bool _syncing;
        private bool _previewing;
        private bool _hooked;
        private global::ConditioningControlPanel.Models.AppSettings? _watched;

        public CompanionPickerCard()
        {
            InitializeComponent();
            CmbPersonality.SelectionChanged += CmbPersonality_SelectionChanged;
            CmbAvatar.SelectionChanged += (_, _) =>
            {
                if (_syncing || CmbAvatar.SelectedItem is not ComboBoxItem { Tag: int set }) return;
                if ((Shell?.Tube ?? AvatarTubeWindow.Live)?.SelectAvatarSet(set) == true) Refresh();
            };
            BtnMorePersonality.Click += BtnMorePersonality_Click;
            BtnTurnOn.Click += (_, _) => { Shell?.SetAvatarEnabled(true); Refresh(); };
            BtnTubeFit.Click += (_, _) => _ = new TubeFitDialog().ShowDialogSafe(TopLevel.GetTopLevel(this) as Window);
            BtnPerkChange.Click += Perk_Click;
            Refresh();
            AttachedToVisualTree += (_, _) =>
            {
                if (!_hooked)
                {
                    PersonalityService.Shared.PersonalityChanged += OnPersonalityChanged;
                    _watched = CoreSettings.Current;
                    if (_watched != null) _watched.PropertyChanged += OnSettingChanged;
                }
                _hooked = true;
                if (!_previewing) Refresh();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                if (_hooked) PersonalityService.Shared.PersonalityChanged -= OnPersonalityChanged;
                if (_watched != null) _watched.PropertyChanged -= OnSettingChanged;
                _watched = null;
                _hooked = false;
            };
        }

        private bool _roomy;
        private string _looksShown = "";

        /// <summary>
        /// The Personality page's face (owner 2026-12-24): no card of its own, a large portrait and every look as a
        /// picture card, the picked one lit. The cards press <c>CmbAvatar</c>, which stays the one door to the tube;
        /// the personality is picked in the page's next card, so its box stands down here.
        /// </summary>
        public bool Roomy
        {
            get => _roomy;
            set
            {
                if (_roomy == value || !value) return;
                _roomy = true;
                CardFrame.Background = null;
                CardFrame.BorderThickness = CardFrame.Padding = default;
                (PortraitFrame.Width, PortraitFrame.Height) = (190, 236);
                PortraitFrame.Margin = new global::Avalonia.Thickness(0, 0, 26, 0);
                TxtLiveName.FontFamily = global::ConditioningControlPanel.Avalonia.Controls.Rows.RowFonts.Fredoka;
                TxtLiveName.FontSize = 28;
                AvatarPick.IsVisible = LblPersonality.IsVisible = CmbPersonality.IsVisible = false;
                PickRow.ColumnDefinitions = new ColumnDefinitions("*");
                foreach (var link in new[] { BtnMorePersonality, BtnTurnOn, BtnTubeFit, BtnPerkChange }) link.FontSize = 15;
                TxtAvatarHint.FontSize = TxtPerk.FontSize = 15;
                Refresh();
            }
        }

        /// <summary>One picture card per look the tube can wear. Rebuilt only when the looks change, so a pick keeps its focus.</summary>
        private void FillLookCards(int set)
        {
            LookPanel.IsVisible = _roomy && CmbAvatar.IsEnabled && CmbAvatar.Items.Count > 1;
            if (!LookPanel.IsVisible) return;
            var items = CmbAvatar.Items.OfType<ComboBoxItem>().ToArray();
            var key = CoreMods.ActiveModId + "|" + CoreSettings.Current.AvatarGeneration + "|" + string.Join(",", items.Select(i => $"{i.Tag}{i.Content}"));
            if (key != _looksShown)
            {
                _looksShown = key;
                LookCards.Children.Clear();
                foreach (var item in items)
                {
                    int pick = (int)item.Tag!;
                    var card = new RadioButton
                    {
                        Theme = (global::Avalonia.Styling.ControlTheme)this.FindResource("LookCard")!,
                        GroupName = "CompanionLook",
                        Tag = item.Content as string,
                        DataContext = pick,
                        Content = new Image { Source = LookPicture(pick), Stretch = Stretch.Uniform },
                    };
                    global::Avalonia.Automation.AutomationProperties.SetName(card, item.Content as string);
                    card.Click += (_, _) =>
                    {
                        CmbAvatar.SelectedItem = CmbAvatar.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == pick);
                        Refresh();   // a refused switch puts the light back on the look the tube really wears
                    };
                    LookCards.Children.Add(card);
                }
            }
            foreach (var card in LookCards.Children.OfType<RadioButton>()) card.IsChecked = card.DataContext is int look && look == set;
        }

        private static IImage? LookPicture(int set) => EmoteStill(CoreMods.ActiveModId, set, CoreMods.ActiveModPackage?.InstalledPath)
            ?? ModArt.TryLoad(set == 1 ? "avatar_pose1.png" : $"avatar{set}_pose1.png", 240);

        /// <summary>The shell that owns the gates: this card's window, or the window that owns it
        /// (the Customise dialog is owned by the shell), else the app's main window.</summary>
        internal MainShellWindow? Shell
        {
            get
            {
                for (var w = TopLevel.GetTopLevel(this) as Window; w != null; w = w.Owner as Window)
                    if (w is MainShellWindow shell) return shell;
                return MainShellWindow.Current;
            }
        }

        /// <summary>Re-reads the live companion. Cheap; call it after a mod switch.</summary>
        public void Refresh()
        {
            _syncing = true;
            try
            {
                _previewing = false;
                LivePanel.IsVisible = true;
                PreviewPanel.IsVisible = false;
                TxtPreviewGlyph.Bind(ConditioningControlPanel.Avalonia.Controls.IconGlyph.ForegroundProperty, TxtPreviewGlyph.GetResourceObservable("TextMutedBrush"));
                TxtLiveName.Text = LiveName();
                ShowPerk();
                FillAvatars();
                FillPersonalities();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[CompanionPicker] refresh failed");
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>The companion's own name (the active mod's identity), not the look's name.</summary>
        private static string LiveName()
        {
            var name = CoreMods.ActiveModPackage?.Manifest?.Identity?.CompanionName;
            if (string.IsNullOrWhiteSpace(name)) name = Loc.Get("modmgr_companion_fallback");
            return CoreMods.MakeModAware(name!);
        }

        /// <summary>WPF ShowPerk, over CompanionService.ActivePerk's own resolution.</summary>
        private void ShowPerk()
        {
            var type = CompanionPerks.Active(CoreSettings.Current);
            var perk = CompanionPerks.For(type);
            BtnPerkChange.IsVisible = CompanionExperience.IsV2Enabled && !_previewing;
            TxtPerkGlyph.Text = perk.Glyph;
            TxtPerk.Text = (CompanionExperience.IsV2Enabled ? Loc.Get(CompanionPerks.NameKey(type)) + ": " : string.Empty) + Loc.Get(perk.LocKey);
            // A cost keeps its salmon; everything else is body copy (Type.Body ink).
            if (perk.Negative) TxtPerk.Foreground = Brushes.Salmon;
            else TxtPerk.ClearValue(TextBlock.ForegroundProperty);
            if (perk.Negative) TxtPerkGlyph.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            else TxtPerkGlyph.Bind(TextBlock.ForegroundProperty, TxtPerkGlyph.GetResourceObservable("SectionInkBrush"));
        }

        private async void Perk_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            await GuardAsync("perk picker", () => PerkPicker.Show(owner));
            Refresh();
        }

        // ------------------------------------------------------------------ preview

        /// <summary>
        /// Read-only face for a mod the user is looking at but not using (WPF ShowPreview).
        /// Reads the manifest and the mod's personality list off disk; activates nothing.
        /// </summary>
        public void ShowPreview(ModPackage mod, Color accent)
        {
            LivePanel.IsVisible = false;
            PreviewPanel.IsVisible = true;
            _previewing = true;
            ShowPerk();
            try
            {
                var personalities = ModCompanionContent.GetPersonalities(
                    mod.Id, mod.InstalledPath, mod.Manifest.Personalities, out _);
                var singleEmote = (mod.Id == BuiltInMods.BambiSleepId || mod.Id == BuiltInMods.SissyHypnoId)
                                  && (mod.Manifest.SupportedAvatarSets?.Count ?? 0) == 0
                                  && (mod.Manifest.CustomAvatarSets?.Count ?? 0) == 0;
                var info = CompanionPreview.Build(mod.Manifest, personalities, singleEmote,
                    neutral: mod.Id == BuiltInMods.CCPDefaultId);

                TxtPreviewName.Text = info.Name;
                TxtPreviewCounts.Text = Loc.GetF("modmgr_preview_counts",
                    Loc.GetF(info.Looks == 1 ? "modmgr_looks_one" : "modmgr_looks_n", info.Looks),
                    Loc.GetF(info.Personalities == 1 ? "modmgr_personalities_one" : "modmgr_personalities_n", info.Personalities));
                PreviewSampleBorder.IsVisible = !string.IsNullOrWhiteSpace(info.SampleLine);
                TxtPreviewSample.Text = "\u201C" + info.SampleLine + "\u201D";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[CompanionPicker] preview failed for {Mod}", mod.Id);
            }

            TxtPreviewGlyph.Foreground = new SolidColorBrush(accent);
            ShowPortrait(EmoteStill(mod.Id, 1, mod.InstalledPath) ?? PortraitInFolder(mod.InstalledPath));
        }

        /// <summary>The release gate as the still reads it (Core RainV2Gate, on since the 1210 preview); tests set it.</summary>
        internal static Func<bool> V2GateOn = static () => RainV2Gate.On;

        // WPF EmoteIdleClipUri: a registered mod-local set wins over the bundled registry. While the tube
        // plays the V2 avatar (the same Effective rule), its idle is the still; an idle may be .webp or .gif.
        private static global::Avalonia.Media.Imaging.Bitmap? EmoteStill(string? modId, int set, string? installedPath)
        {
            if (string.IsNullOrEmpty(modId)) return null;
            try
            {
                using var registry = global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/avatar_emotes_registry.json"));
                using var reader = new System.IO.StreamReader(registry);
                var (sets, _) = AvatarGenerationRule.ParseRegistry(reader.ReadToEnd());
                if (AvatarGenerationRule.IsV2(AvatarGenerationRule.Effective(Views.AvatarTube.AvatarTubeWindow.ChosenGeneration(modId), V2GateOn()))
                    && EmbeddedIdle(Views.AvatarTube.AvatarTubeWindow.HerV2Folder(modId)) is { } v2)   // her row, or the Customise tick
                    return v2;
                if (!string.IsNullOrEmpty(installedPath))
                {
                    var dir = System.IO.Path.Combine(installedPath, "resources", "emotes", $"set{set}");
                    if (System.IO.File.Exists(System.IO.Path.Combine(dir, "emotes.json")))
                        foreach (var name in new[] { "idle.webp", "idle.gif" })
                        {
                            var clip = System.IO.Path.Combine(dir, name);
                            if (!System.IO.File.Exists(clip)) continue;
                            using var stream = System.IO.File.OpenRead(clip);
                            return global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 240);
                        }
                }
                return EmbeddedIdle(sets.FirstOrDefault(e => string.Equals(e.modId, modId, StringComparison.OrdinalIgnoreCase) && e.set == set).folder);
            }
            catch { return null; }
        }

        /// <summary>A shipped set's idle still (Helpers.ShippedAsset: loose under Resources/, her set from its pack).</summary>
        private static global::Avalonia.Media.Imaging.Bitmap? EmbeddedIdle(string? folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            foreach (var name in new[] { "idle.webp", "idle.gif" })
            {
                using var asset = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.TryOpen($"{folder}/{name}");
                if (asset == null) continue;
                return global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(asset, 240);
            }
            return null;
        }

        /// <summary>Pose 1 from a mod's own folder, never through the resolver (which answers
        /// for the ACTIVE mod). Null when the mod ships no pose art on disk.</summary>
        private static global::Avalonia.Media.Imaging.Bitmap? PortraitInFolder(string? installedPath)
        {
            if (string.IsNullOrEmpty(installedPath)) return null;
            foreach (var name in new[] { "avatar3_pose1.png", "avatar_pose1.png" })
            {
                try
                {
                    var full = System.IO.Path.Combine(installedPath, "resources", name);
                    if (!System.IO.File.Exists(full)) continue;
                    using var stream = System.IO.File.OpenRead(full);
                    return global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 240);
                }
                catch { }
            }
            return null;
        }

        // ------------------------------------------------------------------ look

        private void FillAvatars()
        {
            CmbAvatar.Items.Clear();
            var tube = Shell?.Tube ?? AvatarTubeWindow.Live;
            BtnTurnOn.IsVisible = tube == null;
            BtnTubeFit.IsVisible = tube != null;
            var set = Math.Max(1, tube?.CurrentAvatarSet ?? CoreSettings.Current.SelectedAvatarSet);
            if (tube == null)
            {
                CmbAvatar.IsEnabled = false;
                ShowHint(Loc.Get("modmgr_avatar_off_hint"));
            }
            else
            {
                var sets = tube.PickableAvatarSets();
                foreach (var pick in sets)
                {
                    var item = new ComboBoxItem { Content = AvatarTubeWindow.AvatarSetTitle(pick), Tag = pick };
                    CmbAvatar.Items.Add(item);
                    if (pick == set) CmbAvatar.SelectedItem = item;
                }
                // The looks belong to the classic avatar: while 3D plays, a pick here would change nothing she wears.
                var threeD = tube.Plays3dAvatar;
                CmbAvatar.IsEnabled = sets.Length > 1 && !threeD;
                if (sets.Length <= 1) ShowHint(Loc.Get("modmgr_avatar_single_hint"));
                else if (threeD) ShowHint(Loc.Get("modmgr_avatar_3d_hint"));
                else TxtAvatarHint.IsVisible = false;
            }
            FillLookCards(set);
            ShowPortrait(LookPicture(set));
        }

        private void ShowHint(string text)
        {
            TxtAvatarHint.Text = text;
            TxtAvatarHint.IsVisible = true;
        }

        internal void ShowPortrait(IImage? source)
        {
            ImgPreview.Transitions = null;
            ImgPreview.Source = source;
            TxtPreviewGlyph.IsVisible = source == null;
            if (source == null || !AmbientFxCanvas.Env.AllowTransitions)
            {
                ImgPreview.ClearValue(OpacityProperty);
                return;
            }
            ImgPreview.Opacity = 0.2;
            ImgPreview.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(160)) }
            };
            ImgPreview.Opacity = 1;
        }

        // ------------------------------------------------------------------ personality

        private void FillPersonalities()
        {
            CmbPersonality.Items.Clear();
            var svc = PersonalityService.Shared;
            var active = svc.GetActivePreset();
            foreach (var preset in svc.GetAllPresets())
            {
                var item = new ComboBoxItem { Content = DisplayName(preset), Tag = preset.Id };
                CmbPersonality.Items.Add(item);
                if (preset.Id == active?.Id) CmbPersonality.SelectedItem = item;
            }
            CmbPersonality.IsEnabled = CmbPersonality.Items.Count > 1;
            ShowSamples(active);
        }

        private static string DisplayName(PersonalityPreset p) =>
            CoreMods.Service?.GetPersonalityDisplayName(p.Name) ?? p.Name;

        private async void CmbPersonality_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_syncing || CmbPersonality.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            await GuardAsync("personality switch", () => ActivateAsync(id));
        }

        /// <summary>The gate lives on the shell; a refusal or a failed switch puts the combo back
        /// on whatever is really active.</summary>
        internal async Task ActivateAsync(string id)
        {
            var ok = Shell is { } shell && await shell.ActivatePersonalityPresetAsync(id);
            if (!ok) Refresh();
            else ShowSamples(PersonalityService.Shared.GetPresetById(id));
        }

        private void OnPersonalityChanged(object? sender, PersonalityPreset preset)
            // Another door (chip row, tube menu) switched her. Follow it.
            => Dispatcher.UIThread.Post(() => { if (!_previewing) Refresh(); });

        // Classic | 3D is picked on the tube's own switch or the Customise tick. Follow either one.
        private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(global::ConditioningControlPanel.Models.AppSettings.AvatarGeneration)
                or nameof(global::ConditioningControlPanel.Models.AppSettings.Mod3dCompanion))
                Dispatcher.UIThread.Post(() => { if (_hooked && !_previewing) Refresh(); });
        }

        private void ShowSamples(PersonalityPreset? preset)
        {
            SamplePanel.Children.Clear();
            if (preset == null) return;

            var lines = PersonalitySamples.For(preset);
            if (lines.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(preset.Description))
                    SamplePanel.Children.Add(Line(CoreMods.MakeModAware(preset.Description), italic: false));
                return;
            }

            foreach (var line in lines)
                SamplePanel.Children.Add(Line("\u201C" + CoreMods.MakeModAware(line) + "\u201D", italic: true));
        }

        // A sample line is body copy (Type.Body); the quote marks and the italic say it is the personality talking.
        private TextBlock Line(string text, bool italic)
        {
            var line = new TextBlock
            {
                Text = text,
                FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
                Margin = new global::Avalonia.Thickness(0, 0, 0, 4),
            };
            if (this.TryFindResource("Type.Body", out var theme) && theme is global::Avalonia.Styling.ControlTheme t)
                line.Theme = t;
            if (_roomy) line.FontSize = 16;
            return line;
        }

        // ------------------------------------------------------------------ more options

        private Func<Window, Task>? _morePersonalityOptions;

        /// <summary>Opens the deeper personality editor; null hides the link (WPF MorePersonalityOptions).</summary>
        public Func<Window, Task>? MorePersonalityOptions
        {
            get => _morePersonalityOptions;
            set
            {
                _morePersonalityOptions = value;
                BtnMorePersonality.IsVisible = value != null;
            }
        }

        private async void BtnMorePersonality_Click(object? sender, RoutedEventArgs e)
        {
            if (_morePersonalityOptions == null || TopLevel.GetTopLevel(this) is not Window owner) return;
            await GuardAsync("personality editor", () => _morePersonalityOptions(owner));
            if (!_previewing) Refresh();
        }

        /// <summary>For the async void handlers: a throw there would end the app. WPF's handlers are
        /// sync, so the same throw reaches App.xaml.cs:2425 DispatcherUnhandledException (log +
        /// msg_unexpected_error); the Avalonia head has no such hook, so do both here.</summary>
        private async Task GuardAsync(string what, Func<Task> work)
        {
            try { await work(); }
            catch (Exception ex)
            {
                Log.Error(ex, "[CompanionPicker] {What} failed", what);
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                try
                {
                    await MessageDialog.ShowAsync(owner, Loc.Get("title_unexpected_error"),
                        Loc.GetF("msg_unexpected_error", ex.Message), MessageIcon.Error);
                }
                catch (Exception dialogEx) { Log.Warning(dialogEx, "[CompanionPicker] error dialog failed"); }
            }
        }
    }
}
