// PORTED from ConditioningControlPanel/MainWindow/MainWindow.xaml.cs - the one mod-switching path:
// ModSelectorCombo_SelectionChanged (:2926), ActivateChosenMod (:2998), ApplyActiveModChange
// (:3035), InitializeModSelector (:2481) and RefreshThemeAwareElements' palette (:2259) - plus
// ConditioningControlPanel/Services/PendingModActivation.cs (Attach / ApplyIfReady), whose rules
// already live in Core's PendingModChoice. The combo, the Mod Manager, the pending first-run
// choice and the wizard all go through ActivateMod + ApplyActiveModChange; nothing else switches.
//
// ApplyActiveModChange repaints the selector, the logo and the palette. The other surfaces WPF reloads
// here repaint themselves on CoreMods.ModChanged instead: the takeover art (BambiTakeoverTabView), the
// achievement grid (AchievementsTabView), the BambiCloud radio and browser URL (SettingsTabView.BrowserCard),
// the video link pool editor (WorkshopLibraryCell) and the Home tile art (OnModChangedFeatureImages).
// The per-mod default presets picked in the Customise window apply last (ApplyModDefaultPresets), as WPF.

using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>Which timing applied a pending choice (PendingModActivation.Trigger). Log only.</summary>
        internal enum ModChoiceTrigger { Immediate, PackArrived, RestartResume }

        // True until InitializeModSelector first runs: the XAML's SelectedIndex="0" on the sample row
        // raises SelectionChanged during load, which must not read as a user switch.
        private bool _suppressModSelectorChange = true;
        internal const string ModManagerEntryId = "__open_mod_manager__";

        /// <summary>The window that hosts the switch (PendingModActivation._window).</summary>
        private static MainShellWindow? _modSwitchHost;
        private static ModService? _hookedMods;

        /// <summary>PendingModActivation.Attach: arm the pack-arrived hook and honour a choice whose
        /// download finished while the app was closed. Also paints the saved mod's selector and palette.</summary>
        private void AttachModSwitch()
        {
            if (AvApp.Mods is not { } mods) return;   // headless render: keep the sample chip
            _modSwitchHost = this;
            Closed += (_, _) => { if (_modSwitchHost == this) _modSwitchHost = null; };
            InitializeModSelector();
            RefreshThemeAwareElements();
            LoadFeatureImages();
            CoreMods.ModChanged += OnModChangedFeatureImages;
            Closed += (_, _) => CoreMods.ModChanged -= OnModChangedFeatureImages;
            if (_hookedMods != mods)
            {
                _hookedMods = mods;
                mods.ModAvailabilityChanged += (_, modOrPackId) =>
                {
                    try { if (PendingModChoice.Matches(PendingModChoice.Pending, modOrPackId)) ApplyPendingModChoice(ModChoiceTrigger.PackArrived); }
                    catch (Exception ex) { Log.Warning(ex, "[ModPicker] Pending activation handler failed"); }
                };
            }
            // Row B260 a: a pack-arrived switch held by a Lockdown, a session, a remote session, the Descent or the Arcademy
            // is tried again at the Lockdown's end, the session's stop, the remote session's end and the engine's stop
            // (the remote end calls RetryHeldPackArrivedChoice from OnRemoteSessionEnded).
            Action lockdownEnded = RetryHeldPackArrivedChoice;
            Action<Session, bool> sessionStopped = (_, _) => RetryHeldPackArrivedChoice();
            EventHandler engineStopped = (_, _) => RetryHeldPackArrivedChoice();
            var lockdown = LockdownService.Current;
            var sessions = AvApp.Sessions;
            if (lockdown != null) lockdown.LockdownDeactivated += lockdownEnded;
            if (sessions != null) sessions.Stopped += sessionStopped;
            EngineStopped += engineStopped;
            Closed += (_, _) =>
            {
                if (lockdown != null) lockdown.LockdownDeactivated -= lockdownEnded;
                if (sessions != null) sessions.Stopped -= sessionStopped;
                EngineStopped -= engineStopped;
            };
            ApplyPendingModChoice(ModChoiceTrigger.RestartResume);
        }

        /// <summary>Row B260 a: set while a pack-arrived switch waits for the member's run to end.</summary>
        private static volatile bool s_packArrivedHeld;

        /// <summary>Row B260 a: a pack arriving mid-run must not switch the mod under a Lockdown, a session or a remote
        /// session, nor close the Descent or the Arcademy mid-play (the switch closes them). Only the pack-arrived
        /// trigger waits: the member's own pick in the mod picker is unchanged.</summary>
        internal static bool PackArrivedSwitchHeld()
        {
            if (LockdownActive || CoreSession.IsSessionRunning || AvApp.Sessions?.IsRunning == true) return true;
            if (Tabs.RemoteControlTabView.Relay is { IsValueCreated: true } relay && relay.Value.IsActive) return true;
            return Games.GameWindow.IsDtrhOpen() || Games.GameWindow.IsArcademyOpen();
        }

        /// <summary>Row B260 a: tries a held pack-arrived switch again, after the ending run has settled.</summary>
        internal static void RetryHeldPackArrivedChoice()
        {
            if (!s_packArrivedHeld) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!s_packArrivedHeld) return;
                s_packArrivedHeld = false;
                ApplyPendingModChoice(ModChoiceTrigger.PackArrived);
            }, DispatcherPriority.Normal);
        }

        /// <summary>PendingModActivation.ApplyIfReady: safe from any thread; no-ops until the bytes land.</summary>
        internal static void ApplyPendingModChoice(ModChoiceTrigger trigger)
        {
            try
            {
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(() => ApplyPendingModChoice(trigger), DispatcherPriority.Normal);
                    return;
                }

                var pending = PendingModChoice.Pending;
                if (pending == null) return;

                var activeModId = AvApp.Mods?.ActiveModId;
                if (string.Equals(pending, activeModId, StringComparison.OrdinalIgnoreCase))
                {
                    // Row B259: an activate that threw after the mod moved never saved it; save the active id here so
                    // the choice is not lost at the next launch.
                    if (CoreSettings.Service?.Current is { } s && !string.Equals(s.ActiveModId, activeModId, StringComparison.OrdinalIgnoreCase))
                    {
                        s.ActiveModId = activeModId!;
                        CoreSettings.Save();
                    }
                    PendingModChoice.Clear("it is already the active mod");
                    return;
                }

                if (!PendingModChoice.ShouldActivate(pending, activeModId,
                        PendingModChoice.IsContentAvailable(pending, AvApp.ReleaseContent))) return;

                // Row B260 a: only the pack-arrived switch waits for the run to end; the choice stays saved meanwhile.
                if (trigger == ModChoiceTrigger.PackArrived && PackArrivedSwitchHeld())
                {
                    s_packArrivedHeld = true;
                    Log.Information("[ModPicker] {ModId} arrived mid-run; it becomes the active mod when the run ends", pending);
                    return;
                }

                _modSwitchHost?.ActivateChosenMod(pending, trigger);   // no window yet: the next signal applies it
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[ModPicker] Pending activation failed");
            }
        }

        private void ModSelectorCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppressModSelectorChange) return;
            if ((sender as ComboBox)?.SelectedItem is not ModSelectorItem item) return;
            if (item.Id == ModManagerEntryId)
            {
                // WPF OpenModManagerFromSelector: the action is never the worn mod. Reset before
                // opening the modal; defer the modal until the combo finishes its selection cycle.
                _suppressModSelectorChange = true;
                try
                {
                    var combo = (ComboBox)sender!;
                    combo.SelectedItem = AvailableMods.FirstOrDefault(i => i.Id == AvApp.Mods?.ActiveModId);
                    combo.IsDropDownOpen = false;
                }
                finally { _suppressModSelectorChange = false; }
                Dispatcher.UIThread.Post(() => BtnManageMods_Click(this, new global::Avalonia.Interactivity.RoutedEventArgs()), DispatcherPriority.Normal);
                return;
            }
            if (AvApp.Mods == null || AvApp.Mods.ActiveModId == item.Id) return;

            AvApp.Mods.ActivateMod(item.Id);
            // Deferred: rebuilding the combo's items from inside its own SelectionChanged leaves the
            // closed chip blank on Avalonia, so the whole repaint runs after this handler returns.
            Dispatcher.UIThread.Post(() => ApplyActiveModChange(), DispatcherPriority.Normal);
        }

        /// <summary>WPF SwitchActiveModFromLauncher (MainWindow.xaml.cs:2984): the panel's own switching path.</summary>
        internal void SwitchActiveModFromLauncher(string modId)
        {
            if (AvApp.Mods == null || string.IsNullOrWhiteSpace(modId)) return;
            if (string.Equals(AvApp.Mods.ActiveModId, modId, StringComparison.OrdinalIgnoreCase)) return;
            AvApp.Mods.ActivateMod(modId);
            if (!string.Equals(AvApp.Mods.ActiveModId, modId, StringComparison.OrdinalIgnoreCase)) return;
            ApplyActiveModChange();
        }

        /// <summary>WPF OpenModManagerFromLauncher: the launcher's "Manage mods" row.</summary>
        internal void OpenModManagerFromLauncher() => BtnManageMods_Click(this, new global::Avalonia.Interactivity.RoutedEventArgs());

        /// <summary>WPF ActivateChosenMod: the first-run / picker choice through the same two steps.</summary>
        internal void ActivateChosenMod(string modId, ModChoiceTrigger trigger)
        {
            try
            {
                if (AvApp.Mods == null || string.IsNullOrWhiteSpace(modId)) return;

                AvApp.Mods.ActivateMod(modId);
                if (!string.Equals(AvApp.Mods.ActiveModId, modId, StringComparison.OrdinalIgnoreCase))
                {
                    // ActivateMod refuses ids it doesn't know yet (registration can trail the pack).
                    Log.Warning("[ModPicker] {ModId} could not be activated yet - keeping the choice pending", modId);
                    return;
                }

                ApplyActiveModChange(fromPickerChoice: true);
                PendingModChoice.Clear("activated");
                Log.Information("[ModPicker] Auto-activated the mod chosen in the first-run picker: {ModId} (trigger: {Trigger})",
                    modId, trigger);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[ModPicker] Failed to activate the chosen mod {ModId}", modId);
            }
        }

        /// <summary>WPF ApplyActiveModChange. A manual switch (fromPickerChoice false) drops a pending choice.</summary>
        internal void ApplyActiveModChange(bool fromPickerChoice = false)
        {
            if (AvApp.Mods is not { } mods) return;

            if (!fromPickerChoice) PendingModChoice.Clear("the user switched mods manually");

            CoreSettings.Current.ActiveModId = mods.ActiveModId;
            CoreSettings.Current.ModChosen = true;
            CoreSettings.Save();

            // audio-base is fetched only for the mod that plays it (no-op when stamped/offline).
            // Same sandbox guard as startup: a restart-resumed choice is not a user action.
            if (ModAudioPolicy.UsesBaselineVoicePack(mods.ActiveModId) && AvApp.ReleaseContent is { } releaseContent
                && !AvApp.SkipStartupFetch(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable("CCP_CONTENT_BASE_URL")))
                _ = System.Threading.Tasks.Task.Run(() => releaseContent.EnsureBaselineAsync());

            // WPF App.KeywordPresets.NotifyVisibilityChanged: themed presets show only under their mod.
            NamedIfCreated<Tabs.AwarenessTabView>("AwarenessTab")?.RefreshAwarenessPresetCards();

            InitializeModSelector();
            LoadLogo();   // WPF MainWindow.xaml.cs:3127
            RefreshThemeAwareElements();

            // WPF ApplyActiveModChange: restore only an explicit pick remembered in this mod.
            // A restore keeps custom prompts intact and does not record a new pick.
            try { PersonalityService.Shared.RestoreForActiveMod(); }
            catch (Exception ex) { Log.Warning(ex, "Mod switch: personality restore failed"); }
            foreach (var personality in this.GetLogicalDescendants().OfType<Controls.Companion.MakeHerYoursView>())
                personality.ViewModel.Sync();

            // Last: the user's per-mod default presets (Customise window), if they picked any.
            ApplyModDefaultPresets(mods.ActiveModId);

            Log.Information("Mod changed to {ModId}", mods.ActiveModId);
        }

        /// <summary>
        /// WPF ApplyModDefaultPresets (MainWindow.Presets.cs:2299): the per-mod defaults picked in the
        /// Customise window, applied on every switch to <paramref name="modId"/>. Only the user's
        /// stored choice applies (ModPresetDefaults); assets go through the one asset apply path,
        /// settings through the Presets tab's LoadPreset (session-lock guard included), quietly.
        /// </summary>
        internal void ApplyModDefaultPresets(string? modId)
        {
            var s = CoreSettings.Service?.Current;
            if (s == null) return;

            var assetId = ModPresetDefaults.ForActivation(s.ModDefaultAssetPreset, modId);
            if (assetId != null && AssetPresetService.Find(s.AssetPresets, assetId) != null)
                ApplyAssetPresetFromLauncher(assetId);

            var settingsId = ModPresetDefaults.ForActivation(s.ModDefaultSettingsPreset, modId);
            var preset = settingsId == null ? null
                : Preset.GetDefaultPresets().Concat(s.UserPresets).FirstOrDefault(p => p.Id == settingsId);
            if (preset != null) Named<Tabs.PresetsTabView>("PresetsTab")?.LoadPreset(preset);

            ApplyModDefault3dOutfit(s, modId);
        }

        /// <summary>Round 3 (Mort): the 3D companion's saved outfit picked for <paramref name="modId"/> goes on her, through
        /// the dressing room's own store (checked, clamped to what the account owns, synced, then baked for the tube). Not
        /// while the room is open: what the player has on in there wins.</summary>
        internal static bool ApplyModDefault3dOutfit(ConditioningControlPanel.Models.AppSettings s, string? modId)
        {
            var slot = ModPresetDefaults.ForActivation(s.ModDefault3dOutfit, modId);
            if (slot == null || !int.TryParse(slot, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) return false;
            if (ConditioningControlPanel.Services.Companion.Avatar3dOutfitSlots.Slot(s.Avatar3dOutfits, n) is not { } record) return false;
            if (Games.DressingRoomHost.IsOpen) return false;
            Games.DressingRoomHost.StoreLook(record);
            return true;
        }

        /// <summary>WPF InitializeModSelector: stock mods in canonical order, then user mods A-Z.</summary>
        internal void InitializeModSelector()
        {
            if (AvApp.Mods is not { } mods) return;
            _suppressModSelectorChange = true;
            try
            {
                string[] stockOrder =
                {
                    BuiltInMods.CCPDefaultId, BuiltInMods.BambiSleepId, BuiltInMods.SissyHypnoId,
                    BuiltInMods.DronificationId, BuiltInMods.LockedId, BuiltInMods.InfectionControlId,
                };
                var rows = stockOrder.Where(mods.InstalledMods.ContainsKey).Select(id => mods.InstalledMods[id])
                    .Concat(mods.InstalledMods.Values.Where(m => !m.IsBuiltIn)
                        .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                    .Select(BuildSelectorItem).ToList();
                rows.Add(new ModSelectorItem(ModManagerEntryId, Loc.Get("label_open_mod_manager"),
                    Brushes.Transparent, isAction: true));
                // Rebuild only when the mod set changed. Unlike WPF, clearing an Avalonia ComboBox's
                // items from inside its own SelectionChanged leaves the closed chip blank.
                if (!rows.Select(r => (r.Id, r.Name)).SequenceEqual(AvailableMods.Select(r => (r.Id, r.Name))))
                {
                    AvailableMods.Clear();
                    foreach (var row in rows) AvailableMods.Add(row);
                }

                if (Named<ComboBox>("ModSelectorCombo") is { } combo)
                    combo.SelectedItem = AvailableMods.FirstOrDefault(i => i.Id == mods.ActiveModId);
            }
            finally
            {
                _suppressModSelectorChange = false;
            }
        }

        private static ModSelectorItem BuildSelectorItem(ModPackage mod)
        {
            var color = Color.FromRgb(0xE8, 0x43, 0x93);
            try { color = Color.Parse(mod.Manifest.Theme?.AccentColor ?? "#E84393"); } catch { }
            return new ModSelectorItem(mod.Id, mod.Name, new SolidColorBrush(color));
        }

        /// <summary>
        /// WPF MainWindow/MainWindow.xaml.cs:2489-2536, RefreshThemeAwareElements: the same keys, the same math, written to
        /// the application resources so every DynamicResource repaints. Only neutrals see the fuse's
        /// dim step; accent washes always blend from the active mod's original ground, as WPF.
        /// WPF's per-control writes (:2660-2697: title bar rule, player title and its glow, LVL chip fill and glow, XP
        /// fill, banner lines) are DynamicResource bindings on PinkBrush / PinkColor / AccentGradientBrush in this
        /// head's markup, which Avalonia re-resolves on the writes below; the chip's drop band is painted here.
        /// </summary>
        private void RefreshThemeAwareElements()
        {
            try
            {
                var mods = AvApp.Mods;
                var res = global::Avalonia.Application.Current?.Resources;
                if (mods == null || res == null) return;

                static Color C(string? hex, string fallback)
                {
                    try { return Color.Parse(hex ?? fallback); } catch { return Color.Parse(fallback); }
                }
                static Color A(byte a, Color c) => Color.FromArgb(a, c.R, c.G, c.B);
                static Color Lighten(Color c, double t) => Color.FromRgb(
                    (byte)Math.Min(255, c.R + (255 - c.R) * t), (byte)Math.Min(255, c.G + (255 - c.G) * t), (byte)Math.Min(255, c.B + (255 - c.B) * t));
                static Color Darken(Color c, double t) => Color.FromRgb(
                    (byte)Math.Max(0, c.R * (1 - t)), (byte)Math.Max(0, c.G * (1 - t)), (byte)Math.Max(0, c.B * (1 - t)));
                static Color Mix(Color bg, Color acc, double t) => Color.FromRgb(
                    (byte)(bg.R + (acc.R - bg.R) * t), (byte)(bg.G + (acc.G - bg.G) * t), (byte)(bg.B + (acc.B - bg.B) * t));

                var accent = C(mods.GetAccentColorHex(), "#FF69B4");
                var dark = C(mods.GetAccentDarkColorHex(), "#FF1493");
                var light = C(mods.GetAccentLightColorHex(), "#FF8FAF");
                var secondary = C(mods.GetSecondaryColorHex(), "#9B59B6");
                var bg = C(mods.GetBackgroundColorHex(), "#1A1A2E");
                var panel = C(mods.GetPanelColorHex(), "#252542");
                var surface = C(mods.GetSurfaceColorHex(), "#1E1E3A");
                var pressed = Color.FromRgb((byte)Math.Max(0, accent.R - 30), (byte)Math.Max(0, accent.G - 30), (byte)Math.Max(0, accent.B - 30));

                var step = AvApp.DescentCountdown?.DimStep ?? 0;
                var neutralBg = Helpers.DescentFuseChrome.Dim(bg, step);
                var neutralPanel = Helpers.DescentFuseChrome.Dim(panel, step);
                var neutralSurface = Helpers.DescentFuseChrome.Dim(surface, step);

                void Put(string key, Color c) { res[key] = c; res[key + "Brush"] = new SolidColorBrush(c); }
                Put("DarkerBg", neutralBg);
                Put("PanelBg", neutralPanel);
                Put("SurfaceBg", neutralSurface);
                Put("PanelAccent", Lighten(neutralPanel, 0.15));
                Put("PanelAccentHover", Lighten(neutralPanel, 0.25));
                Put("PreviewBg", Darken(neutralBg, 0.15));
                Put("PanelBgTransparent", A(0xB0, neutralPanel));
                Put("DarkPink", dark);
                Put("PinkButtonHovered", light);
                Put("TransparentPink", A(0x30, accent));
                Put("TransparentPink20", A(0x20, accent));
                Put("TransparentPink40", A(0x40, accent));
                Put("TransparentPink50", A(0x50, accent));
                Put("AccentPressed", pressed);
                Put("PatreonPurple", secondary);
                Put("AccentTintedBg", Mix(bg, accent, 0.15));
                Put("AccentTintedBgHover", Mix(bg, accent, 0.20));
                Put("AccentMidGradient", Mix(bg, accent, 0.10));
                res["PinkColor"] = accent;
                res["PinkBrush"] = new SolidColorBrush(accent);
                res["SecondaryBrush"] = new SolidColorBrush(secondary);
                res["AccentGradientBrush"] = mods.IsCCPDefault && this.TryFindResource("BrandGradient", out var brand) && brand is IBrush b
                    ? b : new SolidColorBrush(accent);
                ReleaseLockdownAccentHolds();   // WPF :2628-2636 repaints title glow, LVL chip and XP fill even in Lockdown
                PaintHudChipDepth(accent);      // WPF :2679 PaintLevelChip -> PaintHudChipDepth
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to refresh some theme-aware elements");
            }
        }
    }
}
