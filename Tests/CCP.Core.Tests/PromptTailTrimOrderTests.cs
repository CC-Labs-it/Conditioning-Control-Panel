using System;
using System.Linq;
using ConditioningControlPanel.Services.Companion.Brain;
using ConditioningControlPanel.Services.Moderation;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Preview bug 35: on 19 replies across both testers the companion's tail was cut from about 1,400 chars to the
/// header and the instruction ("tail 1445->177 chars"), because the 9,000-char soft ceiling left about 270 chars
/// after a stock 8,700-char prefix. The tail now keeps whole up to the proxy's own limit, and past it the
/// context lines (time of day, the name line, the vary reminder) go before any reply rule, memory line or
/// exclusion set. The prefix, which ends with the safety floor, is still never cut.
/// </summary>
public sealed class PromptTailTrimOrderTests
{
    private const string Memory1 = "What you remember about them:";
    private const string Memory2 = "- They asked you never to bring up their job.";
    private const string NameLine = "Call them Mort now and then. Never ask their name, a real name or about family; if they give you another name, use it.";
    private const string Exclusion = "Already suggested recently (pick something else): Naughty Bambi, Bambi Bae, Overload, Day 1";

    private static readonly string TimeLine = PromptAssembler.TimeOfDayLine(new DateTime(2026, 12, 11, 14, 0, 0));
    private static readonly string Instruction = PromptAssembler.ReactionInstruction;

    /// <summary>A Reaction tail in BuildTail's order: memory, name, exclusion, vary, time, the two reply rules, instruction.</summary>
    private static string Tail() => string.Join("\n",
        PromptAssembler.TailHeader, Memory1, Memory2, NameLine, Exclusion, PromptAssembler.VaryPicksRule, TimeLine,
        PromptAssembler.SpokenAloudRule, PromptAssembler.AntiRepeatLine, Instruction);

    /// <summary>A prefix of exactly <paramref name="length"/> chars that ends with the safety floor.</summary>
    private static string Prefix(int length)
    {
        var floor = "\n\n" + SafetyComposer.Floor;
        return SafetyComposer.Preamble + new string('p', length - SafetyComposer.Preamble.Length - floor.Length) + floor;
    }

    /// <summary>A prefix that leaves the tail <paramref name="over"/> chars more than the hard cap allows.</summary>
    private static string PrefixOver(string tail, int over) => Prefix(PromptAssembler.ProxyHardRejectCap - 2 - tail.Length + over);

    [Fact]
    public void Over_the_soft_ceiling_but_under_the_proxy_cap_the_tail_is_sent_whole()
    {
        var tail = Tail();
        var prefix = PrefixOver(tail, -40);
        Assert.True(prefix.Length + 2 + tail.Length > PromptAssembler.SystemMessageCharCeiling);

        var composed = PromptAssembler.Compose(prefix, tail, Instruction);

        Assert.Equal(prefix + "\n\n" + tail, composed);
    }

    [Fact]
    public void Just_over_the_proxy_cap_only_the_time_of_day_line_goes()
    {
        var tail = Tail();
        var composed = PromptAssembler.Compose(PrefixOver(tail, 10), tail, Instruction);

        Assert.True(composed.Length <= PromptAssembler.ProxyHardRejectCap, $"{composed.Length} chars");
        Assert.DoesNotContain(TimeLine, composed);
        foreach (var kept in new[] { Memory1, Memory2, NameLine, Exclusion, PromptAssembler.VaryPicksRule,
                     PromptAssembler.SpokenAloudRule, PromptAssembler.AntiRepeatLine })
            Assert.Contains(kept, composed);
        Assert.EndsWith(Instruction, composed);
    }

    [Fact]
    public void At_the_testers_size_the_context_lines_go_and_every_reply_rule_memory_line_and_the_exclusion_set_stay()
    {
        // About the testers' size: prefix_tok~2181 is an 8,724-char prefix, and the logged Reaction tail was 1,445 chars.
        var tail = Tail();
        tail = tail.Replace(Memory2, Memory2 + "\n" + string.Join("\n",
            Enumerable.Repeat("- A remembered fact padding the tail to the logged size.", 1)));
        var pad = 1445 - tail.Length;
        Assert.True(pad >= 0, $"the stock tail is already {tail.Length} chars");
        tail = tail.Replace(Memory1, Memory1 + new string(' ', pad));
        Assert.Equal(1445, tail.Length);
        var prefix = Prefix(8700);

        var composed = PromptAssembler.Compose(prefix, tail, Instruction);

        Assert.True(composed.Length <= PromptAssembler.ProxyHardRejectCap, $"{composed.Length} chars");
        Assert.StartsWith(prefix, composed);
        Assert.Contains(SafetyComposer.Floor, composed);
        foreach (var gone in new[] { TimeLine, NameLine, PromptAssembler.VaryPicksRule })
            Assert.DoesNotContain(gone, composed);
        foreach (var kept in new[] { Memory1, Memory2, Exclusion, PromptAssembler.SpokenAloudRule, PromptAssembler.AntiRepeatLine })
            Assert.Contains(kept, composed);
        Assert.EndsWith(Instruction, composed);
    }

    [Fact]
    public void Once_the_context_lines_are_gone_the_rest_still_goes_from_the_end_and_the_instruction_stays_last()
    {
        var tail = Tail();
        var context = TimeLine.Length + NameLine.Length + PromptAssembler.VaryPicksRule.Length + 3;
        var composed = PromptAssembler.Compose(PrefixOver(tail, context + 5), tail, Instruction);

        Assert.True(composed.Length <= PromptAssembler.ProxyHardRejectCap, $"{composed.Length} chars");
        Assert.DoesNotContain(PromptAssembler.AntiRepeatLine, composed);
        foreach (var kept in new[] { Memory1, Memory2, Exclusion, PromptAssembler.SpokenAloudRule })
            Assert.Contains(kept, composed);
        Assert.EndsWith(PromptAssembler.TailHeader + "\n" + Memory1 + "\n" + Memory2 + "\n" + Exclusion + "\n"
                        + PromptAssembler.SpokenAloudRule + "\n" + Instruction, composed);
    }
}
