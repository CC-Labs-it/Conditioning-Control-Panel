using System.Globalization;
using CCP.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row B234: the Deeper player's Left arrow seeks the page's video by a negative whole number, which went
/// into the script text in the member's culture. Under Swedish formats the minus is a sign JavaScript rejects.</summary>
public sealed class EnhancementPlayerSeekScriptTests
{
    [Fact]
    public void A_seek_back_is_written_with_a_plain_minus_under_Swedish_formats()
    {
        using var culture = new CultureScope("sv-SE");
        Assert.NotEqual("-5", (-5).ToString(CultureInfo.CurrentCulture));   // the premise: this culture writes another sign

        var back = EnhancementPlayerWindow.SeekScript(-5);
        Assert.Contains("l.currentTime+(-5))", back);
        Assert.Contains("l.currentTime+(30))", EnhancementPlayerWindow.SeekScript(30));
    }
}
