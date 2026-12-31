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
            // One folder at every Motion level, or the options look reset after a change.
            Assert.Equal(GameWindow.DtrhBrowserFolder(CorePaths.UserData, level), dtrh.Web.WindowsUserDataFolder);
        }
        finally { breakout.Close(); dtrh.Close(); }
    });

    [Fact]
    public void AFolderWhoseBrowserIsStillClosing_KeepsItsMotionSwitch() => RunBoard(() =>
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-hold-" + System.Guid.NewGuid().ToString("N"));
        string Arguments(MotionLevel level)
        {
            CoreSettings.Current.MotionLevel = level;
            var args = (global::Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(global::Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs));
            args.UserDataFolder = folder;
            GameWindow.ConfigureHostedPageMotion(args);
            return args.AdditionalBrowserArguments!;
        }
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder, "EBWebView"));
            var normal = Arguments(MotionLevel.Full);
            Assert.Contains("--force-prefers-no-reduced-motion", normal);
            if (System.OperatingSystem.IsWindows())
                using (new System.IO.FileStream(System.IO.Path.Combine(folder, "EBWebView", "lockfile"), System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read))
                    Assert.Equal(normal, Arguments(MotionLevel.Off));
            Assert.Contains("--force-prefers-reduced-motion", Arguments(MotionLevel.Off));   // closed, its lock file left behind
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    });

    // What a member saw before the update stays, and a later Motion change never moves it.
    [Theory]
    [InlineData("", MotionLevel.Full, "motion")]
    [InlineData("", MotionLevel.Off, "motion")]
    [InlineData("reduce", MotionLevel.Full, "reduce")]
    [InlineData("motion", MotionLevel.Off, "motion")]
    [InlineData("motion,reduce", MotionLevel.Full, "motion")]
    [InlineData("motion,reduce", MotionLevel.Reduced, "motion")]
    [InlineData("motion,reduce", MotionLevel.Off, "reduce")]
    public void Descent_KeepsOneFolder(string used, MotionLevel level, string kept)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-dtrh-" + System.Guid.NewGuid().ToString("N"));
        string Folder(string end) => System.IO.Path.Combine(root, "browser_data_avalonia_dtrh_" + end);
        try
        {
            foreach (var end in used.Split(',', System.StringSplitOptions.RemoveEmptyEntries))
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Folder(end), "EBWebView", "Default", "Local Storage", "leveldb"));
            Assert.Equal(Folder(kept), GameWindow.DtrhBrowserFolder(root, level));
            foreach (var later in new[] { MotionLevel.Off, MotionLevel.Reduced, MotionLevel.Full })
                Assert.Equal(Folder(kept), GameWindow.DtrhBrowserFolder(root, later));
        }
        finally { try { System.IO.Directory.Delete(root, true); } catch { } }
    }
}
