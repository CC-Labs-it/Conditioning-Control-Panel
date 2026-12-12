using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 5 (ccp-bugs #1863): a tester heard no Brain Drain audio and the preview log
/// said nothing about it, where WPF 7.4.7 logs the clip pool at start and every clip that fails to play
/// (BrainDrainService.cs:193-199,243,317,368). These pin the same lines on the Avalonia head.</summary>
public class BrainDrainLogTests
{
    private sealed class Capture : ILogEventSink
    {
        public readonly List<string> Lines = new();
        public void Emit(LogEvent logEvent) { lock (Lines) Lines.Add(logEvent.RenderMessage()); }
        public bool Has(string text) { lock (Lines) return Lines.Exists(l => l.Contains(text, StringComparison.Ordinal)); }
    }

    private static (Capture sink, Serilog.ILogger old) Listen()
    {
        var sink = new Capture();
        var old = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        return (sink, old);
    }

    [Fact]
    public void A_start_with_an_empty_folder_says_the_audio_stays_idle()
    {
        using var state = new BrainDrainTestState();
        var root = Directory.CreateTempSubdirectory("ccp-drain-log-empty-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "braindrain"));
        var player = new BrainDrainPlayer((_, _) => null, new BrainDrainAudioTests.Clock(), () => 1, a => a());
        var (sink, old) = Listen();
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            CoreSettings.Current.BrainDrainEnabled = true;
            player.Start();
            Assert.True(sink.Has("BrainDrain audio started at intensity"));
            Assert.True(sink.Has("0 clips"));
            Assert.True(sink.Has("the audio stays idle"));
        }
        finally { player.Stop(); Serilog.Log.Logger = old; Directory.Delete(root, true); }
    }

    [Fact]
    public void A_start_counts_the_clips_and_a_clip_that_cannot_open_is_named()
    {
        using var state = new BrainDrainTestState();
        var root = Directory.CreateTempSubdirectory("ccp-drain-log-open-").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "braindrain")).FullName;
        File.WriteAllText(Path.Combine(folder, "whisper.mp3"), "");
        var player = new BrainDrainPlayer((_, _) => null, new BrainDrainAudioTests.Clock(), () => 0, a => a());
        var (sink, old) = Listen();
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            CoreSettings.Current.BrainDrainEnabled = true;
            player.Start();
            Assert.True(sink.Has("1 clips"));
            Assert.False(sink.Has("the audio stays idle"));
            player.Tick(TimeSpan.FromSeconds(5));
            Assert.True(sink.Has("BrainDrain: could not open clip \"whisper.mp3\""));   // Serilog quotes a string value
            Assert.False(sink.Has(root));   // file names only, never a path
        }
        finally { player.Stop(); Serilog.Log.Logger = old; Directory.Delete(root, true); }
    }
}
