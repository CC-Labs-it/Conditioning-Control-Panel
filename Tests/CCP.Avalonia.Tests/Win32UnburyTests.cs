using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class Win32UnburyTests
{
    // Top to bottom: 1 = blur, 2 = one of our own effects, 9 = another program's topmost window, 5 = her.
    [Theory]
    [InlineData("1,5", false, null)]          // in place
    [InlineData("1,2,5", false, null)]        // our own effect over her stays over her
    [InlineData("1,9,5", false, "5>1")]       // covered by another program: back under the blur
    [InlineData("1,2,9,5", false, "5>1")]
    [InlineData("9,1,5", false, null)]        // over the blur as well: not hers to pass
    [InlineData("1,5,9", false, null)]
    [InlineData("1,2,5", true, "5>1")]        // lost her topmost bit
    [InlineData("5,1", false, null)]          // over the blur: StackUnder's case
    [InlineData("9,5", false, null)]          // no blur in the order
    public void A_window_covered_by_another_program_comes_back_under_the_blur(string order, bool lost, string? move)
    {
        var moves = new List<string>();
        Win32Overlay.Unbury(new IntPtr(5), new[] { new IntPtr(1) }, order.Split(',').Select(s => new IntPtr(int.Parse(s))).ToArray(),
            lost, h => h == new IntPtr(9), (w, after) => { moves.Add(w + ">" + after); return true; });
        Assert.Equal(move == null ? Array.Empty<string>() : new[] { move }, moves);
    }
}
