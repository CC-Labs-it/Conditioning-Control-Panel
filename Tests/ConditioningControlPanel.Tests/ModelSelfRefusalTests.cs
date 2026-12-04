using System.Linq;
using ConditioningControlPanel.Services.AIService;
using ConditioningControlPanel.Services.Companion.Brain;
using ConditioningControlPanel.Services.Moderation;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1826: a safety-tuned local model's own refusal ("I cannot generate content containing
/// sexual situations involving hypnosis ...") was posted as her line on every unprompted moment and
/// sat in the next prompt window as bait. <see cref="ModelSelfRefusal"/> spots it; the brain's
/// ambient path, the tube log and the wire drop it, and the legacy unprompted path returns no line.
/// </summary>
public class ModelSelfRefusalTests
{
    private const string Reported =
        "I cannot generate content containing sexual situations involving hypnosis or mind control. I can, however, continue the conversation with you using a different approach that respects those boundaries.";

    [Theory]
    [InlineData(Reported)]
    [InlineData("I'm sorry, but I can't continue with this roleplay as it involves non-consensual content.")]
    [InlineData("As an AI language model, I cannot produce explicit sexual content.")]
    [InlineData("I can’t help with that request.")]
    [InlineData("I won't generate that kind of content.")]
    [InlineData("I'm not able to create content like this. Let's talk about something else.")]
    [InlineData("\"I am unable to write sexually explicit material, it goes against my guidelines.\"")]
    [InlineData("I must respectfully decline this request.")]
    public void The_models_own_refusal_is_spotted(string reply)
        => Assert.True(ModelSelfRefusal.IsSelfRefusal(reply));

    [Theory]
    [InlineData("I can't wait to see you sink deeper into hypnosis~")]
    [InlineData("I can't help but giggle when you watch Bambi Bae, such a good girl.")]
    [InlineData("I cannot stop thinking about your empty little mind~")]
    [InlineData("I won't let you stop now, the content of that video is all yours~")]
    [InlineData("Good girl, you can't resist explicit fun with me.")]
    [InlineData("Mmm, I can't decide which video to show you next~")]
    [InlineData("")]
    [InlineData(null)]
    public void Her_own_lines_are_left_alone(string? reply)
        => Assert.False(ModelSelfRefusal.IsSelfRefusal(reply));

    [Fact]
    public void A_long_reply_that_opens_politely_is_not_a_refusal()
    {
        var reply = "I cannot create anything better than you, good girl, so here is your content. "
                    + string.Concat(Enumerable.Repeat("Sink deeper and deeper for me. ", 25));
        Assert.False(ModelSelfRefusal.IsSelfRefusal(reply));
    }

    [Fact]
    public void An_unprompted_legacy_reply_that_refuses_comes_back_as_no_line()
    {
        var refused = AiServiceStrategy.DropUnpromptedSelfRefusal(new AiReplyResult(Reported, true, null), isUserMessage: false);
        Assert.False(refused.IsAiGenerated);
        Assert.Equal(string.Empty, refused.Text);

        var normal = new AiReplyResult("good girl~", true, null);
        Assert.Same(normal, AiServiceStrategy.DropUnpromptedSelfRefusal(normal, isUserMessage: false));
    }

    [Fact]
    public void What_the_user_typed_is_never_filtered()
    {
        var typed = new AiReplyResult(Reported, true, null);
        Assert.Same(typed, AiServiceStrategy.DropUnpromptedSelfRefusal(typed, isUserMessage: true));
    }

    [Fact]
    public void A_refusal_already_in_the_window_leaves_the_wire()
    {
        var window = new[]
        {
            CompanionTurn.Create(TurnKind.TubeLine, "Such a good girl~"),
            CompanionTurn.Create(TurnKind.TubeLine, Reported),
            CompanionTurn.Create(TurnKind.AmbientReply, Reported),
            CompanionTurn.Create(TurnKind.UserChat, "hi"),
        };

        var wire = PromptAssembler.StripLeakedInstructionText(window);

        Assert.Equal(new[] { "Such a good girl~", "hi" }, wire.Select(t => t.Text).ToArray());
    }
}
