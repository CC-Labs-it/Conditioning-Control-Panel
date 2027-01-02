using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.ScreenCapture;
using PixelRect = Avalonia.PixelRect;

namespace ConditioningControlPanel.Avalonia.Platform;

// A scan owns its streams. Keep no stream, pooled frame or native surface between scans.
internal sealed class MacScreenFrames : IScreenFrameSource
{
    internal readonly record struct Display(string Name, PixelRect Bounds, double Scaling, bool IsPrimary);

    private readonly Func<MacDesktopFrameSource?> _open;
    private readonly Func<CancellationToken, Task<IReadOnlyList<Display>>> _eligible;
    private bool _refused;

    internal MacScreenFrames(Func<MacDesktopFrameSource?> open, Func<CancellationToken, Task<IReadOnlyList<Display>>> eligible)
    {
        _open = open;
        _eligible = eligible;
    }

    internal static IScreenFrameSource Create() => MacDesktopFrameSource.Eligible
        ? new MacScreenFrames(MacDesktopFrameSource.Create, ActiveDisplays)
        : new UnavailableScreenFrames();

    private static Task<IReadOnlyList<Display>> ActiveDisplays(CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<IReadOnlyList<Display>>(() =>
        {
            if (token.IsCancellationRequested || !MacDesktopFrameSource.Eligible) return [];
            var settings = CoreSettings.Current;
            if (!settings.KeywordTriggersEnabled || !settings.ScreenOcrEnabled || !KeywordAudioRuntime.HasAccess ||
                !KeywordTriggerHead.Engine.IsActive || (CoreSession.IsSessionRunning && CoreSession.IsSessionPaused))
                return [];
            if (KeywordMatchRules.NeedsForeground(settings))
            {
                var app = KeywordTriggerHead.OcrForeground();
                if (string.IsNullOrEmpty(app.Process) || !KeywordMatchRules.AppAllowed(settings, app.Process, app.Own))
                    return [];
            }
            return WebcamScreens.Enumerate().Select(s =>
                new Display(WebcamScreens.Name(s), s.Bounds, s.Scaling, s.IsPrimary)).ToArray();
        }).GetTask();

    public async Task<ScreenFrameResult> CaptureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_refused) return ScreenFrameResult.Unavailable;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var token = limit.Token;
        var frames = new List<ScreenFrame>();
        bool published = false;
        try
        {
            var displays = await _eligible(token).WaitAsync(token).ConfigureAwait(false);
            if (displays.Count == 0) return ScreenFrameResult.Unavailable;
            token.ThrowIfCancellationRequested();
            using var source = _open();
            if (source is not { Usable: true })
            {
                _refused = true;
                return ScreenFrameResult.Unavailable;
            }
            using var cancel = token.Register(source.Dispose);
            foreach (var display in displays)
            {
                token.ThrowIfCancellationRequested();
                var b = display.Bounds;
                if (b.Width <= 0 || b.Height <= 0) return ScreenFrameResult.Unavailable;
                source.SetTargets([(b, display.Scaling, display.IsPrimary)]);
                int downscale = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)b.Width * b.Height / 16_777_216)));
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using var frame = source.Capture(b, downscale);
                    token.ThrowIfCancellationRequested();
                    if (frame != null)
                    {
                        source.StopCapture();
                        int stride = checked(frame.Width * 4);
                        var copy = frame.Pixels.AsMemory(0, checked(stride * frame.Height)).ToArray();
                        frames.Add(new ScreenFrame(display.Name, new Rectangle(b.X, b.Y, b.Width, b.Height),
                            display.Scaling, frame.Width, frame.Height, stride, ScreenPixelFormat.Bgra32, copy));
                        break;
                    }
                    if (!source.Usable) return ScreenFrameResult.Unavailable;
                    await Task.Delay(30, token).ConfigureAwait(false);
                }
                // Refuse the entire scan on an access, app scope or monitor change.
                if (!displays.SequenceEqual(await _eligible(token).WaitAsync(token).ConfigureAwait(false)))
                    return ScreenFrameResult.Unavailable;
            }
            token.ThrowIfCancellationRequested();
            published = true;
            return new ScreenFrameResult(ScreenFrameStatus.Available, frames);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return ScreenFrameResult.Unavailable; }
        finally { if (!published) Clear(frames); }
    }

    internal static void Clear(IEnumerable<ScreenFrame> frames)
    {
        foreach (var frame in frames)
            if (MemoryMarshal.TryGetArray(frame.Pixels, out var buffer)) buffer.AsSpan().Clear();
    }
}
