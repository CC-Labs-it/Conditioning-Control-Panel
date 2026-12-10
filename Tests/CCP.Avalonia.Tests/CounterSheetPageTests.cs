using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-counter-sheet, the page bridge (WPF CounterSheetView.cs:325-560, CONTRACT.md "Reuse"): the page
/// is handed over on ready with its queued frames, frames nobody owns are dropped, a closed sheet resets its page
/// and the next open takes it without a load.</summary>
public sealed class CounterSheetPageTests
{
    private static void WithPlainPage(Action body)
    {
        var s = CoreSettings.Current;
        var (oldLevel, oldPage) = (s.MotionLevel, CounterSheetView.PageFactory);
        try
        {
            s.MotionLevel = MotionLevel.Off;
            CounterSheetView.PageFactory = _ => new Border { Background = Brushes.Transparent };   // no web engine in tests
            body();
        }
        finally { (s.MotionLevel, CounterSheetView.PageFactory) = (oldLevel, oldPage); }
    }

    [Fact]
    public void ThePageIsHandedOverOnReadyThenResetAndKeptForTheNextOpen() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        WithPlainPage(() =>
        {
            var d = CounterSheetViewTests.MakeDoor();
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
            var sent = new List<JObject>();
            sheet.Posted += json => sent.Add(JObject.Parse(json));
            var url = new Uri("http://127.0.0.1:9/prizecounter/sheet.html");
            var got = new List<string>();
            int readies = 0;

            int first = sheet.Open(_ => { });
            sheet.Load(first, url, () => { readies++; sheet.Post(first, new { type = "init", sheet = true }); }, o => got.Add((string)o["type"]!));
            sheet.Post(first, new { type = "reply", reqId = "r1" });   // queued until the page is live
            sheet.HandleMessage("{\"type\":\"request\",\"reqId\":\"early\"}");   // nobody owns it yet: dropped
            Assert.Empty(sent);
            Assert.Empty(got);
            sheet.HandleMessage("\"{\\\"type\\\":\\\"ready\\\",\\\"protocol\\\":1}\"");   // the string carrier's wrapped frame
            Assert.Equal(1, readies);
            // WPF HandOver (CounterSheetView.cs:356-359): the queued frames first, then the ready hook's init (audit e7 item 4).
            Assert.Equal(new[] { "reply", "init" }, sent.ConvertAll(o => (string)o["type"]!));
            Assert.True(sheet.IsPageReady(first));
            sheet.HandleMessage("{\"type\":\"request\",\"reqId\":\"q\"}");
            Assert.Equal(new[] { "request" }, got);

            sheet.Close(first, animate: false);
            Assert.Equal("reset", (string)sent[^1]["type"]!);   // CONTRACT "Reuse": the used page starts over
            sheet.HandleMessage("{\"type\":\"request\",\"reqId\":\"stale\"}");
            Assert.Single(got);   // a closed sheet's page reaches nobody
            sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");   // the reset page, waiting

            int second = sheet.Open(_ => { });
            Assert.NotEqual(first, second);
            sheet.Load(second, url, () => readies++, _ => { });
            Dispatcher.UIThread.RunJobs();   // the kept page is handed over without a load
            Assert.Equal(2, readies);
            Assert.True(sheet.IsPageReady(second));
            CounterSheetViewTests.ShootIf(d.Window, "sheet-down.png");
            sheet.Close(second, animate: false);
            d.Window.Close();
        });
    });

    /// <summary>WPF ScheduleWarm (CounterSheetView.cs:218): a door's sheet makes and loads its page about 1.2 s after the
    /// door shows, hidden, so the first press takes the waiting page without a load; a hidden door warms only when it shows,
    /// and a game sheet (made on a press) never warms.</summary>
    [Fact]
    public void AWarmPageIsLoadedBeforeThePressAndTheFirstOpenTakesItWithoutALoad() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        var url = new Uri("http://127.0.0.1:9/prizecounter/sheet.html");
        var oldUrl = CounterSheetView.SheetUrl;
        try
        {
            CounterSheetView.SheetUrl = () => url;
            WithPlainPage(() =>
            {
                var d = CounterSheetViewTests.MakeDoor();
                int made = 0;
                var plain = CounterSheetView.PageFactory;
                CounterSheetView.PageFactory = s => { made++; return plain(s); };
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
                Assert.True(sheet.WarmPending);   // on its clock, never on the mount itself
                Assert.Equal(0, made);
                sheet.WarmNow();
                Assert.Equal(1, made);
                Assert.Equal(1, sheet.PageLoads);
                sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");   // the warm page waits for its init

                int readies = 0;
                int session = sheet.Open(_ => { });
                sheet.Load(session, url, () => readies++, _ => { });
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, readies);
                Assert.True(sheet.IsPageReady(session));
                Assert.Equal(1, sheet.PageLoads);   // taken as it stood: no second load
                Assert.Equal(1, made);
                sheet.Close(session, animate: false);

                var game = CounterSheetViewTests.MakeDoor();
                var cold = CounterSheetView.Mount(game.Window, game.Root, game.Bar, "backroom", warm: false);
                Assert.False(cold.WarmPending);
                cold.WarmNow();
                Assert.Equal(1, made);   // a game sheet opens cold: no page before its press
                game.Window.Close();

                var hidden = CounterSheetViewTests.MakeDoor();
                hidden.Window.Hide();
                var later = CounterSheetView.Mount(hidden.Window, hidden.Root, hidden.Bar, CounterSheetRules.FromWallet, () => hidden.Chip);
                later.WarmNow();
                Assert.Equal(1, made);   // a hidden door does not warm
                Assert.False(later.WarmPending);
                hidden.Window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(later.WarmPending);   // it warms once it shows
                hidden.Window.Close();
                d.Window.Close();
            });
        }
        finally { CounterSheetView.SheetUrl = oldUrl; }
    });

    /// <summary>The sheet keeps its page hidden until <c>ready</c>, and layout never measures a hidden subtree: a templated
    /// page (WebHost is a UserControl) must still get its content into the visual tree while hidden, or its native view
    /// never attaches, no browser starts, no ready comes and the sheet waits on its card for good (desk run 2026-12-08).</summary>
    [Fact]
    public void AHiddenTemplatedPageStillGetsItsContentIntoTheTree() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        var s = CoreSettings.Current;
        var (oldLevel, oldPage) = (s.MotionLevel, CounterSheetView.PageFactory);
        var probe = new Border();
        bool attached = false;
        probe.AttachedToVisualTree += (_, _) => attached = true;
        try
        {
            s.MotionLevel = MotionLevel.Off;
            CounterSheetView.PageFactory = _ => new UserControl { Content = probe };
            var d = CounterSheetViewTests.MakeDoor();
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
            int session = sheet.Open(_ => { });
            Assert.NotEqual(0, session);
            Assert.False(sheet.IsPageReady(session));   // still hidden: no ready yet
            Assert.True(attached);
            sheet.Close(session, animate: false);
            d.Window.Close();
        }
        finally { (s.MotionLevel, CounterSheetView.PageFactory) = (oldLevel, oldPage); }
    });
}
