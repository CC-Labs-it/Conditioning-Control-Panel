using System;
using System.IO;
using System.Runtime.CompilerServices;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using App = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public class PersonalityLegacyMigrationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void LaunchMigrationRunsOnEveryLaunchMatchingWpf(int scenario)
    {
        var root = Directory.CreateTempSubdirectory("ccp-personality-mig");
        var assets = Path.Combine(root.FullName, "assets");
        var file = Path.Combine(root.FullName, "settings.json");
        var oldProvider = CoreSettings.ServiceProvider;
        SettingsService? service = null;
        try
        {
            var seed = new SettingsService(file);
            var s = seed.Current;
            s.MigratedFlashClickableDecoupling = true;
            // A returning profile has already taken the one-time "3D by default" step (owner 2026-12-10,
            // AvatarGenerationRule.ApplyThreeDDefault, Avalonia only, its own save covered by AvatarThreeDDefaultTests);
            // this test is about the WPF personality migration alone.
            s.AvatarGeneration3dDefaultApplied = true;
            s.CompanionProgressData[(int)CompanionId.OGBambiSprite] =
                CompanionProgress.CreateNew(CompanionId.OGBambiSprite);
            s.ActivePersonalityPresetId = scenario switch
            {
                1 => PersonalityPresets.BambiSpriteId,
                3 => "already-chosen",
                _ => PersonalityPresets.NeutralDefaultId
            };
            s.SlutModeEnabled = scenario is 0 or 1 or 3 or 5 or 6;
            s.CompanionPrompt.UseCustomPrompt = scenario is 2 or 3;
            s.CompanionPrompt.Personality = "A saved personality";
            s.UserPersonalityPresets.Clear();
            seed.SaveImmediate(suppressCloudBackup: true);
            seed.SealForReset();

            SettingsService Launch()
            {
                if (service != null)
                {
                    service.SaveImmediate(suppressCloudBackup: true);
                    service.SealForReset();
                }
                var loaded = new SettingsService(file);
                service = loaded;
                CoreSettings.ServiceProvider = () => loaded;
                App.RunLaunchMigrations(loaded, assets, root.FullName);
                return loaded;
            }

            var loaded = Launch();
            var migrated = loaded.Current;

            if (scenario is 0 or 1)
            {
                Assert.Equal(PersonalityPresets.SlutModeId, migrated.ActivePersonalityPresetId);
                Assert.True(loaded.HasPendingSave);
                Assert.True(loaded.TrySaveImmediate());
                Assert.Equal(PersonalityPresets.SlutModeId, new SettingsService(file).Current.ActivePersonalityPresetId);
            }
            else if (scenario == 2)
            {
                var preset = Assert.Single(migrated.UserPersonalityPresets);
                Assert.Equal("My Custom Personality", preset.Name);
                Assert.Equal("A saved personality", preset.PromptSettings!.Personality);
                Assert.Equal(preset.Id, migrated.ActivePersonalityPresetId);
                Assert.False(migrated.CompanionPrompt.UseCustomPrompt);
                Assert.True(loaded.HasPendingSave);
                Assert.True(loaded.TrySaveImmediate());
                var reloaded = new SettingsService(file).Current;
                Assert.Equal(preset.Id, reloaded.ActivePersonalityPresetId);
                Assert.False(reloaded.CompanionPrompt.UseCustomPrompt);
            }
            else if (scenario == 3)
            {
                Assert.Equal("already-chosen", migrated.ActivePersonalityPresetId);
                Assert.Empty(migrated.UserPersonalityPresets);
                Assert.True(migrated.CompanionPrompt.UseCustomPrompt);
                Assert.False(loaded.HasPendingSave);
            }
            else if (scenario == 4)
            {
                // Returning profile with neither legacy flag active must not schedule a startup save.
                Assert.Equal(PersonalityPresets.NeutralDefaultId, migrated.ActivePersonalityPresetId);
                Assert.False(loaded.HasPendingSave);
            }
            else if (scenario is 5 or 6)
            {
                // Launch 1 migrated SlutModeEnabled -> slutmode.
                Assert.Equal(PersonalityPresets.SlutModeId, migrated.ActivePersonalityPresetId);

                // Picking a default again while SlutModeEnabled is on must re-migrate on Launch 2 (no latch).
                var revertedDefault = scenario == 6
                    ? PersonalityPresets.BambiSpriteId
                    : PersonalityPresets.NeutralDefaultId;
                migrated.ActivePersonalityPresetId = revertedDefault;
                loaded = Launch();
                migrated = loaded.Current;
                Assert.Equal(PersonalityPresets.SlutModeId, migrated.ActivePersonalityPresetId);

                // And re-enabling a custom prompt on a default preset migrates again on Launch 3.
                if (scenario == 5)
                {
                    migrated.ActivePersonalityPresetId = PersonalityPresets.NeutralDefaultId;
                    migrated.CompanionPrompt.UseCustomPrompt = true;
                    migrated.CompanionPrompt.Personality = "Re-activated custom prompt";
                    loaded = Launch();
                    migrated = loaded.Current;
                    var preset = Assert.Single(migrated.UserPersonalityPresets);
                    Assert.Equal("Re-activated custom prompt", preset.PromptSettings!.Personality);
                    Assert.Equal(preset.Id, migrated.ActivePersonalityPresetId);
                    Assert.False(migrated.CompanionPrompt.UseCustomPrompt);
                }
            }
        }
        finally
        {
            service?.SealForReset();
            CoreSettings.ServiceProvider = oldProvider;
            root.Delete(true);
        }
    }

    [Fact]
    public void DesktopStartupCallsRunLaunchMigrationsAfterSettingsLoad()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
        var start = src.IndexOf("private async Task StartDesktop(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var load = src.IndexOf("CoreSettings.ServiceProvider = () => Settings;", start, StringComparison.Ordinal);
        Assert.True(load > start);
        var call = src.IndexOf("RunLaunchMigrations(Settings, DefaultAssetsRoot, CorePaths.UserData);", start, StringComparison.Ordinal);
        Assert.True(call > load, "StartDesktop must run launch migrations after settings load");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
