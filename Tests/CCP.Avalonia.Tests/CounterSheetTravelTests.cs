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
using ConditioningControlPanel.Services.Startup;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c27 items 4-7 and 9 (WPF Controls/CounterSheetView.cs): the gold edge stays out while the sheet slides and
/// comes in on landing; the page itself travels with the slide (layout margin, native shape cut at the bar line) and slides
/// up on close; a warm page holds the slide for its hand-over; a re-open while it slides up resets the same page; the
/// door's floating cards hide while it is down; the scrim's hole round the chip is rounded.</summary>
public sealed class CounterSheetTravelTests
{
    private static readonly Uri Url = new("http://127.0.0.1:9/prizecounter/sheet.html");
    private static readonly double Inset = CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip;

    private static void With(MotionLevel level, Func<Control, PixelRect[], bool> shaper, Action body)
    {
        var s = CoreSettings.Current;
        var keep = (s.MotionLevel, s.GentleVisuals, CounterSheetView.PageFactory, CounterSheetView.PageShaper);
        try
        {
            (s.MotionLevel, s.GentleVisuals) = (level, false);
            CounterSheetView.PageFactory = _ => new Border { Background = Brushes.Transparent };
            CounterSheetView.PageShaper = shaper;
            body();
        }
        finally { (s.MotionLevel, s.GentleVisuals, CounterSheetView.PageFactory, CounterSheetView.PageShaper) = keep; }
    }

    /// <summary>A warm page, ready and waiting for its init (WPF ScheduleWarm).</summary>
    private static CounterSheetView WarmSheet(CounterSheetViewTests.Door d, List<string> sent)
    {
        var oldUrl = CounterSheetView.SheetUrl;
        CounterSheetView.SheetUrl = () => Url;
        try
        {
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
            sheet.Posted += json => sent.Add((string)JObject.Parse(json)["type"]!);
            sheet.WarmNow();
            sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            return sheet;
        }
        finally { CounterSheetView.SheetUrl = oldUrl; }
    }

