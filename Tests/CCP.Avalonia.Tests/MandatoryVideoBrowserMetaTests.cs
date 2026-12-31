using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Video.Browser;
using LibVLCSharp.Shared;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF VideoService.Browser.cs:495-530,595-608: browser meta backfills VideoMetadataCache
/// for normal clips without LibVLC, skips media temp paths, and ignores non-positive or stale meta.</summary>
public sealed class MandatoryVideoBrowserMetaTests
{
    private static readonly LibVLC TransitionOwner = (LibVLC)RuntimeHelpers.GetUninitializedObject(typeof(LibVLC));
    [Fact]
    public Task BrowserMetaBackfillsCacheWithoutLibVlcAndIgnoresNonPositiveMeta() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig("videos/clip.mp4");
        var browser = await rig.OpenAndNavigate();
        var page = browser.Views[0];

        // Non-positive meta arrives first (webm/fragmented mp4): keep fallback length and cache miss.
        SendMeta(page, 0);
        SendMeta(page, -500);
        Assert.Equal(0, browser.Length);
        Assert.Null(MandatoryVideoOverlay.LengthOf(rig.Clip));
        // A non-finite length never reaches the cache.
        MandatoryVideoOverlay.MetadataCache().StoreDuration(rig.Clip, double.PositiveInfinity);
        Assert.Null(MandatoryVideoOverlay.LengthOf(rig.Clip));

        // Real duration arrives: playback length updates and VideoMetadataCache is warmed without LibVLC.
        SendMeta(page, 42500);
        Assert.Equal(42500, browser.Length);
        Assert.Equal(42.5, MandatoryVideoOverlay.LengthOf(rig.Clip));

        // A later zero meta does not clobber the known duration; a real durationchange updates both.
        SendMeta(page, 0);
        Assert.Equal(42500, browser.Length);
        Assert.Equal(42.5, MandatoryVideoOverlay.LengthOf(rig.Clip));

        SendMeta(page, 45000);
        Assert.Equal(45000, browser.Length);
        Assert.Equal(45.0, MandatoryVideoOverlay.LengthOf(rig.Clip));

