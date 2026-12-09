using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF QuizWindow.TriggerRandomEffect (QuizWindow.xaml.cs:1160-1186): an answer rolls one of
/// four (flash, two or three bubbles, subliminal, nothing), then an independent one-in-four Mind Wipe
/// that only plays with clips loaded. Stricter here: no roll inside the post-panic quiet.</summary>
public sealed class QuizRandomEffectTests
{
    /// <summary>Plays back scripted dice in call order.</summary>
    private sealed class ScriptedRandom(params int[] rolls) : Random
    {
        private readonly Queue<int> _rolls = new(rolls);
        public override int Next(int maxValue) => _rolls.Dequeue();
        public override int Next(int minValue, int maxValue) => _rolls.Dequeue();
    }

    private sealed class Counts
    {
        public int Flash, Bubble, Subliminal, MindWipe;
        public int Clips = 3;
        public bool Silenced;

        public QuizWindow.QuizEffects Effects() => new(
            () => Flash++, () => Bubble++, () => Subliminal++, () => Clips, () => MindWipe++, () => Silenced);
    }

    [Theory]
    [InlineData(0, 1, 0, 0)]   // flash burst
    [InlineData(2, 0, 0, 1)]   // subliminal
    [InlineData(3, 0, 0, 0)]   // nothing
    public void EachPrimaryBranchFiresOnlyItsEffect(int roll, int flash, int bubbles, int subliminal)
    {
        var c = new Counts();
        QuizWindow.RollRandomEffect(new ScriptedRandom(roll, 1), c.Effects());
        Assert.Equal((flash, bubbles, subliminal, 0), (c.Flash, c.Bubble, c.Subliminal, c.MindWipe));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void TheBubbleBranchSpawnsTwoOrThree(int count)
    {
        var c = new Counts();
        QuizWindow.RollRandomEffect(new ScriptedRandom(1, count, 1), c.Effects());
        Assert.Equal((0, count, 0, 0), (c.Flash, c.Bubble, c.Subliminal, c.MindWipe));
    }

    [Fact]
    public void MindWipeRollsIndependentlyAndNeedsClips()
    {
        var c = new Counts();
        QuizWindow.RollRandomEffect(new ScriptedRandom(0, 0), c.Effects());
        Assert.Equal((1, 1), (c.Flash, c.MindWipe));   // both on one answer

        c = new Counts { Clips = 0 };
        QuizWindow.RollRandomEffect(new ScriptedRandom(3, 0), c.Effects());
        Assert.Equal(0, c.MindWipe);   // WPF checks AudioFileCount first: no clips, no Mind Wipe path at all

        c = new Counts();
        QuizWindow.RollRandomEffect(new ScriptedRandom(3, 2), c.Effects());
        Assert.Equal(0, c.MindWipe);
    }

    [Fact]
    public void TheOddsMatchWpf()
    {
        var c = new Counts();
        var rng = new Random(1234);
        const int n = 20_000;
        for (var i = 0; i < n; i++) QuizWindow.RollRandomEffect(rng, c.Effects());
        // A quarter each for flash, bubbles, subliminal; bubbles average 2.5 a burst; Mind Wipe a quarter.
        Assert.InRange(c.Flash / (double)n, 0.23, 0.27);
        Assert.InRange(c.Subliminal / (double)n, 0.23, 0.27);
        Assert.InRange(c.Bubble / (double)n, 0.25 * 2.5 - 0.05, 0.25 * 2.5 + 0.05);
        Assert.InRange(c.MindWipe / (double)n, 0.23, 0.27);
    }

    [Fact]
    public void NothingRollsInsideThePanicQuiet()
    {
        var c = new Counts { Silenced = true };
        for (var i = 0; i < 200; i++) QuizWindow.RollRandomEffect(new Random(i), c.Effects());
        Assert.Equal((0, 0, 0, 0), (c.Flash, c.Bubble, c.Subliminal, c.MindWipe));
    }

    [Fact]
    public void TheAnswerHandlerRollsTheHeadEffects()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "QuizWindow.axaml.cs"));
        var answer = src.IndexOf("PlayRandomChime();\n            }", StringComparison.Ordinal);
        if (answer < 0) answer = src.IndexOf("PlayRandomChime();\r\n            }", StringComparison.Ordinal);
        Assert.True(answer > 0);
        Assert.Contains("TriggerRandomEffect();", src.Substring(answer, 120));
        Assert.Contains("PanicAftermath.TriggersSilenced", src);
        Assert.Contains("CoreMindWipe.ClipCount", src);
        Assert.Contains("mayRest: false", src);
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
