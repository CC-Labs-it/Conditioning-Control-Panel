using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remix;
using ConditioningControlPanel.Services.Flash;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// WPF FlashService.cs:1041-1118: one cached remix replaces one ordinary burst.
internal static partial class FlashOverlay
{
    private static JackpotRemixBuilder? _remixBuilder;
    private static readonly JackpotRemixBuilder.FailureState RemixFailures = new();
    internal static JackpotRemixDirector? _remix;

    internal static bool IsRemixLoopSource(string path) =>
        path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
        || (path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
            && ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.IsAnimatedWebpFile(path));

    private static JackpotRemixDirector EnsureRemix()
    {
        if (_remix != null) return _remix;
        var folder = Path.Combine(CorePaths.UserData, "cache", "remix");
        _remixBuilder = new JackpotRemixBuilder(Path.Combine(AppContext.BaseDirectory, "Resources", "web"), () => CorePaths.EffectiveAssets, folder, failures: RemixFailures);
        var builder = _remixBuilder;
        _remix = new JackpotRemixDirector(() =>
        {
            var root = CorePaths.EffectiveAssets;
            var dir = Path.Combine(root, "images");
            return Directory.Exists(dir) ? AssetFolderExclusion.Enabled(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Where(IsRemixLoopSource).ToList(), root, CoreSettings.Current) : Array.Empty<string>();
        }, () => Active.Count > 0, RemixVideoBusy,
            () => CoreFlash.IsRunning && CoreSettings.Current.FlashEnabled && CoreSettings.Current.JackpotRemixEnabled,
            folder, () => PrizeOwnership.IsGranted(PrizeOwnership.JackpotRemix), () => CoreSettings.Current.MotionLevel,
            () => builder.Disabled, builder.BuildAsync, AvailableMemory);
        _remix.Start();
        return _remix;
    }

    // The mandatory scheduler owns all its mirrored surfaces; the bubble game has its own player.
    internal static bool RemixVideoBusy() => CoreEngine.Video?.IsPlaying == true
        || BrowserVideoSurface.SessionActive || Views.Windows.BubbleCountWindow.VideoSessionActive
        || Views.Tabs.SettingsTabView.RemixBrowserVideoBusy;

    private static void StopRemix()
    {
        _remix?.Dispose(); _remix = null;
        _remixBuilder?.Dispose(); _remixBuilder = null;
    }

