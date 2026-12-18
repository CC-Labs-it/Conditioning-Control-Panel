using System;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LocalRecoveryTests
{
    [Fact]
    public void WindowsTrashOnlyRequestsRecyclingOnAFixedDrive()
    {
        var calls = 0;
        bool Recycle(string _) { calls++; return true; }
        TrashBin.RecycleLocal(@"C:\local.ccp", _ => DriveType.Fixed, Recycle);
        Assert.Throws<IOException>(() => TrashBin.RecycleLocal(@"\\host\share\x.ccp", _ => DriveType.Fixed, Recycle));
        Assert.Throws<IOException>(() => TrashBin.RecycleLocal(@"E:\x.ccp", _ => DriveType.Removable, Recycle));
        Assert.Throws<IOException>(() => TrashBin.RecycleLocal(@"Y:\x.ccp", _ => DriveType.Network, Recycle));
        Assert.Throws<IOException>(() => TrashBin.RecycleLocal(@"C:\x.ccp", _ => DriveType.Fixed, _ => false));
        Assert.Equal(1, calls);
    }

    private sealed class Desktop : IWallpaperPlatform
    {
        public bool Accept;
        public string? Snapshot;
        public string? Capture() => null;
        public bool Apply(string path) => false;
        public bool Restore(string snapshot) { Snapshot = snapshot; return Accept; }
    }

    [Fact]
    public async Task FailedResetRestorationSurvivesFreshSettingsAndIsReadOnLaunch()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-reset-desktop-").FullName;
        try
        {
            var desk = new Desktop();
            var old = new AppSettings { WallpaperOriginalPath = "picture and style" };
            await WallpaperHead.PrepareResetAsync(dir, old, new WallpaperHost(desk) { Settings = () => old });
            Assert.Equal("picture and style", desk.Snapshot);
            var fresh = new AppSettings();
            WallpaperHead.ReadResetWallpaper(dir, fresh);
            Assert.Equal("picture and style", fresh.WallpaperOriginalPath);
            desk.Accept = true;
            desk.Snapshot = null;
            await WallpaperHead.RestoreOnLaunch(new WallpaperHost(desk) { Settings = () => fresh }, dir);
            Assert.Equal("picture and style", desk.Snapshot);
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