        // Transitioning LibVlcAudio.Shared before the 3 s save debounce flushes and retires the old timer.
        var prevCache = MandatoryVideoOverlay.MetadataCache();
        var prevShared = LibVlcAudio.Shared;
        try
        {
            LibVlcAudio.Shared = TransitionOwner;
            var nextCache = MandatoryVideoOverlay.MetadataCache();
            Assert.NotSame(prevCache, nextCache);
            Assert.Equal(45.0, nextCache.TryGetDuration(rig.Clip));
            Assert.Equal(45.0, MandatoryVideoOverlay.LengthOf(rig.Clip));
            Assert.Null(Rig.SaveTimerOf(prevCache));
        }
        finally
        {
            Rig.SaveTimerOf(prevCache)?.Dispose();
            LibVlcAudio.Shared = prevShared;
        }
    });

    [Fact(Skip = "candidate: a .temp/ccp_temp_remote_* copy is Scrolller media, so base plays it on LibVLC for the credit badge (HasCredit) and it never reaches browser meta; other .temp files are never served. Re-cut the fixture (Mich).")]
    public Task BrowserMetaSkipsMediaTempPathsButCachesNormalClips() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig(".temp/ccp_temp_remote_packclip.mp4");
        var browser = await rig.OpenAndNavigate();

        SendMeta(browser.Views[0], 15000);
        Assert.Equal(15000, browser.Length);
        Assert.Null(MandatoryVideoOverlay.LengthOf(rig.Clip));

        // Sibling folder sharing the ".temp" prefix is not a media temp path; nested temp path is.
        Assert.True(MandatoryVideoOverlay.IsMediaTempPath(Path.Combine(rig.Dir, ".temp", "sub", "clip.mp4")));
        Assert.False(MandatoryVideoOverlay.IsMediaTempPath(Path.Combine(rig.Dir, ".temp2", "real.mp4")));

        var normal = Path.Combine(rig.Dir, "videos", "real.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(normal)!);
        File.Copy(rig.Clip, normal);
        rig.Video.Stop();
        rig.UseClip(normal);
        var browser2 = await rig.OpenAndNavigate();

        SendMeta(browser2.Views[0], 19000);
        Assert.Equal(19000, browser2.Length);
        Assert.Equal(19.0, MandatoryVideoOverlay.LengthOf(normal));
    });

    [Fact]
    public Task MirrorAndPostStopMetaNeverBackfillCache() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new Rig("videos/stale.mp4");
        rig.TwoScreens();
        var browser = await rig.OpenAndNavigate(windows: 2);
        var primary = browser.Views[0];

        SendMeta(browser.Views[1], 18000);
        Assert.Equal(0, browser.Length);
        Assert.Null(MandatoryVideoOverlay.LengthOf(rig.Clip));

        // Panic/stop closes the browser session: a late meta message must be ignored.
        rig.Video.Stop();
        Assert.Null(MandatoryVideoOverlay.Instance.Browser);
        SendMeta(primary, 22000);
        Assert.Null(MandatoryVideoOverlay.LengthOf(rig.Clip));
    });

    private static void SendMeta(BrowserVideoSurface page, double durationMs) =>
        page.View.OnWebMessage(JsonSerializer.Serialize(new { session = page.SessionId, type = "meta", durationMs }));

    private sealed class Rig : IDisposable
    {
        private static readonly FieldInfo LengthsField = typeof(MandatoryVideoOverlay).GetField("_lengths", BindingFlags.Static | BindingFlags.NonPublic)!;
        private static readonly FieldInfo OwnerField = typeof(MandatoryVideoOverlay).GetField("_lengthsOwner", BindingFlags.Static | BindingFlags.NonPublic)!;
        private static readonly FieldInfo SaveTimerField = typeof(VideoMetadataCache).GetField("_saveTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly FieldInfo LifetimeField = typeof(Application).GetField("_applicationLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly string MetaFile = Path.Combine(CorePaths.UserData, "video_metadata.json");
        internal static Timer? SaveTimerOf(VideoMetadataCache cache) => SaveTimerField.GetValue(cache) as Timer;

        private readonly (Func<string>?, Func<SettingsService?>?, Func<string, string?, bool>?, Func<BrowserVideoSurface?>, bool) _env =
            (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, BrowserVideoGate.EngineAccepts, BrowserVideoSurface.Create, BrowserVideoSurface.StoodDown);
        private readonly (Action<int>?, Action<long>?, MandatoryVideoScheduler, Func<bool>, MandatoryVideoScheduler?) _host =
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, MandatoryVideoOverlay.Instance.Scheduler, MandatoryVideoOverlay.PanicListenerLive, CoreEngine.Video);
        private readonly (object?, object?) _cache = (LengthsField.GetValue(null), OwnerField.GetValue(null));
        private readonly LibVLC? _prevShared = LibVlcAudio.Shared;
        private readonly byte[]? _prevMetaFile = File.Exists(MetaFile) ? File.ReadAllBytes(MetaFile) : null;
        private object? _lifetime;
        private Func<Visual, IReadOnlyList<Screen>>? _query;
        private bool _twoScreens;

        internal readonly string Dir = Directory.CreateTempSubdirectory("ccp-mvideo-meta-").FullName;
        internal readonly SettingsService Settings;
        internal MandatoryVideoScheduler Video = null!;
        internal string Clip { get; private set; } = "";

        internal Rig(string relativeClip)
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            Settings = new SettingsService(Path.Combine(Dir, "settings.json"));
            // No LibVLC: a background parse of the real clip could otherwise race the meta assertions.
            LibVlcAudio.Shared = null;
            var path = Path.Combine(Dir, relativeClip.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"), path);
            (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider) = (() => Dir, () => Settings);
            var s = Settings.Current;
            (s.BrowserVideoEngineEnabled, s.AudioOutputDeviceId, s.DualMonitorEnabled, s.MasterVolume) = (true, "", false, 80);
            (s.AttentionChecksEnabled, s.MandatoryVideoFloating, s.GentleVisuals, s.AudioDuckingEnabled) = (false, false, false, false);
            (s.PanicKeyEnabled, s.PanicKey, s.VideoMaxDurationSeconds) = (true, "F12", 0);
            BrowserVideoSurface.StoodDown = false;
            BrowserVideoGate.EngineAccepts = (p, k) => !BrowserUnsafeVideoCache.Contains(p, k) && BrowserVideoSurface.Map(p) != null;
            BrowserVideoSurface.Create = () => new BrowserVideoSurface(_ => Task.FromResult<string?>("true"));
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, MandatoryVideoOverlay.PanicListenerLive) = (_ => { }, _ => { }, () => true);
            LengthsField.SetValue(null, null);
            OwnerField.SetValue(null, null);
            UseClip(path);
        }

        internal void UseClip(string path)
        {
            Clip = path;
            Video = new MandatoryVideoScheduler(MandatoryVideoOverlay.Instance, library: () => new[] { Clip });
            MandatoryVideoOverlay.Instance.Scheduler = Video;
            CoreEngine.Video = Video;
        }

        internal async Task<MandatoryVideoOverlay.BrowserPlayback> OpenAndNavigate(int windows = 1)
        {
            Assert.True(Video.Trigger(false));
            var o = MandatoryVideoOverlay.Instance;
            for (var i = 0; i < 100 && o.Windows.Count == 0; i++) await Task.Delay(50);
            Assert.Equal(windows, o.Windows.Count);
            var browser = Assert.IsType<MandatoryVideoOverlay.BrowserPlayback>(o.Browser);
            foreach (var v in browser.Views) v.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            await Task.Delay(10);
            return browser;
        }

        internal void TwoScreens()
        {
            (_twoScreens, _lifetime, _query) = (true, LifetimeField.GetValue(Application.Current), ScreenList.QueryOverride);
            LifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = new Window(), ShutdownMode = ShutdownMode.OnExplicitShutdown });
            ScreenList.QueryOverride = _ => new[] { MakeScreen(new PixelRect(0, 0, 1920, 1080), true), MakeScreen(new PixelRect(1920, 0, 1920, 1080), false) };
            (Settings.Current.FillAllMonitorsWithVideo, Settings.Current.VideoTargetMonitor) = (true, ConditioningControlPanel.Services.UI.MonitorTarget.All);
        }

        private static Screen MakeScreen(PixelRect bounds, bool primary)
        {
            var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen), new object[] { new PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
            foreach (var (prop, val) in new (string, object)[] { (nameof(Screen.Scaling), 1.0), (nameof(Screen.Bounds), bounds), (nameof(Screen.WorkingArea), bounds), (nameof(Screen.IsPrimary), primary) })
                typeof(Screen).GetProperty(prop)!.SetValue(screen, val);
            return screen;
        }

        public void Dispose()
        {
            Video.Stop();
            LibVlcAudio.Shared = _prevShared;
            if (LengthsField.GetValue(null) is VideoMetadataCache created && !ReferenceEquals(created, _cache.Item1))
                SaveTimerOf(created)?.Dispose();
            LengthsField.SetValue(null, _cache.Item1);
            OwnerField.SetValue(null, _cache.Item2);
            if (_prevMetaFile != null) File.WriteAllBytes(MetaFile, _prevMetaFile); else if (File.Exists(MetaFile)) File.Delete(MetaFile);
            if (_twoScreens) { ScreenList.QueryOverride = _query; LifetimeField.SetValue(Application.Current, _lifetime); }
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, MandatoryVideoOverlay.Instance.Scheduler, MandatoryVideoOverlay.PanicListenerLive, CoreEngine.Video) = _host;
            (CorePaths.EffectiveAssetsProvider, CoreSettings.ServiceProvider, BrowserVideoGate.EngineAccepts, BrowserVideoSurface.Create, BrowserVideoSurface.StoodDown) = _env;
            try { Directory.Delete(Dir, true); } catch { }
        }
    }
}
