using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Skill art missing (a mod or install with no skills/&lt;id&gt;.png): WPF MainWindow.Enhancements.cs blurs a
/// locked node's tier gradient as it blurs locked art (:965-972, BlurEffect Radius 8), and a secret card falls back to
/// EmojiImage.Get(skill.Icon), which is null for every secret's emoji pair, so the card shows no icon (:1873-1891).</summary>
public sealed class EnhancementsNoArtTests
{
    private static uint[] Pixels(Bitmap bitmap)
    {
        int w = bitmap.PixelSize.Width, h = bitmap.PixelSize.Height;
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(w * h * 4);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, w, h), buffer, w * h * 4, w * 4);
            var pixels = new int[w * h];
            System.Runtime.InteropServices.Marshal.Copy(buffer, pixels, 0, pixels.Length);
            return pixels.Select(p => unchecked((uint)p)).ToArray();
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }

    private static void Still(Control target, int w, int h, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        using var bitmap = new RenderTargetBitmap(new PixelSize(w, h));
        bitmap.Render(target);
        bitmap.Save(System.IO.Path.Combine(dir, name));
    }

    private static Task WithSettings(Action<AppSettings> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        try
        {
            var s = CoreSettings.Current;
            s.MotionLevel = MotionLevel.Off;
            s.SkillPoints = 1000;
            s.NightTimeUsageCount = 10;                       // night_shift revealed
            s.EarlyMorningUsageCount = 0;
            s.UnlockedSkills = new List<string> { "pink_hours", "sparkle_boost_1" };
            body(s);
        }
        finally { CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    /// <summary>Preview bug 19: every Skill Tree icon carries settled snow. A node is a plain rounded Border with no name
    /// and no hand of its own, so the snow finder skipped all of them; each node is a ledge on purpose.</summary>
    [Fact]
    public Task Every_Skill_Tree_icon_is_a_ledge() => WithSettings(s =>
    {
        var tab = new EnhancementsTabView();
        var skills = new[] { "lucky_bimbo", "sparkle_boost_2", "pink_hours" }.Select(id => SkillDefinition.All.Single(x => x.Id == id)).ToList();
        foreach (var k in skills) tab.ArtCache[k.Id] = null;       // locked, purchasable and owned
        var nodes = skills.Select(tab.Node).ToList();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        foreach (var n in nodes) row.Children.Add(n);
        var layer = new Border { IsHitTestVisible = false };
        var root = new Grid { Width = 700, Height = 400, Children = { row, layer } };
        var window = new Window { Width = 700, Height = 400, Content = root };
        window.Show();
        try
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var found = new List<ConditioningControlPanel.Avalonia.Views.Overlays.SnowEdges.Found>();
            ConditioningControlPanel.Avalonia.Views.Overlays.SnowEdges.Find(root, layer, found);
            foreach (var n in nodes)
            {
                var clip = n.GetLogicalChildren().OfType<Border>().Single(b => b.ClipToBounds);
                var edge = Assert.Single(found, f => ReferenceEquals(f.Element, clip));
                Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.SnowEdges.IsCovered(root, clip, edge.Bounds));
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task LockedNodeWithoutArtBlursItsTierGradient() => WithSettings(s =>
    {
        var tab = new EnhancementsTabView();
        var locked = SkillDefinition.All.Single(x => x.Id == "lucky_bimbo");       // prerequisite not owned
        var buyable = SkillDefinition.All.Single(x => x.Id == "sparkle_boost_2");  // sparkle_boost_1 owned, SP enough
        Assert.False(SkillTreeRules.HasSkill(s, locked.Id) || SkillTreeRules.CanPurchaseSkill(s, locked.Id));
        Assert.True(SkillTreeRules.CanPurchaseSkill(s, buyable.Id));
        tab.ArtCache[locked.Id] = null;
        tab.ArtCache[buyable.Id] = null;
        tab.ArtCache["pink_hours"] = null;

        // Locked: the tier gradient comes baked and blurred, laid over the image row with the blur's reach as a
        // negative margin; never an Effect.
        var node = tab.Node(locked);
        Assert.DoesNotContain(node.GetLogicalDescendants().OfType<Control>().Prepend(node), c => c.Effect != null);
        var art = Assert.Single(node.GetLogicalDescendants().OfType<Image>());
        var baked = Assert.IsAssignableFrom<Bitmap>(tab.BakedArt[$"tier:{locked.Tier}"]);
        Assert.Same(baked, art.Source);
        Assert.Equal(new Thickness(-EnhancementsTabView.LockedBlurReach), art.Margin);
        Assert.Equal(0, Grid.GetRow(art));
        Assert.Same(baked, Assert.Single(tab.Node(locked).GetLogicalDescendants().OfType<Image>()).Source);  // baked once per tier

        // The baked gradient is opaque inside, soft at its edge (about half alpha on the shape's edge) and gone
        // past the reach: what a BlurEffect does to a filled shape over a transparent surround.
        var px = Pixels(baked);
        int w = baked.PixelSize.Width, h = baked.PixelSize.Height;
        double scale = w / (156 + 2 * EnhancementsTabView.LockedBlurReach);
        int edgeX = (int)Math.Round(EnhancementsTabView.LockedBlurReach * scale), midY = h / 2;
        byte Alpha(int x, int y) => (byte)(px[y * w + x] >> 24);
        Assert.Equal(255, Alpha(w / 2, midY));
        Assert.InRange(Alpha(edgeX, midY), 90, 170);
        Assert.Equal(0, Alpha(0, midY));
        Assert.Equal(0, Alpha(w / 2, 0));

        // Purchasable and owned nodes keep the sharp gradient (WPF blurs only when locked).
        foreach (var open in new[] { tab.Node(buyable), tab.Node(SkillDefinition.All.Single(x => x.Id == "pink_hours")) })
        {
            Assert.Empty(open.GetLogicalDescendants().OfType<Image>());
            Assert.Contains(open.GetLogicalDescendants().OfType<Border>(), b => b.Background is LinearGradientBrush);
        }

        // No outline on any node (WPF :826-872 computes borderColor and never assigns it); only the glows mark
        // state: LimeGreen 18 at 0.6 owned, HotPink 15 at 0.7 purchasable, none locked.
        (Color color, double blur, double opacity)? Glow(Control n)
        {
            var g = n.GetLogicalDescendants().OfType<Border>().SingleOrDefault(b => b.BoxShadow.Count > 0);
            return g is null ? null : (g.BoxShadow[0].Color, g.BoxShadow[0].Blur, g.Opacity);
        }
        var nodes = new Control[] { tab.Node(locked), tab.Node(buyable), tab.Node(SkillDefinition.All.Single(x => x.Id == "pink_hours")) };
        foreach (var n in nodes)
        {
            var clip = Assert.Single(n.GetLogicalDescendants().OfType<Border>(), b => b.ClipToBounds && b.CornerRadius == new CornerRadius(10));
            Assert.Equal(default, clip.BorderThickness);
            Assert.Null(clip.BorderBrush);
        }
        Assert.Null(Glow(nodes[0]));
        Assert.Equal((Colors.HotPink, 15d, 0.7), Glow(nodes[1]));
        Assert.Equal((Colors.LimeGreen, 18d, 0.6), Glow(nodes[2]));

        // Still: locked (blurred) beside purchasable and owned (sharp), on the tree's own #151528.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Margin = new Thickness(24) };
        row.Children.Add(tab.Node(locked));
        row.Children.Add(tab.Node(buyable));
        row.Children.Add(tab.Node(SkillDefinition.All.Single(x => x.Id == "pink_hours")));
        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x28)), Child = row };
        var window = new Window { Width = 580, Height = 190, Content = host };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try { Still(host, 580, 190, "skill-nodes-no-art-locked-vs-open.png"); }
        finally { window.Close(); }
    });

    [Fact]
    public Task SecretCardWithoutArtShowsNoIcon() => WithSettings(s =>
    {
        var tab = new EnhancementsTabView();
        var night = SkillDefinition.All.Single(x => x.Id == "night_shift");
        Assert.True(SkillTreeRules.IsSecretSkillAvailable(s, night.Id));

        var withArt = tab.SecretSkillCard(night);                 // skills/night_shift.png ships: the art shows
        Assert.Single(withArt.GetLogicalDescendants().OfType<Image>());

        tab.ArtCache[night.Id] = null;
        var card = tab.SecretSkillCard(night);
        Assert.Empty(card.GetLogicalDescendants().OfType<Image>());
        // No skill icon: the only glyph left is the price's diamond.
        Assert.All(card.GetLogicalDescendants().OfType<IconGlyph>(), g => Assert.Equal(FluentIcons.Common.Symbol.Diamond, g.Kind));
        var body = Assert.IsType<Grid>(((Border)card).Child);
        var only = Assert.Single(body.Children);
        Assert.Equal(1, Grid.GetColumn(only));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        row.Children.Add(withArt);
        row.Children.Add(card);
        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x28)), Child = row };
        var window = new Window { Width = 420, Height = 100, Content = host };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try { Still(host, 420, 100, "secret-card-art-vs-no-art.png"); }
        finally { window.Close(); }
    });
}
