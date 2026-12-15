using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Phase A parity tests: Linux Electron shell Dressing Room receives full InitFrame (master, saveForLook, slots),
/// live volume updates, save-for-look, slots, and bounded chunked PNG photo transfers under RaceShellProtocol.MaxLineLength.</summary>
public sealed partial class GameWindowTests
{
    private static byte[] MakeValidPngBytes(int bodyLen)
    {
        var sig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var bytes = new byte[sig.Length + bodyLen];
        Buffer.BlockCopy(sig, 0, bytes, 0, sig.Length);
        for (int i = sig.Length; i < bytes.Length; i++) bytes[i] = (byte)((i * 31) & 0xFF);
        return bytes;
    }

    private static List<JObject> ChunkPhoto(string dataUrl, string id, int chunkChars = 32 * 1024)
    {
        var chunks = new List<JObject>();
        int total = (dataUrl.Length + chunkChars - 1) / chunkChars;
        for (int i = 0; i < total; i++)
        {
            int start = i * chunkChars;
            int len = Math.Min(chunkChars, dataUrl.Length - start);
            chunks.Add(new JObject
            {
                ["type"] = "photo-chunk",
                ["id"] = id,
                ["index"] = i,
                ["total"] = total,
                ["data"] = dataUrl.Substring(start, len),
            });
        }
        return chunks;
    }

