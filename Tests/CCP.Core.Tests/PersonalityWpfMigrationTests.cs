using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

[Collection(SessionStatics.Name)]
public class PersonalityWpfMigrationTests
{
    [Theory]
    [InlineData(PersonalityPresets.NeutralDefaultId)]
    [InlineData(PersonalityPresets.BambiSpriteId)]
    public void LegacySlutModeMigratesOnEveryLaunch(string defaultPresetId)
    {
        var previous = CoreSettings.ServiceProvider;
        try
        {
            CoreSettings.ServiceProvider = null;
            var service = new PersonalityService();
            var settings = new AppSettings
            {
                ActivePersonalityPresetId = defaultPresetId,
                SlutModeEnabled = true
            };

            service.MigrateFromLegacy(settings);
            Assert.Equal(PersonalityPresets.SlutModeId, settings.ActivePersonalityPresetId);

            // Reverting to a default preset with SlutModeEnabled still on migrates again on the next launch.
            settings.ActivePersonalityPresetId = defaultPresetId;
            service.MigrateFromLegacy(settings);
            Assert.Equal(PersonalityPresets.SlutModeId, settings.ActivePersonalityPresetId);
        }
        finally { CoreSettings.ServiceProvider = previous; }
    }

    [Fact]
    public void LegacyCustomPromptMigratesOnEveryLaunch()
    {
        var previous = CoreSettings.ServiceProvider;
        try
        {
            CoreSettings.ServiceProvider = null;
            var service = new PersonalityService();
            var settings = new AppSettings
            {
                ActivePersonalityPresetId = PersonalityPresets.NeutralDefaultId,
                SlutModeEnabled = false
            };
            settings.CompanionPrompt.UseCustomPrompt = true;
            settings.CompanionPrompt.Personality = "first custom prompt";

            service.MigrateFromLegacy(settings);
            var first = Assert.Single(settings.UserPersonalityPresets);
            Assert.Equal("My Custom Personality", first.Name);
            Assert.Equal("first custom prompt", first.PromptSettings!.Personality);
            Assert.Equal(first.Id, settings.ActivePersonalityPresetId);
            Assert.False(settings.CompanionPrompt.UseCustomPrompt);

            // Re-activating a custom prompt on a default preset migrates again on the next launch.
            settings.ActivePersonalityPresetId = PersonalityPresets.BambiSpriteId;
            settings.CompanionPrompt.UseCustomPrompt = true;
            settings.CompanionPrompt.Personality = "second custom prompt";

            service.MigrateFromLegacy(settings);
            Assert.Equal(2, settings.UserPersonalityPresets.Count);
            var second = settings.UserPersonalityPresets[1];
            Assert.Equal("second custom prompt", second.PromptSettings!.Personality);
            Assert.Equal(second.Id, settings.ActivePersonalityPresetId);
            Assert.False(settings.CompanionPrompt.UseCustomPrompt);
        }
        finally { CoreSettings.ServiceProvider = previous; }
    }

    [Fact]
    public void NonDefaultSelectionIsPreserved()
    {
        var previous = CoreSettings.ServiceProvider;
        try
        {
            CoreSettings.ServiceProvider = null;
            var settings = new AppSettings
            {
                ActivePersonalityPresetId = "already-chosen",
                SlutModeEnabled = true
            };
            settings.CompanionPrompt.UseCustomPrompt = true;
            settings.CompanionPrompt.Personality = "saved prompt";

            new PersonalityService().MigrateFromLegacy(settings);

            Assert.Equal("already-chosen", settings.ActivePersonalityPresetId);
            Assert.Empty(settings.UserPersonalityPresets);
            Assert.True(settings.CompanionPrompt.UseCustomPrompt);
        }
        finally { CoreSettings.ServiceProvider = previous; }
    }
}
