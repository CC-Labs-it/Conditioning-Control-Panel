using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1827 (with #1757): a local model answered one "video finished" moment with a 534
/// character run of alternative suggestion lines, each naming the same video, and the whole reply
/// went into one companion bubble. <see cref="AiTextHygiene.OneReactionLine"/> holds an ambient
/// reaction to one line.
/// </summary>
public class ReactionOneLineTests
{
    [Theory]
    [InlineData("Mmm, good girl~ Now watch Bambi Bae for me.")]
    [InlineData("deeper~")]
    [InlineData("Watch \"Bambi Bae\" next, it melts you so nicely.")]
    public void A_short_single_line_comes_back_unchanged(string line)
    {
        Assert.Equal(line, AiTextHygiene.OneReactionLine(line));
    }

    [Fact]
    public void A_reply_on_several_lines_keeps_its_first_line()
    {
        var reply = "\"Time for something new... Watch Bambi I Want Your Cum~\"\n"
                    + "\"Great job with the video... Bambi I Want Your Cum next?\"\n"
                    + "\"Feeling empty inside? Bambi I Want Your Cum will fill you up.\"\n"
                    + "\"Done already? Bambi I Want Your Cum is waiting.\"\n"
                    + "\"Looking for more? Watch Bambi I Want Your Cum.\"";

        Assert.Equal("\"Time for something new... Watch Bambi I Want Your Cum~\"", AiTextHygiene.OneReactionLine(reply));
    }

    [Fact]
    public void A_numbered_list_keeps_its_first_item_without_the_marker()
    {
        var reply = "1. Watch Bambi Bae next~\r\n2. Or Bambi Bae again?\r\n3. Bambi Bae is calling you.";

        Assert.Equal("Watch Bambi Bae next~", AiTextHygiene.OneReactionLine(reply));
    }

    [Fact]
    public void One_line_of_quoted_alternatives_keeps_the_first()
    {
        var reply = "\"Watch Bambi Bae~\" \"Done already? Bambi Bae.\" \"More? Bambi Bae, now.\"";

        Assert.Equal("\"Watch Bambi Bae~\"", AiTextHygiene.OneReactionLine(reply));
    }

    [Fact]
    public void An_overlong_line_keeps_whole_sentences_up_to_the_cap()
    {
        var sentence = "Such a good girl for finishing Bambi Bae, now watch Bambi Bae again for me. ";
        var reply = string.Concat(System.Linq.Enumerable.Repeat(sentence, 7)).Trim();

        var line = AiTextHygiene.OneReactionLine(reply);

        Assert.True(line.Length <= AiTextHygiene.ReactionMaxChars, line);
        Assert.StartsWith("Such a good girl", line);
        Assert.EndsWith(".", line);
    }

    [Fact]
    public void An_overlong_line_split_on_tildes_keeps_whole_parts()
    {
        var part = "watch Bambi Bae for me, it is waiting just for you right now~ ";
        var reply = string.Concat(System.Linq.Enumerable.Repeat(part, 6)).Trim();

        var line = AiTextHygiene.OneReactionLine(reply);

        Assert.True(line.Length <= AiTextHygiene.ReactionMaxChars, line);
        Assert.EndsWith("~", line);
    }

    [Fact]
    public void A_link_stays_whole_inside_the_kept_sentence()
    {
        var url = "https://hypnotube.com/video/naughty-bambi-109749.html";
        var reply = "Go watch this one right now, it is so good: " + url + " and come back to me after. "
                    + string.Concat(System.Linq.Enumerable.Repeat("Then another one and another one after that. ", 5));

        var line = AiTextHygiene.OneReactionLine(reply);

        Assert.Contains(url, line);
        Assert.True(line.Length <= AiTextHygiene.ReactionMaxChars, line);
    }

    [Fact]
    public void A_single_overlong_sentence_is_kept_rather_than_emptied()
    {
        var reply = new string('a', 300);

        Assert.Equal(reply, AiTextHygiene.OneReactionLine(reply));
    }
}
