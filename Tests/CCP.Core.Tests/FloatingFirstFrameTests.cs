using ConditioningControlPanel.Services.Video;
using Xunit;
using Verdict = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict;

namespace CCP.Core.Tests;

/// <summary>WPF FloatingFirstFrame.Decide (Services/Video/Floating/FloatingSpawn.cs:35-44), pinned by the same
/// cases as WPF FloatingVideoPolishTests.</summary>
public class FloatingFirstFrameTests
{
    [Fact]
    public void A_frame_reveals_at_once()
    {
        Assert.Equal(Verdict.Reveal, MandatoryVideoPresentation.DecideFirstFrame(true, null, 0, null));
        Assert.Equal(Verdict.Reveal, MandatoryVideoPresentation.DecideFirstFrame(true, 10, 0, 50));
    }

    [Fact]
    public void Without_a_frame_the_clip_must_have_played_a_while_before_it_is_shown()
    {
        var grace = MandatoryVideoPresentation.PlayingGraceMs;
        var moved = MandatoryVideoPresentation.AdvanceMs;
        Assert.Equal(Verdict.Wait, MandatoryVideoPresentation.DecideFirstFrame(false, grace - 1, moved, 100));
        Assert.Equal(Verdict.Reveal, MandatoryVideoPresentation.DecideFirstFrame(false, grace, moved, 100));
        // "Playing" alone is not a painted picture: a clip stuck on its first frame waits.
        Assert.Equal(Verdict.Wait, MandatoryVideoPresentation.DecideFirstFrame(false, grace * 5, moved - 1, 100));
        Assert.Equal((1000, 400), (grace, moved));
    }

    [Fact]
    public void A_clip_that_never_plays_is_skipped_at_the_budget()
    {
        var budget = MandatoryVideoPresentation.ReadyBudgetMs;
        Assert.Equal(Verdict.Wait, MandatoryVideoPresentation.DecideFirstFrame(false, null, 0, budget - 1));
        Assert.Equal(Verdict.Skip, MandatoryVideoPresentation.DecideFirstFrame(false, null, 0, budget));
        Assert.Equal(Verdict.Wait, MandatoryVideoPresentation.DecideFirstFrame(false, null, 0, null));
        Assert.Equal(4000, budget);
    }

    [Fact]
    public void A_playing_clip_with_no_proof_is_shown_at_the_budget_never_skipped()
    {
        var budget = MandatoryVideoPresentation.ReadyBudgetMs;
        Assert.Equal(Verdict.Wait, MandatoryVideoPresentation.DecideFirstFrame(false, 0, 0, budget - 1));
        Assert.Equal(Verdict.Reveal, MandatoryVideoPresentation.DecideFirstFrame(false, 0, 0, budget));
        Assert.Equal(Verdict.Reveal, MandatoryVideoPresentation.DecideFirstFrame(false, budget, 0, null));
    }
}
