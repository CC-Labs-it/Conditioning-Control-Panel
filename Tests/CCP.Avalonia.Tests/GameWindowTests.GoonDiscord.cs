using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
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
}
