using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private sealed class RecordingVoice : IBackRoomVoice
    {
        public readonly List<(string Text, bool Reversed, int Seed)> Said = new();
        public readonly List<bool> Made = new();
        public int Stops;
        public BackRoomVoiceAck Speak(string text, bool reversed, int seed) { Said.Add((text, reversed, seed)); return new("preset", 640); }
        public void Stop() => Stops++;
    }

    /// <summary>WPF BackRoomHostService.cs:231,431 + BackRoomBridge.cs:218-224,528-547: the standalone Breakout page rides
    /// the room's bridge, so its words reach the recorded-clip voice at Breakout's own level, each gets exactly one
    /// word-ack, a held or leaving page is acked none, and word.stop, panic, minimise, exit and close cut the line.</summary>
    [Fact]
    public void Breakout_WordsReachTheRecordedVoiceAndEveryStopCutsTheLine() => Run((_, launcher) =>
    {
        launcher.Hide();
        var oldFactory = GameWindow.RoomVoiceFactory;
        var voice = new RecordingVoice();
        try
        {
            GameWindow.RoomVoiceFactory = breakout => { voice.Made.Add(breakout); return voice; };
            var window = GameWindow.Launch("breakoutdemo")!;
            window.BreakoutVoiceOffUi = work => work();
            var frames = new List<JObject>();
            window.Posted += json => frames.Add(JObject.Parse(json));
            JObject Ack() => frames.Last(f => (string?)f["type"] == "word-ack");

            window.HandleMessage("{\"type\":\"word.speak\",\"token\":\"w1\",\"text\":\"Let Go\",\"reversed\":true,\"seed\":42,\"volume\":0.5}");
            Assert.Equal(new[] { true }, voice.Made);   // Breakout's own subliminal level
            Assert.Equal(new[] { ("Let Go", true, 42) }, voice.Said);
            Assert.Equal(("w1", "preset", 640), ((string?)Ack()["token"], (string?)Ack()["source"], (int)Ack()["durationMs"]!));

            window.HandleMessage("{\"type\":\"word.stop\"}");
            Assert.Equal(1, voice.Stops);

            // Panic press one holds the page: the line is cut and a word while held is acked none.
            Assert.True(GameWindow.HandleBreakoutPanic(DateTime.UtcNow));
            Assert.Equal(2, voice.Stops);
            window.HandleMessage("{\"type\":\"word.speak\",\"token\":\"w2\",\"text\":\"Drop\"}");
            Assert.Single(voice.Said);
            Assert.Equal(("w2", "none", 0), ((string?)Ack()["token"], (string?)Ack()["source"], (int)Ack()["durationMs"]!));
            window.ResumeBreakoutAfterPanic(DateTime.UtcNow.AddSeconds(3));

            window.RoomMinimizedChanged(true);
            Assert.Equal(3, voice.Stops);
            window.RoomMinimizedChanged(false);

            window.HandleMessage("{\"type\":\"exit\"}");
            Assert.Equal(4, voice.Stops);
            window.HandleMessage("{\"type\":\"word.speak\",\"token\":\"w3\",\"text\":\"Drop\"}");
            Assert.Single(voice.Said);
            window.Close();
            Assert.Equal(5, voice.Stops);
        }
        finally { GameWindow.RoomVoiceFactory = oldFactory; }
    });
}
