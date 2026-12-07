using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;
using IOPath = System.IO.Path;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorPreviewResetTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object? Field(DeeperEditorWindow w, string n) => typeof(DeeperEditorWindow).GetField(n, Private)!.GetValue(w);
    private static object? Call(DeeperEditorWindow w, string n, params object?[] a)
    {
        var r = typeof(DeeperEditorWindow).GetMethod(n, Private)!.Invoke(w, a);
        Dispatcher.UIThread.RunJobs();
        return r;
    }
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private sealed class FakeLocalAudio : IDeeperLocalAudio
    {
        public bool Playing, Disposed, ThrowOnDispose;
        public int Volume { get; set; }
        public double DurationSeconds { get; set; } = 95;
        public double? PlaybackDurationSeconds { get; set; } = 95;
        public double PositionSeconds { get; set; }
        public void Play() => Playing = true;
        public void Pause() => Playing = false;
        public event Action? Ended { add { } remove { } }
        public event Action? Failed { add { } remove { } }
        public void Dispose()
        {
            Playing = false;
            Disposed = true;
            if (ThrowOnDispose) throw new InvalidOperationException("dispose failed");
        }
    }

    [Fact]
    public Task TeardownPreviewResetsDurationPlayheadAndDisposesLocalMedia() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-teardown-").FullName;
        var path = IOPath.Combine(dir, "clip.mp3");
        File.WriteAllBytes(path, new byte[16]);
        var originalOpen = DeeperLocalAudio.Open;
        var originalDecoder = AudioWaveformCache.Decoder;
        var fake = new FakeLocalAudio { DurationSeconds = 95, PlaybackDurationSeconds = 95 };
        DeeperLocalAudio.Open = p => Task.FromResult<IDeeperLocalAudio?>(p == path ? fake : null);
        AudioWaveformCache.Decoder = _ => new AudioWaveformResult { Peaks = new[] { 0.4f, 0.8f }, DurationSeconds = 95 };
        var editor = new DeeperEditorWindow(new Enhancement { MediaType = MediaTypes.Audio, MediaSource = path }, null);
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            await editor._waveformLoad!.WaitAsync(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 20 && Field(editor, "_localAudio") is null; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Same(fake, Field(editor, "_localAudio"));

            editor.UpdateLayout();
            Click(editor.BtnPlayPause);
            Call(editor, "SeekToFraction", 0.5);
            Assert.True(fake.Playing);
            Assert.Equal(95d, (double)Field(editor, "_totalSeconds")!, 6);
            Assert.Equal(47.5d, (double)Field(editor, "_currentSeconds")!, 6);
            Assert.Equal("1:35.0", editor.TxtTotalTime.Text);
            Assert.Equal("0:47.5", editor.TxtCurrentTime.Text);
            Assert.True(editor.PlayheadLine.StartPoint.X > 0);
            Assert.NotNull(Field(editor, "_waveformPeaks"));

            Call(editor, "TeardownPreview");

            Assert.True(fake.Disposed);
            Assert.False(fake.Playing);
            Assert.Null(Field(editor, "_localAudio"));
            Assert.False((bool)Field(editor, "_isPlaying")!);
            Assert.Equal(IconKind.Play, editor.PlayPauseGlyph.Kind);
            Assert.Null(Field(editor, "_waveformPeaks"));
            Assert.False((bool)Field(editor, "_hasWaveformDuration")!);
            Assert.Null(editor.WaveformPath.Data);
            Assert.Equal(0d, (double)Field(editor, "_totalSeconds")!, 6);
            Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
            Assert.Equal("0:00.0", editor.TxtTotalTime.Text);
            Assert.Equal("0:00.0", editor.TxtCurrentTime.Text);
            Assert.Equal(0d, editor.PlayheadLine.StartPoint.X, 6);
        }
        finally
        {
            editor.ForceClose();
            DeeperLocalAudio.Open = originalOpen;
            AudioWaveformCache.Decoder = originalDecoder;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task ClearingLinkedMediaResetsDurationPlayheadAndDisposesLocalVideo() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-clear-").FullName;
        var path = IOPath.Combine(dir, "clip.mkv");
        File.WriteAllBytes(path, new byte[16]);
        var originalOpenVideo = DeeperLocalAudio.OpenVideo;
        var fake = new FakeLocalAudio { DurationSeconds = 95, PlaybackDurationSeconds = 95 };
        DeeperLocalAudio.OpenVideo = (p, _) => Task.FromResult<IDeeperLocalAudio?>(p == path ? fake : null);
        var model = new Enhancement { MediaType = MediaTypes.Video, MediaSource = path };
        var editor = new DeeperEditorWindow(model, null);
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            for (var i = 0; i < 20 && Field(editor, "_localAudio") is null; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Same(fake, Field(editor, "_localAudio"));

            Click(editor.BtnPlayPause);
            Call(editor, "SeekToFraction", 0.5);
            Assert.Equal(95d, (double)Field(editor, "_totalSeconds")!, 6);
            Assert.Equal(47.5d, (double)Field(editor, "_currentSeconds")!, 6);

            Click(editor.FindControl<Button>("BtnLinkedMediaClear")!);
            var dialog = Assert.Single(editor.OwnedWindows.OfType<MessageDialog>());
            dialog.Close(true);
            for (var i = 0; i < 20 && model.MediaSource != ""; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }

            Assert.Equal("", model.MediaSource);
            Assert.True(fake.Disposed);
            Assert.Null(Field(editor, "_localAudio"));
            Assert.False(editor.LocalVideoImage.IsVisible);
            Assert.Null(editor.LocalVideoImage.Source);
            Assert.True(editor.PreviewPlaceholder.IsVisible);
            Assert.Equal(0d, (double)Field(editor, "_totalSeconds")!, 6);
            Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
            Assert.Equal("0:00.0", editor.TxtTotalTime.Text);
            Assert.Equal("0:00.0", editor.TxtCurrentTime.Text);
        }
        finally
        {
            editor.ForceClose();
            DeeperLocalAudio.OpenVideo = originalOpenVideo;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task TeardownPreviewResetsDurationEvenWhenLocalMediaDisposeThrows() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-throw-").FullName;
        var path = IOPath.Combine(dir, "clip.mkv");
        File.WriteAllBytes(path, new byte[16]);
        var originalOpenVideo = DeeperLocalAudio.OpenVideo;
        var fake = new FakeLocalAudio { DurationSeconds = 60, PlaybackDurationSeconds = 60, ThrowOnDispose = true };
        DeeperLocalAudio.OpenVideo = (p, _) => Task.FromResult<IDeeperLocalAudio?>(p == path ? fake : null);
        var editor = new DeeperEditorWindow(new Enhancement { MediaType = MediaTypes.Video, MediaSource = path }, null);
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            for (var i = 0; i < 20 && Field(editor, "_localAudio") is null; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Call(editor, "SeekToFraction", 0.25);

            Call(editor, "TeardownPreview");

            Assert.True(fake.Disposed);
            Assert.Null(Field(editor, "_localAudio"));
            Assert.Equal(0d, (double)Field(editor, "_totalSeconds")!, 6);
            Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
            Assert.Equal("0:00.0", editor.TxtTotalTime.Text);
            Assert.Equal("0:00.0", editor.TxtCurrentTime.Text);
        }
        finally
        {
            editor.ForceClose();
            DeeperLocalAudio.OpenVideo = originalOpenVideo;
            Directory.Delete(dir, true);
        }
    });
}