    /// <summary>
    /// WPF TryShowRemixAsync (FlashService.cs:1079-1118): take a built remix, decode it, announce, wait the lead,
    /// pick the burst's voice line, then hand one centred copy per targeted monitor to the ordinary show path
    /// (ShowImages there, <see cref="ScheduleOwned"/> here, with no stagger as :1636). So a remix plays the voice,
    /// ducks, raises the tube's bubble, takes the voice's lifetime, fires the decay haptic and the luminance cue per
    /// copy, reads the glow and Perk effects rules, and pays the sound bonus, exactly as a normal flash; the copies
    /// after the first are mirrors (<see cref="ShowOwned"/>). False, with the roll spent, when there is nothing to
    /// show or it will not load, so the caller carries on with an ordinary flash.
    /// </summary>
    internal static async Task<bool> TryShowRemix(AppSettings s, IReadOnlyList<Screen> screens, int? durationMs, bool ambient, int generation,
        bool suppressHaptic = false, CancellationTokenSource? owner = null)
    {
        if (!ambient) return false;
        var director = EnsureRemix();
        bool Retired() => _closed || generation != Volatile.Read(ref _generation) || owner?.IsCancellationRequested == true;
        var path = await Task.Run(() => director.TakeForFlash());
        if (path == null) return false;
        if (Retired()) { director.Consumed(path); return true; }
        var (frames, delay) = await Task.Run(() => DecodeRemix(path, s));
        if (frames.Count == 0) { director.LoadFailed(path); return false; }
        director.Consumed(path);   // frames are in memory now; the file is spent
        // WPF FlashService.cs:1094-1096: announce, the 1 s lead, then the burst's one voice line.
        if (!Announce(generation)) { frames.ForEach(f => f.Dispose()); return true; }
        var timing = new BurstLifetime(s, ambient, durationMs);
        Action<double> durationChanged = seconds => Dispatcher.UIThread.Post(() => { if (!Retired()) timing.Report(seconds); });
        await VoiceAfterLead(s, generation, durationChanged: durationChanged, owner: owner);
        if (Retired()) { frames.ForEach(f => f.Dispose()); return true; }
        var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
        var targets = PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary);
        if (targets.Length == 0) { frames.ForEach(f => f.Dispose()); return false; }   // WPF :1109
        var shows = new List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>(targets.Length);
        foreach (var index in targets)
        {
            var b = screens[index].Bounds;
            var (x, y, w, h) = JackpotRemixRoll.CentredGeometry(b.X, b.Y, b.Width, b.Height, frames[0].PixelSize.Width, frames[0].PixelSize.Height);
            shows.Add((frames[0], new PixelRect(x, y, w, h), path, screens[index]));
        }
        Log.Information("JackpotRemix: showing {File} ({Frames} frames) on {N} monitor(s)", Path.GetFileName(path), frames.Count, shows.Count);
        RemixFrames.AddOrUpdate(frames[0], new SharedRemix(frames, delay, shows.Count));
        ScheduleOwned(shows, 0, 0, generation, Math.Clamp(s.FlashOpacity / 100.0, 0, 1),
            TimeSpan.FromSeconds(s.FadeDuration * FlashPlacement.FadeSecondsPerPercent), timing.Current, s.FlashClickable, ambient,
            hydraGeneration: 0, done: () => FinishOwnedBurst(generation, owner), inheritMotion: null, timing: timing, owner: owner, suppressHaptic: suppressHaptic);
        return true;
    }

    /// <summary>WPF TryShowRemixAsync decodes the remix with the ordinary flash loader (LoadImageAsync, FlashService.cs:1084
    /// and :1201-1290): the flash frame rules (at most 60 frames inside 30 MB, a ceiling stride over the loop, the flash
    /// delay rule, the 4096x4096 source guard) at the tier's decode size (ComputeDecodeMaxDim).</summary>
    internal static (List<Bitmap> Frames, TimeSpan Delay) DecodeRemix(string path, AppSettings s) =>
        SpiralOverlay.Decode(path, ComputeDecodeMaxDim(s), flash: true, maxSourcePixels: FlashFrames.MaxSourcePixels);

    /// <summary>The one decode a remix's copies share, keyed by its first frame; the last copy to close (or to be
    /// dropped before it showed) disposes every frame.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, SharedRemix> RemixFrames = new();

    internal sealed class SharedRemix
    {
        private int _left;
        internal List<Bitmap> Frames { get; }
        internal TimeSpan Delay { get; }
        /// <summary>True once the last copy let go and every frame was disposed.</summary>
        internal bool Released => Volatile.Read(ref _left) <= 0;
        internal SharedRemix(List<Bitmap> frames, TimeSpan delay, int copies) { Frames = frames; Delay = delay; _left = copies; }
        internal void Release()
        {
            if (Interlocked.Decrement(ref _left) != 0) return;
            RemixFrames.Remove(Frames[0]);
            foreach (var f in Frames) f.Dispose();
        }
    }

    /// <summary>Tests: the shared decode holding the frame a remix copy shows, or null.</summary>
    internal static SharedRemix? RemixOf(Bitmap frame) =>
        RemixFrames.Select(e => e.Value).FirstOrDefault(r => r.Frames.Contains(frame));

    // Conservative if the platform cannot report free memory: skip the large browser build.
    private static ulong AvailableMemory()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var line = File.ReadLines("/proc/meminfo").First(s => s.StartsWith("MemAvailable:", StringComparison.Ordinal));
                return ulong.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;
            }
            if (OperatingSystem.IsWindows())
            {
                var s = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                return GlobalMemoryStatusEx(ref s) ? s.Available : 0;
            }
        }
        catch { }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
