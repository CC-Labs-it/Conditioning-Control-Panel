using System;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class SharedOverlayHostTests
{
    [Fact]
    public void FreeDesktopRaiseDemotesEvenWhenAlreadyNonTopmost() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var active = typeof(ChaosRunHost).GetField("_active", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldActive = active.GetValue(null);
        var pin = ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;
        var configure = SharedOverlayHost.Configure;
        var demote = SharedOverlayHost.Demote;
        var raise = SharedOverlayHost.Raise;
        Window? stage = null;
        int demotions = 0, raises = 0;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        SharedOverlayHost.Demote = w => { Assert.Same(stage, w); Assert.False(w.Topmost); demotions++; return true; };
        SharedOverlayHost.Raise = _ => { raises++; return true; };
        try
        {
            active.SetValue(null, true);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = false;
            using var lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            lease.Raise();
            lease.Raise();
            Assert.Equal(2, demotions);
            Assert.Equal(0, raises);
        }
        finally
        {
            active.SetValue(null, oldActive);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = pin;
            SharedOverlayHost.Configure = configure;
            SharedOverlayHost.Demote = demote;
            SharedOverlayHost.Raise = raise;
        }
    });
}
