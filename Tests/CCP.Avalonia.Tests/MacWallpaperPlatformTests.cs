using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

// Every screen, file and journal is in memory. Never instantiate the AppKit backend.
public sealed class MacWallpaperPlatformTests
{
    private static readonly string First = Path.GetFullPath("original one.png");
    private static readonly string Second = Path.GetFullPath("original two.jpg");
    private static readonly string Image = Path.GetFullPath("Studio's pick #1.jpg");

    private sealed class Desktop : IMacWallpaperDesktop
    {
        internal MacScreen[] Screens =
        [
            new("left", new(First, 2, false)),
            new("right", new(Second, 3, true))
        ];
        internal string? Journal, Fail, Missing;
        internal int Writes;
        internal bool DiskFull, WriteBeforeJournal;
        public string? SpaceVersion { get; set; } = "first";

        internal MacWallpaperPlatform Open() => new(this, () => Journal,
            data => Journal = DiskFull ? throw new IOException() : data,
            path => path != Missing);

        public MacScreen[] Read() => Screens.ToArray();

        public bool Set(string display, MacPicture picture)
        {
            Writes++;
            WriteBeforeJournal |= Journal == null;
            if (display == Fail) return false;
            Screens = Screens.Select(s => s.Id == display ? s with { Picture = picture } : s).ToArray();
            return true;
        }
    }

    [Fact]
    public void NoAutomaticSetterOrWriteWithoutAStudioCapture()
    {
        var desktop = new Desktop();
        var platform = desktop.Open();
        Assert.Null(platform.Capture());
        Assert.False(platform.Apply(Image));
        Assert.False(platform.Apply(Image, WallpaperFit.Fill));
        Assert.False(platform.Restore("foreign profile marker"));
        Assert.Null(desktop.Journal);
        Assert.Equal(0, desktop.Writes);
    }

    [Theory]
    [InlineData(WallpaperFit.Center, 2, false)]
    [InlineData(WallpaperFit.Fill, 3, true)]
    [InlineData(WallpaperFit.Fit, 3, false)]
    [InlineData(WallpaperFit.Stretch, 1, false)]
    public void RelaunchRestoresBothOriginalPicturesAndFitsByDisplay(WallpaperFit fit, int scale, bool clip)
    {
        var desktop = new Desktop();
        var original = desktop.Read();
        var platform = desktop.Open();
        string handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.DoesNotContain("original", handle);
        Assert.True(platform.Apply(Image, fit));
        Assert.False(desktop.WriteBeforeJournal);
        Assert.All(desktop.Screens, s => Assert.Equal(new MacPicture(Image, scale, clip), s.Picture));
        Array.Reverse(desktop.Screens);
        var relaunched = desktop.Open();
        Assert.False(relaunched.Restore(handle + "x"));
        Assert.True(relaunched.Restore(handle));
        Assert.Equal(original.Reverse().ToArray(), desktop.Screens);
        Assert.Null(desktop.Journal);
    }

