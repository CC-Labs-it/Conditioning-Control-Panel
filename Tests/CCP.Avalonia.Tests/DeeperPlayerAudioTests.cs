using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

public sealed class DeeperPlayerAudioTests
{
    // The player waits for the waveform decode before Play (WPF EnhancementPlayerWindow.xaml.cs:640); a decode that
    // fails at once keeps these opens synchronous.
    internal static Task<ConditioningControlPanel.Services.Deeper.AudioWaveformResult> NoPeaks(string path) =>
        Task.FromException<ConditioningControlPanel.Services.Deeper.AudioWaveformResult>(new FileNotFoundException("no peaks in this test", path));

    private sealed class Audio : IDeeperLocalAudio
    {
        public double DurationSeconds { get; set; } = 95;
        public double? PlaybackDurationSeconds => null;
        public double PositionSeconds { get; set; }
        public int Volume { get; set; }
        public bool Playing, Disposed;
        public event Action? Ended;
        public bool StartSucceeds = true;
        public void Play() { if (!StartSucceeds) throw new InvalidOperationException("Audio transport could not start"); Playing = true; }
        public event Action? Failed;
        public void Error() => Failed?.Invoke();
        public void Pause() => Playing = false;
        public void Dispose() { Disposed = true; Playing = false; }
        public void End() { PositionSeconds = 0; Playing = false; Ended?.Invoke(); }
    }

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static void Invoke(object obj, string name, params object?[] args) =>
        obj.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(obj, args);
    private static void Click(EnhancementPlayerWindow window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task PausedAudioEscapeRequiresHoldAndPanicStillPauses() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var strict = CoreSettings.Current.StrictLockEnabled;
        CoreSettings.Current.StrictLockEnabled = false;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var now = DateTimeOffset.UtcNow;
        var win = new EnhancementPlayerWindow(null, null) { LoadWaveformPeaks = NoPeaks, InputNow = () => now };
        try
        {
            win.Show();
            win.OpenLocalMediaFile("escape.mp3");
            Assert.True(audio.Playing);
            Click(win, "BtnPlayPause");
            Assert.False(audio.Playing);
            win.PlayerKey(Key.Escape);
            Invoke(win, "EscapeUp");
            Assert.True(win.IsVisible);
            Assert.False(audio.Disposed);
            win.PlayerKey(Key.Escape);
            now = now.AddSeconds(2);
            win.PlayerKey(Key.Escape, repeat: true);
            now = now.AddSeconds(1.1);
            win.TickPlayerInput();
            Assert.True(audio.Disposed);
            Assert.Equal(Loc.Get("deeper_player_status_escape_stopped"), win.FindControl<TextBlock>("TxtStatus")!.Text);
            var resumed = new Audio();
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(resumed);
            win.OpenLocalMediaFile("panic.mp3");
            Assert.True(resumed.Playing);
            win.LoadEnhancementFromMemory(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*", Regions = { new Region { Id = "test", End = 200 } } }, "test");
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.True(EnhancementPlayerWindow.IsAnyEnhancementRunning);
            Click(win, "BtnPlayPause");
            var audioField = typeof(EnhancementPlayerWindow).GetField("_localAudio", BindingFlags.Instance | BindingFlags.NonPublic)!;
            audioField.SetValue(win, null);
            try
            {
                win.PlayerKey(Key.Escape);
                Invoke(win, "EscapeUp");
                Assert.True(win.IsVisible);
            }
            finally { audioField.SetValue(win, resumed); }
            Click(win, "BtnPlayPause");
            Assert.True(resumed.Playing);
            PanicSurfaces.All.Single(s => s.Id == "deeper-player").Stop(null);
            Assert.False(EnhancementPlayerWindow.IsAnyEnhancementRunning);
            Assert.False(resumed.Playing);
            win.PlayerKey(Key.Escape);
            Invoke(win, "EscapeUp");
            Assert.True(win.IsVisible);
            CoreSettings.Current.StrictLockEnabled = true;
            win.PlayerKey(Key.Escape);
            now = now.AddSeconds(2);
            win.PlayerKey(Key.Escape, repeat: true);
            now = now.AddSeconds(1.1);
            win.TickPlayerInput();
            Invoke(win, "EscapeUp");
            Assert.True(win.IsVisible);
            Assert.False(resumed.Disposed);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; CoreSettings.Current.StrictLockEnabled = strict; }
        return Task.CompletedTask;
    });

