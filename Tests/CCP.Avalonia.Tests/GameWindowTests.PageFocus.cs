using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit e6-1: WPF hands the keyboard to the page through ChaosWebViewHost.FocusWeb (activate, then
/// <c>_web.Focus()</c>). The WebHost UserControl is not focusable, so a plain <c>Web.Focus()</c> reached nothing;
/// every moment WPF calls FocusWeb now goes through <see cref="WebHost.FocusPage"/>.</summary>
public sealed partial class GameWindowTests
{
    private static void WithPageFocusProbe(Action<List<WebHost>> body)
    {
        var focused = new List<WebHost>();
        var old = WebHost.PageFocusedForTests;
        WebHost.PageFocusedForTests = focused.Add;
        try { body(focused); }
        finally { WebHost.PageFocusedForTests = old; }
    }

    // WPF GlassroadHostService.cs:132 (launch), :216 (ready), :348 (back from the counter).
    [Fact]
    public void Glassroad_PageTakesTheKeyboardAtLaunchReadyAndCounterReturn() => WithPageFocusProbe(focused => RunGlassroad((_, _, _) =>
    {
        var race = GameWindow.Launch(GameWindow.GlassroadId)!;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(race.Web, focused);

        focused.Clear();
        race.HandleMessage("{\"type\":\"ready\"}");
        Assert.Contains(race.Web, focused);

        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Dispatcher.UIThread.RunJobs();
        var counter = CounterUnderTest.Now()!;
        counter.Ready();
        focused.Clear();
        counter.HandleMessage("{\"type\":\"close\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(race.Web, focused);
    }));

    // WPF TcHostService.cs:148 (launch) and :233 (after every init).
    [Fact]
    public void Tc_PageTakesTheKeyboardAtLaunchAndAfterInit() => WithPageFocusProbe(focused => RunTc("full", (_, w, sent) =>
    {
        Assert.Contains(w.Web, focused);
        focused.Clear();
        w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(sent, o => (string?)o["type"] == "init");
        Assert.Contains(w.Web, focused);
    }));

    // WPF PrizeCounterHostService.cs:399 (the window's launch) and :350 (asked again while open).
    [Fact]
    public void PrizeCounterWindow_PageTakesTheKeyboardAtLaunchAndWhenAskedAgain() => WithPageFocusProbe(focused => RunCounter((_, _, _) =>
    {
        var w = GameWindow.LaunchPrizeCounter("glassroad", null, _ => { })!;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.Web, focused);
        focused.Clear();
        Assert.Same(w, GameWindow.LaunchPrizeCounter("glassroad"));
        Assert.Contains(w.Web, focused);
        w.CloseFor("back");
    }));

    // WPF DtrhHostService.cs:278: ready claims the keyboard so Escape works from the first frame.
    [Fact]
    public void Dtrh_PageTakesTheKeyboardOnReady() => RunDtrh(lab: true, (_, _, _, _) => WithPageFocusProbe(focused =>
    {
        var w = GameWindow.Launch("dtrh")!;
        Dispatcher.UIThread.RunJobs();
        focused.Clear();
        w.HandleMessage("{\"type\":\"ready\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.Web, focused);
        GameWindow.CloseAllForPanic();
        Dispatcher.UIThread.RunJobs();
    }));

    /// <summary>No call site focuses the WebHost UserControl itself (it is not focusable, so the call reaches nothing):
    /// the game windows' <c>Web</c> and the Deeper editor's <c>BrowserPreview</c> hand the keyboard back with FocusPage.</summary>
    [Fact]
    public void NoWebHostIsFocusedAsAControl()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(PageFocusTestsDir(), "..", "..", "CCP.Avalonia"));
        var bad = new List<string>();
        var call = new System.Text.RegularExpressions.Regex(@"\b(Web|BrowserPreview)\??\.Focus\(\)");
        foreach (var file in System.IO.Directory.EnumerateFiles(root, "*.cs", System.IO.SearchOption.AllDirectories))
        {
            if (file.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar)) continue;
            var lines = System.IO.File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                if (call.IsMatch(lines[i])) bad.Add(System.IO.Path.GetFileName(file) + ":" + (i + 1));
        }
        Assert.Empty(bad);
    }

    private static string PageFocusTestsDir([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        System.IO.Path.GetDirectoryName(here)!;

    // WPF ChaosWebViewHost.SetFullscreen (:613) re-activates the window and its page keeps the keyboard.
    [Fact]
    public void ClassicRace_FullscreenToggleHandsTheKeyboardBack() => RunRace("rt.original.03", (_, _, _) => WithPageFocusProbe(focused =>
    {
        var race = OpenRetiredRace();
        Dispatcher.UIThread.RunJobs();
        try
        {
            focused.Clear();
            race.HandleMessage("{\"type\":\"fullscreen-set\",\"on\":true}");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(race.Web, focused);
        }
        finally { race.Close(); }
    }));

    // WPF CaucusHostService.cs:1138 (a menu level opens bambicloud behind the race), :1176 (cloud-start) and
    // :1265 (cloud play starts the run): FocusWeb activates the race window and hands its page the keyboard.
    [Fact]
    public void ClassicRace_CloudOpenStartAndPlayHandTheKeyboardBack() => RunRace("rt.original.03", (_, _, _) => WithPageFocusProbe(focused =>
    {
        var race = OpenRetiredRace();
        Dispatcher.UIThread.RunJobs();
        try
        {
            focused.Clear();
            race.HandleMessage("{\"type\":\"cloud-open\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(race.Web, focused);

            var cloud = (ConditioningControlPanel.Avalonia.Views.Games.RaceCloudWindow)typeof(GameWindow)
                .GetField("_raceCloud", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(race)!;
            cloud.Web.ScriptInvoker = _ => System.Threading.Tasks.Task.FromResult<string?>("ok");
            focused.Clear();
            race.HandleMessage("{\"type\":\"cloud-start\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(race.Web, focused);

            race.RaceNewCloudFetch = () => new ConditioningControlPanel.Services.Race.RaceCloudFetch(System.IO.Path.GetTempPath(), new RaceCloudDownHandler(new List<string>()));
            cloud.Web.OnNavigationCompleted(new Uri("https://bambicloud.com/"));
            cloud.Web.OnWebMessage("{\"type\":\"cloud-track\",\"src\":\"https://bambicloud.com/audio.mp3\",\"durationSec\":100}");
            focused.Clear();
            cloud.Web.OnWebMessage("{\"type\":\"cloud-play\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(race.Web, focused);
        }
        finally { GameWindow.CloseAllForPanic(); }
    }));

    // WPF GoonHostService.cs:438: the page's ready hands it the keyboard (FocusWeb: activate, then focus).
    [Fact]
    public void Goon_PageTakesTheKeyboardOnReady() => RunGoonDuck(shell => WithPageFocusProbe(focused =>
    {
        shell.LaunchPlayGoon();
        var w = GameWindow.OpenForTests("goon")!;
        focused.Clear();
        w.HandleMessage("{\"type\":\"ready\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.Web, focused);
    }));
}
