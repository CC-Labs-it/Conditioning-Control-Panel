using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Tc;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.7 (746-12, owner 2026-12-07, CONTRACT.md scrolller-niches <c>pictures</c>): the desktop host carries
/// the T&amp;C Options pictures choice (keep the theme's pictures and add up to three niches, or only the picks) into the
/// Scrolller pool, through Core <c>TcMediaRules.SubsFor(niches, pictures)</c>; a picked niche's subs are drawn once per
/// changed ask. Mirrors WPF <c>TcHostService.Media.cs OnPictureNiches</c> and the WPF source pin in TcMediaRulesTests.</summary>
public sealed partial class GameWindowTests
{
    private const string TcOnlyFeet = "{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\"],\"pictures\":{\"keep\":false,\"niches\":[\"feet\"]}}";
    private const string TcKeepFeet = "{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\"],\"pictures\":{\"keep\":true,\"niches\":[\"feet\"]}}";

    [Fact]
    public void TcMedia_ThePicturesChoiceReachesThePool_OncePerChangedAsk() => RunTcMedia((_, w, _, pools) =>
    {
        CoreSettings.Current.MediaSource = "online";
        w.TcAskConsent = () => Task.FromResult(true);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var feet = TcMediaRules.CatalogSubs("feet");
        Assert.NotEmpty(feet);

        // Only the picks: no theme sub, and every sub one of the picked niche's.
        w.HandleMessage(TcOnlyFeet);
        var pool = pools.Last();
        Assert.NotEmpty(pool.Channels);
        Assert.All(pool.Channels, c => Assert.Contains(c, feet));
        Assert.DoesNotContain(pool.Channels, c => TcMediaRules.ThemeSubs["sissy"].Contains(c));
        Assert.True(pool.Channels.Count <= TcMediaRules.PictureSubsPerNiche);

        // The same ask again (a source switch, a consent press) keeps the pool it has: no second draw.
        var drawn = w.TcPictureSubs;
        w.HandleMessage(TcOnlyFeet);
        Assert.Same(drawn, w.TcPictureSubs);
        Assert.Equal(drawn, pools.Last().Channels);

        // Keep the theme's pictures: the theme's subs come back beside the picks.
        w.HandleMessage(TcKeepFeet);
        Assert.NotSame(drawn, w.TcPictureSubs);
        var kept = pools.Last().Channels;
        Assert.Contains(TcMediaRules.ThemeSubs["sissy"][0], kept);
        Assert.Contains(kept, c => feet.Contains(c));

        // No pictures field = the theme's own, as before.
        w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\"]}");
        Assert.Equal(TcMediaRules.ThemeSubs["sissy"], pools.Last().Channels);
    });

    [Fact]
    public void TcMedia_TheHostPassesThePicturesChoiceToTheRule()
    {
        var src = File.ReadAllText(Path.Combine(TcRepoRoot(), "CCP.Avalonia", "Views", "Games", "GameWindow.Tc.Media.cs"));
        Assert.Contains("TcMediaRules.SubsFor(_tcNiches, f.Pictures)", src);
        Assert.Contains("var key = TcPictureAskKey(niches, f.Pictures);", src);
        Assert.Equal("sissy|=feet,milf", GameWindow.TcPictureAskKey(new[] { "sissy" }, new TcPictures(false, new[] { "feet", "milf" })));
        Assert.Equal("bimbo,drone|+curvy", GameWindow.TcPictureAskKey(new[] { "bimbo", "drone" }, new TcPictures(true, new[] { "curvy" })));
        Assert.Equal("sissy", GameWindow.TcPictureAskKey(new[] { "sissy" }, null));
    }

    private static string TcRepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