    // Audit d10 item 1. WPF HandlePlayerEnded (EnhancementPlayerWindow.xaml.cs:1223) unbinds the engine and the
    // WaveOut is stopped, so IsSessionActive (:2979) is false: an Esc down starts no hold bar and a tap closes the
    // window (:2965-2973). The clip itself stays held at its end (WindowDropTests); a seek does not wake the session,
    // a Play does, and strict input still keeps the window.
    [Fact]
    public Task EscTapClosesThePlayerOnceTheClipHasEnded() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var strict = CoreSettings.Current.StrictLockEnabled;
        CoreSettings.Current.StrictLockEnabled = false;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var win = new EnhancementPlayerWindow(null, null) { LoadWaveformPeaks = NoPeaks };
        try
        {
            win.Show();
            win.OpenLocalMediaFile("ended.mp3");
            Assert.True(audio.Playing);
            audio.End();
            Dispatcher.UIThread.RunJobs();
            Assert.False(audio.Disposed);
            Assert.Equal(Loc.Get("deeper_player_status_ended"), win.FindControl<TextBlock>("TxtStatus")!.Text);
            win.PlayerKey(Key.Right); // a seek after the end leaves WPF's WaveOut stopped
            Assert.False(audio.Disposed);
            win.PlayerKey(Key.Escape);
            Assert.False(win.FindControl<StackPanel>("HoldEscHint")!.IsVisible);
            CoreSettings.Current.StrictLockEnabled = true;
            Invoke(win, "EscapeUp");
            Assert.True(win.IsVisible);
            CoreSettings.Current.StrictLockEnabled = false;
            Click(win, "BtnPlayPause"); // a replay is a session again: a tap must not close it
            Assert.True(audio.Playing);
            win.PlayerKey(Key.Escape);
            Assert.True(win.FindControl<StackPanel>("HoldEscHint")!.IsVisible);
            Invoke(win, "EscapeUp");
            Assert.True(win.IsVisible);
            audio.End();
            Dispatcher.UIThread.RunJobs();
            win.PlayerKey(Key.Escape);
            Invoke(win, "EscapeUp");
            Assert.False(win.IsVisible);
            Assert.True(audio.Disposed);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; CoreSettings.Current.StrictLockEnabled = strict; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task KeyboardSeekUpdatesAudioAndPanicKeepsItPaused() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var win = new EnhancementPlayerWindow(null, null) { LoadWaveformPeaks = NoPeaks };
        try
        {
            win.Show();
            win.OpenLocalMediaFile("seek.mp3");
            Dispatcher.UIThread.RunJobs();
            audio.PositionSeconds = 20;
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            win.PlayerKey(Key.Right);
            Assert.Equal(25, audio.PositionSeconds);
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.Equal("0:25", win.FindControl<TextBlock>("TxtCurrent")!.Text);
            win.PlayerKey(Key.Left, shift: true);
            Assert.Equal(0, audio.PositionSeconds);
            win.PlayerKey(Key.Right, shift: true);
            Assert.Equal(30, audio.PositionSeconds);
            PanicSurfaces.All.Single(s => s.Id == "deeper-player").Stop(null);
            Assert.False(audio.Playing);
            win.PlayerKey(Key.Right);
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.False(audio.Playing);
            Assert.Equal(35, audio.PositionSeconds);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AudioUnloadsFailedOrPendingVideo(bool navigated) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var win = new EnhancementPlayerWindow(null, null);
        win.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        try
        {
            win.Show();
            var web = win.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("VideoBrowser")!;
            var pending = new TaskCompletionSource<string?>();
            web.ScriptInvoker = _ => navigated ? Task.FromException<string?>(new InvalidOperationException()) : pending.Task;
            win.OpenLocalMediaFile(Path.Combine(Path.GetTempPath(), "pending.mp4"));
            if (navigated) Assert.Null(await web.InvokeScriptAsync("throw new Error()"));
            else Invoke(win, "PollVideoTimeAsync");
            typeof(EnhancementPlayerWindow).GetField("_videoNavigated", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(win, navigated);
            var previousPage = web.Source;
            win.OpenLocalMediaFile("audio.mp3");
            Assert.NotEqual(previousPage, web.Source);
            Assert.Equal(new Uri("about:blank"), web.Source);
            Assert.True(web.NavigationRequests > 0);
            Assert.False(web.AllowNavigation!(new Uri("https://hypnotube.com/video/late")));
            Assert.True(web.AllowNavigation(new Uri("about:blank")));
            Assert.True(audio.Playing);
            Click(win, "BtnPlayPause");
            pending.SetResult("40|500|1");
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(IconKind.Play, win.FindControl<ConditioningControlPanel.Avalonia.Controls.IconGlyph>("TxtPlayPauseGlyph")!.Kind);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AudioStartRejectionOrLaterErrorResetsAndDisposes(bool laterError) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var audio = new Audio { StartSucceeds = laterError };
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var win = new EnhancementPlayerWindow(null, null);
        win.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        try
        {
            win.Show();
            win.OpenLocalMediaFile("error.mp3");
            if (laterError) { Assert.True(audio.Playing); audio.Error(); }
            Dispatcher.UIThread.RunJobs();
            Assert.True(audio.Disposed);
            Assert.False(audio.Playing);
            Assert.Equal(Loc.Get("deeper_player_status_audio_failed"), win.FindControl<TextBlock>("TxtStatus")!.Text);
            // WPF keeps the previous total when playback fails (player.xaml.cs:648-652).
            Assert.Equal(laterError ? "1:35" : "0:00", win.FindControl<TextBlock>("TxtTotal")!.Text);
            Assert.Equal(IconKind.Play, win.FindControl<ConditioningControlPanel.Avalonia.Controls.IconGlyph>("TxtPlayPauseGlyph")!.Kind);
            var replacement = new Audio();
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(replacement);
            win.OpenLocalMediaFile("replacement.mp3");
            audio.Error();
            Dispatcher.UIThread.RunJobs();
            Assert.True(replacement.Playing);
            Click(win, "BtnPlayPause");
            replacement.StartSucceeds = false;
            Click(win, "BtnPlayPause");
            Assert.True(replacement.Disposed);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LocalPickerPathAutoplaysPausesSeeksStopsReplaysAndPanics() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-player-audio-").FullName;
        var path = Path.Combine(dir, "clip.mp3");
        File.WriteAllBytes(path, new byte[16]);
        var open = DeeperLocalAudio.Open;
        var volume = CoreSettings.Current.DeeperPlayerVolume;
        CoreSettings.Current.DeeperPlayerVolume = 37;
        var first = new Audio();
        var replay = new Audio();
        var endedReplay = new Audio();
        var count = 0;
        DeeperLocalAudio.Open = p => Task.FromResult<IDeeperLocalAudio?>(p == path ? (++count == 1 ? first : count == 2 ? replay : endedReplay) : null);
        var win = new EnhancementPlayerWindow(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*", Regions = { new Region { End = 200 } } }, "test");
        win.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        try
        {
            win.Show();
            win.OpenLocalMediaFile(path); // real picker/association entry, not a test-only state assignment
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.Playing);
            Assert.Equal(Loc.Get("deeper_player_pill_live"), win.FindControl<TextBlock>("StatusPillText")!.Text);
            Assert.Equal(37, first.Volume);
            Assert.Equal("1:35", win.FindControl<TextBlock>("TxtTotal")!.Text);
            Click(win, "BtnPlayPause");
            Assert.False(first.Playing);
            Click(win, "BtnPlayPause");
            Assert.True(first.Playing);
            first.PositionSeconds = 30;
            first.DurationSeconds = 100;
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.Equal("0:30", win.FindControl<TextBlock>("TxtCurrent")!.Text);
            Assert.Equal("1:40", win.FindControl<TextBlock>("TxtTotal")!.Text);
            win.UpdateLayout();
            var waveform = win.FindControl<Canvas>("WaveformCanvas")!;
            // WPF EnhancementPlayerWindow.xaml:474-475: the canvas has no Background, so with no waveform
            // drawn a press on the empty pane hits nothing and the clip stays where it was.
            var empty = waveform.TranslatePoint(new Point(waveform.Bounds.Width * 0.5, 20), win)!.Value;
            win.MouseDown(empty, global::Avalonia.Input.MouseButton.Left);
            win.MouseUp(empty, global::Avalonia.Input.MouseButton.Left);
            Assert.Equal(30, first.PositionSeconds, 3);
            // Drawn full-height bars (WPF RenderWaveform, one 1.2 px stroke a column) take the press and seek.
            typeof(EnhancementPlayerWindow).GetField("_peaks", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(win, Enumerable.Repeat(1f, 4000).ToArray());
            Invoke(win, "RenderWaveform");
            win.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var midY = waveform.Bounds.Height / 2;
            var halfway = waveform.TranslatePoint(new Point(waveform.Bounds.Width * 0.5, midY), win)!.Value;
            win.MouseDown(halfway, global::Avalonia.Input.MouseButton.Left);
            win.MouseUp(halfway, global::Avalonia.Input.MouseButton.Left);
            Assert.Equal(50, first.PositionSeconds, 3);
            var point = waveform.TranslatePoint(new Point(waveform.Bounds.Width * 0.25, midY), win)!.Value;
            win.MouseDown(point, global::Avalonia.Input.MouseButton.Left);
            win.MouseUp(point, global::Avalonia.Input.MouseButton.Left);
            Assert.Equal(25, first.PositionSeconds, 3);
            var miniWidth = win.FindControl<Canvas>("MiniTimelineCanvas")!.Bounds.Width;
            Assert.True(miniWidth > 0);
            Invoke(win, "SeekToMiniPosition", miniWidth * 0.375);
            Assert.Equal(75, first.PositionSeconds, 3);
            Invoke(win, "SeekToMiniPosition", miniWidth * 0.75);
            Assert.Equal(100, first.PositionSeconds, 3);
            win.FindControl<Slider>("SliderVolume")!.Value = 23;
            Assert.Equal(23, first.Volume);
            Assert.Equal(23, CoreSettings.Current.DeeperPlayerVolume);
            Click(win, "BtnStop");
            Assert.True(first.Disposed);
            Assert.Equal("0:00", win.FindControl<TextBlock>("TxtCurrent")!.Text);
            Click(win, "BtnPlayPause");
            Dispatcher.UIThread.RunJobs();
            Assert.True(replay.Playing);
            Assert.Equal(2, count); // sticky path opens a fresh transport after Stop
            replay.PositionSeconds = 41;
            PanicSurfaces.All.Single(s => s.Id == "deeper-player").Stop(null);
            Assert.False(replay.Disposed);
            Assert.False(replay.Playing);
            Assert.Equal(41, replay.PositionSeconds);
            Click(win, "BtnPlayPause");
            Assert.True(replay.Playing);
            Click(win, "BtnStop");
            Assert.True(replay.Disposed);
            Click(win, "BtnPlayPause");
            Dispatcher.UIThread.RunJobs();
            Assert.True(endedReplay.Playing);
            endedReplay.End();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(IconKind.Play, win.FindControl<ConditioningControlPanel.Avalonia.Controls.IconGlyph>("TxtPlayPauseGlyph")!.Kind);
            // WPF HandlePlayerEnded (player.xaml.cs:1223-1228) keeps the reader at its end: the read-out and the
            // playhead stay at the end across ticks, the clip stays loaded, and Play replays it from the start.
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.Equal("1:35", win.FindControl<TextBlock>("TxtCurrent")!.Text);
            Assert.Equal(1.0, (double)typeof(EnhancementPlayerWindow).GetMethod("Fraction", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(win, null)!, 3);
            Assert.Equal(Loc.Get("deeper_player_status_ended"), win.FindControl<TextBlock>("TxtStatus")!.Text);
            Assert.False(endedReplay.Disposed);
            if (Directory.Exists("C:/Projects"))
            {
                Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
                HeadlessRendering.RenderLiveTree(win);
                using var frame = win.CaptureRenderedFrame();
                frame?.Save("C:/Projects/ccp-p9-proof/y24/01-player-audio-held-at-end.png");
            }
            Click(win, "BtnPlayPause");
            Dispatcher.UIThread.RunJobs();
            Assert.True(endedReplay.Playing);
            Assert.Equal(3, count);
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty);
            Assert.Equal("0:00", win.FindControl<TextBlock>("TxtCurrent")!.Text);
        }
        finally
        {
            win.Close();
            DeeperLocalAudio.Open = open;
            CoreSettings.Current.DeeperPlayerVolume = volume;
            Directory.Delete(dir, true);
        }
        Assert.True(replay.Disposed);
        Assert.True(endedReplay.Disposed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AReplacementOwnsTheClipAndAnUnavailableBackendNeverClaimsPlayback() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var first = new TaskCompletionSource<IDeeperLocalAudio?>();
        var second = new TaskCompletionSource<IDeeperLocalAudio?>();
        DeeperLocalAudio.Open = p => p == "first.mp3" ? first.Task : p == "second.mp3" ? second.Task : Task.FromResult<IDeeperLocalAudio?>(null);
        var win = new EnhancementPlayerWindow(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*" }, "test");
        win.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        win.Show();
        try
        {
            win.OpenLocalMediaFile("first.mp3");
            win.OpenLocalMediaFile("second.mp3");
            var current = new Audio();
            second.SetResult(current);
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.True(current.Playing);
            Assert.Equal(Loc.Get("deeper_player_pill_live"), win.FindControl<TextBlock>("StatusPillText")!.Text);
            var stale = new Audio();
            first.SetResult(stale);
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.True(stale.Disposed);
            Assert.False(stale.Playing);
            Assert.True(current.Playing);
            win.OpenLocalMediaFile("unavailable.mp3");
            Dispatcher.UIThread.RunJobs();
            Invoke(win, "UiTimer_Tick", null, EventArgs.Empty); // WPF refreshes the pill on its 100 ms tick.
            Assert.True(current.Disposed);
            // WPF leaves the previous total in place if the replacement cannot open.
            Assert.Equal("1:35", win.FindControl<TextBlock>("TxtTotal")!.Text);
            Assert.Equal(IconKind.Play, win.FindControl<ConditioningControlPanel.Avalonia.Controls.IconGlyph>("TxtPlayPauseGlyph")!.Kind);
            Assert.Equal(Loc.Get("deeper_player_pill_loaded"), win.FindControl<TextBlock>("StatusPillText")!.Text);
            var videoSwap = new Audio();
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(videoSwap);
            win.OpenLocalMediaFile("swap.mp3");
            Assert.True(videoSwap.Playing);
            win.OpenLocalMediaFile(Path.Combine(Path.GetTempPath(), "swap.mp4"));
            Assert.True(videoSwap.Disposed);
            Assert.False(videoSwap.Playing);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
    });

    [Theory]
    [InlineData("stop")]
    [InlineData("panic")]
    [InlineData("close")]
    public Task AParseCompletingAfterStopPanicOrCloseNeverStartsSound(string action) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var pending = new TaskCompletionSource<IDeeperLocalAudio?>();
        DeeperLocalAudio.Open = _ => pending.Task;
        var win = new EnhancementPlayerWindow(null, null);
        win.LoadWaveformPeaks = DeeperPlayerAudioTests.NoPeaks;
        win.Show();
        try
        {
            win.OpenLocalMediaFile("pending.mp3");
            if (action == "stop") Click(win, "BtnStop");
            else if (action == "panic") PanicSurfaces.All.Single(s => s.Id == "deeper-player").Stop(null);
            else win.Close();
            var late = new Audio();
            pending.SetResult(late);
            await Task.Yield();
            Dispatcher.UIThread.RunJobs();
            Assert.True(late.Disposed);
            Assert.False(late.Playing);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
    });
    // WPF EnhancementPlayerWindow.xaml.cs:2934-2960: a held Esc runs its own 50 ms timer (progress bar and the 3 s stop)
    // that starts with the press and ends with the release; the player's 100 ms tick is not what drives it.
    [Fact]
    public Task HeldEscapeRunsOnItsOwnFiftyMillisecondBeat() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var strict = CoreSettings.Current.StrictLockEnabled;
        CoreSettings.Current.StrictLockEnabled = false;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var now = DateTimeOffset.UtcNow;
        var win = new EnhancementPlayerWindow(null, null) { LoadWaveformPeaks = NoPeaks, InputNow = () => now };
        var step = typeof(ConditioningControlPanel.Avalonia.Helpers.BeatLoop).GetMethod("Step", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            win.Show();
            win.OpenLocalMediaFile("hold.mp3");
            Assert.Null(win.EscHoldBeat);
            win.PlayerKey(Key.Escape);
            Assert.NotNull(win.EscHoldBeat);
            Assert.True(win.EscHoldBeat!.IsRunning);
            Assert.Equal(TimeSpan.FromMilliseconds(50), win.EscHoldBeat.Interval);
            Invoke(win, "EscapeUp");
            Assert.False(win.EscHoldBeat.IsRunning);
            win.PlayerKey(Key.Escape);
            now = now.AddSeconds(1.2);
            win.PlayerKey(Key.Escape, repeat: true);
            step.Invoke(win.EscHoldBeat, null);
            Assert.Equal(0.4, win.FindControl<ProgressBar>("HoldEscProgress")!.Value, 2);
            now = now.AddSeconds(1.0);
            win.PlayerKey(Key.Escape, repeat: true);
            now = now.AddSeconds(0.9);
            step.Invoke(win.EscHoldBeat, null);
            Assert.True(audio.Disposed);
            Assert.False(win.EscHoldBeat.IsRunning);
            Assert.Equal(Loc.Get("deeper_player_status_escape_stopped"), win.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; CoreSettings.Current.StrictLockEnabled = strict; }
        return Task.CompletedTask;
    });

    // WPF EnhancementPlayerWindow.Mission3.cs:707: an audio enhancement's mini-timeline ignores a press until the
    // clip's length is known; once the clip is open the same press seeks.
    [Fact]
    public Task MiniTimelineIgnoresAPressBeforeTheAudioLengthIsKnown() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var open = DeeperLocalAudio.Open;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var win = new EnhancementPlayerWindow(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*", Regions = { new Region { Id = "a", Start = 10, End = 80 } } }, "test")
            { LoadWaveformPeaks = NoPeaks };
        var current = typeof(EnhancementPlayerWindow).GetField("_currentSec", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            win.Show();
            win.UpdateLayout();
            var mini = win.FindControl<Canvas>("MiniTimelineCanvas")!;
            Assert.True(mini.Bounds.Width > 0);
            var half = mini.TranslatePoint(new Point(mini.Bounds.Width * 0.5, 4), win)!.Value;
            win.MouseDown(half, MouseButton.Left);
            win.MouseUp(half, MouseButton.Left);
            Assert.Equal(0.0, (double)current.GetValue(win)!);
            Invoke(win, "LoadAudio", "clip.mp3", false); // the clip alone, so the loaded enhancement stays
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            half = mini.TranslatePoint(new Point(mini.Bounds.Width * 0.5, 4), win)!.Value;
            win.MouseDown(half, MouseButton.Left);
            win.MouseUp(half, MouseButton.Left);
            Assert.True(audio.PositionSeconds > 0);
        }
        finally { win.Close(); DeeperLocalAudio.Open = open; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AudioEndPublishesTheLoadedPath() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("deeper-finished-").FullName;
        var media = Path.Combine(dir, "audio.mp3");
        var path = Path.Combine(dir, "audio.ccpenh.json");
        File.WriteAllBytes(media, new byte[16]);
        var enh = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = media };
        enh.Metadata.Name = "Audio";
        File.WriteAllText(path, EnhancementSerializer.Save(enh));
        var oldOpen = DeeperLocalAudio.Open;
        var audio = new Audio();
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        var player = new EnhancementPlayerWindow(null, null) { LoadWaveformPeaks = NoPeaks };
        string? finished = null;
        void OnFinished(string? p) => finished = p;
        EnhancementPlayerWindow.PlaybackFinished += OnFinished;
        try
        {
            player.Show();
            player.OpenLocalMediaFile(media);
            Assert.Equal(path, player.LoadedFilePath);
            Assert.True(audio.Playing);
            audio.End();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(path, finished);
        }
        finally
        {
            EnhancementPlayerWindow.PlaybackFinished -= OnFinished;
            player.Close();
            DeeperLocalAudio.Open = oldOpen;
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

}
