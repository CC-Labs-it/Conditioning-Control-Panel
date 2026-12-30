using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.LocalLlm;
using ConditioningControlPanel.Services;
using Serilog;
using Words = System.Collections.Generic.IReadOnlyList<ConditioningControlPanel.Avalonia.Platform.ScreenOcrService.Word>;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>What the local AI stress test puts on the screen: the user's own videos and pictures in the app's own players and
/// overlays. It holds them up at runtime only and writes no setting, so a kill halfway leaves nothing to restore.</summary>
internal sealed class LocalStressLoad : ILocalStressLoad
{
    internal const int MostVideos = 3;
    private const int ReadEveryMs = 1000;   // the setting allows no less than 2000
    // Not higher: the page with its Cancel button must stay visible through it, and the cost is the same at any opacity.
    private const double VideoOpacity = 0.8, SpiralOpacity = 0.4, TintOpacity = 0.25;

    private static volatile LocalStressLoad? _current;

    private readonly IReadOnlyList<string> _library;
    private readonly Func<CancellationToken, Task<Words>>? _read;
    private readonly Func<Window?> _host;

    private readonly object _players = new();   // a pause from another thread must not meet a player that is being disposed
    private readonly List<InlineLoopVideo> _videos = [];
    private readonly Stack<Action> _down = new();   // UI thread: how to undo what is up, newest last
    private volatile CancellationTokenSource? _up;
    private volatile ScreenOcrService? _reader;
    private volatile SoftwareRender.FrameMeter? _meter;
    private IReadOnlyList<LocalStressFrames> _before = [];

    internal TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <param name="library">Videos, the ones to use first in front. More than needed, for when one does not play.</param>
    /// <param name="read">One reading of the screen. Null: this PC or account has none.</param>
    internal LocalStressLoad(IReadOnlyList<string> library, bool pictures, Func<CancellationToken, Task<Words>>? read, Func<Window?> host)
    {
        (_library, _read, _host) = (library, read, host);
        Parts = new(Math.Min(library.Count, MostVideos), pictures, read != null);
        Steps = (Parts.Videos, read != null) switch
        {
            (0, true) => ["effects", "all"],
            (0, false) => ["effects"],
            (1, true) => ["video", "effects", "all"],
            (1, false) => ["video", "effects"],
            (_, true) => ["video", "effects", "videos", "all"],
            (_, false) => ["video", "effects", "videos"],
        };
    }

    /// <summary>Looks through the user's library, off the UI thread.</summary>
    internal static Task<LocalStressLoad> PrepareAsync() => Task.Run(() =>
    {
        // The largest files are the heaviest to decode, and a second test uses the same ones.
        var videos = MandatoryVideoScheduler.LocalLibrary().Where(File.Exists).OrderByDescending(f => new FileInfo(f).Length).Take(MostVideos * 2).ToList();
        var read = WindowsOcrSource.Available ? WindowsOcrSource.Scan : ScreenOcrService.Linux.Value;
        return new LocalStressLoad(videos, FlashOverlay.FlashFiles(CoreSettings.Current).Count > 0, read,
            () => MainShellWindow.Current);
    });

    /// <summary>Something else has the screen, or would take the panic key away from the test.</summary>
    internal static bool Busy() => CoreEngine.IsRunning || CoreSession.IsSessionRunning || CoreEngine.Video?.IsPlaying == true
        || MainShellWindow.LockdownActive || MainShellWindow.LeashHoldLeashed || LockCardWindow.IsAnyOpen() || ChaosRunHost.IsActive
        || PanicSurfaces.AnyOwnsTheScreen() || GazeFocus.Instance.IsActive || PanicWatchdog.PanicPending;

    /// <summary>For the whole test, also between two steps, and in every window of the app: a lock card or the Ctrl+K palette may have the keyboard.</summary>
    internal static IDisposable EscapeEnds(Action cancel) => InputElement.KeyDownEvent.AddClassHandler<TopLevel>(
        (_, e) => { if (e.Key == Key.Escape) { cancel(); StopCurrent(); } }, RoutingStrategies.Tunnel, handledEventsToo: true);

