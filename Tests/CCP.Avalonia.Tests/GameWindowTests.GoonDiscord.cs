using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private const string GoonTinyPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/a3sAAAAASUVORK5CYII=";
    private static readonly GameWindow.Game GoonDiscordSpec = new("goon", "launcher_game_goon_title", "goon/index.html");

    [Fact]
    public void GoonDiscord_InitBlockAndPrefsSyncRetractAndEcho() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var oldHooks = (GoonAvatarCache.OwnDiscordProvider, ProfilePrivacyPanel.PushPrivacy, CoreDiscord.ServiceProvider, DiscordRichPresenceService.Sandboxed);
        var oldPrefs = (s.GoonShareAvatar, s.GoonShareDiscordDm, s.GoonRichPresence, s.GoonSeenSharePrompt, s.GoonLastOpponentJson);
        using var rpc = new DiscordRichPresenceService();
        try
        {
            DiscordRichPresenceService.Sandboxed = () => true;
            rpc.IsEnabled = true;
            CoreDiscord.ServiceProvider = () => rpc;
            var pushed = new List<SyncBody.Field>();
            ProfilePrivacyPanel.PushPrivacy = f => { pushed.Add(f); return Task.CompletedTask; };
            (s.GoonShareAvatar, s.GoonShareDiscordDm, s.GoonRichPresence, s.GoonSeenSharePrompt) = (false, false, false, false);
            s.GoonLastOpponentJson = "{\"name\":\"Rival\",\"dmId\":\"999888777666555444\",\"avatarFile\":\"../escape.png\",\"ts\":42}";
            GoonAvatarCache.OwnDiscordProvider = () => (false, null, null);
            var w = new GameWindow(GoonDiscordSpec); w.Load(GameWindow.Server()); w.Show();
            var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));

            var d0 = (JObject)JObject.FromObject(w.InitMessage())["discord"]!;
            Assert.Equal("unlinked", (string?)d0["avatarState"]);
            Assert.Null((string?)d0["avatarDataUri"]);
            Assert.Equal("Rival", (string?)d0["lastOpponent"]?["name"]);
            Assert.True((bool?)d0["lastOpponent"]?["dm"]);
            Assert.Null((string?)d0["lastOpponent"]?["avatarDataUri"]);
            Assert.DoesNotContain("999888777666555444", d0.ToString());

            GoonAvatarCache.OwnDiscordProvider = () => (true, "h1", "https://cdn.discordapp.com/avatars/1/h1.png?size=128");
            Assert.Equal("off", (string?)JObject.FromObject(w.InitMessage())["discord"]?["avatarState"]);
            Assert.True(GoonAvatarCache.Write(GoonAvatarCache.OwnFile, Convert.FromBase64String(GoonTinyPng)));
            File.WriteAllText(Path.Combine(GoonAvatarCache.Dir, "own.tag"), "h1|" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            w.HandleMessage("{\"type\":\"discord-prefs\",\"shareAvatar\":true,\"shareDm\":true,\"richPresence\":true,\"seenSharePrompt\":true}");
            Assert.Equal(new[] { SyncBody.Field.GoonShareAvatar | SyncBody.Field.GoonShareDm }, pushed);
            var echo = frames.Last(f => (string?)f["type"] == "discord");
            Assert.Equal("shared", (string?)echo["avatarState"]);
            Assert.StartsWith("data:image/png;base64,", (string?)echo["avatarDataUri"]);
            Assert.Null(echo["lastOpponent"]);

            w.HandleMessage("{\"type\":\"rp-state\",\"s\":\"live\"}");
            Assert.Equal("In a duel", rpc.CurrentState);
            w.HandleMessage("{\"type\":\"discord-prefs\",\"seenSharePrompt\":false,\"richPresence\":false}");
            Assert.Single(pushed);
            Assert.Equal("Idle", rpc.CurrentState);
            w.Close();
        }
        finally
        {
            (GoonAvatarCache.OwnDiscordProvider, ProfilePrivacyPanel.PushPrivacy, CoreDiscord.ServiceProvider, DiscordRichPresenceService.Sandboxed) = oldHooks;
            (s.GoonShareAvatar, s.GoonShareDiscordDm, s.GoonRichPresence, s.GoonSeenSharePrompt, s.GoonLastOpponentJson) = oldPrefs;
            GoonAvatarCache.Delete(GoonAvatarCache.OwnFile);
            File.Delete(Path.Combine(GoonAvatarCache.Dir, "own.tag"));
        }
    });

    [Fact]
    public void GoonDiscord_RpStateEnumGateAndPanicTeardown() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GoonRichPresence, CoreDiscord.ServiceProvider, DiscordRichPresenceService.Sandboxed);
        using var rpc = new DiscordRichPresenceService();
        try
        {
            DiscordRichPresenceService.Sandboxed = () => true;
            rpc.IsEnabled = true;
            CoreDiscord.ServiceProvider = () => rpc;
            s.GoonRichPresence = false;
            var w = new GameWindow(GoonDiscordSpec); w.Load(GameWindow.Server()); w.Show();
            w.HandleMessage("{\"type\":\"rp-state\",\"s\":\"live\"}");
            Assert.Equal("Idle", rpc.CurrentState);
            s.GoonRichPresence = true;
            w.HandleMessage("{\"type\":\"rp-state\",\"s\":\"bogus\"}");
            Assert.Equal("Idle", rpc.CurrentState);
            w.HandleMessage("{\"type\":\"rp-state\",\"s\":\"lobby\"}");
            Assert.Equal("Goon Game", rpc.CurrentDetails);
            Assert.Equal("In the lobby", rpc.CurrentState);
            GameWindow.CloseAllForPanic();
            Assert.Equal("Idle", rpc.CurrentState);
        }
        finally { (s.GoonRichPresence, CoreDiscord.ServiceProvider, DiscordRichPresenceService.Sandboxed) = old; }
    });

    [Fact]
    public void GoonDiscord_LinkRequestAndLastOpponentClear() => Run((shell, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GoonLastOpponentJson, s.GoonFullscreen);
        var lifeField = typeof(global::Avalonia.Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var oldLife = lifeField.GetValue(global::Avalonia.Application.Current);
        using var life = new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime { MainWindow = shell, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            lifeField.SetValue(global::Avalonia.Application.Current, life);
            (s.GoonLastOpponentJson, s.GoonFullscreen) = ("{\"name\":\"Rival\",\"dmId\":\"111111111111111111\",\"avatarFile\":\"last.img\",\"ts\":9}", true);
            Assert.True(GoonAvatarCache.Write(GoonAvatarCache.LastOpponentFile, Convert.FromBase64String(GoonTinyPng)));
            var w = new GameWindow(GoonDiscordSpec); w.Load(GameWindow.Server()); w.Show();
            var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));

            var initLast = JObject.FromObject(w.InitMessage())["discord"]?["lastOpponent"];
            Assert.StartsWith("data:image/png;base64,", (string?)initLast?["avatarDataUri"]);

            w.HandleMessage("{\"type\":\"last-opponent-clear\"}");
            Assert.Equal("", s.GoonLastOpponentJson);
            Assert.Null(GoonAvatarCache.Read(GoonAvatarCache.LastOpponentFile));

            w.WindowState = WindowState.FullScreen;
            shell.WindowState = WindowState.Minimized;
            shell.ShowTab("settings");
            w.HandleMessage("{\"type\":\"discord-link-request\"}");
            Assert.NotEqual(WindowState.FullScreen, w.WindowState);
            Assert.True(s.GoonFullscreen);
            Assert.Contains(frames, f => (string?)f["type"] == "fullscreen" && (bool?)f["on"] == false);
            Assert.Equal(WindowState.Normal, shell.WindowState);
            Assert.Equal("discord", shell.CurrentTab);
            w.Close();
        }
        finally
        {
            lifeField.SetValue(global::Avalonia.Application.Current, oldLife);
            (s.GoonLastOpponentJson, s.GoonFullscreen) = old;
            GoonAvatarCache.Delete(GoonAvatarCache.LastOpponentFile);
        }
    });

    [Fact]
    public void GoonDiscord_PeerCardOpenDmAndLastOpponentRecord() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GoonLastOpponentJson, GameWindow.GoonPeerCardFetch, GameWindow.GoonOpenExternal);
        try
        {
            s.GoonLastOpponentJson = "";
            var opened = new List<string>();
            GameWindow.GoonOpenExternal = url => { opened.Add(url); return true; };
            var asked = new List<string>();
            GameWindow.GoonPeerCardFetch = (code, token, role) =>
            {
                asked.Add(code + "|" + token + "|" + role);
                return Task.FromResult<JObject?>(new JObject { ["name"] = " Rival ", ["dm_id"] = "123456789012345678", ["avatar"] = "data:image/png;base64," + GoonTinyPng, ["avatar_reason"] = "ok", ["ver"] = "v1" });
            };
            var w = new GameWindow(GoonDiscordSpec); w.Load(GameWindow.Server()); w.Show();
            var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));

            w.HandleMessage("{\"type\":\"peer-card-req\",\"code\":\"ROOM\",\"token\":\"t\",\"role\":\"guest\"}");
            for (var i = 0; i < 200 && !frames.Any(f => (string?)f["type"] == "peer-card"); i++) { System.Threading.Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
            var card = frames.Single(f => (string?)f["type"] == "peer-card");
            Assert.Equal(new[] { "ROOM|t|guest" }, asked);
            Assert.Equal("Rival", (string?)card["name"]);
            Assert.True((bool?)card["dm"]);
            Assert.StartsWith("data:image/png;base64,", (string?)card["avatarDataUri"]);
            Assert.DoesNotContain("123456789012345678", card.ToString());

            w.HandleMessage("{\"type\":\"discord-open-dm\",\"which\":\"123456789012345678\"}");
            Assert.Empty(opened);
            w.HandleMessage("{\"type\":\"discord-open-dm\",\"which\":\"peer\"}");
            Assert.Equal(new[] { "https://discord.com/users/123456789012345678" }, opened);

            w.HandleMessage("{\"type\":\"match-result\",\"practice\":true}");
            Assert.Equal("", s.GoonLastOpponentJson);
            w.HandleMessage("{\"type\":\"match-result\",\"result\":{}}");
            var rec = JObject.Parse(s.GoonLastOpponentJson);
            Assert.Equal("Rival", (string?)rec["name"]);
            Assert.Equal(GoonAvatarCache.LastOpponentFile, (string?)rec["avatarFile"]);
            Assert.NotNull(GoonAvatarCache.Read(GoonAvatarCache.LastOpponentFile));
            w.HandleMessage("{\"type\":\"discord-open-dm\",\"which\":\"last\"}");
            Assert.Equal(2, opened.Count);

            w.Close();
            Assert.Null(GoonAvatarCache.Read(GoonAvatarCache.PeerFile));
        }
        finally
        {
            (s.GoonLastOpponentJson, GameWindow.GoonPeerCardFetch, GameWindow.GoonOpenExternal) = old;
            GoonAvatarCache.Delete(GoonAvatarCache.LastOpponentFile);
            GoonAvatarCache.Delete(GoonAvatarCache.PeerFile);
        }
    });

    // Offline answers an error card without a request; the same setup online does reach the endpoint.
    [Fact]
    public void GoonDiscord_PeerCardOfflineFetchesNothing() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, s.UnifiedId, ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultIdentity, ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultBaseUrl);
        var oldSecrets = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        var secrets = new Dictionary<string, string?>();
        (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (key => secrets.GetValueOrDefault(key), (key, value) => secrets[key] = value);
        using var server = new CCP.Tests.Shared.FakeServer();
        server.Handle = c => CCP.Tests.Shared.FakeServer.Send(c, System.Text.Encoding.UTF8.GetBytes("{\"name\":\"Rival\",\"avatar_reason\":\"none\"}"));
        try
        {
            (s.OfflineMode, s.UnifiedId, s.AuthToken) = (true, "u1", "tok");
            ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultIdentity = ConditioningControlPanel.Avalonia.Platform.FriendsHead.Identity;
            ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultBaseUrl = () => server.Prefix.TrimEnd('/');
            var w = new GameWindow(GoonDiscordSpec); w.Load(GameWindow.Server()); w.Show();
            var cards = new List<JObject>(); w.Posted += json => { var f = JObject.Parse(json); if ((string?)f["type"] == "peer-card") cards.Add(f); };
            void Ask(int n)
            {
                w.HandleMessage("{\"type\":\"peer-card-req\",\"code\":\"ROOM\",\"token\":\"t\",\"role\":\"guest\"}");
                for (var i = 0; i < 800 && cards.Count < n; i++) { System.Threading.Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
            }

            Ask(1);
            Assert.Equal("error", (string?)Assert.Single(cards)["reason"]);
            Assert.Empty(server.Requests);

            s.OfflineMode = false;
            Ask(2);
            Assert.Equal("/v2/goon/peercard", Assert.Single(server.Requests).Path);
            Assert.Equal("Rival", (string?)cards[1]["name"]);
            w.Close();
        }
        finally
        {
            (s.OfflineMode, s.UnifiedId, ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultIdentity, ConditioningControlPanel.Services.Lobby.LobbyWire.DefaultBaseUrl) = old;
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = oldSecrets;
        }
    });
}
