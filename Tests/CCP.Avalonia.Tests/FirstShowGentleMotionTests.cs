using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.WelcomeShow;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF's welcome show reads MotionFx.Level everywhere (FirstShowDesktopWindow.cs:312, FirstShowHighlight.cs:21-22,
/// FirstShowEffects, Guide): the motion setting capped to Reduced while Gentle Visuals is on or Windows animations are
/// off. This head read the raw setting, so a Gentle Visuals player got full-speed rings, nudges, bob and spiral.
/// </summary>
public class FirstShowGentleMotionTests
{
    [Fact]
    public Task TheShowsMotionIsCappedByGentleVisualsAndTheOs() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var s = CoreSettings.Current;
        var prev = (s.MotionLevel, s.GentleVisuals, UiMotionPreference.OsProbe);
        try
        {
            UiMotionPreference.OsProbe = () => true;
            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Full, true);
            UiMotionPreference.CacheStamp = long.MinValue;
            Assert.Equal(MotionLevel.Reduced, FirstShowEffects.Motion);
            Assert.Equal(MotionLevel.Reduced, new FirstShowHighlight().Motion());

            s.GentleVisuals = false;
            Assert.Equal(MotionLevel.Full, FirstShowEffects.Motion);
            Assert.Equal(MotionLevel.Full, new FirstShowHighlight().Motion());

            UiMotionPreference.OsProbe = () => false;
            UiMotionPreference.CacheStamp = long.MinValue;
            Assert.Equal(MotionLevel.Reduced, FirstShowEffects.Motion);

            s.MotionLevel = MotionLevel.Off;
            Assert.Equal(MotionLevel.Off, FirstShowEffects.Motion);
        }
        finally
        {
            (s.MotionLevel, s.GentleVisuals, UiMotionPreference.OsProbe) = prev;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });
}
