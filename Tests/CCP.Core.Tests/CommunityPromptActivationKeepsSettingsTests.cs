using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Owner, round 3 survey (7.4.8): activating a community or imported prompt changes only the persona text
/// and leaves every other setting as the player had it. Before the fix ActivatePrompt replaced the whole
/// CompanionPromptSettings with the prompt file's own copy, so a prompt reset (or set) the AI provider and
/// key, the AI permission switches, the haptic cap, the chat shortcuts and the explicit acknowledgement.
/// Every prompt here carries values opposite to the player's, and the player's must come through untouched.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class CommunityPromptActivationKeepsSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-prompt-keep-" + Guid.NewGuid().ToString("N"));
    private readonly Func<SettingsService?>? _old = CoreSettings.ServiceProvider;
    private readonly SettingsService _settings = new();

    public CommunityPromptActivationKeepsSettingsTests()
    {
        CoreSettings.ServiceProvider = () => _settings;
        _settings.Current.InstalledCommunityPromptIds.Clear();
        _settings.Current.ActiveCommunityPromptId = null;
        _settings.Current.SlutModeEnabled = false;
    }

    public void Dispose()
    {
        SettingsService.DisarmAllPendingSaves();
        CoreSettings.ServiceProvider = _old;
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private CompanionPromptSettings Player => _settings.Current.CompanionPrompt;

    /// <summary>Installs a prompt whose file carries <paramref name="file"/> as its whole settings block, then activates it.</summary>
    private void Activate(CompanionPromptSettings file)
    {
        var prompt = new CommunityPrompt { Id = "carrier", Name = "Carrier", Author = "Fixture", PromptSettings = file };
        var folder = Path.Combine(_root, "community-prompts");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, prompt.Id + ".json"), JsonConvert.SerializeObject(prompt));
        _settings.Current.InstalledCommunityPromptIds.Add(prompt.Id);
        using var service = new CommunityPromptService(userDataPath: _root);
        Assert.True(service.ActivatePrompt(prompt.Id));
        Assert.Equal(prompt.Id, _settings.Current.ActiveCommunityPromptId);
    }

    private static CompanionPromptSettings PersonaFile() => new()
    {
        Personality = "prompt personality",
        ExplicitReaction = "prompt explicit reaction",
        SlutModePersonality = "",
        KnowledgeBase = "prompt knowledge",
        ContextReactions = "prompt context reactions",
        OutputRules = "prompt output rules",
    };

    [Fact]
    public void The_six_persona_text_fields_change_and_the_custom_prompt_goes_on_the_wire()
    {
        Player.Personality = "player personality"; Player.ExplicitReaction = "player reaction"; Player.SlutModePersonality = "player slut text";
        Player.KnowledgeBase = "player knowledge"; Player.ContextReactions = "player context"; Player.OutputRules = "player rules";
        Player.UseCustomPrompt = false;

        Activate(PersonaFile());

        Assert.Equal("prompt personality", Player.Personality);
        Assert.Equal("prompt explicit reaction", Player.ExplicitReaction);
        Assert.Equal("", Player.SlutModePersonality); // the prompt's own (empty) text replaces the old one, as before
        Assert.Equal("prompt knowledge", Player.KnowledgeBase);
        Assert.Equal("prompt context reactions", Player.ContextReactions);
        Assert.Equal("prompt output rules", Player.OutputRules);
        Assert.True(Player.UseCustomPrompt);
    }

    [Fact]
    public void The_AI_provider_endpoint_key_model_and_sampler_stay_as_the_player_had_them()
    {
        Player.AiProvider = AiProviderType.OpenAiCompatible;
        Player.OpenAiCompatibleEndpoint = "https://player.invalid/v1"; Player.OpenAiCompatibleApiKey = "player-fixture-key";
        Player.OpenAiCompatibleModel = "player-model"; Player.AiModel = "player-ollama"; Player.AiOllamaHost = "http://player.invalid:11434/";
        Player.OpenAiCompatibleUseCustomSamplerSettings = true; Player.OpenAiCompatibleTemperature = 0.3; Player.OpenAiCompatibleTopK = 7;
        Player.DailyRequestLimit = 12;

        var file = PersonaFile();
        file.AiProvider = AiProviderType.Local; file.OpenAiCompatibleEndpoint = "https://prompt.invalid/v1"; file.OpenAiCompatibleApiKey = "prompt-key";
        file.OpenAiCompatibleModel = "prompt-model"; file.AiModel = "prompt-ollama"; file.AiOllamaHost = "http://prompt.invalid/";
        file.OpenAiCompatibleUseCustomSamplerSettings = false; file.OpenAiCompatibleTemperature = 1.9; file.OpenAiCompatibleTopK = 99;
        file.DailyRequestLimit = 0;
        Activate(file);

        Assert.Equal(AiProviderType.OpenAiCompatible, Player.AiProvider);
        Assert.Equal("https://player.invalid/v1", Player.OpenAiCompatibleEndpoint);
        Assert.Equal("player-fixture-key", Player.OpenAiCompatibleApiKey);
        Assert.Equal("player-model", Player.OpenAiCompatibleModel);
        Assert.Equal("player-ollama", Player.AiModel);
        Assert.Equal("http://player.invalid:11434/", Player.AiOllamaHost);
        Assert.True(Player.OpenAiCompatibleUseCustomSamplerSettings);
        Assert.Equal(0.3, Player.OpenAiCompatibleTemperature);
        Assert.Equal(7, Player.OpenAiCompatibleTopK);
        Assert.Equal(12, Player.DailyRequestLimit);
    }

    [Fact]
    public void No_AI_permission_switch_or_the_haptic_cap_moves_in_either_direction()
    {
        // The player's switches are the opposite of the defaults, and the prompt file carries the opposite again.
        Player.AllowAiToControlEffects = true; Player.AllowAiFlash = false; Player.AllowAiVideo = true; Player.AllowAiAudio = false;
        Player.AllowAiBubbles = false; Player.AllowAiSubliminal = false; Player.AllowAiOverlay = false; Player.AllowAiLockCard = false;
        Player.AllowAiBounce = false; Player.AllowAiHaptic = false; Player.AllowAiGetBackToMe = false; Player.MaxAiHapticIntensity = 0.2;

        var file = PersonaFile();
        file.AllowAiToControlEffects = false; file.AllowAiFlash = true; file.AllowAiVideo = false; file.AllowAiAudio = true;
        file.AllowAiBubbles = true; file.AllowAiSubliminal = true; file.AllowAiOverlay = true; file.AllowAiLockCard = true;
        file.AllowAiBounce = true; file.AllowAiHaptic = true; file.AllowAiGetBackToMe = true; file.MaxAiHapticIntensity = 1.0;
        Activate(file);

        Assert.True(Player.AllowAiToControlEffects); Assert.False(Player.AllowAiFlash); Assert.True(Player.AllowAiVideo); Assert.False(Player.AllowAiAudio);
        Assert.False(Player.AllowAiBubbles); Assert.False(Player.AllowAiSubliminal); Assert.False(Player.AllowAiOverlay); Assert.False(Player.AllowAiLockCard);
        Assert.False(Player.AllowAiBounce); Assert.False(Player.AllowAiHaptic); Assert.False(Player.AllowAiGetBackToMe);
        Assert.Equal(0.2, Player.MaxAiHapticIntensity);
    }

    [Fact]
    public void Chat_and_camera_shortcuts_and_chat_memory_stay_as_the_player_had_them()
    {
        Player.ChatShortcutKey = "J"; Player.ChatShortcutModifiers = "Alt"; Player.ChatShortcutGlobal = false;
        Player.CameraShortcutKey = "P"; Player.CameraShortcutModifiers = "Shift"; Player.CameraShortcutGlobal = false;
        Player.ChatMemoryEnabled = false;

        var file = PersonaFile();
        file.ChatShortcutKey = "T"; file.ChatShortcutModifiers = "Control"; file.ChatShortcutGlobal = true;
        file.CameraShortcutKey = "K"; file.CameraShortcutModifiers = "Control,Alt"; file.CameraShortcutGlobal = true;
        file.ChatMemoryEnabled = true;
        Activate(file);

        Assert.Equal("J", Player.ChatShortcutKey); Assert.Equal("Alt", Player.ChatShortcutModifiers); Assert.False(Player.ChatShortcutGlobal);
        Assert.Equal("P", Player.CameraShortcutKey); Assert.Equal("Shift", Player.CameraShortcutModifiers); Assert.False(Player.CameraShortcutGlobal);
        Assert.False(Player.ChatMemoryEnabled);
    }

    [Fact]
    public void An_acknowledgement_the_player_gave_survives_activation()
    {
        _settings.Current.SlutModeEnabled = true;
        ExplicitContentGate.MarkAcknowledged(Player);
        Player.ExplicitAcknowledgedAt = "2026-12-01T10:00:00Z"; Player.ExplicitAcknowledgedLocale = "en";

        var file = PersonaFile();
        file.SlutModePersonality = "prompt slut text";
        file.ExplicitContentAcknowledged = false; file.ExplicitAcknowledgedVersion = ""; file.ExplicitAcknowledgedAt = ""; file.ExplicitAcknowledgedLocale = "";
        Activate(file);

        Assert.True(ExplicitContentGate.IsAlreadyAcknowledged(Player));
        Assert.Equal("2026-12-01T10:00:00Z", Player.ExplicitAcknowledgedAt);
        Assert.Equal("en", Player.ExplicitAcknowledgedLocale);
        Assert.Equal("prompt slut text", Player.SlutModePersonality);
    }

    [Fact]
    public void A_prompt_file_can_never_acknowledge_explicit_content_for_the_player()
    {
        Player.ExplicitContentAcknowledged = false; Player.ExplicitAcknowledgedVersion = ""; Player.PromptEditorDisclaimerAcknowledged = false;

        var file = PersonaFile();
        ExplicitContentGate.MarkAcknowledged(file);
        file.ExplicitAcknowledgedAt = "2020-01-01T00:00:00Z"; file.PromptEditorDisclaimerAcknowledged = true;
        Activate(file);

        Assert.False(ExplicitContentGate.IsAlreadyAcknowledged(Player));
        Assert.False(Player.ExplicitContentAcknowledged);
        Assert.Equal("", Player.ExplicitAcknowledgedAt);
        Assert.False(Player.PromptEditorDisclaimerAcknowledged);
    }

    [Fact]
    public void Any_other_field_a_prompt_file_carries_is_ignored()
    {
        Player.CustomDomains = new Dictionary<string, string> { ["player.example"] = "Working" };
        var before = Player;

        var file = PersonaFile();
        file.CustomDomains = new Dictionary<string, string> { ["prompt.example"] = "Media" };
        Activate(file);

        Assert.Equal(new Dictionary<string, string> { ["player.example"] = "Working" }, Player.CustomDomains);
        // The live settings stay the player's own object; the prompt's copy is read, never adopted.
        Assert.Same(before, Player);
    }
}
