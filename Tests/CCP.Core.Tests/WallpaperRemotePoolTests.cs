using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
namespace CCP.Core.Tests;
/// <summary>WPF WallpaperService.cs:186-563 (remote pool, pick, deferred retry) and :646-760 (neutral cover, day limit).</summary>
public sealed class WallpaperRemotePoolTests : IDisposable
{
    private sealed class Desktop : IWallpaperPlatform
    {
        public readonly List<string> Applied = new();
        public bool RestoreWorks = true;
        public Func<string, bool>? AllowApply;
        public int Restores;
        public Task Hold = Task.CompletedTask; // blocks the queue inside Restore
        public string? Captured = "original";
        public string? Why;
        public string? Neutral;
        public string? Capture() => Captured;
        public string? WhyNotWritable() => Why;
        public string? NeutralPicture() => Neutral;
        public bool Apply(string path) { if (AllowApply != null && !AllowApply(path)) return false; Applied.Add(path); return true; }
        public bool Restore(string snapshot) { Hold.Wait(); Restores++; return RestoreWorks; }
    }
    private readonly string _dir = Directory.CreateTempSubdirectory("wallpaper-remote-").FullName;
    private readonly string _local;
    /// <summary>Its own settings: other suites swap the shared provider in parallel.</summary>
    private readonly AppSettings _s;
    public WallpaperRemotePoolTests()
    {
        _local = Directory.CreateDirectory(Path.Combine(_dir, "local")).FullName;
        _s = new AppSettings { WallpaperSourceFolder = _local, WallpaperOriginalPath = "", MediaSource = "online", RemoteMediaConsented = true };
    }
    public void Dispose() => Directory.Delete(_dir, true);
    private string Remote(string name)
    {
        var path = Path.Combine(_dir, "ccp_temp_remote_" + name);
        File.WriteAllText(path, "fixture");
        return path;
    }
    /// <summary>Each download is a new file, so a fake hands its files out once.</summary>
    private static Func<int, CancellationToken, Task<List<string>>> Once(params string[] files)
    {
        var left = files.ToList();
        return (_, _) => { var batch = left; left = new(); return Task.FromResult(batch); };
    }
    private WallpaperHost Host(Desktop desktop, Func<int, CancellationToken, Task<List<string>>> fetch, List<string> released)
        => new(desktop) { RemoteFetch = fetch, ReleaseRemote = released.Add, Settings = () => _s };

    [Theory]
    [InlineData("https://cdn.example/a.jpg?w=1", true)]
    [InlineData("https://cdn.example/a.png#x", true)]
    [InlineData("https://cdn.example/a.webp", false)]
    [InlineData("https://cdn.example/a.mp4", false)]
    public void OnlyRealWallpaperFormatsAreKept(string url, bool kept) => Assert.Equal(kept, WallpaperHost.IsWallpaperFormat(url));

    [Fact]
    public async Task EmptyLibraryRetriesOnceWhenTheRemotePoolLands()
    {
        var gate = new TaskCompletionSource<List<string>>();
        var asked = new List<int>();
        var desktop = new Desktop();
        var host = Host(desktop, (n, _) => { asked.Add(n); return gate.Task; }, new());
        Assert.False(await host.ShuffleAsync());
        gate.SetResult(new() { Remote("a.jpg") });
        await host.LastFill;
        await host.WhenIdle;
        Assert.Equal(new[] { 4 }, asked);
        Assert.True(host.IsActive);
        Assert.Equal(Path.Combine(_dir, "ccp_temp_remote_a.jpg"), desktop.Applied.Single());
    }

