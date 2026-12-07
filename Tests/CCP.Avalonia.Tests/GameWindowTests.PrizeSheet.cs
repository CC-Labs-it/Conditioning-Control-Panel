using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-counter-sheet, the doors (WPF PrizeCounterHostService.Sheet.cs, LauncherWindow WalletChip_Click :250,
/// MainWindow.SparkleWallet.cs:118): a wallet door slides the counter down inside its own window, the page gets the
/// sheet init, a second press closes it, a game door closes it before its window opens, Escape is its back and panic
/// closes it.</summary>
public sealed partial class GameWindowTests
{
    private static void RunSheet(Action<MainShellWindow, LauncherWindow, List<JObject>> body) => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var (oldHttp, oldBase, oldSecret, oldIn) = (GameWindow.CounterHttp, GameWindow.CounterServerBase, CoreSecrets.RetrieveProvider, CoreAccount.IsLoggedInProvider);
        var (oldId, oldSp, oldMotion, oldKey, oldEnabled) = (s.UnifiedId, s.SkillPoints, s.MotionLevel, s.PanicKey, s.PanicKeyEnabled);
        var oldPage = CounterSheetView.PageFactory;
        try
        {
            GameWindow.CounterHttp = () => new HttpClient(new ShopWire());   // no network in tests
            GameWindow.CounterServerBase = () => "http://shop.test";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;   // P02: never the keyring
            CoreAccount.IsLoggedInProvider = () => true;
            CounterSheetView.PageFactory = _ => new Border();   // no web engine in tests
            (s.UnifiedId, s.SkillPoints, s.MotionLevel) = ("acct-1", 123, MotionLevel.Off);
            body(shell, launcher, new List<JObject>());
        }
        finally
        {
            PrizeSheetHost.CloseForPanic();
            (GameWindow.CounterHttp, GameWindow.CounterServerBase, CoreSecrets.RetrieveProvider, CoreAccount.IsLoggedInProvider) = (oldHttp, oldBase, oldSecret, oldIn);
            (s.UnifiedId, s.SkillPoints, s.MotionLevel, s.PanicKey, s.PanicKeyEnabled) = (oldId, oldSp, oldMotion, oldKey, oldEnabled);
            CounterSheetView.PageFactory = oldPage;
        }
    });

    private static readonly HashSet<(CounterSheetView, List<JObject>)> Listening = new();

    private static CounterSheetView ReadySheet(List<JObject> sent)
    {
        var view = PrizeSheetHost.OpenView!;
        // The door keeps its page between opens: one listener per view and list.
        if (Listening.Add((view, sent))) view.Posted += json => sent.Add(JObject.Parse(json));
        view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        return view;
    }

    private static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void PrizeSheet_LauncherChipSlidesItDown_ASecondPressClosesIt_PanicClosesIt() => RunSheet((shell, launcher, sent) =>
    {
        launcher.RefreshAccount();
        var chip = launcher.FindControl<Button>("SpChip")!;
        Assert.True(chip.IsVisible);
        Click(chip);
        Assert.True(PrizeSheetHost.IsOpen);
        Assert.False(GameWindow.IsAnyOpen());   // no counter window: the sheet is inside the launcher
        var view = ReadySheet(sent);
        Assert.Same(launcher, view.DoorWindow);
        var init = sent.Single(o => (string?)o["type"] == "init");
        Assert.Equal(("launcher", true), ((string?)init["from"], (bool)init["sheet"]!));
        Assert.Equal(JTokenType.Integer, init["walletAt"]!["x"]!.Type);   // the page's stars fly to the real chip
        Assert.DoesNotContain("tok", init.ToString());
        view.HandleMessage("{\"type\":\"request\",\"reqId\":\"r1\",\"op\":\"shop-state\"}");
        Assert.NotNull(AwaitReply(sent, "r1"));
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 })
            CounterSheetViewTests.ShootIf(launcher, "sheet-launcher.png");

        Click(chip);   // the second press
        Assert.False(PrizeSheetHost.IsOpen);
        Assert.True(launcher.IsVisible);

        Click(chip);
        Assert.True(PrizeSheetHost.IsOpen);
        PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
        Assert.False(PrizeSheetHost.IsOpen);
    });

    [Fact]
    public void PrizeSheet_PanelWalletOpensItThere_EscapeIsItsBack_AGameDoorTakesTheWindow() => RunSheet((shell, launcher, sent) =>
    {
        var (oldLauncher, oldPanel) = (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor);
        try
        {
            // The live shell is the lifetime's MainWindow in the app; the headless test has no desktop lifetime.
            (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor) = (() => null, () => shell);
            launcher.Hide();
            shell.Show();
            shell.Activate();
            Dispatcher.UIThread.RunJobs();
            Click(shell.Named<SparkleWallet>("HeaderSparkleWallet")!.FindControl<Button>("WalletButton")!);
            Assert.True(PrizeSheetHost.IsOpen);
            var view = ReadySheet(sent);
            Assert.Same(shell, view.DoorWindow);
            Assert.Equal("wallet", (string?)sent.Single(o => (string?)o["type"] == "init")["from"]);

            // A game door wants the counter: one counter at a time, the sheet goes first and the window opens.
            var w = GameWindow.LaunchPrizeCounter("glassroad", "kart")!;
            Assert.False(PrizeSheetHost.IsOpen);
            w.CloseFor("back");
            Dispatcher.UIThread.RunJobs();

            // Escape is the sheet's back (the page hears kept-escape), a second inside 2 s a full panic.
            var s = CoreSettings.Current;
            (s.PanicKey, s.PanicKeyEnabled) = ("Escape", true);
            GameWindow.LaunchPrizeCounter("wallet", "desk");   // EMI's options door: wallet, desk tab
            sent.Clear();
            view = ReadySheet(sent);
            Assert.Equal("desk", (string?)sent.Single(o => (string?)o["type"] == "init")["tab"]);
            shell.Activate();
            Dispatcher.UIThread.RunJobs();
            Assert.True(PrizeSheetHost.InFront);
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            shell.HandlePanicKeyPress(t0); Dispatcher.UIThread.RunJobs();
            Assert.Equal("kept-escape", (string?)sent[^1]["type"]);
            Assert.True(PrizeSheetHost.IsOpen);
            shell.HandlePanicKeyPress(t0.AddSeconds(1)); Dispatcher.UIThread.RunJobs();
            Assert.False(PrizeSheetHost.IsOpen);

            // The page's own close.
            GameWindow.LaunchPrizeCounter("wallet");
            ReadySheet(sent).HandleMessage("{\"type\":\"close\",\"reason\":\"back\"}");
            Assert.False(PrizeSheetHost.IsOpen);
        }
        finally { (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor) = (oldLauncher, oldPanel); }
    });
}
