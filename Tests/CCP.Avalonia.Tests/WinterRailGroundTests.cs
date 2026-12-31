using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Owner, 1210 preview: the settled snow on the lit rail door (Home at start) sat on "an imaginary line above it", a
/// flat line across the rail slot over the tile's rounded top. Every rail door's snow ground must be the tile's own
/// visible top (as WPF 7.4.5 draws it), lit or not. Set <c>CCP_SNOW_PROOF</c> to a folder for a still of the rail.
/// </summary>
public sealed class WinterRailGroundTests
{
    private static readonly string[] Doors = { "DoorHome", "DoorStudio", "DoorCompanion", "DoorPlay", "DoorSocial", "DoorYou", "DoorLibrary", "DoorSettings" };

    /// <summary>Owner, 15 Dec 2026: snow lay on the small text of the Library's media cards. An unlit card is nearly clear, so
    /// the ground fell through its edge onto the letters; lit or not, the snow rests on the card's own top.</summary>
    [Fact]
    public void Library_media_cards_settle_their_snow_on_the_card_not_the_words() => AvaloniaTestDispatcher.Run(() =>
    {
        var view = new ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView();
        var win = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var row = view.FindControl<global::Avalonia.Controls.Primitives.UniformGrid>("RemoteFlavourTiles")!;
            Assert.True(row.TryFindResource("RemoteFlavourTile", out var theme));
            var tiles = ConditioningControlPanel.Services.Fyp.Online.FlavourPresets.All.Append(ConditioningControlPanel.Services.Fyp.Online.FlavourPresets.Mine).Select(p =>
                ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView.CreateFlavourTile(p, (global::Avalonia.Styling.ControlTheme)theme!)).ToList();
            ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView.PaintFlavourTiles(tiles, null, null);
            var host = new StackPanel(); foreach (var tile in tiles) { tile.Width = 240; host.Children.Add(tile); }
            win.Content = host; Dispatcher.UIThread.RunJobs();
            Assert.True(tiles.Count == 6);
            foreach (var tile in tiles)
            {
                var g = SnowSilhouette.Measure(tile);
                Assert.True(g != null, tile.Name + ": no ground");
                int held = g!.Count(v => !float.IsNaN(v)); float low = g.Where(v => !float.IsNaN(v)).Max();
                Assert.True(held > 200 && low < 10, $"{tile.Name}: ground on {held} of {g.Length} columns, lowest {low:F1} px down the card");
                Assert.Null(SnowSilhouette.HoldScale(g));
                Assert.Equal(1.0, ((Control)tile.Content!).Opacity);
            }
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    [Fact]
    public void Every_rail_door_settles_its_snow_on_the_tile_top() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var win = new MainShellWindow { Width = 1100, Height = 780 };
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var layer = win.FindControl<Grid>("RootGrid")!.Children.OfType<WinterLayer>().Single();
            double now = 50; layer.Clock = () => now;
            layer.Wake(show: true);
            for (int i = 0; i < 90; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); Dispatcher.UIThread.RunJobs(); }

            var report = new StringBuilder();
            int checkedDoors = 0;
            foreach (var name in Doors)
            {
                if (win.FindControl<Button>(name) is not { IsEffectivelyVisible: true } door) continue;
                var ledge = layer.Ledges.FirstOrDefault(l => ReferenceEquals(l.Key, door));
                Assert.True(ledge != null, name + " carries no snow ledge");
                var tb = SnowEdges.BoundsIn(Tile(door), layer);
                var db = SnowEdges.BoundsIn(door, layer);
                float ground = ledge!.Y + ledge.G(ledge.CellAt((float)tb.Center.X));
                int beside = 0;
                for (int cell = 0; cell < ledge.N; cell++)
                {
                    float x = ledge.X0 + cell * ledge.CellW;
                    bool slot = (x > db.Left + 1 && x < tb.Left - 6) || (x > tb.Right + 6 && x < db.Right - 6);
                    if (slot && !float.IsNaN(ledge.G(cell))) beside++;
                }
                report.AppendLine($"{name}: active={door.Classes.Contains("active")} door=({db.Left:F1},{db.Top:F1})-({db.Right:F1}) tile=({tb.Left:F1},{tb.Top:F1})-({tb.Right:F1}) groundAtCentre={ground:F1} slotCellsWithGround={beside}");
                Assert.False(float.IsNaN(ground), name + ": no ground under the tile's centre");
                Assert.True(Math.Abs(ground - tb.Top) <= 1.5, $"{name}: snow rests at {ground:F1}, the tile top is {tb.Top:F1}");
                Assert.True(beside == 0, $"{name}: {beside} cells of the empty slot beside the tile carry snow ground (the imaginary line)");
                checkedDoors++;
            }
            Assert.True(checkedDoors >= 7, "rail doors found: " + checkedDoors);

            var dir = Environment.GetEnvironmentVariable("CCP_SNOW_PROOF");
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "rail-ground.txt"), report.ToString());
                // a few seconds of snowfall so the caps show, then the rail
                for (int i = 0; i < 150; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); if (i % 30 == 0) Dispatcher.UIThread.RunJobs(); }
                Dispatcher.UIThread.RunJobs();
                SaveRail(win, layer, dir, "rail");
            }
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });


    /// <summary>Seen in the 7.5.2 preview (24 Dec 2026): the pile on a door covered the lower half of the name above it.</summary>
    [Fact]
    public void Snow_on_a_door_never_reaches_the_name_above_it() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, true, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var win = new MainShellWindow { Width = 1100, Height = 1000 };
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var layer = win.FindControl<Grid>("RootGrid")!.Children.OfType<WinterLayer>().Single();
            double now = 50; layer.Clock = () => now;
            layer.Wake(show: true);
            for (int i = 0; i < 60; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); Dispatcher.UIThread.RunJobs(); }
            var doors = Doors.Select(n => win.FindControl<Button>(n)).Where(d => d is { IsEffectivelyVisible: true }).Select(d => d!).ToArray();
            float snow = 0; int near = 0;
            foreach (var door in doors)
            {
                var ledge = layer.Ledges.Single(l => ReferenceEquals(l.Key, door));
                ledge.Grow(10_000);
                for (int i = 0; i < 400; i++) for (int c = 0; c < ledge.N; c++) ledge.Deposit(c, 3f);
                float top = Enumerable.Range(0, ledge.N).Where(c => !float.IsNaN(ledge.G(c))).Min(c => ledge.Y + ledge.G(c) - ledge.H[c]);
                snow = Math.Max(snow, ledge.H.Max());
                foreach (var above in doors.Where(d => d != door))
                {
                    var name = above.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text?.Length > 2);
                    var words = SnowEdges.BoundsIn(name, layer);
                    double letters = words.Bottom - (name.TextLayout.Height - name.TextLayout.Baseline);   // capitals end on the baseline
                    if (letters > ledge.Y + ledge.Rh / 2 || ledge.Y - letters > 20) continue;
                    near++;
                    Assert.True(top >= letters, $"{door.Name}: snow up to {top:F1}, the letters of {name.Text} end at {letters:F1}");
                }
            }
            Assert.True(near >= 5, "names above a door: " + near);
            Assert.True(snow > 2, "the doors carry no snow");
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    [Fact]
    public void A_lit_door_reads_its_tile_not_its_row_fill() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var win = new MainShellWindow { Width = 1100, Height = 780 };
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            int measured = 0;
            foreach (var name in Doors)
            {
                if (win.FindControl<Button>(name) is not { IsEffectivelyVisible: true } door) continue;
                foreach (bool lit in new[] { true, false })
                {
                    door.Classes.Set("active", lit); Dispatcher.UIThread.RunJobs();
                    var fill = door.GetVisualDescendants().OfType<Border>().First(b => b.Name == "NavActiveFill");
                    Assert.Equal(lit ? 1.0 : 0.0, fill.Opacity);
                    var g = SnowSilhouette.Measure(door);
                    Assert.True(g != null, name + " measured nothing");
                    Assert.Equal(lit ? 1.0 : 0.0, fill.Opacity);                 // the plate is back as it was
                    var t = Tile(door).TransformToVisual(door)!.Value;
                    var tr = new Rect(Tile(door).Bounds.Size).TransformToAABB(t);
                    float centre = g![Math.Min(g.Length - 1, (int)tr.Center.X)];
                    Assert.True(Math.Abs(centre - tr.Top) <= 1.5, $"{name} lit={lit}: ground {centre:F1} at the centre, tile top {tr.Top:F1}");
                    for (int x = 1; x < g.Length - 6; x++)
                        if (x < tr.Left - 6 || x > tr.Right + 6)
                            Assert.True(float.IsNaN(g[x]), $"{name} lit={lit}: column {x} beside the tile reads ground {g[x]:F1}");
                    measured++;
                }
            }
            Assert.True(measured >= 14, "doors measured: " + measured);
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    [Fact]
    public void Launcher_tiles_still_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SNOW_PROOF");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        var win = new LauncherWindow();
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var layer = win.FindControl<Panel>("RootGrid")!.Children.OfType<WinterLayer>().Single();
            double now = 50; layer.Clock = () => now;
            layer.Wake(show: true);
            for (int i = 0; i < 240; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); if (i % 10 == 0) Dispatcher.UIThread.RunJobs(); }
            Dispatcher.UIThread.RunJobs();
            using var frame = win.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(dir, "launcher-full.png"));
        }
        finally { win.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    private static Border Tile(Button door) => ((Panel)door.Content!).Children.OfType<Border>().First(b => b.Tag == null && b.Width == 56);

    private static void SaveRail(Window win, WinterLayer layer, string dir, string name)
    {
        using var frame = win.CaptureRenderedFrame()!;
        string full = Path.Combine(dir, name + "-full.png");
        frame.Save(full);
        using var bmp = SKBitmap.Decode(full);
        if (bmp == null) return;
        float sc = bmp.Width / (float)win.Bounds.Width;
        var home = SnowEdges.BoundsIn(win.FindControl<Button>("DoorHome")!, layer);
        var src = SKRect.Create(0, (float)Math.Max(0, home.Top - 70) * sc, 130 * sc, 330 * sc);
        int w = (int)(src.Width * 3 / sc), h = (int)(src.Height * 3 / sc);
        using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        surf.Canvas.DrawBitmap(bmp, src, SKRect.Create(0, 0, w, h), paint);
        using var img = surf.Snapshot(); using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(Path.Combine(dir, name + "-crop3x.png")); data.SaveTo(fs);
    }
}
