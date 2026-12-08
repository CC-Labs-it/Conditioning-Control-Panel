using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The dressing room (owner 2026-12-08, step one): the tube's hanger slides it down in the panel's own counter
/// sheet, the page hears init with Gentle visuals, the page's Close and panic close it, every close tells the page to
/// put her back, and it never shares the panel with the counter sheet.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void DressingRoom_OpensInThePanelSheet_ClosesOnItsPagePanicAndTheCounter() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldGentle, oldPrizePanel, oldPrizeLauncher) =
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, PrizeSheetHost.PanelDoor, PrizeSheetHost.LauncherDoor);
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.Gentle = () => true;
            (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor) = (() => null, () => shell);
            launcher.Hide();
            shell.Show();
            shell.Activate();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Toggle());
            Assert.True(DressingRoomHost.IsOpen);
            var view = DressingRoomHost.OpenView!;
            Assert.Same(shell, view.DoorWindow);
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            var init = sent.Single(o => (string?)o["type"] == "init");
            Assert.True((bool)init["gentle"]!);
            Assert.Null(init["walletAt"]);   // no wallet, no prices: try-on only

            // The page's own Close; the next open is told to put her back first.
            view.HandleMessage("{\"type\":\"close\",\"reason\":\"back\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsOpen);

            // The hanger twice: open, then closed.
            Assert.True(DressingRoomHost.Toggle());
            Assert.True(DressingRoomHost.IsOpen);
            Assert.Contains(sent, o => (string?)o["type"] == "reset");
            Assert.True(DressingRoomHost.Toggle());
            Assert.False(DressingRoomHost.IsOpen);

            // Panic: the "dressing-room" surface reports it open and cuts it.
            DressingRoomHost.Open();
            var surface = PanicSurfaces.All.Single(x => x.Id == "dressing-room");
            Assert.True(surface.OwnsTheScreen!());
            surface.Stop(shell);
            Assert.False(DressingRoomHost.IsOpen);

            // One sheet at a time: the counter takes the panel from the room, and the room from the counter.
            DressingRoomHost.Open();
            GameWindow.LaunchPrizeCounter("wallet");
            Assert.False(DressingRoomHost.IsOpen);
            Assert.True(PrizeSheetHost.IsOpen);
            DressingRoomHost.Open();
            Assert.False(PrizeSheetHost.IsOpen);
            Assert.True(DressingRoomHost.IsOpen);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, PrizeSheetHost.PanelDoor, PrizeSheetHost.LauncherDoor) =
                (oldPanel, oldUrl, oldGentle, oldPrizePanel, oldPrizeLauncher);
        }
    });
}