    [Fact]
    public void DressingRoom_LinuxElectronShell_HasFullInitVolumeSaveForLookSlotsAndRefreshParity() => Run((_, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = CoreSettings.Current;
        var oldMaster = s.MasterVolume;
        var (oldUse, oldLaunch, oldUrl, oldGentle, oldSavedLook, oldSaveLook, oldReadBookmark, oldKeepBookmark, oldReadOutfits, oldKeepOutfits, oldClamp) = (
            DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl,
            DressingRoomHost.Gentle, DressingRoomHost.SavedLook, DressingRoomHost.SaveLook,
            DressingRoomHost.SavedSaveForLook, DressingRoomHost.KeepSaveForLook,
            DressingRoomHost.SavedOutfits, DressingRoomHost.KeepOutfits, DressingRoomHost.Clamp);

        string storedLook = "{\"v\":1,\"look\":\"warrior\",\"parts\":[\"outfit_warrior_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}";
        string storedBookmark = "{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:boots_kiera\"],\"hair\":\"lyra\",\"tints\":{},\"morphs\":{}}";
        string storedSlots = "[null,{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:zara_top\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}]";
        var sent = new List<JObject>();
        Process? proc = null;
        LinuxRaceHost? host = null;

        try
        {
            DressingRoomHost.ResetShellFailedForTests();
            DressingRoomHost.UseLinuxShell = () => true;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1:4567/dressing/room/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF");
            DressingRoomHost.Gentle = () => true;
            DressingRoomHost.SavedLook = () => storedLook;
            DressingRoomHost.SaveLook = json => storedLook = json;
            DressingRoomHost.SavedSaveForLook = () => storedBookmark;
            DressingRoomHost.KeepSaveForLook = json => storedBookmark = json;
            DressingRoomHost.SavedOutfits = () => storedSlots;
            DressingRoomHost.KeepOutfits = json => storedSlots = json;
            DressingRoomHost.Clamp = r => r;
            s.MasterVolume = 35;

            GameWindow.LaunchRaceShell = (w, u, _) =>
            {
                w.Posted += json => sent.Add(JObject.Parse(json));
                proc = LinuxRaceHostTests.StartCat();
                host = new LinuxRaceHost(w, proc, launchBackend: "x11", serverOrigin: u.GetLeftPart(UriPartial.Authority));
                return Task.FromResult<LinuxRaceHost?>(host);
            };

            Assert.True(DressingRoomHost.Open());
            Assert.True(DressingRoomHost.ShellLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(host);

            // Initial ready -> full InitFrame with gentle, master, look, saveForLook, slots.
            host!.Receive(JObject.Parse("{\"type\":\"ready\",\"protocol\":1}"));
            Dispatcher.UIThread.RunJobs();
            var init = sent.Last(o => (string?)o["type"] == "init");
            Assert.True((bool)init["gentle"]!);
            Assert.Equal(0.35, (double)init["master"]!, 3);
            Assert.Equal("warrior", (string?)init["look"]!["look"]);
            Assert.Equal("lyra", (string?)init["saveForLook"]!["hair"]);
            var initSlots = (JArray)init["slots"]!;
            Assert.Equal(2, initSlots.Count);
            Assert.Equal("w:zara_top", (string?)initSlots[1]["parts"]![0]);

            // Live master volume changes reach the Electron shell immediately.
            s.MasterVolume = 80;
            Dispatcher.UIThread.RunJobs();
            var vol = sent.Last(o => (string?)o["type"] == "volume");
            Assert.Equal(0.8, (double)vol["master"]!, 3);

            // save-for-look and slots persist through the shared handlers.
            host.Receive(JObject.Parse("{\"type\":\"save-for-look\",\"look\":{\"v\":1,\"look\":\"custom\",\"parts\":[\"w:santa_hat\"],\"hair\":\"monica\",\"tints\":{},\"morphs\":{}}}"));
            Assert.Contains("w:santa_hat", storedBookmark);
            host.Receive(JObject.Parse("{\"type\":\"slots\",\"list\":[{\"v\":1,\"look\":\"pinup\",\"parts\":[\"outfit_pinup_dress\"],\"hair\":\"own\",\"tints\":{},\"morphs\":{}}]}"));
            Assert.Contains("outfit_pinup_dress", storedSlots);

            // Refresh() sends full InitFrame (including master, saveForLook, slots).
            sent.Clear();
            DressingRoomHost.Refresh();
            var refreshed = sent.Single(o => (string?)o["type"] == "init");
            Assert.Equal(0.8, (double)refreshed["master"]!, 3);
            Assert.Equal("monica", (string?)refreshed["saveForLook"]!["hair"]);
            Assert.Single((JArray)refreshed["slots"]!);

            // After close, volume changes stop reaching the closed shell.
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            sent.Clear();
            s.MasterVolume = 15;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(sent, o => (string?)o["type"] == "volume");
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            LinuxRaceHost.DisposeAll();
            try { if (proc != null && !proc.HasExited) proc.Kill(); proc?.Dispose(); } catch { }
            s.MasterVolume = oldMaster;
            (DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl,
                DressingRoomHost.Gentle, DressingRoomHost.SavedLook, DressingRoomHost.SaveLook,
                DressingRoomHost.SavedSaveForLook, DressingRoomHost.KeepSaveForLook,
                DressingRoomHost.SavedOutfits, DressingRoomHost.KeepOutfits, DressingRoomHost.Clamp) =
                (oldUse, oldLaunch, oldUrl, oldGentle, oldSavedLook, oldSaveLook, oldReadBookmark, oldKeepBookmark, oldReadOutfits, oldKeepOutfits, oldClamp);
            DressingRoomHost.ResetShellFailedForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void DressingRoom_LinuxElectronShell_ChunkedPhotoReassemblesUnder64KbPipeLimit_RejectsInvalidAndCleansUpOnClose() => Run((_, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var (oldUse, oldLaunch, oldUrl, oldSavePhoto) = (
            DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto);

        var saved = new List<(byte[] Bytes, string Name)>();
        var sent = new List<JObject>();
        Process? proc = null;
        LinuxRaceHost? host = null;

        try
        {
            DressingRoomHost.ResetShellFailedForTests();
            DressingRoomHost.UseLinuxShell = () => true;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1:4567/dressing/room/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF");
            DressingRoomHost.SavePhoto = (bytes, name) => { saved.Add((bytes, name)); return "/tmp/" + name; };

            GameWindow.LaunchRaceShell = (w, u, _) =>
            {
                w.Posted += json => sent.Add(JObject.Parse(json));
                proc = LinuxRaceHostTests.StartCat();
                host = new LinuxRaceHost(w, proc, launchBackend: "x11", serverOrigin: u.GetLeftPart(UriPartial.Authority));
                return Task.FromResult<LinuxRaceHost?>(host);
            };

            Assert.True(DressingRoomHost.Open());
            Assert.True(DressingRoomHost.ShellLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(host);

            // 1. Large PNG (>100 KB base64, well over 64 KB MAX_LINE if unchunked) succeeds via 32 KB photo-chunk frames.
            var bigPng = MakeValidPngBytes(90 * 1024);
            var dataUrl = "data:image/png;base64," + Convert.ToBase64String(bigPng);
            Assert.True(dataUrl.Length > RaceShellProtocol.MaxLineLength);
            var chunks = ChunkPhoto(dataUrl, "p1", 32 * 1024);
            Assert.True(chunks.Count >= 4);
            foreach (var chunk in chunks)
            {
                var line = chunk.ToString(Formatting.None);
                Assert.True(line.Length < RaceShellProtocol.MaxLineLength, "chunk line stays under RaceShellProtocol.MaxLineLength");
                host!.Receive(RaceShellProtocol.Parse(line));
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Single(saved);
            Assert.Equal(bigPng, saved[0].Bytes);
            Assert.False(DressingRoomHost.HasPendingPhotoTransfer);
            var okReply = sent.Last(o => (string?)o["type"] == "photo-saved");
            Assert.True((bool)okReply["ok"]!);

            // 2. Small single-frame photo still works in Electron shell.
            var smallPng = MakeValidPngBytes(16);
            host!.Receive(JObject.Parse("{\"type\":\"photo\",\"png\":\"data:image/png;base64," + Convert.ToBase64String(smallPng) + "\"}"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, saved.Count);
            Assert.Equal(smallPng, saved[1].Bytes);

            // 3. Invalid chunks: out-of-range index, excessive total, orphan chunk, non-PNG header, duplicate chunk, oversized transfer.
            sent.Clear();
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"bad-range\",\"index\":2,\"total\":2,\"data\":\"data:image/png;base64,AA==\"}"));
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"bad-total\",\"index\":0,\"total\":9999,\"data\":\"data:image/png;base64,AA==\"}"));
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"orphan\",\"index\":1,\"total\":3,\"data\":\"AAAA\"}"));
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"orphan\",\"index\":2,\"total\":3,\"data\":\"AAAA\"}")); // already failed: no duplicate reply
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"not-png\",\"index\":0,\"total\":2,\"data\":\"data:text/html;base64,PGI+\"}"));
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"dup\",\"index\":0,\"total\":2,\"data\":\"data:image/png;base64,AAAA\"}"));
            host.Receive(JObject.Parse("{\"type\":\"photo-chunk\",\"id\":\"dup\",\"index\":0,\"total\":2,\"data\":\"data:image/png;base64,AAAA\"}"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, saved.Count);
            Assert.False(DressingRoomHost.HasPendingPhotoTransfer);
            Assert.Equal(5, sent.Count(o => (string?)o["type"] == "photo-saved" && (bool?)o["ok"] == false));

            // Oversized accumulated transfer exceeding MaxPhotoDataUrlChars is rejected and cleared.
            sent.Clear();
            int chunkLen = 40 * 1024;
            int overCount = (DressingRoomHost.MaxPhotoDataUrlChars / chunkLen) + 2;
            string payload = new string('A', chunkLen);
            host.Receive(new JObject
            {
                ["type"] = "photo-chunk",
                ["id"] = "huge",
                ["index"] = 0,
                ["total"] = overCount,
                ["data"] = "data:image/png;base64," + payload.Substring(22),
            });
            for (int i = 1; i < overCount; i++)
            {
                host.Receive(new JObject
                {
                    ["type"] = "photo-chunk",
                    ["id"] = "huge",
                    ["index"] = i,
                    ["total"] = overCount,
                    ["data"] = payload,
                });
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, saved.Count);
            Assert.False(DressingRoomHost.HasPendingPhotoTransfer);
            Assert.Single(sent, o => (string?)o["type"] == "photo-saved" && (bool?)o["ok"] == false);

            // 4. Mid-flight incomplete transfer is cleared on CloseFor.
            host.Receive(new JObject
            {
                ["type"] = "photo-chunk",
                ["id"] = "partial",
                ["index"] = 0,
                ["total"] = 3,
                ["data"] = "data:image/png;base64,iVBORw0K",
            });
            Assert.True(DressingRoomHost.HasPendingPhotoTransfer);
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.HasPendingPhotoTransfer);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            LinuxRaceHost.DisposeAll();
            try { if (proc != null && !proc.HasExited) proc.Kill(); proc?.Dispose(); } catch { }
            (DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto) =
                (oldUse, oldLaunch, oldUrl, oldSavePhoto);
            DressingRoomHost.ResetShellFailedForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void DressingRoom_PanelSheet_ChunkedPhotoReassemblesAndCleansUpOnClose() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldSave, oldUseShell) = (
            DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto, DressingRoomHost.UseLinuxShell);
        var saved = new List<(byte[] Bytes, string Name)>();
        try
        {
            DressingRoomHost.UseLinuxShell = () => false;
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.SavePhoto = (bytes, name) => { saved.Add((bytes, name)); return "/tmp/" + name; };
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");

            var png = MakeValidPngBytes(48 * 1024);
            var dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
            foreach (var chunk in ChunkPhoto(dataUrl, "sheet-p1", 16 * 1024))
                view.HandleMessage(chunk.ToString(Formatting.None));
            Dispatcher.UIThread.RunJobs();

            Assert.Single(saved);
            Assert.Equal(png, saved[0].Bytes);
            Assert.True((bool)sent.Last(o => (string?)o["type"] == "photo-saved")["ok"]!);
            Assert.False(DressingRoomHost.HasPendingPhotoTransfer);
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.SavePhoto, DressingRoomHost.UseLinuxShell) =
                (oldPanel, oldUrl, oldSave, oldUseShell);
        }
    });
}
