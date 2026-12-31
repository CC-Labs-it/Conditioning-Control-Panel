using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public partial class AfterglowOverlayTests
{
    /// <summary>WPF <c>AfterglowLineLayer.cs:71</c> and <c>SubliminalService.AfterglowRestsCard</c> (:265-266) ask
    /// <c>App.CompositorEnabled</c>, the "Unified overlay renderer" switch: off, no ghost joins a line and the
    /// ambient card never rests for Afterglow.</summary>
    [Fact]
    public Task TheUnifiedRendererSwitchOffShowsNoLineAndKeepsTheCard() => With(premium: true, s =>
    {
        s.UnifiedOverlayHost = false;
        Assert.False(AfterglowLineOverlay.Runs());
        Assert.False(AfterglowLineOverlay.RestsCard());
        AfterglowLineOverlay.WordShown("good");
        Assert.False(AfterglowLineOverlay.Up);
        Assert.Equal(0, AfterglowLineOverlay.Count);

        s.UnifiedOverlayHost = true;
        Assert.True(AfterglowLineOverlay.RestsCard());
        AfterglowLineOverlay.WordShown("good");
        Assert.True(AfterglowLineOverlay.Up);
    });
}
