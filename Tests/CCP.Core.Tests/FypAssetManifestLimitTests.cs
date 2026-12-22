using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Fyp;
using Xunit;

namespace CCP.Core.Tests;

[Collection(SessionStatics.Name)]
public sealed class FypAssetManifestLimitTests
{
    private sealed class Sink : Serilog.Core.ILogEventSink
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public void Emit(Serilog.Events.LogEvent e) => Messages.Enqueue(e.RenderMessage());
    }

    [Fact]
    public void Files_the_limits_leave_out_are_counted_in_one_log_line()
    {
        var root = Directory.CreateTempSubdirectory("ccp-fyp-limits-").FullName;
        var (oldRoot, previous) = (CorePaths.EffectiveAssetsProvider, Serilog.Log.Logger);
        var sink = new Sink();
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            Serilog.Log.Logger = logger;
            var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
            File.WriteAllText(Path.Combine(images, "small.gif"), "x");
            Assert.Single(FypAssetManifest.Build(new FypMetaStore(), out var none));
            Assert.False(none.Any);
            Assert.DoesNotContain(sink.Messages, m => m.Contains("left out"));

            for (var i = 0; i < 5002; i++) File.WriteAllText(Path.Combine(images, i + ".gif"), "x");
            using (var large = File.Create(Path.Combine(images, "large.gif"))) large.SetLength(50L * 1024 * 1024 + 1);
            var deep = Directory.CreateDirectory(Path.Combine(images, "1/2/3/4/5/6/7/8/9")).FullName;
            File.WriteAllText(Path.Combine(deep, "deep.gif"), "x");

            Assert.Equal(5000, FypAssetManifest.Build(new FypMetaStore(), out var hits).Count);
            Assert.Equal((3, 1, 1), (hits.OverCount, hits.TooLarge, hits.TooDeep));
            var line = Assert.Single(sink.Messages, m => m.Contains("left out"));
            Assert.Contains("left out 3 file(s)", line);
            Assert.Contains("1 too large", line);
            Assert.Contains("1 folder(s) deeper", line);
        }
        finally
        {
            (CorePaths.EffectiveAssetsProvider, Serilog.Log.Logger) = (oldRoot, previous);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_too_deep_folder_counts_only_when_it_holds_a_file_the_feed_would_show()
    {
        var root = Directory.CreateTempSubdirectory("ccp-fyp-deep-").FullName;
        var (oldRoot, disabled) = (CorePaths.EffectiveAssetsProvider, CoreSettings.Current.DisabledAssetPaths);
        int TooDeep() { FypAssetManifest.Build(new FypMetaStore(), out var hits); Assert.Equal(hits.TooDeep > 0, hits.Any); return hits.TooDeep; }
        try
        {
            CorePaths.EffectiveAssetsProvider = () => root;
            CoreSettings.Current.DisabledAssetPaths = new();
            var level8 = Path.Combine(root, "images/1/2/3/4/5/6/7/8");
            var deep = Directory.CreateDirectory(Path.Combine(level8, "9")).FullName;
            Assert.Equal(0, TooDeep());   // empty
            File.WriteAllText(Path.Combine(deep, "still.png"), "x");
            Assert.Equal(0, TooDeep());   // the feed takes no stills
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(level8, "9b/10/11")).FullName, "deeper.gif"), "x");
            Assert.Equal(1, TooDeep());   // further down still counts
            CoreSettings.Current.DisabledAssetPaths = new() { "images/1/2/3/4/5/6/7/8/9b/10/11/deeper.gif" };
            Assert.Equal(0, TooDeep());   // the user switched it off
        }
        finally
        {
            (CorePaths.EffectiveAssetsProvider, CoreSettings.Current.DisabledAssetPaths) = (oldRoot, disabled);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void The_page_shows_the_note_the_host_sent()
    {
        var stats = Path.Combine(Path.GetTempPath(), "fyp-nostats-" + Guid.NewGuid().ToString("N") + ".json");
        var none = Array.Empty<FypAssetManifest.Entry>();
        Assert.Equal("left out", (string?)FypRules.BuildInit(new(), none, true, stats, "left out")["libraryNote"]);
        Assert.Null((string?)FypRules.BuildInit(new(), none, true, stats)["libraryNote"]);
    }
}
