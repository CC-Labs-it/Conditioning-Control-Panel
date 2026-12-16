using System;
using System.IO;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public sealed class ChaosDarterFieldTests
{
    private static AmbientBubble Rabbit(double width = 400, double height = 400) =>
        AmbientBubble.SpawnChaos(new Random(7), 0, 0, 0, width, height, 1,
            ChaosBubbleVariants.BuildDarter(0.5), ChaosMotion.RoamBounce);

    [Fact]
    public void Telegraph_holds_then_darter_moves_at_spec_speed()
    {
        var b = Rabbit();
        double x = b.X, y = b.Y;
        for (int i = 0; i < 12; i++) Assert.Equal(AmbientBubble.Result.Alive, b.Step());
        Assert.Equal(x, b.X);
        Assert.Equal(y, b.Y);
        b.Step();
        b.Step();
        Assert.Equal(ChaosBubbleVariants.DARTER_SPEED, Math.Sqrt(Math.Pow(b.X - x, 2) + Math.Pow(b.Y - y, 2)), 5);
    }

    [Fact]
    public void Darter_bounces_then_escapes_instead_of_roaming_forever()
    {
        var b = Rabbit();
        bool leftBounds = false;
        AmbientBubble.Result result = AmbientBubble.Result.Alive;
        for (int i = 0; i < 300 && result == AmbientBubble.Result.Alive; i++)
        {
            result = b.Step();
            leftBounds |= b.X < 0 || b.X > 400 - b.Size || b.Y < 0 || b.Y > 400 - b.Size;
        }
        Assert.True(leftBounds);
        Assert.Equal(AmbientBubble.Result.Done, result);
    }

    [Fact]
    public void Darter_lifetime_runs_at_field_pace()
    {
        var b = Rabbit(100000, 100000);
        for (int i = 0; i < 250; i++) Assert.Equal(AmbientBubble.Result.Alive, b.Step(timeScale: 0.12));
        AmbientBubble.Result result = AmbientBubble.Result.Alive;
        for (int i = 0; i < 2400 && result == AmbientBubble.Result.Alive; i++) result = b.Step(timeScale: 0.12);
        Assert.Equal(AmbientBubble.Result.Done, result);
    }

    [Fact]
    public void Darter_quick_catch_window_starts_after_telegraph_and_scales_with_field_pace()
    {
        var b = Rabbit(10000, 10000);
        Assert.Equal(ChaosBubbleVariants.DARTER_TELEGRAPH_MS, b.TelegraphRemainingMs);
        Assert.Equal(0, b.DarterActiveMs);
        Assert.False(b.WasQuickCatch);

        // During the 400 ms telegraph (12 * 32 = 384 ms < 400 ms), still telegraphing: not quick.
        for (int i = 0; i < 12; i++) b.Step();
        Assert.True(b.TelegraphRemainingMs > 0);
        Assert.Equal(0, b.DarterActiveMs);
        Assert.False(b.WasQuickCatch);

        // 13th step finishes telegraph (416 ms >= 400 ms); next steps advance DarterActiveMs by 32 ms.
        b.Step();
        Assert.Equal(0, b.TelegraphRemainingMs);
        Assert.Equal(0, b.DarterActiveMs);
        Assert.True(b.WasQuickCatch);

        for (int i = 0; i < 15; i++) b.Step();   // 15 * 32 = 480 ms <= 500 ms
        Assert.Equal(480, b.DarterActiveMs, 6);
        Assert.True(b.WasQuickCatch);

        b.Step();   // 16 * 32 = 512 ms > 500 ms
        Assert.Equal(512, b.DarterActiveMs, 6);
        Assert.False(b.WasQuickCatch);

        // Under slow-mo (0.12), active clock advances at field pace Floor(0.15): 32 * 0.15 = 4.8 ms/step.
        var slow = Rabbit(10000, 10000);
        for (int i = 0; i < 13; i++) slow.Step(timeScale: 0.12);
        for (int i = 0; i < 20; i++) slow.Step(timeScale: 0.12);
        Assert.Equal(20 * 32 * 0.15, slow.DarterActiveMs, 6);
        Assert.True(slow.WasQuickCatch);
    }

    [Fact]
    public void Darter_active_clock_pauses_while_field_is_frozen_or_held()
    {
        var field = new AmbientBubbleField(new Random(7));
        var b = Rabbit(10000, 10000);
        field.Bubbles.Add(b);
        for (int i = 0; i < 15; i++) field.Step();   // past telegraph, 2 active steps = 64 ms
        double activeBefore = b.DarterActiveMs;
        Assert.Equal(64, activeBefore, 6);
        Assert.True(b.WasQuickCatch);

        field.FreezeChaos = true;
        for (int i = 0; i < 25; i++) field.Step();
        Assert.Equal(activeBefore, b.DarterActiveMs, 6);
        Assert.True(b.WasQuickCatch);

        field.FreezeChaos = false;
        field.HoldChaos = true;
        for (int i = 0; i < 25; i++) field.Step();
        Assert.Equal(activeBefore, b.DarterActiveMs, 6);
        Assert.True(b.WasQuickCatch);

        field.HoldChaos = false;
        field.Step();
        Assert.Equal(activeBefore + 32, b.DarterActiveMs, 6);
    }

    [Fact]
    public void Sweeper_spank_redirects_boosts_speed_with_cap_and_respects_cooldown()
    {
        var spec = ChaosBubbleVariants.BuildDarter(0.5, sweeper: true);
        var b = AmbientBubble.SpawnChaos(new Random(3), 0, 0, 0, 1000, 1000, 1, spec, ChaosMotion.RoamBounce);
        double Speed() => Math.Sqrt(b.Velocity.X * b.Velocity.X + b.Velocity.Y * b.Velocity.Y);
        double initial = Speed();
        Assert.Equal(ChaosBubbleVariants.DARTER_SPEED, initial, 6);

        var rng = new Random(11);
        Assert.True(b.Spank(rng));
        double afterFirst = Speed();
        Assert.Equal(initial * 1.18, afterFirst, 6);

        // Cooldown (250 ms) blocks an immediate re-smack until stepped down.
        Assert.False(b.Spank(rng));
        Assert.Equal(afterFirst, Speed(), 6);

        // Step past cooldown and smack repeatedly to verify the 2.2x speed cap.
        for (int s = 0; s < 10; s++)
        {
            for (int i = 0; i < 9; i++) b.Step();   // 9 * 32 = 288 ms > 250 ms
            Assert.True(b.Spank(rng));
        }
        Assert.Equal(ChaosBubbleVariants.DARTER_SPEED * 2.2, Speed(), 6);
        Assert.False(b.Popping);
    }

    [Fact]
    public void Gg_multiply_localization_exists_in_all_ten_languages_without_banned_punctuation()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        var files = Directory.GetFiles(directory, "*.json");
        Assert.Equal(10, files.Length);
        foreach (var file in files)
        {
            var strings = JObject.Parse(File.ReadAllText(file));
            Assert.True(strings.TryGetValue("chaos_gg_multiply", out var value), Path.GetFileName(file));
            var text = value.Value<string>();
            Assert.False(string.IsNullOrWhiteSpace(text), Path.GetFileName(file));
            Assert.DoesNotContain("!", text);
            Assert.DoesNotContain("\u2014", text);
            Assert.DoesNotContain("\u2013", text);
        }
    }
}

