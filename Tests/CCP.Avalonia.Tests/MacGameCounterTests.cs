using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacGameCounterTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SheetAndPageMustBothReleaseTheView(bool pageFirst)
    {
        var state = new MacWebVisibility();
        var writes = new List<bool>();
        bool hidden = false;
        bool Apply(bool pageShown) => state.Apply((IntPtr)1, pageShown, () => hidden, value =>
        {
            writes.Add(value);
            hidden = value;
        });

        Assert.False(state.NeedsUpdate);
        if (pageFirst) Assert.True(Apply(false));
        state.GameCut = true;
        Assert.True(Apply(true));
        Assert.True(Apply(true));
        Assert.True(hidden);
        Assert.True(state.NeedsUpdate);
        if (!pageFirst) Assert.True(Apply(false));
        state.GameCut = false;
        Assert.True(Apply(pageFirst));
        Assert.Equal(!pageFirst, hidden);
        Assert.True(Apply(true));
        Assert.False(hidden);
        Assert.False(state.NeedsUpdate);
        Assert.Equal(new[] { true, false }, writes);
    }

    [Fact]
    public void DetachingForgetsNativeOwnershipAndReplaysTheCutOnANewAdapter()
    {
        var state = new MacWebVisibility { GameCut = true };
        bool hidden = false;
        bool Apply(int view) => state.Apply((IntPtr)view, true, () => hidden, value => hidden = value);

        Assert.False(Apply(0));
        Assert.True(Apply(1));
        Assert.True(hidden);
        state.Detach();
        Assert.True(state.NeedsUpdate);
        hidden = false;
        Assert.True(Apply(2));
        Assert.True(hidden);
        state.GameCut = false;
        Assert.True(Apply(2));
        Assert.False(hidden);
    }

    [Fact]
    public void RecycledAddressDoesNotRevealAnIndependentlyHiddenView()
    {
        var state = new MacWebVisibility { GameCut = true };
        bool hidden = false;
        Assert.True(state.Apply((IntPtr)1, true, () => hidden, value => hidden = value));
        state.Detach();
        Assert.True(state.Apply((IntPtr)1, true, () => true, _ => Assert.Fail("Unexpected write")));
        state.GameCut = false;
        Assert.False(state.Apply((IntPtr)1, true, () => true, _ => Assert.Fail("Unexpected reveal")));
        Assert.False(state.NeedsUpdate);
    }

    [Theory]
    [InlineData("glassroad/index.html", true)]
    [InlineData("backroom/index.html", true)]
    [InlineData("piecebypiece/index.html", true)]
    [InlineData("rain-wardrobe/index.html", false)]
    public Task LocalGameDoorsUseTheirOwnPageAndAcceptNoCanvas(string path, bool localGame) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            ChatThresholdLinksTests.Setup();
            var source = new Uri("http://127.0.0.1:1234/" + path);
            var calls = new List<string>();
            var web = new WebHost
            {
                MacLocalGame = localGame,
                AllowNavigation = uri => uri == source,
                Source = source,
                ScriptInvoker = code =>
                {
                    calls.Add(code);
                    return Task.FromResult<string?>(code == WebViewStill.PageFrameAsk ? "1" : "-");
                }
            };
            web.OnNavigationCompleted(source);
            Assert.True(web.OwnsMacCounterGame());
            using var still = await GameCounterSheet.Capture(web);
            Assert.Null(still);
            Assert.Equal(new[] { WebViewStill.PageFrameAsk, WebViewStill.PageFrameRead }, calls);
        });

    private static WebHost FakeRace()
    {
        ChatThresholdLinksTests.Setup();
        var source = new Uri("http://127.0.0.1:1234/glassroad/index.html");
        return new WebHost { Source = source, MacLocalGame = true, AllowNavigation = uri => GameWindow.SameOrigin(source, uri) };
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("path")]
    [InlineData("reload")]
    [InlineData("navigation")]
    [InlineData("adapter")]
    [InlineData("invoker")]
    [InlineData("failed")]
    public Task DocumentChangeDuringAskPreventsEveryRead(string change) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var web = FakeRace();
            var source = web.Source!;
            var calls = new List<string>();
            web.ScriptInvoker = async script =>
            {
                calls.Add(script);
                if (script != WebViewStill.PageFrameAsk) return "-";
                await Task.Yield();
                switch (change)
                {
                    case "origin": web.OnNavigationCompleted(new Uri("http://127.0.0.1:4321/")); break;
                    case "path": web.OnNavigationCompleted(new Uri(source, "/other.html")); break;
                    case "reload": web.OnNavigationCompleted(source); break;
                    case "navigation": web.RecordAllowedNavigation(source); break;
                    case "adapter": web.NewScrolllerEngine(); break;
                    case "invoker":
                        web.ScriptInvoker = next => { calls.Add(next); return Task.FromResult<string?>("-"); };
                        break;
                    case "failed": web.OnNavigationCompleted(source, success: false); break;
                }
                return "1";
            };
            web.OnNavigationCompleted(source);
            var valid = web.PinMacCounterDocument();
            Assert.True(valid());
            using var still = await WebViewStill.CaptureMacGameAsync(web);
            Assert.Null(still);
            Assert.False(valid());
            Assert.Equal(new[] { WebViewStill.PageFrameAsk }, calls);
        });

    [Fact]
    public Task ReloadDuringPollDelayDoesNotReadTheReplacement() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var web = FakeRace();
            int calls = 0;
            web.ScriptInvoker = _ => Task.FromResult<string?>(++calls == 1 ? "1" : "-");
            web.OnNavigationCompleted(web.Source);
            var pending = WebViewStill.CaptureMacGameAsync(web);
            Assert.Equal(1, calls);
            web.OnNavigationCompleted(web.Source);
            using var still = await pending;
            Assert.Null(still);
            Assert.Equal(1, calls);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OnlyTheOriginalDocumentMayReturnAnImage(bool reload) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var web = FakeRace();
            using var pixel = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var bytes = new System.IO.MemoryStream();
            pixel.Save(bytes);
            var data = "data:image/png;base64," + Convert.ToBase64String(bytes.ToArray());
            int reads = 0;
            web.ScriptInvoker = async script =>
            {
                if (script == WebViewStill.PageFrameAsk) return "1";
                ++reads;
                await Task.Yield();
                if (reload) web.OnNavigationCompleted(web.Source);
                return data;
            };
            web.OnNavigationCompleted(web.Source);
            using var still = await WebViewStill.CaptureMacGameAsync(web);
            Assert.Equal(1, reads);
            if (reload) Assert.Null(still);
            else Assert.NotNull(still);
        });

    [Fact]
    public Task DefaultCutRemembersOnlyLocalGamesWhileWaitingForAnAdapter() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            ChatThresholdLinksTests.Setup();
            var source = new Uri("http://127.0.0.1:1234/backroom/index.html");
            var web = new WebHost { Source = source, AllowNavigation = uri => uri == source };
            Assert.False(GameCounterSheet.CutGame(web, true));
            Assert.False(web.MacGameCut);
            web.MacLocalGame = true;
            Assert.False(GameCounterSheet.CutGame(web, true));
            Assert.Equal(OperatingSystem.IsMacOS(), web.MacGameCut);
            web.SetPageShownToBrowser(false);
            web.RecordAllowedNavigation(new Uri("http://127.0.0.1:4321/"));
            Assert.False(GameCounterSheet.CutGame(web, false));
            Assert.False(web.MacGameCut);
            Assert.False(web.PageShownToBrowser);
            return Task.CompletedTask;
        });

    [Fact]
    public Task RefuseUnownedAndChangingOriginsBeforeThePageIsRead() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            ChatThresholdLinksTests.Setup();
            var source = new Uri("http://127.0.0.1:1234/glassroad/index.html");
            var other = new Uri("http://127.0.0.1:4321/glassroad/index.html");
            int calls = 0;
            var web = new WebHost
            {
                Source = source,
                ScriptInvoker = _ => { ++calls; return Task.FromResult<string?>(null); }
            };
            web.OnNavigationCompleted(source);
            Assert.False(web.OwnsMacCounterGame());
            web.AllowNavigation = _ => true;
            Assert.False(web.OwnsMacCounterGame());
            web.MacLocalGame = true;
            Assert.True(web.OwnsMacCounterGame());
            web.RecordAllowedNavigation(other);
            Assert.False(web.OwnsMacCounterGame());
            if (OperatingSystem.IsMacOS()) Assert.Null(await GameCounterSheet.Capture(web));
            web.OnNavigationCompleted(other);
            Assert.False(web.OwnsMacCounterGame());
            if (OperatingSystem.IsMacOS()) Assert.Null(await GameCounterSheet.Capture(web));
            Assert.Equal(0, calls);
            web.OnNavigationCompleted(source);
            web.AllowNavigation = _ => false;
            Assert.False(web.OwnsMacCounterGame());
            web.AllowNavigation = _ => throw new InvalidOperationException();
            Assert.False(web.OwnsMacCounterGame());
            web.AllowNavigation = _ => true;
            foreach (var address in new[] { "https://127.0.0.1:1234/", "http://localhost:1234/", "http://127.0.0.1:0/" })
            {
                var invalid = new Uri(address);
                web.Source = invalid;
                web.OnNavigationCompleted(invalid);
                Assert.False(web.OwnsMacCounterGame());
            }
        });
}

// Exercise the sheet's own handoff after the asynchronous capture returns.
public sealed partial class GameWindowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GameSheet_OnlyMacDiscardsAnImageFromThePriorLoad(bool reload) =>
        RunGameSheet((_, game, steps, _) =>
        {
            var web = game.Web;
            var page = new Uri("http://127.0.0.1:1234/backroom/index.html");
            web.MacLocalGame = true;
            web.AllowNavigation = uri => uri == page;
            web.ScriptInvoker = _ => Task.FromResult<string?>(null);
            web.Source = page;
            web.OnNavigationCompleted(page);
            var pending = new TaskCompletionSource<Bitmap?>();
            GameCounterSheet.Capture = _ => { steps.Add("capture"); return pending.Task; };
            GameWindow.LaunchPrizeCounter("backroom", "backroom");
            Assert.Contains("capture", steps);
            var sheet = PrizeSheetHost.OpenGame!;
            if (reload) web.OnNavigationCompleted(page);
            pending.SetResult(TinyFrame());
            Dispatcher.UIThread.RunJobs();
            Assert.True(sheet.IsCut);
            Assert.Equal(!reload || !OperatingSystem.IsMacOS(), sheet.ShowsStill);
        });
}
