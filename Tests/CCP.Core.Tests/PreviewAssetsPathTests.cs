using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Preview bug 36, the owner's option A (survey, 13 December): the preview copies the WPF profile, and a copied custom
/// assets path that names WPF's own default folder made the preview read, write and sweep the WPF app's media. That
/// copied path is now ignored, once, so the preview uses its own copy; a library the player keeps elsewhere stays shared.
/// Nothing is moved or deleted in either folder, and the Scrolller sweep never reaches into the WPF profile.
/// </summary>
[Collection(SessionStatics.Name)]   // the Scrolller cache seams are process-wide
public sealed class PreviewAssetsPathTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ccp-preview-assets-" + Guid.NewGuid().ToString("N"));
    private string Wpf => Path.Combine(_base, "Local", PreviewProfile.WpfFolderName);
    private string WpfAssets => Path.Combine(Wpf, "assets");
    private string PreviewData => Path.Combine(_base, "Local", PreviewProfile.FolderName);

    public void Dispose()
    {
        ScrolllerDiskCache.ResetForTests();
        ScrolllerDiskCache.RootProvider = () => null;
        ScrolllerDiskCache.RootsFileProvider = () => null;
        ScrolllerDiskCache.SeedRootsProvider = () => Array.Empty<string>();
        ScrolllerDiskCache.ForeignProfileProvider = () => null;
        try { Directory.Delete(_base, true); } catch { }
    }

    private static AppSettings With(string custom) => new() { CustomAssetsPath = custom };

    [Theory]
    [InlineData("")]
    [InlineData("sep")]
    public void A_copied_WPF_default_path_is_dropped_once_on_the_preview(string tail)
    {
        Directory.CreateDirectory(WpfAssets);
        var marker = Path.Combine(WpfAssets, "keep.png");
        File.WriteAllBytes(marker, new byte[] { 1 });
        var s = With(WpfAssets + (tail == "sep" ? Path.DirectorySeparatorChar.ToString() : ""));
        Assert.True(PreviewProfile.HealCopiedAssetsPath(s, previewActive: true, Wpf));
        Assert.Equal("", s.CustomAssetsPath);
        Assert.False(PreviewProfile.HealCopiedAssetsPath(s, previewActive: true, Wpf));   // healed once
        Assert.True(File.Exists(marker));                                                  // nothing moved or deleted
    }

    [Fact]
    public void The_same_path_in_other_letter_case_is_the_WPF_default_too()
    {
        var s = With(WpfAssets.ToUpperInvariant());
        Assert.Equal(OperatingSystem.IsWindows(), PreviewProfile.HealCopiedAssetsPath(s, previewActive: true, Wpf));
    }

    [Fact]
    public void A_library_kept_elsewhere_stays_shared()
    {
        foreach (var other in new[] { Path.Combine(_base, "D", "CCP media"), Path.Combine(Wpf, "assets-old"), Path.Combine(WpfAssets, "images") })
        {
            var s = With(other);
            Assert.False(PreviewProfile.HealCopiedAssetsPath(s, previewActive: true, Wpf));
            Assert.Equal(other, s.CustomAssetsPath);
        }
    }

    [Fact]
    public void No_custom_path_stays_empty()
    {
        var s = With("");
        Assert.False(PreviewProfile.HealCopiedAssetsPath(s, previewActive: true, Wpf));
        Assert.Equal("", s.CustomAssetsPath);
    }

    [Fact]
    public void Outside_the_preview_profile_nothing_changes()
    {
        var s = With(WpfAssets);
        Assert.False(PreviewProfile.HealCopiedAssetsPath(s, previewActive: false, Wpf));
        Assert.Equal(WpfAssets, s.CustomAssetsPath);
    }

    /// <summary>The preview's cache sweep keeps to its own folders: a remembered or seeded cache folder inside the WPF
    /// profile (copied with the profile, or used before the heal) is neither listed nor purged.</summary>
    [Fact]
    public void The_preview_sweep_never_touches_the_WPF_cache()
    {
        var own = Path.Combine(PreviewData, "assets", ScrolllerDiskCache.FolderName);
        var wpfCache = Path.Combine(WpfAssets, ScrolllerDiskCache.FolderName);
        var oldOwn = Path.Combine(_base, "Local", "elsewhere", ScrolllerDiskCache.FolderName);
        Directory.CreateDirectory(wpfCache);
        Directory.CreateDirectory(oldOwn);
        var wpfFile = Path.Combine(wpfCache, ScrolllerDiskCache.FileNameFor("https://images.scrolller.com/a.jpg"));
        var oldFile = Path.Combine(oldOwn, ScrolllerDiskCache.FileNameFor("https://images.scrolller.com/b.jpg"));
        File.WriteAllBytes(wpfFile, new byte[16]);
        File.WriteAllBytes(oldFile, new byte[16]);
        var rootsFile = Path.Combine(PreviewData, ScrolllerDiskCache.RootsFileName);
        Directory.CreateDirectory(PreviewData);
        File.WriteAllText(rootsFile, "[" + string.Join(",", new[] { wpfCache, oldOwn }.Select(p => Newtonsoft.Json.JsonConvert.ToString(p))) + "]");

        ScrolllerDiskCache.ResetForTests();
        ScrolllerDiskCache.RootProvider = () => own;
        ScrolllerDiskCache.RootsFileProvider = () => rootsFile;
        ScrolllerDiskCache.SeedRootsProvider = () => new[] { wpfCache };
        ScrolllerDiskCache.ForeignProfileProvider = () => Wpf;

        Assert.DoesNotContain(ScrolllerDiskCache.KnownRoots(), r => r.StartsWith(Wpf, StringComparison.OrdinalIgnoreCase));
        ScrolllerDiskCache.SweepOldRoots(offSwitch: false);
        Assert.True(File.Exists(wpfFile));    // the WPF app's own download stays
        Assert.False(File.Exists(oldFile));   // the preview's own old folder is still swept as before

        // Outside the preview (no foreign profile) the old behaviour holds: a remembered folder is swept.
        ScrolllerDiskCache.ForeignProfileProvider = () => null;
        Assert.Contains(ScrolllerDiskCache.KnownRoots(), r => r.StartsWith(Wpf, StringComparison.OrdinalIgnoreCase));
    }
}
