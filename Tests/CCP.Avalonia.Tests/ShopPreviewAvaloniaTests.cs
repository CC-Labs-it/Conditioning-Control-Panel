using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Tests;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Row pc-1124-27: local shop preview backend (CCP_SHOP_PREVIEW=1) wired into Avalonia
/// behind #if DEBUG — startup hook, GameWindow.PrizeCounter wallet/wear isolation, SparkleWallet
/// tooltip + header balance, and the Release wall.</summary>
public sealed class ShopPreviewAvaloniaTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

    private static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static JObject Sample() =>
        JObject.Parse(File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "Assets", "web", "prizecounter", "mock", "state.sample.json")));

    private static string TempPreviewFile() =>
        Path.Combine(Path.GetTempPath(), "ccp-av-shop-preview-" + Guid.NewGuid().ToString("N"), ShopPreviewBackend.FileName);

    [Fact]
    public void Release_Wall_Switch_And_Avalonia_Callers_Sit_Inside_Debug()
    {
#if DEBUG
        Assert.True(ShopPreviewBackend.EnabledFor("1"));
        Assert.True(ShopPreviewBackend.EnabledFor(" 1 "));
        Assert.NotNull(typeof(AvApp).GetMethod("WireShopPreview", BindingFlags.NonPublic | BindingFlags.Static));
#else
        Assert.False(ShopPreviewBackend.EnabledFor("1"));
        Assert.False(ShopPreviewBackend.Enabled);
        Assert.Null(typeof(AvApp).GetMethod("WireShopPreview", BindingFlags.NonPublic | BindingFlags.Static));
        Assert.Equal(321, MainShellWindow.WalletDisplayBalance(321));
#endif
        Assert.False(ShopPreviewBackend.EnabledFor(null));
        Assert.False(ShopPreviewBackend.EnabledFor("0"));

        var avaloniaRoot = Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia");
        int callers = 0;
        foreach (var file in SourceRoots.EnumerateProductSources("*.cs")
            .Where(f => f.StartsWith(avaloniaRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
        {
            int depth = 0;
            var stack = new Stack<bool>();
            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith("#if")) { bool dbg = line == "#if DEBUG"; stack.Push(dbg); if (dbg) depth++; continue; }
                if (line.StartsWith("#else") || line.StartsWith("#elif")) { if (stack.Count > 0 && stack.Peek()) { depth--; stack.Pop(); stack.Push(false); } continue; }
                if (line.StartsWith("#endif")) { if (stack.Count > 0 && stack.Pop()) depth--; continue; }
                if (!line.Contains("ShopPreviewBackend") || line.StartsWith("//") || line.StartsWith("///")) continue;
                callers++;
                Assert.True(depth > 0, $"{SourceRoots.Relative(file)}: '{line}' reaches ShopPreviewBackend outside #if DEBUG");
            }
        }
        Assert.True(callers >= 4, $"expected App, GameWindow.PrizeCounter, SparkleWallet, and MainShellWindow to reference ShopPreviewBackend inside #if DEBUG (found {callers})");
    }

#if DEBUG
    [Fact]
    public void Startup_Hook_Wires_Relay_WornLooks_And_Rewards_When_Enabled_And_NoOps_When_Disabled()
    {
        var path = TempPreviewFile();
        var oldOn = PrizeCounterRelay.PreviewOn;
        var oldHandle = PrizeCounterRelay.PreviewHandle;
        var oldWorn = WornLooks.Source;
        EventHandler<SparklePointAward>? sub = null;
        try
        {
            PrizeCounterRelay.PreviewOn = null;
            PrizeCounterRelay.PreviewHandle = null;
            WornLooks.Source = null;

            // Disabled: pure no-op — leaves every static seam untouched.
            Assert.Null(AvApp.WireShopPreview(enabled: () => false));
            Assert.Null(PrizeCounterRelay.PreviewOn);
            Assert.Null(PrizeCounterRelay.PreviewHandle);
            Assert.Null(WornLooks.Source);

            // Enabled: wires relay, WornLooks.Source, and SparklePointRewards.Awarded into the preview backend.
            var backend = new ShopPreviewBackend(path, Sample(), () => Now);
            sub = AvApp.WireShopPreview(enabled: () => true, backend: () => backend);
            Assert.NotNull(sub);
            Assert.NotNull(PrizeCounterRelay.PreviewOn);
            Assert.True(PrizeCounterRelay.PreviewOn!());
            Assert.NotNull(PrizeCounterRelay.PreviewHandle);

            var state = PrizeCounterRelay.PreviewHandle!("shop-state", null, null);
            Assert.True((bool)state["ok"]!);
            Assert.True((bool)state["preview"]!);

            Assert.Equal("fx.bubble.soap", WornLooks.Get(WornLooks.Bubble));

            var spBefore = backend.Sp;
            SparklePointRewards.PublishCredit(10, 15, SparklePointSource.LevelUp);
            Assert.Equal(spBefore + 5, backend.Sp);
        }
        finally
        {
            if (sub != null) SparklePointRewards.Awarded -= sub;
            PrizeCounterRelay.PreviewOn = oldOn;
            PrizeCounterRelay.PreviewHandle = oldHandle;
            WornLooks.Source = oldWorn;
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
        }
    }

    [Fact]
    public void GameWindow_PrizeCounter_Preview_Isolates_Wallet_And_Wear_From_Real_Account() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var path = TempPreviewFile();
        var root = Directory.CreateTempSubdirectory("game-preview-").FullName;
        var server = new WebAssetServer(root);
        var s = CoreSettings.Current;
        var (oldServer, oldHttp, oldBase, oldWear, oldPreviewOn, oldPreview, oldSp) = (
            GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase,
            GameWindow.CounterWearProfile, GameWindow.CounterPreviewOn, GameWindow.CounterPreview, s.SkillPoints);
        try
        {
            var backend = new ShopPreviewBackend(path, Sample(), () => Now);
            backend.Credit(2000, ShopPreviewRules.CodeLevel);
            Assert.True((bool)backend.Handle("shop-buy", new JObject { ["itemId"] = "profile.frame.lace" }, "pf-1")["ok"]!);

            s.SkillPoints = 9999;   // real wallet — must never leak into init
            int realWearCalls = 0;
            GameWindow.Server = () => server;
            GameWindow.CounterHttp = () => new HttpClient();
            GameWindow.CounterServerBase = () => "http://shop.test";
            GameWindow.CounterWearProfile = _ => { realWearCalls++; return true; };
            GameWindow.CounterPreviewOn = () => true;
            GameWindow.CounterPreview = () => backend;

            var sent = new List<JObject>();
            var w = GameWindow.LaunchPrizeCounter("wallet")!;
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");

            var init = sent.Single(m => (string?)m["type"] == "init");
            Assert.Equal(backend.Sp, (int)init["sp"]!);
            Assert.NotEqual(s.SkillPoints, (int)init["sp"]!);

            // Owned profile frame: wears in preview file, never calls real CounterWearProfile.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"profile.frame.lace\"}");
            Dispatcher.UIThread.RunJobs();
            var wornOwned = sent.Last(m => (string?)m["type"] == "worn");
            Assert.Equal("profile.frame.lace", (string?)wornOwned["id"]);
            Assert.True((bool)wornOwned["ok"]!);
            Assert.Equal("profile.frame.lace", backend.ProfileWorn().Frame);
            Assert.Equal(0, realWearCalls);

            // Unowned profile frame: refused by preview backend, never calls real CounterWearProfile.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"profile.frame.gilt\"}");
            Dispatcher.UIThread.RunJobs();
            var wornRefused = sent.Last(m => (string?)m["type"] == "worn");
            Assert.Equal("profile.frame.gilt", (string?)wornRefused["id"]);
            Assert.False((bool)wornRefused["ok"]!);
            Assert.Equal(0, realWearCalls);

            // Non-profile wear (e.g. desk/chess/kart): replies worn ok:true without touching real account.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.hat.bow\"}");
            Dispatcher.UIThread.RunJobs();
            var wornOther = sent.Last(m => (string?)m["type"] == "worn");
            Assert.Equal("desk.hat.bow", (string?)wornOther["id"]);
            Assert.True((bool)wornOther["ok"]!);
            Assert.Equal(0, realWearCalls);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            (GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase,
                GameWindow.CounterWearProfile, GameWindow.CounterPreviewOn, GameWindow.CounterPreview, s.SkillPoints) =
                (oldServer, oldHttp, oldBase, oldWear, oldPreviewOn, oldPreview, oldSp);
            server.Dispose();
            try { Directory.Delete(root, true); } catch { }
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
        }
    });

    [Fact]
    public void SparkleWallet_Tooltip_And_Shell_Balance_Use_Preview_When_Active() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var s = CoreSettings.Current;
        var (oldWalletPreview, oldShellOn, oldShellSp, oldSp) = (
            SparkleWallet.PreviewOn, MainShellWindow.WalletPreviewOn, MainShellWindow.WalletPreviewSp, s.SkillPoints);
        MainShellWindow? shell = null;
        try
        {
            s.SkillPoints = 1234;
            var hint = Loc.Get("sparkle_help_tooltip");

            // Preview off: normal tooltip and real balance.
            SparkleWallet.PreviewOn = () => false;
            MainShellWindow.WalletPreviewOn = () => false;
            Assert.Equal(1234, MainShellWindow.WalletDisplayBalance(1234));

            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var wallet = shell.Named<SparkleWallet>("HeaderSparkleWallet")!;
            var walletButton = wallet.FindControl<Button>("WalletButton")!;
            var helpButton = wallet.FindControl<Button>("HelpButton")!;
            Assert.Equal(hint, ToolTip.GetTip(walletButton));
            Assert.Equal(hint, ToolTip.GetTip(helpButton));
            Assert.Equal(1234, wallet.Balance);

            // Preview on: "Preview wallet. " + hint on WalletButton (HelpButton keeps plain hint) and preview SP balance.
            SparkleWallet.PreviewOn = () => true;
            MainShellWindow.WalletPreviewOn = () => true;
            MainShellWindow.WalletPreviewSp = () => 410;
            wallet.RefreshText();
            shell.RefreshSparkleWalletBalance();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Preview wallet. " + hint, ToolTip.GetTip(walletButton));
            Assert.Equal(hint, ToolTip.GetTip(helpButton));
            Assert.Equal(410, MainShellWindow.WalletDisplayBalance(1234));
            Assert.Equal(410, wallet.Balance);
        }
        finally
        {
            shell?.Close();
            (SparkleWallet.PreviewOn, MainShellWindow.WalletPreviewOn, MainShellWindow.WalletPreviewSp, s.SkillPoints) =
                (oldWalletPreview, oldShellOn, oldShellSp, oldSp);
        }
    });
#endif
}