    [Fact]
    public void TheEdgeIsOutWhileTheSheetSlidesInOnLandingAndOutAsTheCloseStarts() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(MotionLevel.Full, (_, _) => true, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            try
            {
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
                int session = sheet.Open(_ => { });
                sheet.Step(CounterSheetRules.SlideMs * 0.3);
                Assert.Equal(0, sheet.Edge.Opacity);   // WPF :595: out while the page slides
                Assert.True(sheet.CardShown);           // a cold open slides on the waiting card
                Assert.True(sheet.PageMargin.Top < CounterSheetRules.GapUnderBarDip + Inset);   // the card travels by margin
                CounterSheetViewTests.ShootIf(d.Window, "travel-mid-slide.png");
                CoreSettings.Current.MotionLevel = MotionLevel.Off;   // no fade: the landing value is read at once
                sheet.Step(CounterSheetRules.SlideMs * 2);
                Assert.Equal(1, sheet.Progress);
                Assert.Equal(1, sheet.Edge.Opacity);   // WPF :662: in on landing
                Assert.Equal(CounterSheetRules.GapUnderBarDip + Inset, sheet.PageMargin.Top);
                CounterSheetViewTests.ShootIf(d.Window, "travel-landed.png");
                CoreSettings.Current.MotionLevel = MotionLevel.Full;
                sheet.Close(session, animate: true);
                Assert.Equal(0, sheet.Edge.Opacity);   // WPF :619: out as the close starts
            }
            finally { d.Window.Close(); }
        });
    });

    [Fact]
    public void AWarmPageHoldsTheSlideThenTravelsDownAndUpWithItsShapeCutAtTheBar() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        var shapes = new List<PixelRect[]>();
        With(MotionLevel.Full, (_, rects) => { shapes.Add(rects); return true; }, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            try
            {
                var sent = new List<string>();
                var sheet = WarmSheet(d, sent);
                int session = sheet.Open(_ => { });
                Assert.True(sheet.HoldsForPage);   // WPF HoldsSlide: a kept ready page holds the slide
                Assert.Equal(0, sheet.Progress);
                Assert.False(sheet.CardShown);
                sheet.Load(session, Url, () => sheet.Post(session, new { type = "init" }), _ => { });
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, sheet.PageLoads);   // taken as it stood
                sheet.Post(session, new { type = "reply", reqId = "state" });
                sheet.Reveal();
                Assert.False(sheet.HoldsForPage);
                sheet.Step(CounterSheetRules.SlideMs * 0.15);
                Assert.True(sheet.PageOnScreen);   // the shelves slide, not the card
                Assert.True(sheet.PageMargin.Top < 0);   // still partly above the bar line
                Assert.True(sheet.PageShapeNow![0].Y > 0);   // so its top rows are cut
                sheet.Step(CounterSheetRules.SlideMs * 3);
                Assert.Equal(1, sheet.Progress);
                Assert.Equal(0, sheet.PageShapeNow![0].Y);   // at rest: only the rounded corners are cut
                Assert.True(sheet.PageShapeNow[0].X > 0);
                sheet.Close(session, animate: true);
                sheet.Step(CounterSheetRules.SlideMs * 0.7);
                Assert.True(sheet.PageOnScreen);   // WPF: the page itself slides up
                Assert.False(sheet.CardShown);
                Assert.True(sheet.PageMargin.Top < CounterSheetRules.GapUnderBarDip + Inset);
                sheet.Step(CounterSheetRules.SlideMs * 3);
                Assert.False(sheet.IsDown);
                Assert.Contains("reset", sent);
            }
            finally { d.Window.Close(); }
        });
    });

    [Fact]
    public void WhereThePlatformRefusesAShapeThePageShowsOnlyAtRestAndTheCardTravels() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(MotionLevel.Full, (_, _) => false, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            try
            {
                var sheet = WarmSheet(d, new List<string>());
                int session = sheet.Open(_ => { });
                sheet.Load(session, Url, () => { }, _ => { });
                Dispatcher.UIThread.RunJobs();
                sheet.Reveal();
                sheet.Step(CounterSheetRules.SlideMs * 0.3);
                Assert.False(sheet.PageOnScreen);
                Assert.True(sheet.CardShown);
                sheet.Step(CounterSheetRules.SlideMs * 3);
                Assert.True(sheet.PageOnScreen);
                sheet.Close(session, animate: true);
                sheet.Step(CounterSheetRules.SlideMs * 0.3);
                Assert.False(sheet.PageOnScreen);
                Assert.True(sheet.CardShown);
            }
            finally { d.Window.Close(); }
        });
    });

    [Fact]
    public void OpenedAgainWhileItSlidesUpTheSamePageStartsOverWithNoLoad() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(MotionLevel.Full, (_, _) => true, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            try
            {
                var sent = new List<string>();
                var sheet = WarmSheet(d, sent);
                int first = sheet.Open(_ => { });
                sheet.Load(first, Url, () => { }, _ => { });
                Dispatcher.UIThread.RunJobs();
                sheet.Reveal();
                sheet.Step(CounterSheetRules.SlideMs * 3);
                sheet.Close(first, animate: true);
                sheet.Step(CounterSheetRules.SlideMs * 0.3);   // still sliding up
                Assert.DoesNotContain("reset", sent);
                int second = sheet.Open(_ => { });
                int readies = 0;
                sheet.Load(second, Url, () => readies++, _ => { });
                Assert.Equal("reset", sent[^1]);   // WPF :344: the same page starts over
                Assert.Equal(1, sheet.PageLoads);   // no load
                sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
                Assert.Equal(1, readies);
                Assert.True(sheet.IsPageReady(second));
                sheet.Close(second, animate: false);
            }
            finally { d.Window.Close(); }
        });
    });

    private sealed class PassiveCard : Window, IPassiveStartupSurface { }

    [Fact]
    public void TheDoorsFloatingCardsHideWhileTheSheetIsDownAndComeBackAfter() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        var oldCandidates = CounterSheetView.CardCandidates;
        With(MotionLevel.Off, (_, _) => true, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            var card = new PassiveCard { Width = 200, Height = 100 };
            var other = new Window { Width = 200, Height = 100 };
            try
            {
                card.Show();
                other.Show();
                CounterSheetView.CardCandidates = _ => new[] { card, other };
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
                int session = sheet.Open(_ => { });
                Assert.False(card.IsVisible);   // WPF HideCards: a passive card nobody owns
                Assert.True(other.IsVisible);   // anything else stays
                Assert.Single(sheet.HiddenCards);
                sheet.Close(session, animate: false);
                Assert.True(card.IsVisible);
                Assert.Empty(sheet.HiddenCards);
            }
            finally { CounterSheetView.CardCandidates = oldCandidates; card.Close(); other.Close(); d.Window.Close(); }
        });
    });

    [Fact]
    public void TheScrimsHoleRoundTheWalletChipIsRounded() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        With(MotionLevel.Off, (_, _) => true, () =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            try
            {
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
                int session = sheet.Open(_ => { });
                var scrim = sheet.ScrimLayer;
                var tl = d.Chip.TranslatePoint(default, scrim)!.Value;
                Assert.False(scrim.Clip!.FillContains(new Point(tl.X + 45, tl.Y + 15)));   // the chip stays clear
                Assert.True(scrim.Clip.FillContains(new Point(tl.X - 2.5, tl.Y - 2.5)));   // WPF :766: rounded 10, its corner dims
                sheet.Close(session, animate: false);
            }
            finally { d.Window.Close(); }
        });
    });

    [Fact]
    public void ThePageShapeIsRoundedAndCutAtTheBarLine()
    {
        var full = CounterSheetRulesHead.PageShape(100, 60, 0, 10);
        Assert.Equal(0, full[0].Y);
        Assert.True(full[0].X > 0);   // a rounded corner row
        Assert.Contains(full, r => r.X == 0 && r.Width == 100);   // the straight middle
        Assert.Equal(60, full[^1].Bottom);
        Assert.True(full[^1].X > 0);
        var cut = CounterSheetRulesHead.PageShape(100, 60, 25, 10);
        Assert.Equal(25, cut[0].Y);
        Assert.Equal(0, cut[0].X);   // cut below the corner: a straight top
        Assert.Empty(CounterSheetRulesHead.PageShape(100, 60, 60, 10));   // wholly above the bar line
        Assert.Equal(60 - 25, cut.Sum(r => r.Height));
    }
}
