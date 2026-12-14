using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 52: the Dressing Room (a counter sheet over the panel) showed only in a rectangle of its old size after
/// the window was maximized. The sheet shaped its native page from the page slot's bounds before the slot was laid out at the
/// new size, and never shaped it again; the page's shape now follows the page slot's size whenever that size changes.</summary>
public sealed class CounterSheetResizeShapeTests
{
    private static readonly Uri Url = new("http://127.0.0.1:9/dressing/index.html");

    private static void With(Action<Func<Control?>> body)
    {
        var s = CoreSettings.Current;
        var keep = (s.MotionLevel, s.GentleVisuals, CounterSheetView.PageFactory, CounterSheetView.PageShaper, CounterSheetView.SheetUrl);
        Control? page = null;
        try
        {
            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Off, false);
            CounterSheetView.PageFactory = _ => page = new Border { Background = Brushes.Transparent };
            CounterSheetView.PageShaper = (_, _) => true;
            CounterSheetView.SheetUrl = () => Url;
            body(() => page);
        }
        finally { (s.MotionLevel, s.GentleVisuals, CounterSheetView.PageFactory, CounterSheetView.PageShaper, CounterSheetView.SheetUrl) = keep; }
    }

    /// <summary>Open the sheet and land its page (Motion Off: no slide).</summary>
    private static int OpenAndReveal(CounterSheetView sheet)
    {
        int session = sheet.Open(_ => { });
        sheet.Load(session, Url, () => { }, _ => { });
        sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        Dispatcher.UIThread.RunJobs();
        sheet.Post(session, new { type = "reply", reqId = "state" });
        sheet.Reveal();
        Dispatcher.UIThread.RunJobs();
        return session;
    }

    /// <summary>The device-pixel extent of a shape: its rightmost and lowest edge.</summary>
    private static (int W, int H) Extent(PixelRect[] rects) => (rects.Max(r => r.Right), rects.Max(r => r.Bottom));

    private static (int W, int H) PageSize(Control page) =>
        ((int)Math.Ceiling(page.Bounds.Width), (int)Math.Ceiling(page.Bounds.Height));

    [Fact]
    public void MaximizedWhileOpenThePageShapeGrowsWithThePage() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(page =>
        {
            var d = CounterSheetViewTests.MakeDoor(1000, 700);
            try
            {
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, "dressing", warm: false);
                OpenAndReveal(sheet);
                Assert.True(sheet.PageOnScreen);
                Assert.Equal(PageSize(page()!), Extent(sheet.PageShapeNow!));

                d.Window.Width = 1600;
                d.Window.Height = 1000;
                Dispatcher.UIThread.RunJobs();
                Assert.True(sheet.IsDown);
                Assert.True(PageSize(page()!).W > 1000);
                Assert.Equal(PageSize(page()!), Extent(sheet.PageShapeNow!));
            }
            finally { d.Window.Close(); }
        });
    });

    [Fact]
    public void OpenedAgainAfterTheWindowGrewThePageShapeIsTheNewSize() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(page =>
        {
            var d = CounterSheetViewTests.MakeDoor(1000, 700);
            try
            {
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, "dressing", warm: false);
                int first = OpenAndReveal(sheet);
                sheet.Close(first, animate: false);
                Dispatcher.UIThread.RunJobs();
                Assert.False(sheet.IsDown);

                d.Window.Width = 1600;
                d.Window.Height = 1000;
                Dispatcher.UIThread.RunJobs();
                OpenAndReveal(sheet);
                Assert.True(sheet.PageOnScreen);
                Assert.True(PageSize(page()!).W > 1000);
                Assert.Equal(PageSize(page()!), Extent(sheet.PageShapeNow!));
            }
            finally { d.Window.Close(); }
        });
    });
}
