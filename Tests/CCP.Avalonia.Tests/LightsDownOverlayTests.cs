using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

public partial class LightsDownOverlayTests
{
    [Fact]
    public void RefusesUnsafePlatformsBeforeMapping() => AvaloniaTestDispatcher.Run(() =>
    {
        var video = new Window();
        var shapeCalls = 0;
        Assert.False(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
            _ => false, _ => { shapeCalls++; return true; }));
        Assert.Equal(0, shapeCalls);
        Assert.False(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
            _ => true, _ => false));
        Assert.Equal(0, LightsDownOverlay.Count);
        video.Close();
    });

    [Fact]
    public void RefusesWhenWindowManagerCannotKeepVideoAbove() => AvaloniaTestDispatcher.Run(() =>
    {
        var video = new Window();
        var old = X11Overlay.WmCannotKeepAboveForTests;
        var shapeCalls = 0;
        try
        {
            X11Overlay.WmCannotKeepAboveForTests = () => true;
            Assert.False(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
                _ => true, _ => { shapeCalls++; return true; }, _ => true, (_, _) => true));
            Assert.Equal(0, shapeCalls);
            Assert.Equal(0, LightsDownOverlay.Count);
        }
        finally { X11Overlay.WmCannotKeepAboveForTests = old; LightsDownOverlay.CloseAll(); video.Close(); }
    });

    [Fact]
    public void RefusesTransparencyAndStackingFailures() => AvaloniaTestDispatcher.Run(() =>
    {
        var video = new Window();
        Assert.False(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
            _ => true, _ => true, _ => false));
        Assert.False(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
            _ => true, _ => true, _ => true, (_, _) => false));
        Assert.Equal(0, LightsDownOverlay.Count);
        video.Close();
    });

    // WPF opens the floating dim on Windows (Services/Super/LightsDownService.cs Open); X11 needs a compositor.
    [Theory]
    [InlineData("Win32", false, true)]
    [InlineData("X11", true, true)]
    [InlineData("X11", false, false)]
    [InlineData("None", true, false)]
    public void FloatingDimOpensOnWindowsAndOnComposedX11(string backend, bool composed, bool expected) =>
        Assert.Equal(expected, LightsDownOverlay.EligibleBackend(Enum.Parse<OverlayBackend>(backend), () => composed));

    // WPF LightsDownOverlay.KeepBelow: z-order walked from the top, the dim slotted directly under the lowest video.
    [Fact]
    public void WindowsKeepsTheDimDirectlyUnderTheLowestVideo()
    {
        IntPtr dim = 10, videoA = 20, videoB = 30, card = 40, other = 50;
        var moves = new System.Collections.Generic.List<(IntPtr, IntPtr)>();
        bool Insert(IntPtr me, IntPtr after) { moves.Add((me, after)); return true; }
        // Top to bottom: card, video A, dim, video B: the dim sits over B, so it goes under B.
        Assert.Equal(ConditioningControlPanel.SuperCore.LightsDownStack.Below,
            Win32Overlay.StackUnder(dim, new[] { videoA, videoB, card }, new[] { card, videoA, dim, videoB, other }, Insert));
        Assert.Equal((dim, videoB), Assert.Single(moves));
        // Already under every one of them: nothing moves.
        moves.Clear();
        Assert.Equal(ConditioningControlPanel.SuperCore.LightsDownStack.Below,
            Win32Overlay.StackUnder(dim, new[] { videoA, videoB }, new[] { videoA, videoB, dim, other }, Insert));
        Assert.Empty(moves);
        // A window that is not in the order cannot be promised; a refused move stays Wrong for the guard.
        Assert.Equal(ConditioningControlPanel.SuperCore.LightsDownStack.Unknown,
            Win32Overlay.StackUnder(dim, new[] { videoA, IntPtr.Zero }, new[] { videoA, dim }, Insert));
        Assert.Equal(ConditioningControlPanel.SuperCore.LightsDownStack.Wrong,
            Win32Overlay.StackUnder(dim, new[] { videoA }, new[] { dim, videoA }, (_, _) => false));
    }

    [Fact]
    public void PanicClosesAndCloseAllIsIdempotent() => AvaloniaTestDispatcher.Run(() =>
    {
        var video = new Window();
        Window? overlay = null;
        try
        {
            Assert.True(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
                _ => true, w => { overlay = w; return true; }, _ => true, (_, _) => true));
            Assert.False(overlay!.ShowActivated);
            Assert.False(overlay.Focusable);
            Assert.False(overlay.IsHitTestVisible);
            PanicSurfaces.All.Single(s => s.Id == "lights-down").Stop(null);
            Assert.Equal(0, LightsDownOverlay.Count);
            Assert.False(overlay.IsVisible);
            LightsDownOverlay.CloseAll();
            Assert.True(LightsDownOverlay.TryOpen(video, new PixelRect(0, 0, 100, 100), 1,
                _ => true, _ => true, _ => true, (_, _) => true));
            MandatoryVideoOverlay.Instance.CloseAll();
            Assert.Equal(0, LightsDownOverlay.Count);
        }
        finally { LightsDownOverlay.CloseAll(); video.Close(); }
    });
}