    /// <summary>Escape always works in the app's own windows, also with the panic key switched off.</summary>
    internal static string StopKey => LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKeyEnabled ? CoreSettings.Current.PanicKey : "Escape");

    /// <summary>For the panic key's hold on the desktop: it lasts while something is up.</summary>
    internal static bool IsUp => _current?._up != null;

    /// <summary>Panic. The test itself is cancelled before this, so no next step follows.</summary>
    internal static void StopCurrent() => _current?.Stop();

    public LocalStressParts Parts { get; }
    public IReadOnlyList<string> Steps { get; }

    public LocalStressFrames Frames => Worst(_before, Count());

    internal static LocalStressFrames Worst(IReadOnlyList<LocalStressFrames> before, IReadOnlyList<LocalStressFrames> now) =>
        before.Zip(now, (b, n) => new LocalStressFrames(Math.Max(0, n.Drawn - b.Drawn), Math.Max(0, n.Dropped - b.Dropped))).MaxBy(f => f.DroppedShare) ?? new(0, 0);

    /// <summary>The render loop, then each video.</summary>
    private IReadOnlyList<LocalStressFrames> Count()
    {
        var meter = _meter;
        lock (_players) return [new(meter?.Drawn ?? 0, meter?.Dropped ?? 0), .. _videos.Select(v => new LocalStressFrames(v.FrameCount, v.DroppedFrames))];
    }

    public async Task StartAsync(string step, CancellationToken stop)
    {
        var up = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _up = up;
        _current = this;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Begin()
        {
            try { await BringUpAsync(step, up); started.TrySetResult(); }
            catch (OperationCanceledException) { started.TrySetCanceled(); }
            catch (Exception ex) { started.TrySetException(ex); }
        }
        // StartEffect asks a Wayland desktop for the panic key first, which can take a while.
        Dispatcher.UIThread.Post(() => { try { MainShellWindow.StartEffect(Begin); } catch (Exception ex) { started.TrySetException(ex); } });
        await started.Task.WaitAsync(up.Token).ConfigureAwait(false);
        _before = Count();
    }

    public void Stop()
    {
        var up = _up;
        Guard(() => up?.Cancel());   // first: a start that is under way puts nothing more up
        Guard(() => _reader?.Stop());
        // The decoders stop here, so that a UI thread that hangs under the load gets air.
        Guard(() => { lock (_players) foreach (var video in _videos) video.Pause(); });
        void Down()
        {
            if (up != null) Guard(() => FlashOverlay.StopOwned(up));
            while (_down.TryPop(out var undo)) Guard(undo);
            if (ReferenceEquals(_up, up)) _up = null;
        }
        if (Dispatcher.UIThread.CheckAccess()) Down(); else Dispatcher.UIThread.Post(Down, DispatcherPriority.Send);
    }

    private static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Warning(ex, "Local AI stress test: part of the load did not stop cleanly"); }
    }

    // UI thread. The token is checked after every wait, so whatever goes up does so before the take-down that a stop queues.
    private async Task BringUpAsync(string step, CancellationTokenSource up)
    {
        var token = up.Token;
        token.ThrowIfCancellationRequested();
        if (Busy()) throw new OperationCanceledException("something else took the screen");
        var host = _host() ?? throw new InvalidOperationException("no window to start from");
        var screens = ScreenList.Enumerate(host);
        var screen = screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault() ?? throw new InvalidOperationException("no screen");

        var stage = SharedOverlayHost.Acquire(screen.Bounds) ?? throw new InvalidOperationException("no overlay window here");
        _down.Push(stage.Dispose);
        ShowBanner(stage.Canvas);

        var videos = step switch { "video" => 1, "effects" => Math.Min(1, Parts.Videos), _ => Parts.Videos };
        if (videos > 0) await PlayAsync(stage.Canvas, videos, token);
        if (step != "video") await ShowEffectsAsync(host, up);
        if (step == "all" && _read != null) await ReadScreenAsync(_read, token);
    }

    /// <summary>On top of everything, so that how to stop is always in sight. It also carries the frame counter.</summary>
    private void ShowBanner(Grid canvas)
    {
        var banner = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 20, 20, 30)), CornerRadius = new CornerRadius(10), Padding = new Thickness(24, 12), Margin = new Thickness(0, 0, 0, 60),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, ZIndex = CompositorLayers.Fx,
            Child = new TextBlock { Text = Loc.GetF("local_ai_stress_banner_fmt", StopKey), FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
        };
        canvas.Children.Add(banner);
        _down.Push(() => canvas.Children.Remove(banner));
        _meter = SoftwareRender.FrameMeter.Attach(banner);
        _down.Push(() => _meter = null);
    }

    private async Task PlayAsync(Grid canvas, int count, CancellationToken token)
    {
        if (LibVlcAudio.Shared == null) throw new InvalidOperationException("LibVLC is not available");
        var row = new Grid { ColumnDefinitions = new(string.Join(",", Enumerable.Repeat("*", count))), ZIndex = CompositorLayers.Video, Opacity = VideoOpacity };
        canvas.Children.Add(row);
        _down.Push(() => canvas.Children.Remove(row));
        _down.Push(() =>
        {
            // Off the UI thread, because a native stop can take long.
            lock (_players) { foreach (var video in _videos) _ = video.Teardown(synchronous: false); _videos.Clear(); }
        });
        var next = 0;
        for (var column = 0; column < count; column++)
            while (true)
            {
                if (next == _library.Count) throw new InvalidOperationException($"only {column} of {count} videos play");
                var video = new InlineLoopVideo(_library[next++]);
                Grid.SetColumn(video, column);
                lock (_players) _videos.Add(video);
                row.Children.Add(video);
                if (await UntilAsync(() => video.FrameCount > 0, token)) break;
                Log.Warning("Local AI stress test: {File} does not play, so the next one is used", Path.GetFileName(_library[next - 1]));
                lock (_players) { _ = video.Teardown(synchronous: false); _videos.Remove(video); }
                row.Children.Remove(video);
            }
    }

    private async Task ShowEffectsAsync(Window host, CancellationTokenSource up)
    {
        var (spiral, tint) = (SpiralOverlay.PayloadHold.Acquire(SpiralOpacity), PinkFilterOverlay.PayloadHold.Acquire(TintOpacity));
        _down.Push(() => { if (spiral()) SpiralOverlay.Refresh(host); });
        _down.Push(() => { if (tint()) PinkFilterOverlay.Refresh(host); });
        SpiralOverlay.Refresh(host);
        PinkFilterOverlay.Refresh(host);
        if (!await UntilAsync(() => SpiralOverlay.IsShowing && PinkFilterOverlay.IsShowing, up.Token)) throw new InvalidOperationException("the spiral or the tint does not show");
        if (!Parts.Pictures) return;
        if (await FlashOverlay.ShowLoadAsync(host, up) == 0 && !up.IsCancellationRequested) throw new InvalidOperationException("no flash shows");
        up.Token.ThrowIfCancellationRequested();
        _ = KeepFlashingAsync(host, up);
    }

    private static async Task KeepFlashingAsync(Window host, CancellationTokenSource up)
    {
        try
        {
            while (true)
            {
                await Task.Delay(FlashOverlay.LoadLifetime, up.Token);
                await FlashOverlay.ShowLoadAsync(host, up);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warning(ex, "Local AI stress test: the flashes stopped"); }
    }

    /// <summary>An own reader, so nothing it reads reaches the keyword triggers, and it goes on while the model writes.</summary>
    private async Task ReadScreenAsync(Func<CancellationToken, Task<Words>> read, CancellationToken token)
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ScreenOcrService(read, () => true, (_, _) => { first.TrySetResult(); return Task.FromResult(false); });
        _reader = reader;
        _down.Push(() => { reader.Stop(); _reader = null; });
        reader.Sync(master: true, ocr: true, ReadEveryMs);
        await first.Task.WaitAsync(StartLimit * 3, token);   // a first reading loads the models
    }

    private async Task<bool> UntilAsync(Func<bool> done, CancellationToken token)
    {
        var limit = Environment.TickCount64 + (long)StartLimit.TotalMilliseconds;
        while (!done())
        {
            if (Environment.TickCount64 > limit) return false;
            await Task.Delay(50, token);
        }
        token.ThrowIfCancellationRequested();
        return true;
    }
}
