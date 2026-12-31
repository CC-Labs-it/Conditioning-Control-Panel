using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;
using App = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public class EngineCrashWireTests
{
    [Fact]
    public void Launch_fires_once_only_for_a_consumed_sentinel_and_exit_clears()
    {
        var path = Path.Combine(CorePaths.UserData, "logs", "engine_session.active");
        EngineCrashSentinel.Clear();
        int fires = 0;
        try
        {
            App.RecoverEngineCrash(() => fires++);
            Assert.Equal(0, fires);
            EngineCrashSentinel.Mark("crash");
            App.RecoverEngineCrash(() => fires++);
            App.RecoverEngineCrash(() => fires++);
            Assert.Equal(1, fires);
            EngineCrashSentinel.Mark("running");
            ConditioningControlPanel.Services.Chaos.ChaosCrashSentinel.Mark("mode=dtrh-web");
            App.ClearCrashSentinelsOnExit();
            Assert.False(File.Exists(path));
            // WPF App.OnExit:6571: a clean exit mid-run must not report a chaos crash next launch.
            Assert.False(File.Exists(Path.Combine(CorePaths.UserData, "logs", "chaos_session.active")));
        }
        finally { EngineCrashSentinel.Clear(); ConditioningControlPanel.Services.Chaos.ChaosCrashSentinel.Clear(); }
    }
}
