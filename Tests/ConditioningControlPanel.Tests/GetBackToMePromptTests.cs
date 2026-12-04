using System;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.CommandData;
using ConditioningControlPanel.Services.AIService;
using ConditioningControlPanel.Services.AIService.Enrichment;
using ConditioningControlPanel.Services.Commands;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1768: "get back to me" never worked on local Ollama while every other companion effect
/// did. Every other effect had a worked example in the effects block; getbacktome was only a name in
/// the list, so a local model never wrote the command in a shape the parser takes. And when a
/// follow-up did fire, the model was sent "[Token=x, JsonOnly=False]", which reads as nothing.
/// </summary>
public class GetBackToMePromptTests
{
    [Fact]
    public void The_effects_block_teaches_a_getbacktome_the_parser_turns_into_a_follow_up()
    {
        var block = new PromptService().BuildEnrichmentMessage("[]", "now").Content;

        var line = block.Split('\n').Single(l => l.Contains("\"command\": \"getbacktome\""));
        var example = line.Substring(line.IndexOf("{ \"command\"", StringComparison.Ordinal)).Trim();
        var reply = "{ \"response\": \"I will~\", \"effects\": [ " + example + " ] }";

        var parsed = new AiResponseParser(() => "fallback").Parse(reply);

        var command = Assert.Single(parsed.Commands);
        Assert.Equal(AICommandType.getbacktome, command.Command);
        var data = Assert.IsType<GetBackToMe>(command.Data);
        Assert.InRange(data.Delay, 1, GetBackToMeCommand.MaxDelaySec);
        Assert.False(string.IsNullOrWhiteSpace(data.Text));
        Assert.False(data.JsonOnly);
        Assert.Equal("I will~", parsed.CleanText);
    }

    [Fact]
    public void The_effects_block_says_the_delay_is_in_seconds_and_capped()
    {
        var block = new PromptService().BuildEnrichmentMessage("[]", "now").Content;

        Assert.Contains("\"Delay\" is in seconds (at most " + GetBackToMeCommand.MaxDelaySec + ")", block);
    }

    [Theory]
    [InlineData(300, "5 minutes")]
    [InlineData(60, "1 minute")]
    [InlineData(90, "90 seconds")]
    public void The_follow_up_frame_tells_the_model_its_timer_is_up(int delay, string when)
    {
        var frame = GetBackToMeCommand.FollowUpFrame(delay, jsonOnly: false, spokenText: null);

        Assert.Contains(when + " ago is due now", frame);
        Assert.Contains("Get back to the user", frame);
        Assert.DoesNotContain("Token=", frame);
    }

    [Fact]
    public void A_follow_up_with_a_planned_line_asks_for_a_line_that_follows_on_and_never_quotes_it()
    {
        var frame = GetBackToMeCommand.FollowUpFrame(120, jsonOnly: false, spokenText: "time is up, good girl");

        Assert.Contains("follows on from it", frame);
        Assert.DoesNotContain("time is up, good girl", frame);
    }

    [Fact]
    public void An_effects_only_follow_up_asks_for_no_text()
        => Assert.Contains("leave \"response\" empty", GetBackToMeCommand.FollowUpFrame(30, jsonOnly: true, spokenText: null));
}
