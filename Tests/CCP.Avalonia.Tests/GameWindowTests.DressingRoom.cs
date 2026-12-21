using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Companion;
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

    [Fact]
    public void DressingRoom_InitCarriesTheSavedLook_ThePagesLookIsKept_EvenAfterTheClose() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldGentle, oldSaved, oldSave) =
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, DressingRoomHost.SavedLook, DressingRoomHost.SaveLook);
        string stored = "{\"v\":1,\"look\":\"warrior\",\"parts\":[\"outfit_warrior_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
        int saves = 0;
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.Gentle = () => false;
            DressingRoomHost.SavedLook = () => stored;
            DressingRoomHost.SaveLook = json => { stored = json; saves++; };
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            var init = sent.Last(o => (string?)o["type"] == "init");
            Assert.Equal("warrior", (string?)init["look"]!["look"]);   // she opens in what was saved
            Assert.Equal("outfit_warrior_top", (string?)init["look"]!["parts"]![0]);

            // a change in the room: the page sends the record, the host keeps it in its one stored form
            view.HandleMessage("{\"type\":\"look\",\"look\":{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:choker_evie\"],\"hair\":\"monica\",\"tints\":{\"hair\":\"#AABBCC\"},\"morphs\":{\"Body_Athletic\":0.5}}}");
            Assert.Equal(1, saves);
            Assert.Contains("\"hair\":\"#aabbcc\"", stored);
            // the same look again is not saved twice; something that is not a record is never saved
            view.HandleMessage("{\"type\":\"look\",\"look\":{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:choker_evie\"],\"hair\":\"monica\",\"tints\":{\"hair\":\"#aabbcc\"},\"morphs\":{\"Body_Athletic\":0.5}}}");
            view.HandleMessage("{\"type\":\"look\",\"look\":{\"v\":7}}");
            Assert.Equal(1, saves);

            // closed by the scrim or the hanger: the page's last look comes with its reset, after the open is gone
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsOpen);
            view.HandleMessage("{\"type\":\"look\",\"look\":{\"v\":1,\"look\":\"pinup\",\"parts\":[\"outfit_pinup_dress\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}}");
            Assert.Equal(2, saves);
            Assert.Equal("pinup", (string?)Avatar3dLookRecord.Read(stored)!["look"]);

            // the next open hands the page that look
            sent.Clear();
            Assert.True(DressingRoomHost.Open());
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Dispatcher.UIThread.RunJobs();
            var again = sent.LastOrDefault(o => (string?)o["type"] == "init");
            Assert.NotNull(again);
            Assert.Equal("pinup", (string?)again!["look"]!["look"]);

            // nothing saved yet: init says so with a null look
            stored = "";
            DressingRoomHost.CloseForPanic();
            sent.Clear();
            Assert.True(DressingRoomHost.Open());
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(JTokenType.Null, sent.Last(o => (string?)o["type"] == "init")["look"]!.Type);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.Gentle, DressingRoomHost.SavedLook, DressingRoomHost.SaveLook) =
                (oldPanel, oldUrl, oldGentle, oldSaved, oldSave);
        }
    });

    /// <summary>Preview bug 47: the room's own sounds ignored the app's master volume (a desk run at master 0 heard
    /// every pick). Init carries the master as 0..1, a move while the room is down reaches the page at once, and a
    /// closed room hears nothing more.</summary>
    [Fact]
    public void DressingRoom_InitCarriesTheMasterVolume_AndAMoveReachesTheOpenRoomOnly() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl);
        var s = CoreSettings.Current;
        var oldMaster = s.MasterVolume;
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            s.MasterVolume = 0;
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal(0.0, (double)sent.Last(o => (string?)o["type"] == "init")["master"]!);

            s.MasterVolume = 40;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.4, (double)sent.Last(o => (string?)o["type"] == "volume")["master"]!, 3);

            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            var before = sent.Count(o => (string?)o["type"] == "volume");
            s.MasterVolume = 90;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, sent.Count(o => (string?)o["type"] == "volume"));
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            s.MasterVolume = oldMaster;
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl) = (oldPanel, oldUrl);
        }
    });

    /// <summary>Round 3 (SOD, 2026-12-13): a rolled look can be bookmarked to save for. The page sends the look, the host
    /// keeps it whole (never clamped: its pieces are the unowned ones), the next init hands it back, and null drops it.</summary>
    [Fact]
    public void DressingRoom_KeepsTheBookmarkedLookWholeAndHandsItBack() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldRead, oldKeep, oldClamp) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl,
            DressingRoomHost.SavedSaveForLook, DressingRoomHost.KeepSaveForLook, DressingRoomHost.Clamp);
        string kept = "";
        int keeps = 0;
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.SavedSaveForLook = () => kept;
            DressingRoomHost.KeepSaveForLook = json => { kept = json; keeps++; };
            DressingRoomHost.Clamp = _ => null;   // an account that owns nothing: the worn look would be emptied
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal(JTokenType.Null, sent.Last(o => (string?)o["type"] == "init")["saveForLook"]!.Type);

            view.HandleMessage("{\"type\":\"save-for-look\",\"look\":{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:zara_top\",\"w:boots_kiera\"],\"hair\":\"lyra\",\"tints\":{},\"morphs\":{}}}");
            Assert.Equal(1, keeps);
            Assert.Contains("w:boots_kiera", kept);                  // kept whole, unowned pieces and all
            view.HandleMessage("{\"type\":\"save-for-look\",\"look\":{\"v\":9}}");   // not a record: ignored
            Assert.Equal(1, keeps);

            DressingRoomHost.CloseForPanic();
            sent.Clear();
            Assert.True(DressingRoomHost.Open());
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Dispatcher.UIThread.RunJobs();
            var init = sent.Last(o => (string?)o["type"] == "init");
            Assert.Equal("lyra", (string?)init["saveForLook"]!["hair"]);

            view.HandleMessage("{\"type\":\"save-for-look\",\"look\":null}");
            Assert.Equal("", kept);
            Assert.Equal(2, keeps);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavedSaveForLook, DressingRoomHost.KeepSaveForLook, DressingRoomHost.Clamp) =
                (oldPanel, oldUrl, oldRead, oldKeep, oldClamp);
        }
    });

    /// <summary>Round 3 (Mort): her saved outfit slots. The page sends the whole list, the host keeps it checked, and the
    /// next init hands it back.</summary>
    [Fact]
    public void DressingRoom_KeepsHerSavedOutfitSlotsAndHandsThemBack() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldRead, oldKeep) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavedOutfits, DressingRoomHost.KeepOutfits);
        string kept = "";
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.SavedOutfits = () => kept;
            DressingRoomHost.KeepOutfits = json => kept = json;
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Empty(sent.Last(o => (string?)o["type"] == "init")["slots"]!);

            view.HandleMessage("{\"type\":\"slots\",\"list\":[null,{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:zara_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}},{\"v\":3}]}");
            Assert.StartsWith("[null,{", kept);
            view.HandleMessage("{\"type\":\"slots\",\"list\":\"nope\"}");   // not a list: ignored
            Assert.StartsWith("[null,{", kept);

            DressingRoomHost.CloseForPanic();
            sent.Clear();
            Assert.True(DressingRoomHost.Open());
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Dispatcher.UIThread.RunJobs();
            var slots = (JArray)sent.Last(o => (string?)o["type"] == "init")["slots"]!;
            Assert.Equal(2, slots.Count);
            Assert.Equal(JTokenType.Null, slots[0].Type);
            Assert.Equal("w:zara_top", (string?)slots[1]["parts"]![0]);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavedOutfits, DressingRoomHost.KeepOutfits) = (oldPanel, oldUrl, oldRead, oldKeep);
        }
    });

    /// <summary>Round 3 (Mort): a photo of her from the room goes to the Pictures folder the season card uses, and the
    /// page hears where. Only a real PNG is saved.</summary>
    [Fact]
    public void DressingRoom_SavesAPhotoOfHerAsAPngAndSaysWhere() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldSave) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto);
        var saved = new List<(byte[] Bytes, string Name)>();
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.SavePhoto = (bytes, name) => { saved.Add((bytes, name)); return "C:/x/" + name; };
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");

            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
            view.HandleMessage("{\"type\":\"photo\",\"png\":\"data:image/png;base64," + Convert.ToBase64String(png) + "\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Single(saved);
            Assert.Equal(png, saved[0].Bytes);
            Assert.StartsWith("CCP companion ", saved[0].Name);
            Assert.EndsWith(".png", saved[0].Name);
            var said = sent.Last(o => (string?)o["type"] == "photo-saved");
            Assert.True((bool)said["ok"]!);
            Assert.Equal("ConditioningControlPanel", (string?)said["folder"]);

            // not a PNG: nothing is written, the page hears it failed
            view.HandleMessage("{\"type\":\"photo\",\"png\":\"data:image/png;base64," + Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }) + "\"}");
            view.HandleMessage("{\"type\":\"photo\",\"png\":\"data:text/html;base64,PGI+\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Single(saved);
            Assert.False((bool)sent.Last(o => (string?)o["type"] == "photo-saved")["ok"]!);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto) = (oldPanel, oldUrl, oldSave);
        }
    });

    /// <summary>Lane zroomload (owner 2026-12-10, "load behind the scenes"): the hanger showing warms the room hidden
    /// once the show is off the screen, a press then opens that page with no second load, and a room nobody opens is let
    /// go after ReleaseAfter (the next press loads it again).</summary>
    [Fact]
    public void DressingRoom_WarmsBehindTheScenes_OpensWithoutALoad_LetsAnUnusedRoomGo() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldAllowed, oldSchedule) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.WarmAllowed, DressingRoomHost.Schedule);
        var oldWarms = DressingRoomHost.WarmsBehindTheScenes;
        var steps = new List<(TimeSpan After, Action Step)>();
        bool allowed = false;
        try
        {
            DressingRoomHost.WarmsBehindTheScenes = () => true;   // the Windows rule, whatever this test runs on
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.WarmAllowed = () => allowed;
            DressingRoomHost.Schedule = (after, step) => { steps.Add((after, step)); return null; };
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var view = ((IDressingRoomDoor)shell).DressingSheet!;
            Assert.Equal(0, view.PageLoads);   // mounted without a warm of its own (that one loads the counter's page)
            Assert.False(view.WarmPending);

            DressingRoomHost.DoorShown(true);
            var warm = Assert.Single(steps);
            Assert.Equal(DressingRoomHost.WarmAfter, warm.After);
            steps.Clear();
            warm.Step();                       // the show is on screen: nothing loads, it tries again later
            Assert.Equal(0, view.PageLoads);
            var retry = Assert.Single(steps);
            steps.Clear();
            allowed = true;
            retry.Step();
            Assert.Equal(1, view.PageLoads);   // loaded hidden; nobody opened it
            Assert.False(DressingRoomHost.IsOpen);
            var release = Assert.Single(steps);
            Assert.Equal(DressingRoomHost.ReleaseAfter, release.After);
            steps.Clear();

            // the warm page says ready; the press takes it as it stands and the open hears init
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.True(DressingRoomHost.Open());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, view.PageLoads);
            Assert.Contains(sent, o => (string?)o["type"] == "init");
            release.Step();                    // a release armed before the open never takes an open room
            Assert.True(DressingRoomHost.IsOpen);
            DressingRoomHost.DoorShown(true);  // nor does a warm-up
            steps.Single(s => s.After == DressingRoomHost.WarmAfter).Step();
            Assert.Equal(1, view.PageLoads);
            steps.Clear();

            // closed and not opened again: the page goes after ReleaseAfter; the next press loads it again
            DressingRoomHost.CloseFor(DressingRoomHost.ClosePanic);
            var afterClose = Assert.Single(steps, s => s.After == DressingRoomHost.ReleaseAfter);
            afterClose.Step();
            Assert.True(DressingRoomHost.Open());
            Assert.Equal(2, view.PageLoads);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            DressingRoomHost.DoorShown(false);
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.WarmAllowed, DressingRoomHost.Schedule) = (oldPanel, oldUrl, oldAllowed, oldSchedule);
            DressingRoomHost.WarmsBehindTheScenes = oldWarms;
        }
    });

    /// <summary>Linux desk 2026-12-21 (7.5.0): the hidden warm-up cost 4 GB of memory and a core and a half 18 s after
    /// every start. Where the room is not warmed behind the scenes the hanger loads nothing and tries nothing later,
    /// and the first press loads the page itself.</summary>
    [Fact]
    public void DressingRoom_WhereItIsNotWarmedBehindTheScenes_LoadsOnlyOnThePress() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldAllowed, oldSchedule) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.WarmAllowed, DressingRoomHost.Schedule);
        var oldWarms = DressingRoomHost.WarmsBehindTheScenes;
        var steps = new List<(TimeSpan After, Action Step)>();
        try
        {
            DressingRoomHost.WarmsBehindTheScenes = () => false;   // the Linux rule
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.WarmAllowed = () => true;
            DressingRoomHost.Schedule = (after, step) => { steps.Add((after, step)); return null; };
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var view = ((IDressingRoomDoor)shell).DressingSheet!;

            DressingRoomHost.DoorShown(true);
            var warm = Assert.Single(steps);
            warm.Step();
            Assert.Equal(0, view.PageLoads);                                   // nothing loaded hidden
            Assert.Single(steps);                                              // and nothing tried later

            Assert.True(DressingRoomHost.Open());
            Assert.Equal(1, view.PageLoads);                                   // the press loads it
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            DressingRoomHost.DoorShown(false);
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.WarmAllowed, DressingRoomHost.Schedule) = (oldPanel, oldUrl, oldAllowed, oldSchedule);
            DressingRoomHost.WarmsBehindTheScenes = oldWarms;
        }
    });
}