    [Fact]
    public void RotationKeepsFitAndAnIndependentDesktopChangeWins()
    {
        var desktop = new Desktop();
        var platform = desktop.Open();
        string handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Windows));
        Assert.Equal(new MacPicture(Image, 2, false), desktop.Screens[0].Picture);
        Assert.Equal(new MacPicture(Image, 3, true), desktop.Screens[1].Picture);
        Assert.True(platform.Apply(Path.GetFullPath("new.png"), WallpaperFit.Center));
        var external = new MacPicture(Path.GetFullPath("other.jpg"), 1, false);
        desktop.Screens[0] = new("left", external);
        Assert.False(platform.Apply(Image, WallpaperFit.Fill));
        Assert.True(platform.Restore(handle));
        Assert.Equal(external, desktop.Screens[0].Picture);
        Assert.Equal(Second, desktop.Screens[1].Picture.Path);
        Assert.Null(desktop.Journal);
        Assert.NotNull(desktop.Open().CaptureForCollage());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpaceSwitchRetainsTheOriginalEvenWhenTheOtherSpaceAlreadyShowsIt(bool same)
    {
        var desktop = new Desktop();
        var original = desktop.Read();
        var platform = desktop.Open();
        var handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        var owned = desktop.Screens[0];
        desktop.SpaceVersion = "another";
        Assert.False(platform.Apply(Image, WallpaperFit.Center));
        var other = same ? original[0] : new MacScreen("left", new(Path.GetFullPath("other.jpg"), 1, false));
        desktop.Screens[0] = other;
        Assert.True(platform.Restore(handle));
        Assert.NotNull(desktop.Journal);
        Assert.Null(desktop.Open().CaptureForCollage());
        Assert.Equal(other, desktop.Screens[0]);
        Assert.Equal(original[1], desktop.Screens[1]);
        desktop.Screens[0] = owned;
        desktop.SpaceVersion = "return";
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(original, desktop.Screens);
        Assert.Null(desktop.Journal);
        Assert.Equal(4, desktop.Writes);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void UncertainSpaceKeepsTheRecoveryRecordBeforeAndAfterCommit(bool pendingOnly, bool sameFile)
    {
        var desktop = new Desktop();
        string? pending = null;
        var platform = new MacWallpaperPlatform(desktop, () => desktop.Journal,
            data => { pending ??= data; desktop.Journal = data; }, _ => true);
        var handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        var owned = desktop.Screens[0];
        if (pendingOnly) desktop.Journal = Assert.IsType<string>(pending);
        desktop.SpaceVersion = "another-process";
        var untouched = owned with { Picture = new MacPicture(sameFile ? Image : First, 1, false) };
        desktop.Screens[0] = untouched;
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(untouched, desktop.Screens[0]);
        Assert.NotNull(desktop.Journal);
        desktop.Screens[0] = owned;
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(new MacPicture(First, 2, false), desktop.Screens[0].Picture);
        Assert.Null(desktop.Journal);
        Assert.Equal(4, desktop.Writes);
    }

    [Fact]
    public void APartialNativeWriteRollsBackBeforeReturning()
    {
        var desktop = new Desktop { Fail = "right" };
        var original = desktop.Read();
        var platform = desktop.Open();
        Assert.NotNull(platform.CaptureForCollage());
        Assert.False(platform.Apply(Image, WallpaperFit.Fill));
        Assert.Equal(original, desktop.Screens);
        Assert.Equal(3, desktop.Writes);
        Assert.Null(desktop.Journal);
    }

    [Fact]
    public void MissingOriginalRetainsTheJournalUntilItCanBeRestored()
    {
        var desktop = new Desktop();
        var platform = desktop.Open();
        string handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        desktop.Missing = First;
        Assert.False(platform.Restore(handle));
        Assert.NotNull(desktop.Journal);
        Assert.Equal(Second, desktop.Screens[1].Picture.Path);
        desktop.Missing = null;
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(First, desktop.Screens[0].Picture.Path);
        Assert.Null(desktop.Journal);
    }

    [Fact]
    public void ReconnectedMonitorCanBeRestoredWithoutRewritingTheOther()
    {
        var desktop = new Desktop();
        var platform = desktop.Open();
        string handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        var disconnected = desktop.Screens[1];
        desktop.Screens = [desktop.Screens[0]];
        Assert.False(platform.Restore(handle));
        Assert.NotNull(desktop.Journal);
        desktop.Screens = [disconnected, desktop.Screens[0]];
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(Second, desktop.Screens[0].Picture.Path);
        Assert.Equal(First, desktop.Screens[1].Picture.Path);
        Assert.Equal(4, desktop.Writes);
    }

    [Fact]
    public void InvalidSnapshotsAndUnrestorableDesktopsNeverWrite()
    {
        var desktop = new Desktop { Journal = "not json" };
        var platform = desktop.Open();
        Assert.False(platform.Restore("mac-wallpaper-invalid"));
        Assert.Null(platform.CaptureForCollage());
        desktop.Journal = null;
        desktop.Missing = First;
        Assert.Null(platform.CaptureForCollage());
        desktop.Missing = null;
        desktop.Screens[1] = new("right", new(Path.GetFullPath("dynamic.heic"), 0, true));
        Assert.NotNull(platform.WhyNotWritable());
        Assert.Null(platform.CaptureForCollage());
        Assert.Equal(0, desktop.Writes);
    }

    [Fact]
    public void NoNativeWriteAfterAStorageFailureOrUnsupportedRequest()
    {
        var desktop = new Desktop();
        var platform = desktop.Open();
        Assert.NotNull(platform.CaptureForCollage());
        Assert.False(platform.Apply("https://example.invalid/a.png", WallpaperFit.Fill));
        Assert.False(platform.Apply(Image, WallpaperFit.Span));
        desktop.Missing = First;
        Assert.False(platform.Apply(Image, WallpaperFit.Center));
        desktop.Missing = null;
        desktop.DiskFull = true;
        Assert.False(platform.Apply(Image, WallpaperFit.Center));
        Assert.Equal(0, desktop.Writes);
        Assert.Null(desktop.Journal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetryAfterPartialWriteKeepsTheOriginalHandleAndOptions(bool rotating)
    {
        var desktop = new Desktop();
        var original = desktop.Read();
        var platform = desktop.Open();
        var handle = Assert.IsType<string>(platform.CaptureForCollage());
        if (rotating) Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        desktop.Fail = "right";
        Assert.False(platform.Apply(Path.GetFullPath("next.jpg"), WallpaperFit.Center));
        if (rotating) Assert.NotNull(desktop.Journal); // The right display still needs to be restored.
        else Assert.Null(desktop.Journal);
        desktop.Fail = null;
        Assert.True(platform.Apply(Image, WallpaperFit.Fit));
        Assert.All(desktop.Screens, s => Assert.Equal(new MacPicture(Image, 3, false), s.Picture));
        Assert.True(platform.Restore(handle));
        Assert.Equal(original, desktop.Screens);
        Assert.Null(desktop.Journal);
        Assert.False(desktop.WriteBeforeJournal);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(1, true)]
    public void PendingJournalLeavesAManualFitChangeOnTheSameImageAlone(int scale, bool clip)
    {
        var desktop = new Desktop();
        string? pending = null;
        var platform = new MacWallpaperPlatform(desktop, () => desktop.Journal,
            data => { pending ??= data; desktop.Journal = data; }, _ => true);
        var handle = Assert.IsType<string>(platform.CaptureForCollage());
        Assert.True(platform.Apply(Image, WallpaperFit.Fill));
        desktop.Journal = Assert.IsType<string>(pending); // Interrupted before commit.
        MacPicture changed = new(Image, scale, clip);
        desktop.Screens[0] = new("left", changed);
        Assert.True(desktop.Open().Restore(handle));
        Assert.Equal(changed, desktop.Screens[0].Picture);
        Assert.Equal(new MacPicture(Second, 3, true), desktop.Screens[1].Picture);
        Assert.Null(desktop.Journal);
    }
}
