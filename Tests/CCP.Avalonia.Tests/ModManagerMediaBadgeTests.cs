using System;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// E12-2: the Mod Manager's "media" badge reads WPF's rule (Dialogs/ModPackCatalog.cs:181-195): nothing without a pack
/// service or on a full install, otherwise the pack is not installed by the service's own test, stamp AND payload.
/// </summary>
public sealed class ModManagerMediaBadgeTests : IDisposable
{
    private readonly Func<(bool FullInstall, Func<string, bool> IsInstalled)?> _old = ModPickerCatalog.PackService;
    private readonly Func<string, InstalledPackStamp?>? _oldStamp = CoreReleaseContent.StampProvider;

    public void Dispose()
    {
        ModPickerCatalog.PackService = _old;
        CoreReleaseContent.StampProvider = _oldStamp;
    }

    [Fact]
    public void A_stamped_pack_whose_payload_is_gone_still_needs_its_media()
    {
        // The stamp is there (the old check said "installed"), the payload is not: WPF shows the badge.
        CoreReleaseContent.StampProvider = _ => new InstalledPackStamp { ContentVersion = 1, Sha256 = "x" };
        ModPickerCatalog.PackService = () => (false, _ => false);
        Assert.True(ModPickerCatalog.NeedsDownload(BuiltInMods.BambiSleepId));
    }

    [Fact]
    public void No_badge_without_a_service_on_a_full_install_when_installed_or_for_ccp_default()
    {
        ModPickerCatalog.PackService = () => null;
        Assert.False(ModPickerCatalog.NeedsDownload(BuiltInMods.BambiSleepId));

        ModPickerCatalog.PackService = () => (true, _ => false);
        Assert.False(ModPickerCatalog.NeedsDownload(BuiltInMods.BambiSleepId));

        ModPickerCatalog.PackService = () => (false, id => id == CoreReleaseContent.PackModBambi);
        Assert.False(ModPickerCatalog.NeedsDownload(BuiltInMods.BambiSleepId));
        Assert.True(ModPickerCatalog.NeedsDownload(BuiltInMods.SissyHypnoId));

        ModPickerCatalog.PackService = () => (false, _ => false);
        Assert.False(ModPickerCatalog.NeedsDownload(BuiltInMods.CCPDefaultId));
        Assert.False(ModPickerCatalog.NeedsDownload(null));
    }

    [Fact]
    public void A_service_that_throws_shows_no_badge()
    {
        ModPickerCatalog.PackService = () => (false, _ => throw new InvalidOperationException());
        Assert.False(ModPickerCatalog.NeedsDownload(BuiltInMods.BambiSleepId));
    }
}
