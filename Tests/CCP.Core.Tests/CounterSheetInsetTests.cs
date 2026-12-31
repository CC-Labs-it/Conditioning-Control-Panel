using ConditioningControlPanel.Services.PrizeCounter;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Inset and framing rules for the 2D counter sheet (WPF commit 51850a9bb1):
/// 44 DIP side inset and 40 DIP bottom inset so the sheet sits further in from the window edges.
/// </summary>
public class CounterSheetInsetTests
{
    [Fact]
    public void InsetConstants_Are44SideAnd40BottomDip()
    {
        Assert.Equal(44, CounterSheetRules.SideInsetDip);
        Assert.Equal(40, CounterSheetRules.BottomInsetDip);
    }

    [Fact]
    public void Frame_Applies44SideAnd40BottomInset_AndClampsLeftWhenBarStartsInsideInset()
    {
        // Full-width bar (bar.Left = 0 < 44): left clamps to 44, right = 1280 - 44 = 1236, bottom = 800 - 40 = 760.
        var fullBar = CounterSheetRules.Frame(
            new SheetSize(1280, 800),
            new SheetRect(0, 0, 1280, 48),
            CounterSheetRules.SideInsetDip,
            CounterSheetRules.BottomInsetDip,
            CounterSheetRules.MinWidthDip,
            CounterSheetRules.MinHeightDip);

        Assert.NotNull(fullBar);
        Assert.Equal(44, fullBar.Value.Left);
        Assert.Equal(48, fullBar.Value.Top);
        Assert.Equal(1236, fullBar.Value.Right);
        Assert.Equal(760, fullBar.Value.Bottom);
        Assert.Equal(1192, fullBar.Value.Width);
        Assert.Equal(712, fullBar.Value.Height);

        // Bar starting at 20 (< 44) still clamps left to 44.
        var narrowLeftBar = CounterSheetRules.Frame(
            new SheetSize(1000, 700),
            new SheetRect(20, 10, 980, 40),
            CounterSheetRules.SideInsetDip,
            CounterSheetRules.BottomInsetDip,
            CounterSheetRules.MinWidthDip,
            CounterSheetRules.MinHeightDip);

        Assert.NotNull(narrowLeftBar);
        Assert.Equal(44, narrowLeftBar.Value.Left);
        Assert.Equal(50, narrowLeftBar.Value.Top);
        Assert.Equal(956, narrowLeftBar.Value.Right);
        Assert.Equal(660, narrowLeftBar.Value.Bottom);
    }

    [Fact]
    public void Frame_KeepsBarLeftWhenPast44Inset_WhileApplyingRightAndBottomInsets()
    {
        // Panel header sits to the right of the nav rail (bar.Left = 100 > 44).
        var f = CounterSheetRules.Frame(
            new SheetSize(1500, 900),
            new SheetRect(100, 40, 1400, 50),
            CounterSheetRules.SideInsetDip,
            CounterSheetRules.BottomInsetDip,
            CounterSheetRules.MinWidthDip,
            CounterSheetRules.MinHeightDip);

        Assert.NotNull(f);
        Assert.Equal(100, f.Value.Left);
        Assert.Equal(90, f.Value.Top);
        Assert.Equal(1456, f.Value.Right);
        Assert.Equal(860, f.Value.Bottom);
        Assert.Equal(1356, f.Value.Width);
        Assert.Equal(770, f.Value.Height);
    }

    [Theory]
    [InlineData(448, 400, 0, true)]    // 448 - 44 - 44 = 360 (exact MinWidthDip)
    [InlineData(447, 400, 0, false)]   // 447 - 44 - 44 = 359 < 360
    [InlineData(800, 328, 0, true)]    // 328 - 48 - 40 = 240 (exact MinHeightDip)
    [InlineData(800, 327, 0, false)]   // 327 - 48 - 40 = 239 < 240
    [InlineData(504, 400, 100, true)]  // 504 - 44 - 100 = 360 (exact MinWidthDip past bar.Left)
    [InlineData(503, 400, 100, false)] // 503 - 44 - 100 = 359 < 360
    public void Frame_ReturnsNullWhenInsetsShrinkSlotBelowMinimum(double width, double height, double barLeft, bool fits)
    {
        var f = CounterSheetRules.Frame(
            new SheetSize(width, height),
            new SheetRect(barLeft, 0, width - barLeft, 48),
            CounterSheetRules.SideInsetDip,
            CounterSheetRules.BottomInsetDip,
            CounterSheetRules.MinWidthDip,
            CounterSheetRules.MinHeightDip);

        Assert.Equal(fits, f != null);
    }
}
