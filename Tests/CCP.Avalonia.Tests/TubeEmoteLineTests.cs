using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The companion's animated emote sets on this head, against WPF 7.4.5: every set WPF embeds ships
/// loose under Resources\ (ConditioningControlPanel.csproj:403-416), the Locked mod's four poses reach
/// Circe's four folders (avatar_emotes_registry.json), and a spoken line plays talk clips sized to
/// the voice, then its reaction (CirceEmotes.cs:626-860).
/// </summary>
public class TubeEmoteLineTests
{
    private static Task Run(Func<Task> action) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        return action();
    });

    private sealed class Step(Action fire, TimeSpan delay) : IDisposable
    {
        public TimeSpan Delay => delay;
        public bool Cancelled;
        public void Fire() => fire();
        public void Dispose() => Cancelled = true;
    }

    // Proof stills for the lane log (headless frames of the tube), only on the desk PC.
    private static void SaveFrame(global::Avalonia.Controls.Window w, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Dispatcher.UIThread.RunJobs();
        var dir = "C:/Projects/ccp-p9-proof/s1"; Directory.CreateDirectory(dir);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Assets", "avatar_emotes_registry.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static readonly string[] RegistryFolders =
        { "circe_emotes", "circe_emotes_p2", "circe_emotes_p3", "circe_emotes_p4", "avatar0_emotes", "rain_emotes" };

    [Fact]
    public void EverySetWpfEmbedsShipsWithEveryClipItsMapNames()
    {
        var registry = File.ReadAllText(Path.Combine(RepoRoot(), "Assets", "avatar_emotes_registry.json"));
        var (sets, generations) = AvatarGenerationRule.ParseRegistry(registry);
        // The bought 3D companion's set holds the V2 slot (owner 2026-12-08, Rain's rows left the registry; her clips still
        // ship loose for Rain's own doors) and ships only inside her encrypted pack (Avatar3dPackShippingTests).
        Assert.Equal(RegistryFolders.Where(f => f != RainV2Gate.RainFolder).Append(Avatar3dShipped.EmotesFolder).OrderBy(f => f),
            sets.Select(s => s.folder).Concat(generations.Select(g => g.folder)).Distinct().OrderBy(f => f));
        Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", Avatar3dShipped.EmotesFolder)));

        var output = Path.Combine(AppContext.BaseDirectory, "Resources");
        foreach (var folder in RegistryFolders)
        {
            Assert.True(ShippedAsset.Exists($"{folder}/emotes.json"), folder);
            var dir = Path.Combine(output, folder);
            bool Has(string clip) => File.Exists(Path.Combine(dir, clip + ".gif")) || File.Exists(Path.Combine(dir, clip + ".webp"));
            var timing = Path.Combine(dir, "clip_timing.json");
            var map = EmoteMap.Parse(File.ReadAllText(Path.Combine(dir, "emotes.json")), File.Exists(timing) ? File.ReadAllText(timing) : null, Has);
            foreach (var clip in map.Known) Assert.True(Has(clip), $"{folder}/{clip}");
            // Every clip WPF embeds for the set is in the layout too, not only the ones the map names.
            foreach (var source in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Assets", folder)).Where(f => f.EndsWith(".gif") || f.EndsWith(".webp") || f.EndsWith(".json")))
                Assert.True(File.Exists(Path.Combine(dir, Path.GetFileName(source))), $"{folder}/{Path.GetFileName(source)}");
        }
        // The same items publish (installer-avalonia.iss, installer-preview.iss and build-tarball.sh take the
        // whole publish folder): each set's Content item copies to publish and stays out of the single file.
        var csproj = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "CCP.Avalonia.csproj"));
        foreach (var folder in RegistryFolders)
        {
            var item = Regex.Match(csproj, $@"<Content Include=""[^""]*\\Assets\\{folder}\\\*\.(gif|webp)[^>]*>", RegexOptions.Singleline);
            Assert.True(item.Success, folder);
            Assert.Contains("CopyToPublishDirectory=\"PreserveNewest\"", item.Value);
            Assert.Contains("ExcludeFromSingleFile=\"true\"", item.Value);
        }
    }

    [Fact]
    public Task LockedPosesPlayCircesFourSetsAndOtherSetsKeepThePoses() => Run(async () =>
    {
        var savedSettings = CoreSettings.ServiceProvider; var savedMod = CoreMods.ActiveModIdProvider;
        try
        {
            CoreMods.ActiveModIdProvider = () => "builtin-locked";
            foreach (var (set, folder) in new[] { (1, "circe_emotes"), (2, "circe_emotes_p2"), (3, "circe_emotes_p3"), (4, "circe_emotes_p4"), (5, (string?)null) })
            {
                var service = new SettingsService(); service.Current.SelectedAvatarSet = set;
                CoreSettings.ServiceProvider = () => service;
                var tube = new AvatarTubeWindow(null);
                try
                {
                    tube.Show(); await tube.RefreshRainPlayback();
                    Assert.Equal(folder, tube.RainFolder);
                    if (folder == null)
                    {
                        Assert.Null(tube.EmoteMapForTests);
                        Assert.Equal(0.6, tube.EmoteAudioLeadInSeconds(0.6));   // no emote set: WPF's flat lead-in
                        continue;
                    }
                    for (var i = 0; i < 100 && tube.RainActivePlayer?.IsReady != true; i++) await Task.Delay(50);
                    Assert.True(tube.RainActivePlayer!.IsReady, folder);
                    Assert.True(tube.RainActivePlayer.FrameCount > 1, folder);   // a real animated clip, not the poses
                    Assert.Contains(tube.RainClip, tube.EmoteMapForTests!.Idle.Select(i => i.Clip));
                    await Task.Delay(400); SaveFrame(tube, $"circe-set{set}-{folder}-{tube.RainClip}.png");
                }
                finally { tube.Close(); }
            }
        }
        finally { CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod; }
    });

    [Fact]
    public Task SpokenLinesTalkThenReactAndPanicCutsTheLine() => Run(async () =>
    {
        var savedSettings = CoreSettings.ServiceProvider; var savedMod = CoreMods.ActiveModIdProvider;
        var service = new SettingsService(); service.Current.AvatarEnabled = true; service.Current.AvatarMuted = false;
        AvatarTubeWindow? tube = null;
        try
        {
            CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
            PanicAftermath.EndQuiet();
            tube = new AvatarTubeWindow(null);
            long clock = 100_000; tube.RainClock = () => clock;
            var steps = new List<Step>();
            tube.EmoteLineScheduler = (fire, delay) => { var s = new Step(fire, delay); steps.Add(s); return s; };
            var leads = new List<TimeSpan>();
            tube.SpeechDelayScheduler = (delay, _) => { leads.Add(delay); return () => { }; };
            tube.SpeechAudioPlayer = (_, _, _, done) => done?.Invoke();
            async Task Until(Func<bool> done, string what)
            {
                for (var i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
                Assert.True(done(), what);
            }

            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar0_emotes", tube.RainFolder);
            await Until(() => tube.RainActivePlayer?.IsReady == true, "idle ready");
            var map = tube.EmoteMapForTests!;
            Assert.Equal(new[] { "talkA", "talkB", "talkC", "talkD", "talkE", "talkF" }, map.TalkPool);

            // A giggle is one expressive clip; the voice and bubble wait 250 ms for it (WPF NonverbalLeadInMs).
            clock += 10_000;
            tube.Giggle("*giggles*");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(steps);   // no hold left: the clip starts at once
            Assert.Equal(TimeSpan.FromMilliseconds(250), Assert.Single(leads));
            await Until(() => map.Expressive.Contains(tube.RainClip ?? ""), "expressive clip");
            Assert.False(tube.TalkSequenceActive);

            // A voiced line: talk clips join 1000 ms in, the reaction lands 500 ms before the line ends.
            clock += 10_000; leads.Clear();
            tube.GigglePriority("one two three four five six seven eight nine ten", aiGenerated: false, mood: "teasing");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(leads);   // a priority (AI-source) line never waits
            var start = Assert.Single(steps); Assert.Equal(TimeSpan.FromMilliseconds(1000), start.Delay); Assert.True(tube.EmoteLinePending);
            steps.Clear(); start.Fire();
            Assert.True(tube.TalkSequenceActive);
            await Until(() => (tube.RainClip ?? "").StartsWith("talk"), "talk clip");
            await Task.Delay(1200); SaveFrame(tube, $"avatar0-1-talk-{tube.RainClip}-during-line.png");
            var reaction = Assert.Single(steps); Assert.Equal(TimeSpan.FromMilliseconds(3800), reaction.Delay);   // 5300 - 500 - 1000
            steps.Clear(); reaction.Fire();
            Assert.False(tube.TalkSequenceActive);
            await Until(() => tube.RainClip == "tease", "mood reaction");
            await Task.Delay(1200); SaveFrame(tube, "avatar0-2-reaction-tease-after-line.png");

            // Panic mid-line: the schedule is dropped, the tube leaves the talk clip, a stale step does nothing.
            clock += 10_000;
            tube.GigglePriority("one two three four five six seven eight nine ten", aiGenerated: false, mood: "teasing");
            Dispatcher.UIThread.RunJobs();
            var again = Assert.Single(steps); steps.Clear(); again.Fire();
            await Until(() => (tube.RainClip ?? "").StartsWith("talk"), "second talk clip");
            var pending = Assert.Single(steps);
            tube.PanicSilence(); Dispatcher.UIThread.RunJobs();
            Assert.True(pending.Cancelled); Assert.False(tube.TalkSequenceActive); Assert.False(tube.EmoteLinePending);
            await Until(() => map.Idle.Any(i => i.Clip == tube.RainClip), "idle after panic");
            var idle = tube.RainClip; pending.Fire(); Dispatcher.UIThread.RunJobs(); await Task.Delay(100);
            Assert.Equal(idle, tube.RainClip);

            // Hidden, the line is dropped as WPF CircePause drops it.
            clock += 10_000; PanicAftermath.EndQuiet(); steps.Clear();
            tube.GigglePriority("one two three four five six seven eight nine ten", aiGenerated: false);
            Dispatcher.UIThread.RunJobs();
            var hidden = Assert.Single(steps);
            tube.Hide();
            Assert.True(hidden.Cancelled); Assert.False(tube.EmoteLinePending);
        }
        finally
        {
            tube?.Close(); PanicAftermath.EndQuiet();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
        }
    });
}
