using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

// WPF Services/EmiDesk/EmiOffers.cs:42,267,414-511,536,581-711. Unsupported effects stay infeasible.
internal static class EmiOffers
{
    // WPF EmiOffers.cs:346-370. Scan again at the tick so newly installed media counts.
    internal static bool LibraryIsEmpty()
    {
        try
        {
            // WPF :354 UsesRemoteMedia: unconsented mixed/online still draws only local files.
            if (CoreSettings.Current?.UsesRemoteMedia == true) return false;
            bool Has(string folder, string[] extensions)
            {
                var dir = Path.Combine(CorePaths.EffectiveAssets, folder);
                return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Any(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
            }
            return !Has("images", new[] { ".gif", ".png", ".jpg", ".jpeg", ".webp", ".bmp" })
                && !Has("videos", new[] { ".mp4", ".webm", ".mkv", ".avi", ".mov", ".wmv", ".m4v" });
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] empty-library probe failed"); return false; }
    }

    internal static void AnnounceEmptyLibrary(EmiDeskService? desk = null)
    {
        if (LibraryIsEmpty()) (desk ?? EmiDeskService.Instance).EmptyLibraryMoment("noMediaYet");
    }

    private static readonly string[] VideoExts = { ".mp4", ".webm", ".mkv", ".avi", ".mov", ".wmv", ".m4v" };
    private static readonly Random Rng = new();
    private static MandatoryVideoScheduler? _ownedVideo;
    // Tests swap it and restore it in finally.
    internal static Action<string, object?> FireMoment = (moment, ctx) => EmiDeskService.Instance.Fire(moment, ctx);

    // shortcut: WPF caches this walk for a minute; uncached here, cache it if a big library shows in profiles.
    internal static List<string> Videos()
    {
        try
        {
            var dir = Path.Combine(CorePaths.EffectiveAssets, "videos");
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => VideoExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Take(4000).ToList()
                : new();
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] video scan failed"); return new(); }
    }

    internal static bool HasVideos() => Videos().Count > 0;
    internal static bool HasImages() => EmiGifRain.Images().Count > 0;

    // WPF EmiOffers.cs:683-697: up to n distinct random local images.
    internal static List<string> RandomImages(int n)
    {
        var all = EmiGifRain.Images();
        var picks = new List<string>(Math.Min(n, all.Count));
        var used = new HashSet<int>();
        for (int guard = 0; picks.Count < n && used.Count < all.Count && guard < n * 8; guard++)
        {
            int i = Rng.Next(all.Count);
            if (used.Add(i)) picks.Add(all[i]);
        }
        return picks;
    }
    internal static string? RandomVideo() { var all = Videos(); return all.Count == 0 ? null : all[Rng.Next(all.Count)]; }

    // WPF EmiOffers.cs:700: a file name a line can speak, never empty.
    internal static string DisplayName(string? path)
    {
        try
        {
            var n = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(n)) return "that one";
            n = n.Replace('_', ' ').Replace('-', ' ').Trim();
            if (n.Length > 28) n = n.Substring(0, 28).Trim();
            return n.Length == 0 ? "that one" : n.ToLowerInvariant();
        }
        catch { return "that one"; }
    }

    // WPF EmiOffers.cs:463-478: minutes only when the length is genuinely known.
    internal static object VideoCtx(string? path, bool fromAsk)
    {
        int? minutes = null;
        try
        {
            var secs = string.IsNullOrEmpty(path) ? null : MandatoryVideoOverlay.TryCachedLengthOf(path);
            if (secs is > 0) minutes = Math.Max(1, (int)Math.Ceiling(secs.Value / 60.0));
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] video duration probe failed"); }
        var target = DisplayName(path);
        return minutes.HasValue ? new { target, minutes = minutes.Value, fromAsk } : (object)new { target, fromAsk };
    }

