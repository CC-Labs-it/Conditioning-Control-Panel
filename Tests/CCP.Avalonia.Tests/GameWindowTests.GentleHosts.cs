using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // B31 (review G2): the standalone Breakout init and the Descent init hear Gentle Visuals as reduced motion;
    // the browser arguments and profile folders still follow the raw Motion setting only.
    [Theory]
    [InlineData(MotionLevel.Full, false, "full", false)]
    [InlineData(MotionLevel.Full, true, "reduced", true)]
    [InlineData(MotionLevel.Off, true, "off", true)]
    public void BreakoutAndDescent_InitHearGentleVisuals(MotionLevel level, bool gentle, string motion, bool reduced) => RunBoard(() =>
    {
        CoreSettings.Current.MotionLevel = level;
        CoreSettings.Current.GentleVisuals = gentle;
        var breakout = new GameWindow(GameWindow.Games[GameWindow.BreakoutDemoId]);
        var dtrh = new GameWindow(GameWindow.Games[GameWindow.DtrhId]);
        try
        {
            var init = JObject.FromObject(breakout.InitMessage());
            Assert.Equal(motion, (string?)init["motion"]);
            Assert.Equal(reduced, (bool)init["reduced"]!);
            Assert.Equal(motion, (string?)JObject.FromObject(dtrh.DtrhInitMessage())["motionLevel"]);
            // No new browser argument and no new profile folder: the Descent folder still follows Off only.
            Assert.EndsWith(level == MotionLevel.Off ? "browser_data_avalonia_dtrh_reduce" : "browser_data_avalonia_dtrh_motion",
                dtrh.Web.WindowsUserDataFolder);
        }
        finally { breakout.Close(); dtrh.Close(); }
    });
}
