using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Features/AdaptiveSideArt.cs: below CollapseBelow the last column goes to zero, its
/// art hides and the settings column's MaxWidth lifts; it comes back only past threshold + 48 (#1321).</summary>
public sealed class AdaptiveSideArtTests
{
    [Fact]
    public async Task ResizingAHostAcrossTheThresholdCollapsesAndRestoresTheArtColumn()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

            // The shape the ported views carry in their XAML: settings capped at 780 beside the art, 700 as on WPF.
            // (Studio pages are rows:RoomyPage now, so no page of theirs can stand in here.)
            var art = new Border { Name = "SideArt" };
            var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(3, GridUnitType.Star) { MaxWidth = 780 }, new ColumnDefinition(2, GridUnitType.Star) }, Children = { new Border(), art } };
            Grid.SetColumn(art, 1);
            AdaptiveSideArt.SetCollapseBelow(grid, 700);
            var host = new Window { Width = 1100, Height = 800, Content = grid };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                var artCol = grid.ColumnDefinitions[^1];
                var settingsCol = grid.ColumnDefinitions[0];

                void Resize(double w) { host.Width = w; Dispatcher.UIThread.RunJobs(); }

                Assert.True(art.IsVisible);
                Assert.Equal(780, settingsCol.MaxWidth);

                Resize(600);
                Assert.True(grid.Bounds.Width < 700);
                Assert.False(art.IsVisible);
                Assert.Equal(0, artCol.Width.Value);
                Assert.True(double.IsPositiveInfinity(settingsCol.MaxWidth));

                // Hysteresis: just past the threshold but inside WidenMargin stays compact.
                Resize(720 + (host.Width - grid.Bounds.Width));
                Assert.InRange(grid.Bounds.Width, 700, 700 + AdaptiveSideArt.WidenMargin - 1);
                Assert.False(art.IsVisible);

                Resize(1100);
                Assert.True(art.IsVisible);
                Assert.Equal(new GridLength(2, GridUnitType.Star), artCol.Width);
                Assert.Equal(780, settingsCol.MaxWidth);
            }
            finally { host.Close(); }
            return Task.CompletedTask;
        });
    }

    // WallpaperFeatureControl: no Wallpaper door on this head (owner, 2026-11-01), so no twin.
    private static readonly string[] NoArtColumn = { "WallpaperFeatureControl" };

    private static readonly System.Collections.Generic.Dictionary<string, string> RackFrames = new()
    {
        ["SchedulerRackPanel"] = "SchedulerFeatureControl",
        ["RampRackPanel"] = "IntensityRampFeatureControl",
    };

    /// <summary>Every WPF view with CollapseBelow has an Avalonia twin carrying the same threshold(s).</summary>
    [Fact]
    public void EveryWpfCollapseBelowThresholdIsCarriedByItsAvaloniaTwin()
    {
        var root = RepoRoot();
        var attr = new Regex(@"AdaptiveSideArt\.CollapseBelow=""(\d+)""");
        var comment = new Regex(@"<!--.*?-->", RegexOptions.Singleline);
        string Values(string file) => string.Join(",", attr.Matches(comment.Replace(File.ReadAllText(file), ""))
            .Select(m => m.Groups[1].Value).Distinct().OrderBy(v => v));

        var avalonia = Directory.GetFiles(Path.Combine(root, "CCP.Avalonia", "Views"), "*.axaml", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f));
        var wpf = Directory.GetFiles(Path.Combine(root, "ConditioningControlPanel"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => Values(f).Length > 0).ToArray();

        Assert.Equal(24, wpf.Length);
        var checkedViews = 0;
        foreach (var w in wpf)
        {
            var name = Path.GetFileNameWithoutExtension(w);
            if (NoArtColumn.Contains(name)) continue;
            Assert.True(avalonia.TryGetValue(name, out var a), $"{name}: no Avalonia twin");
            // Haptics is a roomy page too, so its preview folds at the page's own 700, not at the old plate's 1000.
            if (name == "HapticsTabView")
            {
                Assert.Contains("<rows:RoomyPage", File.ReadAllText(a!));
                checkedViews++;
                continue;
            }
            // The two rack frames host the page: the threshold sits in the editor they frame.
            if (RackFrames.TryGetValue(name, out var hosted)) a = avalonia[hosted];
            // A roomy page has no attached value: its panel holds the threshold (FlashRoomyPageTests drives it live).
            var twin = comment.Replace(File.ReadAllText(a!), "").Contains("<rows:RoomyPage")
                ? ConditioningControlPanel.Avalonia.Controls.Rows.RoomyPage.PreviewFrom.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : Values(a!);
            Assert.Equal((name, Values(w)), (name, twin));
            checkedViews++;
        }
        Assert.Equal(23, checkedViews);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
