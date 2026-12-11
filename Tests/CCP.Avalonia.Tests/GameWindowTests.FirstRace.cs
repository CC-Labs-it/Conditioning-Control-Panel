using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Race;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private sealed class Fetch : IRaceEngineFetch
    {
        public bool IsInstalled { get; set; }
        public CancellationToken Token;
        public int Calls;
        public IProgress<double>? Progress;
        public TaskCompletionSource<RaceEngineFetchResult> Reply = new();
        public Task<RaceEngineFetchResult> FetchAsync(IProgress<double> progress, CancellationToken cancellationToken)
        { Calls++; Progress = progress; Token = cancellationToken; return Reply.Task; }
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void FirstRace(Action<GameWindow, Fetch> body, bool installed = false) => RunGlassroad("1", (_, _, _) =>
    {
        var oldFetch = GameWindow.RaceEngineFetch;
        var oldOpen = GameWindow.OpenRaceBrowser;
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        var fake = new Fetch { IsInstalled = installed };
        try
        {
            LocalizationManager.Instance.Initialize("en");
            GameWindow.UseLinuxRaceCard = () => true;
            GameWindow.RaceEngineFetch = fake;
            var w = GameWindow.Launch("race")!;
            Assert.Null(w.PageUrl);
            Assert.Same(w, GameWindow.Launch("race"));
            body(w, fake);
        }
        finally { GameWindow.RaceEngineFetch = oldFetch; GameWindow.OpenRaceBrowser = oldOpen; LocalizationManager.Instance.Initialize(oldLanguage); }
    });

    [Fact]
    public void FirstRace_CardOffersBothLabelledFallbacksAndCancel() => FirstRace((w, _) =>
    {
        var card = Assert.IsType<StackPanel>(Assert.IsType<Border>(w.Content).Child);
        Assert.Equal("Racing Thoughts needs its race engine. 124 MB, once.", ((TextBlock)card.Children[0]).Text);
        Assert.Equal("Download", w.RaceDownload.Content);
        Assert.Equal("Cancel", w.RaceCancel.Content);
        Assert.Equal("Play in the app (slower)", w.RaceSlower.Content);
        Assert.Equal("Open in browser", w.RaceBrowser.Content);
        Assert.Equal("Panic cannot close a browser tab.", ((TextBlock)card.Children[5]).Text);
        Click(w.RaceCancel);
        Assert.False(GameWindow.IsAnyOpen());
    });

    [Theory]
    [InlineData(RaceEngineFetchResult.Network, "rt_engine_network")]
    [InlineData(RaceEngineFetchResult.Checksum, "rt_engine_checksum")]
    [InlineData(RaceEngineFetchResult.Storage, "rt_engine_storage")]
    [InlineData(RaceEngineFetchResult.Unsupported, "rt_engine_unsupported")]
    [InlineData(RaceEngineFetchResult.Unavailable, "rt_engine_unavailable")]
    [InlineData(RaceEngineFetchResult.Installed, "rt_engine_start_failed")]
    public void FirstRace_FetchResultsNameTheReason(RaceEngineFetchResult result, string key) => FirstRace((w, fake) =>
    {
        Click(w.RaceDownload);
        Assert.False(w.RaceDownload.IsEnabled);
        fake.Progress!.Report(42);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Loc.GetF("rt_engine_progress", 42), w.RaceStatus.Text);
        fake.Reply.SetResult(result);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Loc.Get(key), w.RaceStatus.Text);
        Assert.True(w.RaceDownload.IsEnabled);
        Assert.Null(w.PageUrl);
    });

    [Fact]
    public void FirstRace_InstalledStartsShellAndPanicStopsIt() => FirstRace((card, fake) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var old = GameWindow.LaunchRaceShell;
        using var process = LinuxRaceHostTests.StartCat();
        using var observer = System.Diagnostics.Process.GetProcessById(process.Id);
        try
        {
            GameWindow.LaunchRaceShell = (w, _, _) => Task.FromResult<LinuxRaceHost?>(new LinuxRaceHost(w, process));
            card.HandoffRaceRoom("abcdef123456");
            Click(card.RaceDownload);
            fake.Reply.SetResult(RaceEngineFetchResult.Installed);
            Dispatcher.UIThread.RunJobs();
            var session = Assert.Single(GameWindow.OpenWindowsForTests());
            Assert.NotSame(card, session);
            Assert.False(session.IsVisible);
            Assert.NotNull(session.RaceShell);
            Assert.Contains("join=abcdef123456", session.PageUrl!.Query);   // the launch URL carries it, as LaunchWindow does
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(null!);
            Assert.False(GameWindow.IsAnyOpen());
            Assert.True(observer.WaitForExit(5000));
        }
        finally { GameWindow.LaunchRaceShell = old; }
    });

    [Fact]   // r72 review P2: invites survive a shell that dies before loading, and the retry carries them
    public void FirstRace_ShellFailureKeepsPendingRoomsForRetry() => FirstRace((card, fake) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var old = GameWindow.LaunchRaceShell;
        using var first = LinuxRaceHostTests.StartCat();
        using var second = LinuxRaceHostTests.StartCat();
        var procs = new System.Collections.Generic.Queue<System.Diagnostics.Process>(new[] { first, second });
        var urls = new System.Collections.Generic.List<Uri>();
        try
        {
            GameWindow.LaunchRaceShell = (w, u, _) => { urls.Add(u); return Task.FromResult<LinuxRaceHost?>(new LinuxRaceHost(w, procs.Dequeue())); };
            card.HandoffRaceRoom("abcdef123456");
            card.HandoffRaceRoom("123456abcdef");
            Click(card.RaceDownload);
            fake.Reply.SetResult(RaceEngineFetchResult.Installed);
            Dispatcher.UIThread.RunJobs();
            var session = Assert.Single(GameWindow.OpenWindowsForTests());
            Assert.Contains("join=abcdef123456", urls[0].Query);
            session.RaceShell!.Kill(pipeEnded: true);
            session.RaceShell.Dispose();
            Dispatcher.UIThread.RunJobs();
            var retry = Assert.Single(GameWindow.OpenWindowsForTests());
            Assert.NotSame(session, retry);
            Assert.Equal(Loc.Get("rt_engine_start_failed"), retry.RaceStatus.Text);
            Click(retry.RaceDownload);
            Dispatcher.UIThread.RunJobs();
            var again = Assert.Single(GameWindow.OpenWindowsForTests());
            Assert.NotNull(again.RaceShell);
            Assert.Contains("join=abcdef123456", urls[1].Query);
            var frames = new System.Collections.Generic.List<string>();
            again.Posted += frames.Add;
            again.HandleMessage("{\"type\":\"ready\"}");
            Assert.Contains(frames, x => x.Contains("123456abcdef"));
            again.Close();
        }
        finally { GameWindow.LaunchRaceShell = old; }
    });

    [Fact]
    public void FirstRace_InstalledEngineReportsMissingHost() => FirstRace((w, _) =>
    {
        Assert.Equal(Loc.Get("rt_engine_start_failed"), w.RaceStatus.Text);
        Assert.Null(w.PageUrl);
    }, installed: true);

    [Fact]
    public void FirstRace_MissingAndThrowingFetcherFailWithCopy() => FirstRace((w, fake) =>
    {
        GameWindow.RaceEngineFetch = null;
        Click(w.RaceDownload);
        Assert.Equal(Loc.Get("rt_engine_unavailable"), w.RaceStatus.Text);
        GameWindow.RaceEngineFetch = fake;
        Click(w.RaceDownload);
        fake.Reply.SetException(new InvalidOperationException());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Loc.Get("rt_engine_failed"), w.RaceStatus.Text);
        Assert.True(w.RaceDownload.IsEnabled);
    });

    [Fact]
    public void FirstRace_CancelAndPanicCancelFetchAndIgnoreLateCompletion() => FirstRace((w, fake) =>
    {
        Click(w.RaceDownload);
        Click(w.RaceCancel);
        Assert.True(fake.Token.IsCancellationRequested);
        Assert.False(w.RaceDownload.IsEnabled);
        Click(w.RaceDownload);
        Assert.Equal(1, fake.Calls);
        fake.Reply.SetResult(RaceEngineFetchResult.Installed);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.RaceDownload.IsEnabled);
        Assert.Equal("", w.RaceStatus.Text);
        Assert.Null(w.PageUrl);
        var second = new Fetch();
        GameWindow.RaceEngineFetch = second;
        Click(w.RaceDownload);
        PanicSurfaces.All.Single(x => x.Id == "games").Stop(null!);
        Assert.True(second.Token.IsCancellationRequested);
        second.Reply.SetResult(RaceEngineFetchResult.Installed);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
        Assert.Null(w.PageUrl);
    });

    [Fact]
    public void FirstRace_CloseCancelsFetch() => FirstRace((w, fake) =>
    {
        Click(w.RaceDownload);
        w.Close();
        var cancelled = fake.Token.IsCancellationRequested;
        fake.Reply.SetResult(RaceEngineFetchResult.Installed);
        Dispatcher.UIThread.RunJobs();
        Assert.True(cancelled);
        Assert.Null(w.PageUrl);
    });

    [Fact]
    public void FirstRace_SlowerStartsOwnedWebHostAndPanicClosesIt() => FirstRace((w, fake) =>
    {
        Click(w.RaceDownload);
        Click(w.RaceSlower);
        Assert.True(fake.Token.IsCancellationRequested);
        Assert.EndsWith("/glassroad/index.html", w.PageUrl!.AbsolutePath);
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal("ok", w.CheckGlassroadWatch(DateTime.UtcNow));
        GameWindow.CloseAllForPanic();
        Assert.False(GameWindow.IsAnyOpen());
        fake.Reply.SetResult(RaceEngineFetchResult.Installed);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
    });

    /// <summary>Linux beta 1 ships no engine fetch (the owned Electron host waits on the bench reply): the card says
    /// so before anyone presses Download and leaves only the two labelled fallbacks, which still work.</summary>
    [Fact]
    public void FirstRace_NoEngineInThisBuild_CardSaysSoAndKeepsTheFallbacks() => RunGlassroad("1", (_, _, _) =>
    {
        var (oldFetch, oldOpen, oldLanguage) = (GameWindow.RaceEngineFetch, GameWindow.OpenRaceBrowser, LocalizationManager.Instance.CurrentLanguage);
        try
        {
            LocalizationManager.Instance.Initialize("en");
            GameWindow.UseLinuxRaceCard = () => true;
            GameWindow.RaceEngineFetch = null;
            var w = GameWindow.Launch("race")!;
            Assert.Null(w.PageUrl);
            Assert.False(w.RaceDownload.IsEnabled);
            Assert.Equal("Race engine download is unavailable in this build.", w.RaceStatus.Text);
            Assert.True(w.RaceSlower.IsEnabled && w.RaceBrowser.IsEnabled);
            var card = Assert.IsType<StackPanel>(Assert.IsType<Border>(w.Content).Child);
            Assert.Equal("Panic cannot close a browser tab.", ((TextBlock)card.Children[5]).Text);
            GameWindow.OpenRaceBrowser = _ => false;
            Click(w.RaceBrowser);
            Assert.False(w.RaceDownload.IsEnabled);   // a failed browser open never re-offers a download
            Click(w.RaceSlower);
            Assert.EndsWith("/glassroad/index.html", w.PageUrl!.AbsolutePath);
            GameWindow.CloseAllForPanic();
            Assert.False(GameWindow.IsAnyOpen());
        }
        finally { GameWindow.RaceEngineFetch = oldFetch; GameWindow.OpenRaceBrowser = oldOpen; LocalizationManager.Instance.Initialize(oldLanguage); }
    });

    [Fact]
    public void FirstRace_BrowserUsesFixedUrlAndReportsFailure() => FirstRace((w, fake) =>
    {
        string? opened = null;
        GameWindow.OpenRaceBrowser = url => { opened = url; return false; };
        Click(w.RaceDownload);
        Click(w.RaceBrowser);
        Assert.True(fake.Token.IsCancellationRequested);
        Assert.Equal(GameWindow.RaceBrowserUrl, opened);
        Assert.Equal(Loc.Get("rt_engine_browser_failed"), w.RaceStatus.Text);
        Assert.True(GameWindow.IsAnyOpen());
        GameWindow.OpenRaceBrowser = url => { opened = url; return true; };
        Click(w.RaceBrowser);
        Assert.Equal("https://app.cclabs.app/race3d", opened);
        Assert.False(GameWindow.IsAnyOpen());
        fake.Reply.SetResult(RaceEngineFetchResult.Network);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
    });

    [Fact]
    public void FirstRace_SlowerUsesWebKitRaceHelperWhenProvidedAndPanicKillsIt() => FirstRace((card, fake) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var oldHelper = GameWindow.LaunchWebKitRaceHelper;
        using var process = LinuxRaceHostTests.StartCat();
        using var observer = System.Diagnostics.Process.GetProcessById(process.Id);
        try
        {
            Uri? launchedUrl = null;
            GameWindow.LaunchWebKitRaceHelper = (w, u, _) =>
            {
                launchedUrl = u;
                return Task.FromResult<LinuxRaceHost?>(new LinuxRaceHost(w, process, launchBackend: "x11", serverOrigin: null, isWebKitHelper: true));
            };
            card.HandoffRaceRoom("abcdef123456");
            Click(card.RaceDownload);
            Click(card.RaceSlower);
            Assert.True(fake.Token.IsCancellationRequested);
            Assert.NotNull(launchedUrl);
            Assert.Contains("join=abcdef123456", launchedUrl!.Query);
            Assert.NotNull(card.RaceShell);
            Assert.True(card.RaceShell!.IsWebKitHelper);
            Assert.False(card.IsVisible);
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(null!);
            Assert.False(GameWindow.IsAnyOpen());
            Assert.True(observer.WaitForExit(5000));
        }
        finally { GameWindow.LaunchWebKitRaceHelper = oldHelper; }
    });

    [Theory]
    [InlineData("http://127.0.0.1:4567/glassroad/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF", true)]
    [InlineData("http://localhost:4567/glassroad/index.html?ccp_t=abc", false)]
    [InlineData("https://127.0.0.1:4567/glassroad/index.html?ccp_t=abc", false)]
    [InlineData("http://127.0.0.1:4567/intake/index.html?ccp_t=abc", false)]
    [InlineData("file:///glassroad/index.html", false)]
    public void FirstRace_ValidatesWebKitRaceLaunchUrl(string url, bool valid)
    {
        Assert.Equal(valid, ConditioningControlPanel.Avalonia.Program.IsValidWebKitRaceLaunchUrl(url, out _));
    }

    [Fact]
    public void FirstRace_PickHorizontalScreen_PrefersHorizontalPrimaryOrTopRightHorizontal()
    {
        var verticalLeft = new ConditioningControlPanel.Avalonia.Program.ScreenRect(0, 0, 1440, 2560, true);
        var horizontalTopRight = new ConditioningControlPanel.Avalonia.Program.ScreenRect(1440, 0, 2560, 1440, false);
        var horizontalBottomRight = new ConditioningControlPanel.Avalonia.Program.ScreenRect(1440, 1440, 1920, 1080, false);

        var picked = ConditioningControlPanel.Avalonia.Program.PickHorizontalScreen(
            new[] { verticalLeft, horizontalBottomRight, horizontalTopRight });
        Assert.Equal(horizontalTopRight, picked);

        var horizontalPrimary = new ConditioningControlPanel.Avalonia.Program.ScreenRect(0, 0, 2560, 1440, true);
        var secondaryWide = new ConditioningControlPanel.Avalonia.Program.ScreenRect(2560, 0, 1920, 1080, false);
        Assert.Equal(
            horizontalPrimary,
            ConditioningControlPanel.Avalonia.Program.PickHorizontalScreen(new[] { secondaryWide, horizontalPrimary }));
    }

    [Fact]
    public void FirstRace_CenterOnScreenRect_CentersWindowInWorkingArea()
    {
        var workArea = new ConditioningControlPanel.Avalonia.Program.ScreenRect(1440, 40, 2560, 1400, false);
        var centered = ConditioningControlPanel.Avalonia.Program.CenterOnScreenRect(workArea, 1.0, 1280, 800);
        Assert.Equal((2080, 340, 1280d, 800d), centered);
    }

    [Fact]
    public void FirstRace_WebKitRaceEscapeState_SuppressesRepeatsAndEmitsUpOnce()
    {
        var state = new ConditioningControlPanel.Avalonia.Program.WebKitRaceEscapeState();
        Assert.Equal(1L, state.OnKeyDown());
        Assert.Null(state.OnKeyDown());
        Assert.Null(state.OnKeyDown());
        Assert.True(state.IsHeld);

        Assert.True(state.OnKeyUp());
        Assert.False(state.IsHeld);
        Assert.False(state.OnKeyUp());

        Assert.Equal(2L, state.OnKeyDown());
        Assert.True(state.IsHeld);
    }
}