    internal static bool EffectFeasible(string? effect)
    {
        if (string.IsNullOrWhiteSpace(effect)) return false;
        var e = effect.Trim();
        var desk = EmiDeskService.Instance;
        if (e.StartsWith("open:", StringComparison.OrdinalIgnoreCase))
            return desk.IsTargetAvailable(e.Substring(5));
        if (e.StartsWith("pinTop:", StringComparison.OrdinalIgnoreCase))
        {
            var id = e.Substring(7);
            return desk.IsTargetAvailable(id) && !EmiState.Current.Pins.Contains(id, StringComparer.OrdinalIgnoreCase);
        }
        if (e.StartsWith("tour:", StringComparison.OrdinalIgnoreCase))
            return TourFeasible(e.Substring(5));
        return ((e.Equals("rain", StringComparison.OrdinalIgnoreCase) || e.Equals("burst", StringComparison.OrdinalIgnoreCase)) && HasImages()) ||
            (e.Equals("spiral", StringComparison.OrdinalIgnoreCase) && desk.Window != null && SpiralOverlay.CanShowTimed) ||
            (e.Equals("shrink", StringComparison.OrdinalIgnoreCase) && desk.Window is { } w && w.BodyWidth > EmiDeskWindow.MinBodyWidth + 1) ||
            e.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            (e.Equals("video", StringComparison.OrdinalIgnoreCase) && HasVideos()) ||
            (e.Equals("bedtime", StringComparison.OrdinalIgnoreCase) && !EmiLineEngine.BedtimeSet);
    }

    // WPF EmiOffers.cs:114-183: reject a dead chip, then spend the knock before starting.
    private static string? TourName(string verb) => verb.Trim().ToLowerInvariant() switch
    {
        "shortwalk" => EmiKnockMachine.ShortWalkTour,
        "upgrade" => EmiKnockMachine.UpgradeTour,
        _ => null
    };

    private static bool TourFeasible(string verb)
    {
        try
        {
            var tour = TourName(verb);
            return tour != null && TutorialHeadHooks.Shell != null && !CoreSession.IsSessionRunning
                && App.Sessions?.IsRunning != true && !TutorialHead.Service.IsActive
                && TutorialHead.ShellStartup.IsCompleted && !EmiState.HasTourDone(tour);
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] tour offer probe failed"); return false; }
    }

