using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.SessionIO.cs Window_Drop / ImportDroppedFilesAsync on the Avalonia shell,
/// driven by a real headless drag-and-drop onto the window.</summary>
public sealed class WindowDropTests
{
    // WPF MainWindow.Presets.cs:822-925: button order, labels and dismiss result.
    [Theory]
    [InlineData("BtnPlay", "Play")]
    [InlineData("BtnEdit", "Edit")]
    [InlineData("BtnOk", "Library")]
    [InlineData("BtnCancel", "Cancel")]
    [InlineData(null, "Cancel")]
    public Task MediaPromptReturnsOnlyTheChosenAction(string? button, string result) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var owner = new Window();
        var dialog = new MediaDropDialog("/tmp/clip.mp4");
        try
        {
            owner.Show();
            var pending = dialog.ShowDialog<MediaDropChoice>(owner);
            Assert.Equal(460, dialog.Width);
            Assert.Equal("clip.mp4", dialog.FindControl<TextBlock>("TxtFileName")!.Text);
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(new[] { "BtnPlay", "BtnEdit", "BtnOk", "BtnCancel" }, buttons.Select(b => b.Name));
            Assert.Equal(new[] { "play", "edit", "library", "cancel" }.Select(k => Loc.Get("dlg_media_drop_" + k)),
                buttons.Select(b => ButtonText(dialog, b.Name!)));
            foreach (var action in buttons.Take(3))
            {
                var label = action.GetVisualDescendants().OfType<TextBlock>().Single();
                Assert.Equal(13, label.FontSize);
                Assert.Equal(global::Avalonia.Media.FontWeight.SemiBold, label.FontWeight);
            }
            Assert.Equal(global::Avalonia.Media.Colors.Transparent,
                Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(buttons[3].Background).Color);
            Assert.Equal(11, buttons[3].FontSize);
            Assert.Equal(global::Avalonia.Media.FontWeight.Normal, buttons[3].FontWeight);
            if (button == null) dialog.Close(); else Click(dialog, button);
            Assert.Equal(Enum.Parse<MediaDropChoice>(result), await pending);
        }
        finally { dialog.Close(); owner.Close(); }
    });

    [Fact]
    public Task MediaDropConfirmedCopiesIntoTheLibraryAndKeepsTheOriginal() => Run(async (shell, root, assets) =>
    {
        var video = Path.Combine(root, "clip.mp4");
        File.WriteAllBytes(video, new byte[] { 1, 2, 3 });

        Drop(shell, video);
        var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
        Assert.Equal(Loc.Get("dlg_media_drop_library"), ButtonText(ask, "BtnOk"));
        Click(ask, "BtnOk");

        var done = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
        Assert.Equal("Imported 1 video", done.FindControl<TextBlock>("TxtMessage")!.Text);
        Assert.True(File.Exists(Path.Combine(assets, "videos", "clip.mp4")));
        Assert.True(File.Exists(video));   // copied, never moved
        Assert.Equal("assets", shell.CurrentTab);
        done.Close();
    });

    // WPF MainWindow.SessionIO.cs:1694-1707: an image import refreshes Flash's file list and the asset tree.
    // This head keeps no Flash list cache: each burst re-reads the folder, so the next flash can deal it.
    [Fact]
    public Task ImageDropReachesTheNextFlashAndTheAssetTree() => Run(async (shell, root, assets) =>
    {
        var flashFiles = typeof(global::ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay)
            .GetMethod("FlashFiles", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        System.Collections.Generic.List<string> Pool() => (System.Collections.Generic.List<string>)flashFiles.Invoke(null, new object[] { ConditioningControlPanel.CoreSettings.Current })!;
        Assert.Empty(Pool());
        var image = Path.Combine(root, "new.png");
        File.WriteAllBytes(image, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        Drop(shell, image);
        var done = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
        var imported = Path.Combine(assets, "images", "new.png");
        Assert.Equal(new[] { imported }, Pool());
        Assert.Equal(imported, global::ConditioningControlPanel.Avalonia.Views.Overlays.FlashOverlay.NextFlashPath(Pool()));
        Assert.Equal("assets", shell.CurrentTab);
        Assert.Contains(shell.Named<global::ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView>("AssetsTab")!.AssetTree, n => n.Name == "images");
        done.Close();
    });

    // WPF MainWindow.DeeperTab.cs:767-775: no enhancement library yet, so the import says so and writes nothing.
    [Fact]
    public Task EnhancementDropWithoutALibraryToastsNotReady() => Run(async (shell, root, _) =>
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var library = typeof(MainShellWindow).GetField("_deeperLibrary", F)!;
        var closed = typeof(MainShellWindow).GetField("_deeperHubClosed", F)!;
        var (oldLibrary, oldClosed) = (library.GetValue(shell), closed.GetValue(shell));
        try
        {
            library.SetValue(shell, null);
            closed.SetValue(shell, true);   // EnsureDeeperLibrary then builds nothing
            shell.ImportEnhancementFiles(new[] { Path.Combine(root, "a.ccpenh") });
            await WaitFor(() => Toast(shell, Loc.Get("deeper_import_library_not_ready")));
        }
        finally { library.SetValue(shell, oldLibrary); closed.SetValue(shell, oldClosed); }
    });

    private sealed class PackWinsRandom : Random
    {
        public readonly System.Collections.Generic.List<int> Bounds = new();
        public override int Next(int maxValue) { Bounds.Add(maxValue); return maxValue - 1; }
    }

    // WPF MainWindow.SessionIO.cs:1814-1818 -> VideoService.RefreshVideosPath: a video import clears the
    // local AND pack dealt queues but keeps every decrypt (restack b199, from #3944 / #4036).
    [Fact]
    public Task VideoImportRestartsThePackCycleWithoutDeletingThePlayingDecrypt() => Run(async (shell, root, assets) =>
    {
        var packRoot = Path.Combine(root, "pack-root");
        var packDir = Path.Combine(packRoot, ".packs", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Directory.CreateDirectory(Path.Combine(packDir, "content"));
        var manifest = new InstalledPackManifest { PackId = "p1", PackGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", PackName = "One" };
        for (var i = 0; i < 3; i++)
        {
            var name = $"{i}.enc";
            File.WriteAllText(Path.Combine(packDir, "content", name), name);
            manifest.Files.Add(new PackFileEntry
                { OriginalName = $"{i}.mp4", ObfuscatedName = name, FileType = "video", Extension = ".mp4" });
        }
        File.WriteAllText(Path.Combine(packDir, ".manifest.enc"), "manifest");
        var settings = new ConditioningControlPanel.Models.AppSettings();
        var store = new ContentPackStore(() => packRoot, () => settings, () => { },
            loadManifest: _ => Newtonsoft.Json.JsonConvert.SerializeObject(manifest),
            decryptFile: File.ReadAllBytes, tempDir: () => Path.Combine(root, "temps"));
        var random = new PackWinsRandom();
        var pool = new PackMediaPool(ContentPackStore.VideoType, random, () => store);
        var overlay = ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        var original = overlay.Scheduler;
        var available = new[] { "old-a.mp4", "old-b.mp4" };
        var scheduler = new MandatoryVideoScheduler(overlay, library: () => available) { PackVideos = pool };
        overlay.Scheduler = scheduler;
        try
        {
            var playing = scheduler.PickNext()!;   // one of three pack clips dealt, two locals remain
            Assert.True(File.Exists(playing));
            Assert.Equal(5, random.Bounds[0]);     // two local + three pack clips
            var video = Path.Combine(root, "new.mp4");
            File.WriteAllBytes(video, new byte[] { 1, 2, 3 });
            available = new[] { Path.Combine(assets, "videos", "new.mp4") };

            Drop(shell, video);
            var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
            Click(ask, "BtnOk");
            var done = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());

            Assert.True(File.Exists(playing));     // fail-proof: the old sweep deleted the playing decrypt
            Assert.True(store.TryGetSourceKey(playing, out _));
            random.Bounds.Clear();
            Assert.NotNull(scheduler.PickNext());
            Assert.Equal(4, random.Bounds[0]);     // one refreshed local + all three pack clips
            done.Close();
        }
        finally { overlay.Scheduler = original; pool.CleanupTemps(); }
    });

    // WPF MainWindow.SessionIO.cs:1481; DeeperTab.cs:604-608: reuse player and load media.
    [Fact]
    public Task MediaDropPlayOpensTheFileAndReusesThePlayer() => Run(async (shell, root, assets) =>
    {
        var path = Path.Combine(root, "clip.mp4");
        File.WriteAllBytes(path, new byte[16]);
        EnhancementPlayerWindow? first = null;
        for (var i = 0; i < 2; i++)
        {
            Drop(shell, path);
            var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
            Assert.Equal(Path.GetFileName(path), ask.FindControl<TextBlock>("TxtFileName")!.Text);
            Assert.Equal(Loc.Get("dlg_media_drop_play"), ButtonText(ask, "BtnPlay"));
            Click(ask, "BtnPlay");
            var player = await WaitFor(() => shell.OwnedWindows.OfType<EnhancementPlayerWindow>().SingleOrDefault());
            Assert.Equal(path, typeof(EnhancementPlayerWindow).GetField("_lastMediaPathForCreateNew",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(player));
            if (first != null) Assert.Same(first, player);
            first = player;
        }
        Assert.False(Directory.Exists(Path.Combine(assets, "videos")));
        Assert.True(File.Exists(path));
    });

    private sealed class ProbeAudio : IDeeperLocalAudio
    {
        public bool Playing, Disposed;
        public int Plays;
        public bool RejectStart;
        public int Volume { get; set; }
        public double DurationSeconds => 95;
        public double? PlaybackDurationSeconds => 95;
        public double PositionSeconds { get; set; }
        public event Action? Ended;
        public event Action? Failed;
        public bool Subscribed => Ended != null || Failed != null;
        public void Play() { if (RejectStart) throw new InvalidOperationException("start failed"); Plays++; Playing = true; }
        public void Fail() => Failed?.Invoke();
        public void Pause() => Playing = false;
        public void End() { Playing = false; Ended?.Invoke(); }
        public void Dispose() => Disposed = true;
    }

    private sealed class WaveformFixture : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("ccp-drop-wave-").FullName;
        private readonly Func<string, AudioWaveformResult>? _decoder = AudioWaveformCache.Decoder;
        // A decoded track has thousands of peaks, one bar per pixel, so a press on the drawn waveform lands on a bar (the
        // canvas takes no press on its empty pane, WPF EnhancementPlayerWindow.xaml:474-475, lane q11 6fcd527a9e).
        public WaveformFixture() => AudioWaveformCache.Decoder = _ => new AudioWaveformResult { Peaks = Enumerable.Repeat(0.5f, 4000).ToArray(), DurationSeconds = 95 };
        public string File(string name) { var path = Path.Combine(_dir, name); System.IO.File.WriteAllBytes(path, new byte[16]); return path; }
        public void Dispose() { AudioWaveformCache.Decoder = _decoder; Directory.Delete(_dir, true); }
    }

    // WPF EnhancementPlayerWindow.xaml.cs:616,686,836,1017,1180,1223,2621.
    [Fact]
    public Task AudioDropPlaysAndTransportStopsReplaysAndCleansUp() => Run(async (shell, root, _) =>
    {
        using var waves = new WaveformFixture();
        var path = Path.Combine(root, "track.mp3");
        File.WriteAllBytes(path, new byte[16]);
        var original = DeeperLocalAudio.Open;
        var opened = new System.Collections.Generic.List<ProbeAudio>();
        DeeperLocalAudio.Open = p =>
        {
            Assert.Equal(path, p);
            var audio = new ProbeAudio(); opened.Add(audio);
            return Task.FromResult<IDeeperLocalAudio?>(audio);
        };
        try
        {
            Drop(shell, path);
            var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
            Assert.True(ask.FindControl<Button>("BtnPlay")!.IsVisible);
            Click(ask, "BtnPlay");
            var player = await WaitFor(() => shell.OwnedWindows.OfType<EnhancementPlayerWindow>().SingleOrDefault());
            var first = Assert.Single(opened);
            await WaitFor(() => first.Playing ? first : null);
            Assert.True(first.Playing);
            Assert.Equal(80, first.Volume);
            Assert.Equal("1:35", player.FindControl<TextBlock>("TxtTotal")!.Text);
            PanicSurfaces.StopAll("test"); Assert.False(first.Playing);
            Click(player, "BtnPlayPause"); Assert.True(first.Playing);
            Click(player, "BtnPlayPause"); Assert.False(first.Playing);
            Click(player, "BtnPlayPause"); Assert.True(first.Playing);
            player.FindControl<Slider>("SliderVolume")!.Value = 42;
            Assert.Equal(42, first.Volume);
            first.PositionSeconds = 12;
            await WaitFor(() => player.FindControl<TextBlock>("TxtCurrent")!.Text == "0:12" ? player : null);
            var canvas = player.FindControl<Canvas>("WaveformCanvas")!;
            await WaitFor(() => player.FindControl<global::Avalonia.Controls.Shapes.Path>("WaveformPath")!.Data != null ? player : null);
            var point = canvas.TranslatePoint(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), player)!.Value;   // on the drawn bars
            player.MouseDown(point, MouseButton.Left); player.MouseUp(point, MouseButton.Left);
            Assert.InRange(first.PositionSeconds, 40, 55);
            first.End();
            // WPF HandlePlayerEnded (EnhancementPlayerWindow.xaml.cs:1223-1228): the clip stays loaded at its end and
            // reads "ended"; a Play replays the same clip, and only Stop or a close lets it go.
            await WaitFor(() => player.FindControl<TextBlock>("TxtStatus")!.Text == Loc.Get("deeper_player_status_ended") ? player : null);
            Assert.False(first.Disposed);
            int plays = first.Plays;
            Click(player, "BtnPlayPause");
            Assert.True(first.Playing); Assert.Equal(plays + 1, first.Plays);
            Click(player, "BtnStop");
            Assert.True(first.Disposed); Assert.False(first.Playing); Assert.False(first.Subscribed);
            Click(player, "BtnPlayPause");
            await WaitFor(() => opened.Count > 1 && opened[1].Playing ? opened[1] : null);
            Assert.True(opened[1].Playing); Assert.Equal(0, opened[1].PositionSeconds);
            player.Close();
            Assert.True(opened[1].Disposed); Assert.False(opened[1].Playing);
            Assert.False(opened[1].Subscribed);
        }
        finally { DeeperLocalAudio.Open = original; }
    });

    // WPF EnhancementPlayerWindow.xaml.cs:630-646,836,2623: a stale open must never start sound.
    [Theory]
    [InlineData("panic")]
    [InlineData("stop")]
    [InlineData("close")]
    [InlineData("video")]
    [InlineData("replace")]
    public Task PendingAudioCannotOutliveItsOwnerOrReplacement(string action) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var waves = new WaveformFixture();
        var firstPath = waves.File("first.mp3"); var secondPath = waves.File("second.mp3");
        var pending = new TaskCompletionSource<IDeeperLocalAudio?>();
        var original = DeeperLocalAudio.Open;
        var stale = new ProbeAudio(); var next = new ProbeAudio();
        DeeperLocalAudio.Open = p => p.EndsWith("first.mp3") ? pending.Task : Task.FromResult<IDeeperLocalAudio?>(next);
        var player = new EnhancementPlayerWindow(null, null);
        try
        {
            player.Show(); player.OpenLocalMediaFile(firstPath);
            if (action == "panic") PanicSurfaces.StopAll("test");
            else if (action == "stop") Click(player, "BtnStop");
            else if (action == "close") player.Close();
            else player.OpenLocalMediaFile(action == "video" ? "/tmp/clip.mp4" : secondPath);
            pending.SetResult(stale);
            await WaitFor(() => stale.Disposed ? player : null);
            Assert.Equal(0, stale.Plays); Assert.False(stale.Subscribed);
            if (action == "replace") { await WaitFor(() => next.Playing ? next : null); Assert.True(next.Playing); }
        }
        finally { player.Close(); DeeperLocalAudio.Open = original; }
        if (action == "replace") { Assert.True(next.Disposed); Assert.False(next.Playing); }
    });

    // WPF EnhancementPlayerWindow.xaml.cs:634,647-650: failed replacement stops the old clip.
    [Theory]
    [InlineData("null")]
    [InlineData("throw")]
    [InlineData("start")]
    [InlineData("late")]
    public Task FailedAudioOpenReportsFailureAndStopsTheOldClip(string failure) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var waves = new WaveformFixture();
        var firstPath = waves.File("first.mp3"); var badPath = waves.File("bad.mp3");
        var original = DeeperLocalAudio.Open;
        var audio = new ProbeAudio();
        var player = new EnhancementPlayerWindow(null, null);
        try
        {
            player.Show();
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
            player.OpenLocalMediaFile(firstPath);
            await WaitFor(() => audio.Playing ? audio : null);
            var next = new ProbeAudio { RejectStart = failure == "start" };
            DeeperLocalAudio.Open = _ => failure == "throw" ? throw new InvalidOperationException("bad media") : Task.FromResult<IDeeperLocalAudio?>(failure == "null" ? null : next);
            player.OpenLocalMediaFile(badPath);
            if (failure == "late") { await WaitFor(() => next.Playing ? next : null); next.Fail(); Dispatcher.UIThread.RunJobs(); }
            await WaitFor(() => player.FindControl<TextBlock>("TxtStatus")!.Text == Loc.Get("deeper_player_status_audio_failed") ? player : null);
            if (failure is "start" or "late") { Assert.True(next.Disposed); Assert.False(next.Playing); Assert.False(next.Subscribed); }
            Assert.True(audio.Disposed); Assert.False(audio.Playing); Assert.False(audio.Subscribed);
            Assert.Equal(Loc.Get("deeper_player_status_audio_failed"), player.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally { player.Close(); DeeperLocalAudio.Open = original; }
    });

    // WPF player:686-742: an old video command must not overwrite a replacement transport.
    [Theory]
    [InlineData("audio")]
    [InlineData("panic")]
    [InlineData("stop")]
    [InlineData("video")]
    public Task DelayedVideoPlayDoesNotOverwriteReplacement(string replacement) => Run(async (shell, _, _) =>
    {
        var player = new EnhancementPlayerWindow(null, null); player.Show(shell);
        player.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        var web = player.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("VideoBrowser")!;
        var pending = new TaskCompletionSource<string?>(); web.ScriptInvoker = _ => pending.Task;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        void Set(string name, object value) => typeof(EnhancementPlayerWindow).GetField(name, flags)!.SetValue(player, value);
        var original = DeeperLocalAudio.Open; var audio = new ProbeAudio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        try
        {
            Set("_isVideoMode", true); Set("_videoNavigated", true); Set("_durationSec", 10d);
            if (replacement == "audio") Set("_isPlaying", true);
            Click(player, "BtnPlayPause");
            if (replacement == "audio") player.OpenLocalMediaFile("/tmp/track.mp3");
            else if (replacement == "panic") PanicSurfaces.StopAll("test");
            else if (replacement == "stop") Click(player, "BtnStop");
            else player.OpenLocalMediaFile("/tmp/next.mp4");
            var status = player.FindControl<TextBlock>("TxtStatus")!.Text;
            var playing = (bool)typeof(EnhancementPlayerWindow).GetField("_isPlaying", flags)!.GetValue(player)!;
            pending.SetResult("ok");
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(status, player.FindControl<TextBlock>("TxtStatus")!.Text);
            Assert.Equal(playing, (bool)typeof(EnhancementPlayerWindow).GetField("_isPlaying", flags)!.GetValue(player)!);
        }
        finally { player.Close(); DeeperLocalAudio.Open = original; }
    });

    // WPF player:1325: cancel loading video and discard its outstanding time readback on audio swap.
    [Fact]
    public Task AudioSwapCancelsDelayedVideoAndItsPoll() => Run(async (shell, _, _) =>
    {
        using var waves = new WaveformFixture();
        var track = waves.File("track.mp3");
        var player = new EnhancementPlayerWindow(null, null); player.Show(shell);
        var web = player.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("VideoBrowser")!;
        var pending = new TaskCompletionSource<string?>(); web.ScriptInvoker = _ => pending.Task;
        var original = DeeperLocalAudio.Open; var audio = new ProbeAudio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        try
        {
            player.OpenLocalMediaFile("/tmp/clip.mp4");
            var poll = (Task)typeof(EnhancementPlayerWindow).GetMethod("PollVideoTimeAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(player, null)!;
            PanicSurfaces.StopAll("video test"); Assert.True(web.Source!.IsFile); // WPF panic pauses, preserving the video for resume.
            player.OpenLocalMediaFile(track);
            Assert.Equal("about:blank", web.Source!.AbsoluteUri); Assert.False(web.AllowNavigation!(new Uri("file:///tmp/clip.mp4")));
            pending.SetResult("90|100|0"); await poll;
            await WaitFor(() => audio.Playing ? audio : null);
            Assert.Equal(95d, typeof(EnhancementPlayerWindow).GetField("_durationSec", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(player));
            Assert.True((bool)typeof(EnhancementPlayerWindow).GetField("_isPlaying", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(player)!);
            Assert.True(audio.Playing); Assert.Equal("1:35", player.FindControl<TextBlock>("TxtTotal")!.Text);
            Assert.Equal(Loc.Get("deeper_player_status_playing"), player.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally { player.Close(); DeeperLocalAudio.Open = original; }
    });

    // WPF MainWindow.DeeperTab.cs:649-660: media type, blank project and no saved path.
    [Theory]
    [InlineData("clip.mp4", MediaTypes.Video)]
    [InlineData("track.mp3", MediaTypes.Audio)]
    public Task MediaDropEditStartsAnUnsavedProject(string name, string mediaType) => Run(async (shell, root, assets) =>
    {
        var path = Path.Combine(root, name);
        File.WriteAllBytes(path, new byte[16]);
        var original = DeeperLocalAudio.Open;
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(null);
        try
        {
            Drop(shell, path);
            var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
            Assert.Equal(Loc.Get("dlg_media_drop_edit"), ButtonText(ask, "BtnEdit"));
            Click(ask, "BtnEdit");
            var editor = await WaitFor(() => shell.OwnedWindows.OfType<DeeperEditorWindow>().SingleOrDefault());
            Assert.Null(editor.LoadedFilePath);
            var project = (Enhancement)typeof(DeeperEditorWindow).GetField("_enhancement",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(editor)!;
            Assert.Equal(mediaType, project.MediaType);
            Assert.Equal(path, project.MediaSource);
            Assert.Empty(project.Metadata.Name ?? "");
            Assert.False(Directory.Exists(Path.Combine(assets, "videos")));
            Assert.True(File.Exists(path));
        }
        finally { DeeperLocalAudio.Open = original; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MediaDropCancelledImportsNothing(bool closeWindow) => Run(async (shell, root, assets) =>
    {
        var video = Path.Combine(root, "clip.mp4");
        File.WriteAllBytes(video, new byte[] { 1, 2, 3 });

        Drop(shell, video);
        var ask = await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().SingleOrDefault());
        if (closeWindow) ask.Close(); else Click(ask, "BtnCancel");
        await WaitFor(() => shell.OwnedWindows.OfType<MediaDropDialog>().Any() ? null : shell);

        Assert.False(File.Exists(Path.Combine(assets, "videos", "clip.mp4")));
        Assert.True(File.Exists(video));
    });

    [Fact]
    public Task EnhancementDropRunsTheRealImport() => Run(async (shell, root, _) =>
    {
        // Tagged but versionless: the shared import batch rejects it (WPF ImportEnhancementFiles), nothing is written.
        var enh = Path.Combine(root, "wave.ccpenh.json");
        File.WriteAllText(enh, "{\"$schema\":\"" + ConditioningControlPanel.Models.Deeper.Enhancement.SchemaTag + "\"}");
        Drop(shell, enh);
        var head = Loc.GetF("deeper_import_failed_fmt", 1);
        await WaitFor(() => shell.Named<Panel>("NotificationHost")!.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Text?.StartsWith(head, StringComparison.Ordinal) == true && t.Text.Contains("wave.ccpenh.json")));
    });

    [Fact]
    public Task UnrecognisedDropToastsAndShowsNoOverlay() => Run(async (shell, root, _) =>
    {
        var txt = Path.Combine(root, "notes.txt");
        File.WriteAllText(txt, "hello");
        Drop(shell, txt, RawDragEventType.DragEnter);
        Assert.False(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        Drop(shell, txt);
        await WaitFor(() => Toast(shell, Loc.Get("drop_not_recognised")));
    });

    // Lane j7 (wave H): WPF 7.4.5's session drop box became the catalogue chip (352e0f9f15) and its
    // SessionDropZone_Drop (SessionIO.cs:1963, msg_only_session_json_files_allowed) has no caller, so a
    // stray file dropped on the Presets tab, chip included, goes through Window_Drop's one door.
    [Fact]
    public Task AStrayFileOnThePresetsChipTakesTheWindowsDoorAsWpf() => Run(async (shell, root, _) =>
    {
        shell.ShowTab("presets");
        Dispatcher.UIThread.RunJobs(); shell.CompleteTabTransition(); shell.UpdateLayout();
        var tab = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.PresetsTabView>("PresetsTab")!;
        var chip = tab.FindControl<Border>("SessionDropZone")!;
        var at = chip.TranslatePoint(new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2), shell)!.Value;
        var txt = Path.Combine(root, "notes.txt");
        File.WriteAllText(txt, "hello");
        var file = shell.StorageProvider.TryGetFileFromPathAsync(txt).GetAwaiter().GetResult()!;
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        shell.DragDrop(at, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        shell.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        await WaitFor(() => Toast(shell, Loc.Get("drop_not_recognised")));
        Assert.NotEqual(Loc.Get("msg_only_session_json_files_allowed"), tab.FindControl<TextBlock>("DropZoneStatus")!.Text);
    });

    // WPF MainWindow.SessionIO.cs:1090-1092, 1451-1458: the native browser yields to the drop overlay.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DropOverlayCoversBrowserUntilLeaveOrDrop(bool drop) => Run(async (shell, root, _) =>
    {
        var zip = Path.Combine(root, "pack.zip");
        File.WriteAllBytes(zip, Array.Empty<byte>());
        var browser = shell.LeashBrowser!;
        browser.IsVisible = true;
        Drop(shell, zip, RawDragEventType.DragEnter);
        Assert.True(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        Assert.False(browser.IsVisible);
        Assert.True(shell.BrowserCovered);
        shell.RestoreBrowser();
        Assert.False(browser.IsVisible);

        var remote = shell.Named<Border>("RemoteControlOverlay")!;
        remote.IsVisible = true;
        Drop(shell, zip, drop ? RawDragEventType.Drop : RawDragEventType.DragLeave);
        if (drop)
        {
            // The import reuses the drag prompt for progress until the ZIP worker finishes.
            var summary = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
            summary.Close();
            Assert.False(shell._dropImport.Busy);
        }
        Assert.False(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        Assert.False(browser.IsVisible); // Another cover still owns the browser.
        remote.IsVisible = false;
        shell.RestoreBrowser();
        Assert.True(browser.IsVisible);
    });

    [Fact]
    public Task AZipDragShowsTheExtractOverlayAndTheDropHidesIt() => Run((shell, root, _) =>
    {
        var zip = Path.Combine(root, "pack.zip");
        File.WriteAllBytes(zip, Array.Empty<byte>());
        Drop(shell, zip, RawDragEventType.DragEnter);
        Assert.True(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        Assert.Equal(Loc.Get("label_drop_to_extract_assets"), shell.Named<TextBlock>("DropOverlayTitle")!.Text);
        Assert.Equal("pack.zip", shell.Named<TextBlock>("DropOverlaySubtitle")!.Text);
        Drop(shell, zip, RawDragEventType.DragLeave);
        Assert.False(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ImportProgressKeepsOverlayUpAndRefusesAnotherDrop() => Run(async (shell, root, _) =>
    {
        var file = Path.Combine(root, "pack.zip");
        File.WriteAllBytes(file, Array.Empty<byte>());
        var run = shell._dropImport.Begin();
        try
        {
            shell.ShowDropImportProgress(null);
            Assert.True(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
            Assert.True(shell.Named<ProgressBar>("DropImportBar")!.IsIndeterminate);
            shell.ShowDropImportProgress(new ImportProgress(3, 4, "clip.mp4"));
            Assert.False(shell.Named<ProgressBar>("DropImportBar")!.IsIndeterminate);
            Assert.Equal(75, shell.Named<ProgressBar>("DropImportBar")!.Value);
            Assert.Equal("3 / 4 - clip.mp4", shell.Named<TextBlock>("DropImportCount")!.Text);
            Drop(shell, file, RawDragEventType.DragEnter); // a leave only reaches an entered target
            Assert.False(shell.Named<StackPanel>("DropOverlayPrompt")!.IsVisible);
            Drop(shell, file, RawDragEventType.DragLeave);
            Assert.True(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
            await shell.ImportDroppedFilesAsync(new[] { file });
            Assert.True(shell._dropImport.Busy);
        }
        finally
        {
            shell._dropImport.End(run);
            shell.HideDropImportProgress();
        }
        Assert.False(shell.Named<Border>("GlobalDropOverlay")!.IsVisible);
        Assert.True(shell.Named<StackPanel>("DropOverlayPrompt")!.IsVisible);
        Assert.False(shell.Named<StackPanel>("DropImportProgress")!.IsVisible);
    });

    [Fact]
    public Task SessionDroppedOnTheWindowImportsIntoTheLibrary() => Run((shell, root, _) =>
    {
        var custom = Directory.CreateDirectory(Path.Combine(root, "custom")).FullName;
        var files = new SessionFileService(custom, Directory.CreateDirectory(Path.Combine(root, "built-in")).FullName);
        var manager = new SessionManager(files);
        manager.LoadAllSessions();
        shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.PresetsTabView>("PresetsTab")!.UseSessionManager(manager);
        var definition = ConditioningControlPanel.Models.SessionDefinition.FromSession(ConditioningControlPanel.Models.Session.MorningDrift);
        definition.Id = "window-dropped";
        definition.Name = "Window Dropped";
        var dropped = Path.Combine(root, "window.session.json");
        files.ExportSession(definition, dropped);

        Drop(shell, dropped);

        Assert.Single(Directory.GetFiles(custom));
        Assert.Contains(manager.AllSessions, x => x.Id == "window-dropped");
        return Task.CompletedTask;
    });

    [Fact]
    public Task PresetDroppedOnTheWindowImports() => Run((shell, root, _) =>
    {
        var settings = ConditioningControlPanel.CoreSettings.Current;
        var users = settings.UserPresets.ToList();
        var id = "window-drop-" + Guid.NewGuid().ToString("N");
        try
        {
            var preset = ConditioningControlPanel.Models.Preset.FromSettings(settings, "Window Drop");
            preset.Id = id;
            var file = Path.Combine(root, "window.preset.json");
            File.WriteAllText(file, new PresetFileService().SerializePreset(preset));

            Drop(shell, file);

            Assert.Contains(settings.UserPresets, p => p.Id == id);
            Assert.NotNull(Toast(shell, Loc.GetF("preset_drop_imported_fmt", "Window Drop")));
        }
        finally
        {
            settings.UserPresets.Clear();
            settings.UserPresets.AddRange(users);
            ConditioningControlPanel.CoreSettings.Save();
            foreach (var f in Directory.Exists(PresetFileService.CustomPresetsFolder)
                         ? Directory.GetFiles(PresetFileService.CustomPresetsFolder, id + "*") : Array.Empty<string>())
                File.Delete(f);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF HandleModDropAsync (ModCatalogue.cs:84): Cancel installs nothing; OK installs and toasts.</summary>
    [Fact]
    public Task ModDropConfirmsByNameAndAuthorThenInstalls() => Run(async (shell, root, _) =>
    {
        var userData = ConditioningControlPanel.CorePaths.UserData;
        var mods = new CoreModsSnapshot();
        var oldSettings = ConditioningControlPanel.CoreSettings.ServiceProvider;
        SettingsService? svc = null;
        try
        {
            svc = new SettingsService();
            ConditioningControlPanel.CoreSettings.ServiceProvider = () => svc;
            global::ConditioningControlPanel.Avalonia.App.StartMods();
            var pkg = Path.Combine(root, "drop.ccpmod");
            using (var zip = System.IO.Compression.ZipFile.Open(pkg, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(zip.CreateEntry("mod.json").Open()))
                w.Write("{\"Id\":\"window-drop-mod\",\"Name\":\"Drop Mod\",\"Version\":\"1.0.0\",\"Author\":\"Tester\"}");
            var installed = Path.Combine(userData, "mods", "window-drop-mod");

            Drop(shell, pkg);
            var ask = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
            Assert.Equal(Loc.GetF("msg_confirm_install_mod_fmt", "Drop Mod", "Tester"), ask.FindControl<TextBlock>("TxtMessage")!.Text);
            Click(ask, "BtnCancel");
            await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().Any() ? null : shell);
            Assert.False(Directory.Exists(installed));

            Drop(shell, pkg);
            Click(await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault()), "BtnOk");
            await WaitFor(() => Toast(shell, Loc.GetF("toast_mod_installed_fmt", "Drop Mod")));
            Assert.True(Directory.Exists(installed));
        }
        finally
        {
            svc?.SaveImmediate();
            svc?.SealForReset();
            ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
            mods.Dispose();
            global::ConditioningControlPanel.Avalonia.App.ResetReleaseContent();
            foreach (var f in Directory.GetFiles(userData, "settings*")) File.Delete(f);
            foreach (var dir in new[] { "mods", "builtin_mods" })
                if (Directory.Exists(Path.Combine(userData, dir))) Directory.Delete(Path.Combine(userData, dir), recursive: true);
        }
    });

    [Fact]
    public Task FinderConfirmsOnlyTheStagedPackageAndRechecksThePanel()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Finder handoff");
        return Run(async (shell, root, _) =>
        {
            Assert.True(SandboxNet.Active);
            var userData = ConditioningControlPanel.CorePaths.UserData;
            var id = "finder-test-" + Guid.NewGuid().ToString("N");
            var installed = Path.Combine(userData, "mods", id);
            Assert.False(Directory.Exists(installed));
            var mods = new CoreModsSnapshot();
            var oldSettings = ConditioningControlPanel.CoreSettings.ServiceProvider;
            SettingsService? svc = null;
            try
            {
                svc = new SettingsService();
                ConditioningControlPanel.CoreSettings.ServiceProvider = () => svc;
                global::ConditioningControlPanel.Avalonia.App.StartMods();
                var pkg = Path.Combine(root, "drop.ccpmod");
                using (var zip = System.IO.Compression.ZipFile.Open(pkg, System.IO.Compression.ZipArchiveMode.Create))
                using (var w = new StreamWriter(zip.CreateEntry("mod.json").Open()))
                    w.Write("{\"Id\":\"" + id + "\",\"Name\":\"Drop Mod\",\"Version\":\"1.0.0\",\"Author\":\"Tester\"}");

                // Becoming unavailable while reading the manifest must not open a dialog.
                await shell.ImportFilesCoreAsync([pkg], () => false);
                Assert.Empty(shell.OwnedWindows);
                Assert.False(Directory.Exists(installed));

                bool ready = true;
                string? snapshot = null;
                Task Open() => global::ConditioningControlPanel.Avalonia.Platform.MacOpenDocuments.StageAsync(
                    pkg, () => ready && shell.IsEnabled && shell.OwnedWindows.Count == 0, (copy, eligible) =>
                    {
                        snapshot = copy;
                        Assert.NotEqual(pkg, snapshot);
                        return shell.ImportFilesCoreAsync([copy], eligible);
                    });

                var pending = Open();
                var ask = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
                ready = false;
                Click(ask, "BtnOk");
                await pending;
                Assert.NotNull(snapshot);
                Assert.False(File.Exists(snapshot));
                Assert.False(Directory.Exists(installed));

                ready = true;
                pending = Open();
                ask = await WaitFor(() => shell.OwnedWindows.OfType<MessageDialog>().SingleOrDefault());
                Assert.Equal(Loc.GetF("msg_confirm_install_mod_fmt", "Drop Mod", "Tester"), ask.FindControl<TextBlock>("TxtMessage")!.Text);
                File.WriteAllText(pkg, "changed while the dialog was open");
                Click(ask, "BtnOk");
                await pending;
                Assert.True(Directory.Exists(installed));
                Assert.False(File.Exists(snapshot));
                Assert.Equal("changed while the dialog was open", File.ReadAllText(pkg));
            }
            finally
            {
                svc?.SealForReset();
                ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
                mods.Dispose();
                global::ConditioningControlPanel.Avalonia.App.ResetReleaseContent();
                if (Directory.Exists(installed))
                {
                    Assert.Null(new DirectoryInfo(installed).LinkTarget);
                    File.Delete(Path.Combine(installed, "mod.json"));
                    Directory.Delete(installed, recursive: false);
                }
            }
        });
    }

    // WPF MainWindow.DeeperTab.cs:610-616, 662-669: a launch failure names its window, type and message.
    [Fact]
    public void DroppedMediaErrorsHaveTranslatedFormatsInEveryLanguage()
    {
        try
        {
            foreach (var language in new[] { "en", "de", "es", "fr", "it", "pt-BR", "ru", "ja", "ko", "zh-CN" })
            {
                LocalizationManager.Instance.SetLanguage(language);
                foreach (var play in new[] { true, false })
                {
                    var error = MainShellWindow.DroppedMediaError(play, new IOException("probe"));
                    Assert.Contains("IOException", error.Message); Assert.Contains("probe", error.Message);
                    Assert.DoesNotContain("media_drop_", error.Title);
                    if (language != "en")
                    { Assert.DoesNotContain("Could not open", error.Message); Assert.DoesNotContain("Open ", error.Title); }
                }
            }
        }
        finally { LocalizationManager.Instance.SetLanguage("en"); }
    }

    // ---- harness ----------------------------------------------------------------------

    private static Task Run(Func<MainShellWindow, string, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var language = LocalizationManager.Instance.CurrentLanguage;
        var notifications = global::ConditioningControlPanel.Avalonia.App.Notifications;
        global::ConditioningControlPanel.Avalonia.App.Notifications = new();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Directory.CreateTempSubdirectory("ccp-window-drop-").FullName;
        var assets = Path.Combine(root, "assets");
        var provider = ConditioningControlPanel.CorePaths.EffectiveAssetsProvider;
        ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = () => assets;
        var shell = new MainShellWindow();
        var host = shell.Named<Panel>("NotificationHost")!;
        global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(host);
        shell.Show();
        try
        {
            await body(shell, root, assets);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            ConditioningControlPanel.CorePaths.EffectiveAssetsProvider = provider;
            global::ConditioningControlPanel.Avalonia.App.Notifications = notifications;
            LocalizationManager.Instance.SetLanguage(language);
            try { Directory.Delete(root, true); } catch { }
        }
    });

    private static void Drop(MainShellWindow shell, string path, RawDragEventType type = RawDragEventType.Drop)
    {
        var file = shell.StorageProvider.TryGetFileFromPathAsync(path).GetAwaiter().GetResult()
                   ?? throw new InvalidOperationException("headless storage provider has no file for " + path);
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file));
        // A real drag always enters before it drops; Avalonia delivers the drop to the entered target.
        if (type == RawDragEventType.Drop)
            shell.DragDrop(new Point(400, 300), RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        shell.DragDrop(new Point(400, 300), type, data, DragDropEffects.Copy, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBlock? Toast(MainShellWindow shell, string text) =>
        shell.Named<Panel>("NotificationHost")!.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == text);

    private static string? ButtonText(Window dialog, string name) =>
        dialog.FindControl<Button>(name)!.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text
        ?? dialog.FindControl<Button>(name)!.Content as string;

    private static void Click(Window dialog, string name) =>
        dialog.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Pumps the UI queue until the side effect exists (the import runs on the pool).</summary>
    private static async Task<T> WaitFor<T>(Func<T?> probe) where T : class
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            if (probe() is { } hit) return hit;
            await Task.Yield();
        }
        throw new TimeoutException("side effect never appeared");
    }
}
