using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // B30 (review G1, a regression against WPF CaucusHostService.cs:274): the classic race page is told reduced
    // motion while Gentle Visuals is on, even with Motion at Full; the Windows animation flag is still not asked.
    [Theory]
    [InlineData(MotionLevel.Full, false, false)]
    [InlineData(MotionLevel.Full, true, true)]
    [InlineData(MotionLevel.Reduced, false, true)]
    [InlineData(MotionLevel.Off, true, true)]
    public void Race_InitTellsReducedMotionUnderGentleVisuals(MotionLevel level, bool gentle, bool reduced) => RunBoard(() =>
    {
        CoreSettings.Current.MotionLevel = level;
        CoreSettings.Current.GentleVisuals = gentle;
        var w = new GameWindow(GameWindow.Games["raceclassic"]);
        try { Assert.Equal(reduced, (bool)JObject.FromObject(w.RaceInitMessage())["settings"]!["reducedMotion"]!); }
        finally { w.Close(); }
    });
}
