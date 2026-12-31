using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The desktop lifetime's mod block (App.StartMods) in this assembly's sandbox profile: it seeds
/// CoreMods, reads the active mod from settings, and writes the same mod keys the Core golden pins
/// (Tests/CCP.Core.Tests/Fixtures/mod_activation_golden.json, captured from the WPF-era service).
/// </summary>
public sealed class StartModsTests
{
    private static string CoreFixture(string name) => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "CCP.Core.Tests", "Fixtures", name));

    [Fact]
    public void StartModsSeedsCoreModsFromTheSavedActiveModAndMatchesTheGolden() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var root = CorePaths.UserData;
        Assert.Equal(TestUserDataProfile.Root, root);   // never the real profile
        File.WriteAllText(Path.Combine(root, "settings.json"), File.ReadAllText(CoreFixture("settings_mods_premove.json")));
        var mods = new CoreModsSnapshot();
        var oldSettings = CoreSettings.ServiceProvider;
        var runStart = DateTime.UtcNow;
        SettingsService? svc = null;
        try
        {
            svc = new SettingsService();
            CoreSettings.ServiceProvider = () => svc;
            Assert.Equal(BuiltInMods.CCPDefaultId, CoreMods.ActiveModId);   // unseeded fallback

            AvApp.StartMods();
            Assert.Equal((Action)AvApp.RefreshVoiceLineIndex, CoreModsHooks.RefreshVoiceLineIndex);   // WPF App.xaml.cs:370

            Assert.Equal(BuiltInMods.BambiSleepId, CoreMods.ActiveModId);   // from settings.json
            Assert.Same(AvApp.Mods!.ActiveMod, CoreMods.ActiveModPackage);
            Assert.True(CoreMods.InstalledMods.Count > 1);

            // Forwarded: a switch on the service reaches CoreMods.ModChanged subscribers.
            string? switchedTo = null;
            EventHandler<ModPackage> onChanged = (_, p) => switchedTo = p.Id;
            CoreMods.ModChanged += onChanged;
            var notifications = new System.Collections.Generic.List<string?>();
            var loc = ConditioningControlPanel.Localization.LocalizationManager.Instance;
            System.ComponentModel.PropertyChangedEventHandler onText = (_, e) => notifications.Add(e.PropertyName);
            loc.PropertyChanged += onText;
            try { AvApp.Mods.ActivateMod(BuiltInMods.SissyHypnoId); Dispatcher.UIThread.RunJobs(); }
            finally { CoreMods.ModChanged -= onChanged; loc.PropertyChanged -= onText; }
            Assert.Contains("Item[]", notifications);
            Assert.Contains("Item", notifications);
            Assert.Equal(BuiltInMods.SissyHypnoId, switchedTo);
            AvApp.Mods.ActivateMod(BuiltInMods.BambiSleepId);

            // The Core golden's capture, on what this head's launch path wrote.
            var json = JObject.Parse(JsonConvert.SerializeObject(svc.Current, Formatting.Indented));
            var golden = JObject.Parse(File.ReadAllText(CoreFixture("mod_activation_golden.json")));
            foreach (var fence in new[] { "PersonaVoiceFenceUtc", "PersonaIdentityFenceUtc" })
                if (json[fence]?.Type == JTokenType.Date && json[fence]!.Value<DateTime>() >= runStart.AddSeconds(-1))
                    json[fence] = "stamped-during-run";
            foreach (var p in golden.Properties())
                Assert.True(JToken.DeepEquals(p.Value, json[p.Name]), $"{p.Name} differs from the Core golden");
        }
        finally
        {
            // ActivateMod queues a debounced save; a late write would land in a later test's file.
            svc?.SaveImmediate();
            svc?.SealForReset();
            CoreSettings.ServiceProvider = oldSettings;
            mods.Dispose();
            AvApp.ResetReleaseContent();   // App.Mods is static: never leak it into a later test
            foreach (var f in Directory.GetFiles(root, "settings*")) File.Delete(f);
            foreach (var dir in new[] { "mods", "builtin_mods" })
                if (Directory.Exists(Path.Combine(root, dir))) Directory.Delete(Path.Combine(root, dir), recursive: true);
        }
    });

    [Fact]
    public void ModSwitchPurgesOldBarkEchoesFromTheBrainCreatedAfterStartup() => WithBrainCreatedAfterStartup((_, brain) =>
    {
        brain.Session.Append(ConditioningControlPanel.Services.Companion.Brain.TurnKind.UserChat, "keep the user's transcript");
        brain.Session.Append(ConditioningControlPanel.Services.Companion.Brain.TurnKind.BarkEcho,
            "Old companion said aloud: stale echo");
        AvApp.Mods!.ActivateMod(BuiltInMods.SissyHypnoId);

        Assert.DoesNotContain(brain.Session.Turns,
            t => t.Kind == ConditioningControlPanel.Services.Companion.Brain.TurnKind.BarkEcho);
        Assert.Contains(brain.Session.Turns, t => t.Text == "keep the user's transcript");
        Assert.Contains(brain.Session.Turns, t => t.Kind == ConditioningControlPanel.Services.Companion.Brain.TurnKind.SystemNote
            && t.Text == "companion changed to " + AvApp.Mods.GetCompanionName());
    });

    [Fact]
    public void ModSwitchEvictsTheCachedPromptWhenSameIdPackTextChanges() => WithBrainCreatedAfterStartup((settings, _) =>
    {
        // A downloaded replacement can change text without changing the mod id.
        // The fingerprint stays the same, so startup must seed the eviction hook.
        var manifest = AvApp.Mods!.ActiveMod.Manifest;
        var priorReplacements = manifest.TextReplacements;
        try
        {
            settings.Current.CompanionPrompt = new CompanionPromptSettings
            {
                UseCustomPrompt = true,
                Personality = "startup pack persona"
            };
            var before = BambiSprite.GetStablePrompt();
            Assert.Contains("startup pack persona", before);
            manifest.TextReplacements = priorReplacements == null
                ? new System.Collections.Generic.Dictionary<string, string>()
                : new System.Collections.Generic.Dictionary<string, string>(priorReplacements);
            manifest.TextReplacements["startup pack persona"] = "fresh pack persona";
            Assert.Equal(before, BambiSprite.GetStablePrompt());
            // Real path (ModService.ActivateMod): same-id activation is a no-op, so round-trip.
            // The single-slot cache still holds Bambi's prefix, whose fingerprint matches again.
            AvApp.Mods.ActivateMod(BuiltInMods.SissyHypnoId);
            AvApp.Mods.ActivateMod(BuiltInMods.BambiSleepId);
            Assert.Contains("fresh pack persona", BambiSprite.GetStablePrompt());
        }
        finally { manifest.TextReplacements = priorReplacements; }
    });

    [Fact]
    public void ModSwitchDropsPrewarmedArtEvenWhenThePathIsReused() => WithBrainCreatedAfterStartup((settings, brain) =>
    {
        var manifest = Path.GetTempFileName();
        var request = new ConditioningControlPanel.Avalonia.Helpers.StartupArt.Request("o", "test.png", null);
        try
        {
            File.WriteAllText(manifest, "[{\"K\":\"o\",\"N\":\"test.png\"}]");
            ConditioningControlPanel.Avalonia.Helpers.StartupArt.Start(manifest, _ => "same-path", (_, _) => null)!.GetAwaiter().GetResult();
            AvApp.Mods!.ActivateMod(BuiltInMods.SissyHypnoId);
            Assert.False(ConditioningControlPanel.Avalonia.Helpers.StartupArt.Take(request, "same-path", out _));
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Helpers.StartupArt.Finish(manifest);
            File.Delete(manifest);
        }
    });

    private static void WithBrainCreatedAfterStartup(
        System.Action<SettingsService, ConditioningControlPanel.Services.Companion.Brain.CompanionBrain> body)
    {
        Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
        using var mods = new CoreModsSnapshot();
        var priorSettings = CoreSettings.ServiceProvider;
        var priorBrain = AvApp.Brain;
        var dir = Directory.CreateTempSubdirectory("ccp-start-mods-brain-").FullName;
        SettingsService? settings = null;
        try
        {
            settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.ActiveModId = BuiltInMods.BambiSleepId;
            AvApp.Brain = null; // WPF seeds lazily; startup constructs the brain after the mods.
            CoreModsHooks.ModSwitched = null;
            CoreModsHooks.InvalidateStablePrompt = null;
            AvApp.StartMods();
            using var transport = new AiService("http://127.0.0.1:1"); // no AI call in this test
            using var brain = new ConditioningControlPanel.Services.Companion.Brain.CompanionBrain(transport,
                memory: new ConditioningControlPanel.Services.Companion.Brain.MemoryStore(Path.Combine(dir, "memory.json")),
                store: new ConditioningControlPanel.Services.Companion.Brain.CompanionSessionStore(
                    Path.Combine(dir, "session.json"), Path.Combine(dir, "legacy.json")));
            AvApp.Brain = brain;
            body(settings, brain);
        }
        finally
        {
            BambiSprite.InvalidateStablePrompt();
            AvApp.Brain = priorBrain;
            settings?.SaveImmediate();
            settings?.SealForReset();
            CoreSettings.ServiceProvider = priorSettings;
            AvApp.ResetReleaseContent();
            Directory.Delete(dir, true);
            foreach (var f in Directory.GetFiles(CorePaths.UserData, "settings*")) File.Delete(f);
            foreach (var name in new[] { "mods", "builtin_mods" })
                if (Directory.Exists(Path.Combine(CorePaths.UserData, name)))
                    Directory.Delete(Path.Combine(CorePaths.UserData, name), true);
        }
    }

    /// <summary>Mod manager's Activate (WPF ModManagerDialog.xaml.cs:578-582): switches the service and saves settings.ActiveModId.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ModManagerActivatePersistsTheSelectedModToSettings()
    {
        await CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().UseSkia()
                    .UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var root = CorePaths.UserData;
            Assert.Equal(TestUserDataProfile.Root, root);
            var mods = new CoreModsSnapshot();
            var oldSettings = CoreSettings.ServiceProvider;
            SettingsService? svc = null;
            try
            {
                svc = new SettingsService();
                CoreSettings.ServiceProvider = () => svc;
                AvApp.StartMods();
                var dialog = new global::ConditioningControlPanel.Avalonia.Views.Dialogs.ModManagerDialog();
                var list = dialog.FindControl<global::Avalonia.Controls.ListBox>("ModList")!;
                list.SelectedItem = list.Items.OfType<global::Avalonia.Controls.ListBoxItem>()
                    .First(i => (string?)i.Tag == BuiltInMods.SissyHypnoId);

                // WPF Customise per-mod defaults: Keep current until picked; an explicit pick is stored
                // for the previewed mod (ModPresetDefaults), before it is even switched to.
                var defaults = dialog.FindControl<global::Avalonia.Controls.ComboBox>("CmbDefaultSettings")!;
                Assert.Equal(ModPresetDefaults.KeepCurrent, (string?)((global::Avalonia.Controls.ComboBoxItem)defaults.SelectedItem!).Tag);
                Assert.False(svc.Current.ModDefaultSettingsPreset.ContainsKey(BuiltInMods.SissyHypnoId));
                defaults.SelectedIndex = 1;
                Assert.Equal((string?)((global::Avalonia.Controls.ComboBoxItem)defaults.SelectedItem!).Tag,
                    svc.Current.ModDefaultSettingsPreset[BuiltInMods.SissyHypnoId]);

                dialog.FindControl<global::Avalonia.Controls.Button>("BtnActivate")!
                    .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));

                Assert.Equal(BuiltInMods.SissyHypnoId, AvApp.Mods!.ActiveModId);
                Assert.True(dialog.ModWasChanged);
                svc.SaveImmediate();
                Assert.Equal(BuiltInMods.SissyHypnoId,
                    JObject.Parse(File.ReadAllText(Path.Combine(root, "settings.json")))["ActiveModId"]?.Value<string>());
            }
            finally
            {
                svc?.SaveImmediate();
                svc?.SealForReset();
                CoreSettings.ServiceProvider = oldSettings;
                mods.Dispose();
                AvApp.ResetReleaseContent();
                foreach (var f in Directory.GetFiles(root, "settings*")) File.Delete(f);
                foreach (var dir in new[] { "mods", "builtin_mods" })
                    if (Directory.Exists(Path.Combine(root, dir))) Directory.Delete(Path.Combine(root, dir), recursive: true);
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });
    }
}
