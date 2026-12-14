using System;
using System.IO;
using ConditioningControlPanel.Services.Billboard.Promo;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>Home opens on the partner offer once per version, and the switch that stops it.</summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class PromoPaneTests
{
    // ---- once per version ---------------------------------------------------------------------

    [Fact]
    public void The_first_launch_after_an_update_is_due()
    {
        Assert.True(PromoPaneRule.IsDue(true, "7.4.5", "", "7.4.6"));
        Assert.True(PromoPaneRule.IsDue(true, "7.4.5", "7.4.5", "7.4.6"));
    }

    [Fact]
    public void It_happens_once_per_version_and_again_on_the_next_one()
    {
        // The launches of one install, with the two stamps moving the way the app moves them.
        string seen = "7.4.5", spent = "";
        bool Launch(string version, bool whatsNewCloses = true)
        {
            bool due = PromoPaneRule.IsDue(true, seen, spent, version);
            spent = version;
            if (whatsNewCloses) seen = version;
            return due;
        }

        Assert.True(Launch("7.4.6", whatsNewCloses: false)); // closed the app with the notes still up
        Assert.False(Launch("7.4.6"));
        Assert.False(Launch("7.4.6"));
        Assert.True(Launch("7.4.7"));
        Assert.False(Launch("7.4.7"));
    }

    [Fact]
    public void A_fresh_install_a_normal_launch_and_the_switch_off_are_never_due()
    {
        Assert.False(PromoPaneRule.IsDue(true, "", "", "7.4.6"));
        Assert.False(PromoPaneRule.IsDue(true, null, null, "7.4.6"));
        Assert.False(PromoPaneRule.IsDue(true, "7.4.6", "", "7.4.6"));
        Assert.False(PromoPaneRule.IsDue(false, "7.4.5", "", "7.4.6"));
    }

    [Fact]
    public void The_switch_starts_on_and_both_settings_survive_a_save()
    {
        var fresh = new Models.AppSettings();
        Assert.True(fresh.PromoPaneAfterUpdate);
        Assert.Equal("", fresh.PromoPaneVersion);
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<Models.AppSettings>(
            Newtonsoft.Json.JsonConvert.SerializeObject(new Models.AppSettings { PromoPaneAfterUpdate = false, PromoPaneVersion = "7.4.6" }))!;
        Assert.False(back.PromoPaneAfterUpdate);
        Assert.Equal("7.4.6", back.PromoPaneVersion);
    }

    /// <summary>What's New stamps LastSeenVersion, so the promo check has to read it first.</summary>
    [Fact]
    public void The_launch_check_runs_before_whats_new()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "MainWindow"))) dir = dir.Parent;
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "ConditioningControlPanel", "MainWindow", "MainWindow.xaml.cs"));
        int promo = code.IndexOf("QueuePromoPane();", StringComparison.Ordinal);
        int notes = code.IndexOf("ShowWhatsNewIfNeeded();", StringComparison.Ordinal);
        Assert.True(promo > 0 && promo < notes);
    }

    /// <summary>The off switch sits on the Updates page and starts on.</summary>
    [Fact]
    public void The_updates_page_carries_the_switch() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = new Views.Controls.AppSettingsSections.UpdatesSettingsSection();
        var label = Assert.Single(RowsRender.Check(page, "settings-updates", before: _ => page.ChkPromoAfterUpdate.IsChecked = true));
        Assert.Equal("Show the partner offer after an update", label.Text);
        Assert.True(label.IsOn);
    });
}
