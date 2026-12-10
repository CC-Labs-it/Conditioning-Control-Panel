using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e7 item 3: WPF raises the sheet page's HWND above every other child HWND of the door window on every open
/// (Controls/CounterSheetView.cs:597 RaiseHwnd, :733-741 SetWindowPos HWND_TOP), so the panel's browser or a video made after
/// the page warmed never draws over the sheet. A native view made later sits on top on Windows (CreateWindowEx, SetParent) and
/// on X11 (XReparentWindow) alike, so this head raises the page's native chain the same way on each open.
/// </summary>
public sealed class CounterSheetRaiseTests
{
    [Fact]
    public void EveryOpenRaisesThePageOverTheWindowsOtherNativeViews() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        var s = CoreSettings.Current;
        var (oldLevel, oldPage, oldRaise) = (s.MotionLevel, CounterSheetView.PageFactory, CounterSheetView.PageRaiser);
        try
        {
            s.MotionLevel = MotionLevel.Off;
            CounterSheetView.PageFactory = _ => new Border { Background = Brushes.Transparent };
            var raised = new List<Control>();
            CounterSheetView.PageRaiser = (_, page) => raised.Add(page);
            var d = CounterSheetViewTests.MakeDoor();
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);

            int first = sheet.Open(_ => { });
            Assert.NotEqual(0, first);
            Assert.Single(raised);
            sheet.Close(first, animate: false);
            Assert.Single(raised);   // a close raises nothing

            int second = sheet.Open(_ => { });
            Assert.Equal(2, raised.Count);
            Assert.Same(raised[0], raised[1]);   // the one kept page, raised again
            sheet.Close(second, animate: false);
            d.Window.Close();
        }
        finally { (s.MotionLevel, CounterSheetView.PageFactory, CounterSheetView.PageRaiser) = (oldLevel, oldPage, oldRaise); }
    });

    [Fact]
    public void TheRaiseWalksFromTheViewUpToTheWindowAndNeverPastIt()
    {
        IntPtr P(int n) => new(n);
        // view 1 inside holder 2 inside the door window 3, whose parent (4) is another app's world
        var parents = new Dictionary<IntPtr, IntPtr> { [P(1)] = P(2), [P(2)] = P(3), [P(3)] = P(4), [P(4)] = IntPtr.Zero };
        IntPtr Up(IntPtr h) => parents.TryGetValue(h, out var p) ? p : IntPtr.Zero;

        Assert.Equal(new[] { P(1), P(2) }, NativeViewCut.ChainBelow(P(1), P(3), Up));
        Assert.Equal(Array.Empty<IntPtr>(), NativeViewCut.ChainBelow(P(3), P(3), Up));
        Assert.Null(NativeViewCut.ChainBelow(P(1), P(9), Up));   // not in this window: nothing is restacked
        parents[P(5)] = P(5);
        Assert.Null(NativeViewCut.ChainBelow(P(5), P(3), Up));   // a loop ends the walk
        Assert.False(NativeViewCut.Raise(null, null));
    }

    private sealed class FakeHandle(IntPtr h, string descriptor) : global::Avalonia.Platform.IPlatformHandle
    {
        public IntPtr Handle { get; } = h;
        public string? HandleDescriptor => descriptor;
    }

    /// <summary>NOT READ NativeViewCut (lane z20): WPF cuts and shapes the web view's HWND, a DIRECT child of the window
    /// (GameCounterSheet.cs Cut, CounterSheetView.cs ApplyRegion). Avalonia hosts a native view inside a holder window of its
    /// own (Win32NativeControlHost / X11NativeControlHost DumbWindow, the attachment's _holder), so the holder is the direct
    /// child here and gets the same shape as the view; a view whose walk never reaches the window keeps the old one-window cut.</summary>
    [Fact]
    public void TheShapeCoversTheViewAndItsHolderUpToTheWindow()
    {
        IntPtr P(int n) => new(n);
        var parents = new Dictionary<IntPtr, IntPtr> { [P(1)] = P(2), [P(2)] = P(3), [P(3)] = P(4) };
        IntPtr Up(IntPtr h) => parents.TryGetValue(h, out var p) ? p : IntPtr.Zero;

        Assert.Equal(new[] { P(1), P(2) }, NativeViewCut.ShapeTargets(P(1), new FakeHandle(P(3), "HWND"), Up));
        Assert.Equal(new[] { P(1) }, NativeViewCut.ShapeTargets(P(1), null, Up));
        Assert.Equal(new[] { P(1) }, NativeViewCut.ShapeTargets(P(1), new FakeHandle(P(9), "HWND"), Up));
        Assert.False(NativeViewCut.Shape(null, null, new FakeHandle(P(3), "HWND")));
        Assert.False(NativeViewCut.Apply(new FakeHandle(P(1), "NSView"), cut: true, new FakeHandle(P(3), "NSView")));
    }
}
