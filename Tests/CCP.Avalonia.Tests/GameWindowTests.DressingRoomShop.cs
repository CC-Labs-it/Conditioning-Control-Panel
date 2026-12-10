using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The dressing room's shop (owner picks 2026-12-10): what is handed to the page and what is saved never holds a
/// sold piece the account does not own, the page's shop requests are answered on the same open, and a look adopted
/// from the account reaches an open room.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void DressingRoom_KeepsOnlyOwnedPieces_AndAnswersTheShopOnTheSameOpen() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldGentle, oldSaved, oldSave, oldClamp, oldRelay) =
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, DressingRoomHost.SavedLook,
             DressingRoomHost.SaveLook, DressingRoomHost.Clamp, DressingRoomShop.RelayFor);
        // the account owns the shirt dress only
        var grants = new HashSet<string>(StringComparer.Ordinal) { "cos.av3d.wear.monica-dress" };
        string stored = "{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:monica_dress\",\"w:boots_monica\"],\"hair\":\"lyra\",\"tints\":{},\"morphs\":{}}";
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.Gentle = () => false;
            DressingRoomHost.SavedLook = () => stored;
            DressingRoomHost.SaveLook = json => stored = json;
            DressingRoomHost.Clamp = r => r == null ? null : Avatar3dShop.Clamp(r, Avatar3dCatalog.Shipped, grants);
            DressingRoomShop.RelayFor = _ => null;   // signed out: the shop answers signed_out
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Dispatcher.UIThread.RunJobs();
            var init = sent.Last(o => (string?)o["type"] == "init");
            Assert.Equal(new[] { "w:monica_dress" }, init["look"]!["parts"]!.Values<string>());   // the boots are not owned
            Assert.Equal("own", (string?)init["look"]!["hair"]);                                 // nor is the side sweep

            // a look with a piece only tried on is saved without it
            view.HandleMessage("{\"type\":\"look\",\"look\":{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:monica_dress\",\"w:latex_suit\",\"w:underdress\"],\"hair\":\"monica\",\"tints\":{},\"morphs\":{}}}");
            var kept = Avatar3dLookRecord.Read(stored)!;
            Assert.Equal(new[] { "w:monica_dress", "w:underdress" }, kept["parts"]!.Values<string>());
            Assert.Equal("monica", (string?)kept["hair"]);

            // the page's shop requests: only her rows, answered on this open
            view.HandleMessage("{\"type\":\"request\",\"reqId\":\"r1\",\"op\":\"shop-buy\",\"body\":{\"itemId\":\"kart.paint.hearts\"},\"idem\":\"i1\"}");
            view.HandleMessage("{\"type\":\"request\",\"reqId\":\"r2\",\"op\":\"shop-state\",\"body\":null,\"idem\":null}");
            Dispatcher.UIThread.RunJobs();
            var replies = sent.Where(o => (string?)o["type"] == "reply").ToDictionary(o => (string)o["reqId"]!, o => (string?)o["body"]!["reason"]);
            Assert.Equal("unavailable", replies["r1"]);
            Assert.Equal("signed_out", replies["r2"]);

            // a look adopted from the account while the room is open reaches the page
            sent.Clear();
            stored = "{\"v\":1,\"look\":\"pinup\",\"parts\":[\"outfit_pinup_dress\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
            DressingRoomHost.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("pinup", (string?)sent.Last(o => (string?)o["type"] == "init")["look"]!["look"]);

            // closed: no refresh, and a late request reaches nobody
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            sent.Clear();
            DressingRoomHost.Refresh();
            view.HandleMessage("{\"type\":\"request\",\"reqId\":\"r3\",\"op\":\"shop-state\",\"body\":null,\"idem\":null}");
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(sent, o => (string?)o["type"] is "init" or "reply");
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, DressingRoomHost.SavedLook,
             DressingRoomHost.SaveLook, DressingRoomHost.Clamp, DressingRoomShop.RelayFor) =
                (oldPanel, oldUrl, oldGentle, oldSaved, oldSave, oldClamp, oldRelay);
        }
    });
}
