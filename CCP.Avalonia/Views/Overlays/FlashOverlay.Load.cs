using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services.Flash;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

internal static partial class FlashOverlay
{
    internal static readonly TimeSpan LoadLifetime = TimeSpan.FromSeconds(5);

    /// <summary>One wave of pictures for the local AI stress test, two more than the most a user can have on screen. The pictures are
    /// loaded and drawn as every flash is, but nobody earned them: no XP, history, voice, haptics or bark. <see cref="StopOwned"/>
    /// takes them down. Returns how many showed.</summary>
    internal static async Task<int> ShowLoadAsync(Visual host, CancellationTokenSource owner)
    {
        if (_closed || !OverlaysAvailable() || Services.UI.DisplayChangeCoordinator.SpawnsSuppressed) return 0;
        var s = CoreSettings.Current;
        var screens = ScreenList.Enumerate(host);
        var files = await Task.Run(() => FlashFiles(s));
        if (files.Count == 0 || screens.Count == 0) return 0;
        var count = ((s.UnifiedOverlayHost || s.FlashSolidMode) && SharedOverlayHost.CanUseHost ? MaxConcurrent : MaxConcurrentWindows) + 2;
        var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
        var targets = PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary);
        var start = Random.Shared.Next(files.Count);
        var picks = Enumerable.Range(start, count).Select(i => (files[i % files.Count], (RemoteFlashItem?)null)).ToList();
        var generation = Generation;
        var flashes = await LoadPicturesOffThreadAsync(count, screens, targets, s, [], null, ComputeDecodeMaxDim(s), owner.Token, files, picks, fixedPool: true);
        var shown = 0;
        foreach (var (bmp, rect, path, screen) in flashes)
        {
            if (_closed || owner.IsCancellationRequested || generation != Generation) { Drop(bmp); continue; }
            var w = new FlashOverlayWindow(bmp, path) { Lifetime = LoadLifetime, FlashOwner = owner, SpawnedAt = Clock.GetTimestamp(), SpawnScreen = screen };
            if (GifFrames.TryGetValue(bmp, out var gif))
            {
                GifFrames.Remove(bmp);
                w.Animate(gif.Frames, GifFrameDelay(gif.Delay, s.FlashGifSpeedMultiplier));
            }
            var clip = ClipPaths.TryGetValue(bmp, out var found) ? found.Path : null;
            if (!Spawn(w, rect, screen.Bounds, screen.Scaling, default, 0.8, TimeSpan.FromMilliseconds(300), LoadLifetime, clickable: false)) continue;
            StartClip(w, bmp, clip, rect.Width, s.FlashGifSpeedMultiplier);
            shown++;
            await Task.Delay(50);
        }
        return shown;
    }
}