    internal static void Run(string? effect, bool fromAsk)
    {
        if (string.IsNullOrWhiteSpace(effect)) return;
        var e = effect.Trim();
        var desk = EmiDeskService.Instance;
        if (e.StartsWith("open:", StringComparison.OrdinalIgnoreCase)) desk.OpenTarget(e.Substring(5));
        else if (e.StartsWith("pinTop:", StringComparison.OrdinalIgnoreCase)) desk.PinTop(e.Substring(7));
        else if (e.StartsWith("tour:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var verb = e.Substring(5);
                if (!TourFeasible(verb)) return;
                var tour = TourName(verb)!;
                EmiState.NoteKnockAnswered();
                TutorialHead.StartOnShell(Enum.Parse<TutorialType>(tour));
                EmiTargets.Moment("effectFired", new { channel = "tour", fromAsk });
            }
            catch (Exception ex) { Log.Warning(ex, "[EmiDesk] tour offer failed"); }
        }
        else if (e.Equals("rain", StringComparison.OrdinalIgnoreCase)) FireRain(fromAsk, desk.Window);
        else if (e.Equals("spiral", StringComparison.OrdinalIgnoreCase)) FireSpiral(fromAsk, desk.Window);
        else if (e.Equals("burst", StringComparison.OrdinalIgnoreCase)) FireBurst(fromAsk, desk.Window);
        else if (e.Equals("video", StringComparison.OrdinalIgnoreCase)) FireVideo(fromAsk, host: desk.Window);
        else if (e.Equals("shrink", StringComparison.OrdinalIgnoreCase) && desk.Window is { } win)
        {
            win.ApplyBodyWidth(EmiDeskWindow.MinBodyWidth);
            win.SnapToNearestCorner();
            win.SavePlacement();
            if (Math.Abs(CoreSettings.Current.EmiDeskWidth - EmiDeskWindow.MinBodyWidth) > 0.5)
            {
                CoreSettings.Current.EmiDeskWidth = EmiDeskWindow.MinBodyWidth;
                CoreSettings.Save();
            }
            desk.Fire("resized", new { n = (int)EmiDeskWindow.MinBodyWidth, bigger = false });
        }
        else if (e.Equals("bedtime", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.Now;
            var six = now.Date.AddHours(6);
            if (now >= six) six = six.AddDays(1);
            EmiState.Current.BedtimeUntil = six.ToUniversalTime();
            EmiState.SaveSoon();
            desk.Fire("bedtimeSet", new { fromAsk });
        }
    }

    // WPF EmiOffers.cs:437-456 and EmiChannels.cs:236-243 (the glass passes the file it showed): non-strict,
    // she goes back on top. Panic gate: the head's TriggersSilenced, as the spiral tap.
    internal static void FireVideo(bool fromAsk, string? specificPath = null, EmiDeskWindow? host = null)
    {
        try
        {
            if (PanicAftermath.TriggersSilenced()) return;
            var path = !string.IsNullOrEmpty(specificPath) && File.Exists(specificPath) ? specificPath : RandomVideo();
            if (path == null) return;
            var video = CoreEngine.Video;
            if (video?.Trigger(strictOverride: false, path: path) == true) WatchVideoEnd(video);
            ReassertTopmost(host ?? EmiDeskService.Instance.Window);
            FireMoment("effectFired", new { channel = "video", fromAsk });
            FireMoment("videoRunning", VideoCtx(path, fromAsk));
        }
        catch (Exception ex) { Log.Warning(ex, "[EmiDesk] video effect failed"); }
    }

    // WPF EmiOffers.cs:416-433: six seconds of the app's spiral at the user's opacity.
    internal static void FireSpiral(bool fromAsk, EmiDeskWindow? host = null)
    {
        try
        {
            if (PanicAftermath.TriggersSilenced()) return;
            var win = host ?? EmiDeskService.Instance.Window;
            if (win == null) return;
            EmiDeskWindow.GlassSpiralEffect(win);
            FireMoment("effectFired", new { channel = "spiral", fromAsk });
        }
        catch (Exception ex) { Log.Warning(ex, "[EmiDesk] spiral effect failed"); }
    }

    // WPF EmiOffers.cs:481-500: four flashes, the user's duration and size, no haptic.
    internal static void FireBurst(bool fromAsk, EmiDeskWindow? host = null)
    {
        try
        {
            if (PanicAftermath.TriggersSilenced()) return;
            var win = host ?? EmiDeskService.Instance.Window;
            if (win == null) return;
            int? durationMs = CoreSettings.Current.FlashDuration > 0 ? CoreSettings.Current.FlashDuration * 1000 : null;
            FlashOverlay.TriggerOnce(win, amount: 4, durationMs: durationMs, suppressHaptic: true);
            FireMoment("effectFired", new { channel = "burst", fromAsk });
        }
        catch (Exception ex) { Log.Warning(ex, "[EmiDesk] burst effect failed"); }
    }

    // WPF EmiOffers.cs:502-511: the Chaos cascade's own rain.
    internal static void FireRain(bool fromAsk, EmiDeskWindow? host = null)
    {
        try
        {
            if (PanicAftermath.TriggersSilenced()) return;
            if (EmiGifRain.Start(host ?? EmiDeskService.Instance.Window))
                FireMoment("effectFired", new { channel = "rain", fromAsk });
        }
        catch (Exception ex) { Log.Warning(ex, "[EmiDesk] rain effect failed"); }
    }

    // WPF EmiDeskWindow.Glass.cs:570,579-594 (_emiOwnsTheVideo): videoEnded only for the video she started.
    // Panic and window shutdown drop the ownership, so a later end says nothing.
    internal static void ClearVideoOwnership()
    {
        var video = Interlocked.Exchange(ref _ownedVideo, null);
        if (video != null) video.VideoEnded -= OnOwnedVideoEnded;
    }

    private static void WatchVideoEnd(MandatoryVideoScheduler video)
    {
        ClearVideoOwnership();
        _ownedVideo = video;
        video.VideoEnded += OnOwnedVideoEnded;
    }

    // WPF raises VideoEnded from Cleanup only: a force stop drops ownership silently, a retry close keeps it.
    private static void OnOwnedVideoEnded()
    {
        var video = _ownedVideo;
        if (video != null && !video.CleanEnd)
        {
            if (!video.NaturalEnding) ClearVideoOwnership();
            return;
        }
        ClearVideoOwnership();
        if (!PanicAftermath.TriggersSilenced())
            Dispatcher.UIThread.Post(() => FireMoment("videoEnded", null));
    }

    // WPF EmiOffers.cs:558-576.
    private static void ReassertTopmost(EmiDeskWindow? win)
    {
        if (win == null) return;
        Dispatcher.UIThread.Post(() => { if (win.IsVisible) { win.Topmost = false; win.Topmost = true; } }, DispatcherPriority.Background);
    }
}
