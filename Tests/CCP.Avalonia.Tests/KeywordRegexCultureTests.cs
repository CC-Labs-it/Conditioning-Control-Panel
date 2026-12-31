using System.Drawing;
using System.Text.RegularExpressions;
using CCP.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row B236: the screen-read matcher folds a regex trigger's case the same way on a Turkish regional format
/// as everywhere else.</summary>
public sealed class KeywordRegexCultureTests
{
    [Fact]
    public void The_screen_read_finds_a_lower_case_regex_trigger_in_upper_case_text_under_Turkish_formats()
    {
        using var culture = new CultureScope("tr-TR");
        Assert.False(Regex.IsMatch("INFO", "info", RegexOptions.IgnoreCase));   // the premise: this culture folds i and I apart

        var words = new[] { new ScreenOcrService.Word("INFO", new Rectangle(10, 10, 40, 20)) };
        var hit = Assert.Single(KeywordAudioRuntime.FindOcrMatches(new KeywordTrigger { Keyword = "info", MatchType = KeywordMatchType.Regex }, words));
        Assert.Equal(new Rectangle(10, 10, 40, 20), hit.Bounds);
    }
}
