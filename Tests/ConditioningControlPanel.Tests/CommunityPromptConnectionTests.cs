using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1818: activating a community prompt (picked by hand, or on a companion switch with an
/// assigned prompt) replaced the whole CompanionPrompt, so the bring-your-own key, endpoint and
/// provider went back to the prompt's empty values. The connection belongs to this PC.
/// </summary>
public class CommunityPromptConnectionTests
{
    private static CompanionPromptSettings MyConnection() => new()
    {
        AiProvider = AiProviderType.OpenAiCompatible,
        AiModel = "dolphin3:latest",
        AiOllamaHost = "http://127.0.0.1:11434/",
        OpenAiCompatibleEndpoint = "https://example.invalid/v1",
        OpenAiCompatibleApiKey = "protected-key-blob",
        OpenAiCompatibleModel = "my-model",
        DailyRequestLimit = 40,
        OpenAiCompatibleUseCustomSamplerSettings = true,
        OpenAiCompatibleTemperature = 0.7,
        OpenAiCompatibleMinP = 0.05,
        Personality = "mine",
    };

    private static CompanionPromptSettings APrompt() => new()
    {
        Personality = "from the prompt",
        OutputRules = "prompt rules",
        AllowAiBubbles = false,
    };

    [Fact]
    public void Activating_a_prompt_keeps_the_key_endpoint_and_provider()
    {
        var applied = CommunityPromptService.WithConnectionKept(APrompt(), MyConnection());

        Assert.Equal(AiProviderType.OpenAiCompatible, applied.AiProvider);
        Assert.Equal("protected-key-blob", applied.OpenAiCompatibleApiKey);
        Assert.Equal("https://example.invalid/v1", applied.OpenAiCompatibleEndpoint);
        Assert.Equal("my-model", applied.OpenAiCompatibleModel);
        Assert.Equal("dolphin3:latest", applied.AiModel);
        Assert.Equal("http://127.0.0.1:11434/", applied.AiOllamaHost);
        Assert.Equal(40, applied.DailyRequestLimit);
        Assert.True(applied.OpenAiCompatibleUseCustomSamplerSettings);
        Assert.Equal(0.7, applied.OpenAiCompatibleTemperature);
        Assert.Equal(0.05, applied.OpenAiCompatibleMinP);
    }

    [Fact]
    public void The_prompt_still_brings_its_own_words_and_switches_the_custom_prompt_on()
    {
        var applied = CommunityPromptService.WithConnectionKept(APrompt(), MyConnection());

        Assert.Equal("from the prompt", applied.Personality);
        Assert.Equal("prompt rules", applied.OutputRules);
        Assert.False(applied.AllowAiBubbles);
        Assert.True(applied.UseCustomPrompt);
    }

    [Fact]
    public void The_installed_prompt_is_never_written_to()
    {
        var prompt = APrompt();

        var applied = CommunityPromptService.WithConnectionKept(prompt, MyConnection());
        applied.OpenAiCompatibleApiKey = "typed later";

        Assert.NotSame(prompt, applied);
        Assert.Equal("", prompt.OpenAiCompatibleApiKey);
        Assert.False(prompt.UseCustomPrompt);
    }

    [Fact]
    public void A_prompt_without_settings_falls_back_to_defaults_and_keeps_the_connection()
    {
        var applied = CommunityPromptService.WithConnectionKept(null, MyConnection());

        Assert.Equal("protected-key-blob", applied.OpenAiCompatibleApiKey);
        Assert.True(applied.UseCustomPrompt);
    }
}