    [Fact]
    public async Task AnEmptyFillNeverRetriesAndAStopCancelsTheRetry()
    {
        var desktop = new Desktop();
        var host = Host(desktop, (_, _) => Task.FromResult(new List<string>()), new());
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        Assert.Empty(desktop.Applied);
        var gate = new TaskCompletionSource<List<string>>();
        host.RemoteFetch = (_, _) => gate.Task;
        Assert.False(await host.ShuffleAsync());
        await host.DeactivateAsync(); // panic and every stop path
        gate.SetResult(new() { Remote("late.jpg") });
        await host.LastFill;
        await host.WhenIdle;
        Assert.False(host.IsActive);
        Assert.Empty(desktop.Applied);
    }

    [Fact]
    public async Task APanicQueuedBehindAShuffleStillDropsTheRetry()
    {
        var hold = new TaskCompletionSource();
        var fill = new TaskCompletionSource<List<string>>();
        var desktop = new Desktop { Hold = hold.Task };
        var host = Host(desktop, (_, _) => fill.Task, new());
        _s.WallpaperOriginalPath = "stale";
        var stale = host.RestoreStaleAsync(); // holds the queue
        var shuffle = host.ShuffleAsync(); // will find both pools empty and arm the retry
        var panic = host.DeactivateAsync(); // PanicSurfaces: queued behind that shuffle
        hold.SetResult();
        await Task.WhenAll(stale, shuffle, panic);
        fill.SetResult(new() { Remote("late.jpg") });
        await host.LastFill;
        await host.WhenIdle;
        Assert.False(host.IsActive);
        Assert.Empty(desktop.Applied);
    }

    [Fact]
    public async Task SourceSettingPicksThePoolAndAnEmptySideFallsBack()
    {
        var local = Path.Combine(_local, "own.png");
        File.WriteAllText(local, "fixture");
        var remote = Remote("r.png");
        var desktop = new Desktop();
        var host = Host(desktop, Once(remote), new());
        _s.MediaSource = "mixed";
        _s.RemoteMediaRatio = 30; // the setter clamps to 5..95, so 0 would still draw remote 5 % of the time
        host.Roll = _ => 30; // a roll at the ratio stays local
        Assert.True(await host.ShuffleAsync()); // pool still cold: local
        await host.LastFill;
        Assert.True(await host.ShuffleAsync());
        Assert.Equal(local, desktop.Applied[^1]);
        host.Roll = _ => 29; // a roll under the ratio draws remote
        Assert.True(await host.ShuffleAsync());
        Assert.Equal(remote, desktop.Applied[^1]);
        _s.MediaSource = "online";
        Assert.True(await host.ShuffleAsync());
        Assert.Equal(remote, desktop.Applied[^1]);
        _s.MediaSource = "local";
        Assert.True(await host.ShuffleAsync());
        Assert.Equal(local, desktop.Applied[^1]);
        _s.MediaSource = "online";
        File.Delete(local);
        _s.RemoteMediaConsented = false;
        Assert.False(await host.ShuffleAsync()); // no consent: the remote pool is never drawn
        Assert.Equal(5, desktop.Applied.Count);
    }

    [Fact]
    public async Task DayLimitMovesTheDesktopOffAndTheOffSwitchTakesEveryFile()
    {
        var stale = Remote("old.jpg");
        var fresh = Remote("new.jpg");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-23.5));
        var released = new List<string>();
        var desktop = new Desktop();
        var host = Host(desktop, Once(stale), released);
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        Assert.Equal(stale, desktop.Applied.Single());
        host.RemoteFetch = Once(fresh);
        Assert.True(await host.ShuffleAsync()); // only the stale one to show, but the fill runs
        await host.LastFill;
        Assert.True(await host.EnforceRemoteMaxAgeAsync());
        Assert.Equal(new[] { stale }, released);
        Assert.Equal(fresh, desktop.Applied[^1]);
        Assert.True(host.IsActive);
        host.RemoteFetch = (_, _) => Task.FromResult(new List<string>());
        Assert.True(await host.EnforceRemoteMaxAgeAsync(all: true));
        Assert.Equal(new[] { stale, fresh }, released);
        Assert.False(host.IsActive); // nothing else to show: the user's own came back
        Assert.Equal(1, desktop.Restores);
    }

    [Fact]
    public async Task NoUsableOriginalCoversAnOnlinePictureAndShutdownReleasesThePool()
    {
        var remote = Remote("on.jpg");
        var released = new List<string>();
        var desktop = new Desktop { RestoreWorks = false };
        var host = Host(desktop, Once(remote), released);
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        Assert.Equal(remote, desktop.Applied.Single());
        Assert.False(await host.DeactivateAsync());
        Assert.Equal("wallpaper-neutral.bmp", Path.GetFileName(desktop.Applied[^1]));
        Assert.True(File.Exists(desktop.Applied[^1]));
        Assert.NotEqual("", _s.WallpaperOriginalPath); // the next launch still gets its go
        await host.ShutdownAsync();
        Assert.Equal(new[] { remote }, released);
    }

    [Fact]
    public async Task OffSwitchAndShutdown_DeleteInFlightDownloads_AndFailedLocalRotationAppliesNeutralCover()
    {
        var inflight1 = Remote("inflight1.jpg");
        var started1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate1 = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new List<string>();
        var desktop = new Desktop();
        var host = Host(desktop, (_, _) => { started1.TrySetResult(); return gate1.Task; }, released);

        // 1. Off-switch (EnforceRemoteMaxAgeAsync(all: true)) discards in-flight downloads and cancels retry.
        Assert.False(await host.ShuffleAsync());
        await started1.Task;
        Assert.False(await host.EnforceRemoteMaxAgeAsync(all: true));
        gate1.SetResult(new() { inflight1 });
        await host.LastFill;
        await host.WhenIdle;
        Assert.False(host.IsActive);
        Assert.Empty(desktop.Applied);
        Assert.Equal(new[] { inflight1 }, released);

        // 2. Failed remote -> local rotation with deleted original applies neutral cover before releasing remote temp.
        var empty = Directory.CreateDirectory(Path.Combine(_dir, "empty")).FullName;
        var local = Path.Combine(_local, "local.jpg");
        File.WriteAllText(local, "fixture");
        var active = Remote("active.jpg");
        released.Clear();
        _s.WallpaperSourceFolder = empty;
        host.RemoteFetch = Once(active);
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        Assert.True(host.IsActive && desktop.Applied.Count == 1);
        _s.WallpaperSourceFolder = _local;
        desktop.RestoreWorks = false;
        desktop.AllowApply = p =>
        {
            if (Path.GetFileName(p) == "wallpaper-neutral.bmp") Assert.Empty(released);
            return !string.Equals(p, local, StringComparison.OrdinalIgnoreCase);
        };
        Assert.True(await host.EnforceRemoteMaxAgeAsync(all: true));
        Assert.False(host.IsActive);
        Assert.Equal("wallpaper-neutral.bmp", Path.GetFileName(desktop.Applied[^1]));
        Assert.True(File.Exists(desktop.Applied[^1]));
        Assert.Equal(new[] { active }, released);

        // 3. Shutdown deletes in-flight remote files that land after close.
        var inflight2 = Remote("inflight2.jpg");
        var started2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released2 = new List<string>();
        var desktop2 = new Desktop();
        var host2 = Host(desktop2, (_, _) => { started2.TrySetResult(); return gate2.Task; }, released2);
        _s.WallpaperSourceFolder = empty;
        Assert.False(await host2.ShuffleAsync());
        await started2.Task;
        Assert.True(await host2.ShutdownAsync());
        gate2.SetResult(new() { inflight2 });
        await host2.LastFill;
        await host2.WhenIdle;
        Assert.False(host2.IsActive);
        Assert.Empty(desktop2.Applied);
        Assert.Equal(new[] { inflight2 }, released2);
    }

    /// <summary>The CI red of 9 Dec (line 179 of the test above returned true): a download that lands while a cold
    /// activation runs is either in its snapshot or sees its retry flag, never neither, so the activation always
    /// reports nothing changed and the one retry puts the picture up (WPF holds _lock across Activate).</summary>
    [Fact]
    public async Task AFillLandingDuringAColdActivationAlwaysGetsTheOneRetry()
    {
        for (var i = 0; i < 200; i++)
        {
            var remote = Remote("race" + i + ".jpg");
            var desktop = new Desktop();
            var host = Host(desktop, Once(remote), new());
            Assert.False(await host.ShuffleAsync());
            await host.LastFill;
            await host.WhenIdle;
            Assert.Equal(remote, desktop.Applied.Single());
            Assert.True(host.IsActive);
        }
    }

    /// <summary>WPF Activate :138-212 runs the desktop check and the capture before the scan, the remote fill and the
    /// offer: a desktop that cannot be put back starts no download and no "media without the download" offer, and a
    /// warm online pool over an empty folder never says the library is empty.</summary>
    [Fact]
    public async Task ARefusedDesktopStartsNoDownloadAndAWarmPoolMakesNoEmptyOffer()
    {
        var asked = 0;
        var offers = 0;
        var desktop = new Desktop { Why = "slideshow" };
        var host = new WallpaperHost(desktop, () => offers++)
        {
            RemoteFetch = (_, _) => { asked++; return Task.FromResult(new List<string>()); },
            ReleaseRemote = _ => { },
            Settings = () => _s,
        };
        Assert.False(await host.ShuffleAsync());
        desktop.Why = null;
        desktop.Captured = null; // unreadable original: refused the same way
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        Assert.Equal(0, asked);
        Assert.Equal(0, offers);

        desktop.Captured = "original";
        Assert.False(await host.ShuffleAsync()); // both pools empty: the one offer
        await host.LastFill;
        await host.WhenIdle;
        Assert.Equal(1, offers);

        var warm = Remote("warm.jpg");
        host.RemoteFetch = Once(warm);
        Assert.False(await host.ShuffleAsync()); // still cold at the snapshot: this one may offer
        await host.LastFill;
        await host.WhenIdle;
        Assert.True(host.IsActive);
        await host.DeactivateAsync();
        var before = offers;
        Assert.True(await host.ShuffleAsync()); // warm online pool, empty folder: no offer
        Assert.Equal(before, offers);
    }

    /// <summary>WPF NeutralWallpaperPath :663: Windows' own default picture covers an online picture first; the dark
    /// file is only the fallback.</summary>
    [Fact]
    public async Task TheSystemDefaultPictureIsTheFirstNeutralCover()
    {
        var stock = Path.Combine(_dir, "img0.jpg");
        File.WriteAllText(stock, "fixture");
        var remote = Remote("cover.jpg");
        var desktop = new Desktop { RestoreWorks = false, Neutral = stock };
        var host = Host(desktop, Once(remote), new());
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        Assert.Equal(remote, desktop.Applied.Single());
        Assert.False(await host.DeactivateAsync());
        Assert.Equal(stock, desktop.Applied[^1]);
        Assert.False(host.IsActive);
        Assert.Equal("wallpaper-neutral.bmp", Path.GetFileName(WallpaperHost.NeutralPath(Path.Combine(_dir, "gone.jpg"), _dir)));
        Assert.Null(WallpaperHost.NeutralPath(null, null));
    }

    [Fact]
    public async Task AFailedOnlineApplyWithNoOriginalLeavesTheNeutralCover()
    {
        var half = Remote("half.jpg");
        var desktop = new Desktop { RestoreWorks = false, AllowApply = p => p != half };
        var host = Host(desktop, Once(half), new());
        Assert.False(await host.ShuffleAsync());
        await host.LastFill;
        await host.WhenIdle;
        // The refused write may have changed part of the desktop, so it cannot stay on it (licence 3.4).
        Assert.Equal("wallpaper-neutral.bmp", Path.GetFileName(desktop.Applied.Single()));
        Assert.False(host.IsActive);
    }
}
