using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Owner, 2026-12-24: the main rail wears simple neon signs in place of its small paintings, by the same switch
/// as Home and Studio. Every mod opens on its pictures, nav/door_*.png first; neon is an extra its wearer can switch on. With CCP_ROWS_DUMP set the rail is drawn for the eye check.</summary>
public sealed class RailSignsTests
{
    private static readonly string[] Doors = { "Home", "Studio", "Companion", "Play", "Social", "You", "Library", "Settings" };

    private static Image Picture(MainShellWindow shell, string door) => shell.Named<Image>("ImgDoor" + door)!;

    private static NeonChip? Sign(MainShellWindow shell, string door) =>
        shell.Named<Button>("Door" + door)!.GetVisualDescendants().OfType<NeonChip>().SingleOrDefault(s => s.IsVisible);

    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId, "default")]
    [InlineData(BuiltInMods.BambiSleepId, "bambi")]
    [InlineData(BuiltInMods.SissyHypnoId, null)]
    [InlineData(BuiltInMods.DronificationId, "drone")]
    [InlineData(BuiltInMods.LockedId, null)]
    [InlineData(BuiltInMods.InfectionControlId, null)]
    public Task A_mod_opens_on_its_pictures_and_the_switch_brings_every_sign(string mod, string? shot) => Run(mod, shell =>
    {
        Assert.Equal(Doors.Length, shell.NavSectionRowsForTests.Count);
        Assert.Equal(mod == BuiltInMods.CCPDefaultId, NeonIcons.IsOn);
        if (!NeonIcons.IsOn)
        {
            Pictures(shell);
            NeonIcons.Set(true);
            Settle(shell);
        }
        foreach (var door in Doors)
        {
            var sign = Sign(shell, door);
            Assert.NotNull(sign);
            Assert.Equal(NeonTile.DoorSign(door.ToLowerInvariant()), sign.Key);
            Assert.True(sign.Lit);
            Assert.False(sign.IsHitTestVisible);
            Assert.False(Picture(shell, door).IsVisible);
            Assert.Equal(new Size(52, 52), sign.Bounds.Size);
            var button = shell.Named<Button>("Door" + door)!;
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
        }
        Assert.Equal(Doors.Length, Doors.Select(d => NeonTile.Chip(Sign(shell, d)!.Key).Image).Distinct().Count());
        Assert.False(shell.Named<Border>("ShadeDoorSocial")!.IsVisible);
        if (shot is null) return;
        foreach (var scale in new[] { 1.0, 1.25 })
        {
            Scale(shell, scale);
            shell.ShowTab("studio");
            Hover(shell, "Play");
            Rail(shell, $"rail-{shot}-{scale * 100:0}", scale);
        }
        NeonIcons.Set(false);
        Settle(shell);
        Pictures(shell);
    });

    private static void Pictures(MainShellWindow shell) => Assert.All(Doors, door =>
    {
        Assert.Null(Sign(shell, door));
        Assert.True(Picture(shell, door).IsVisible);
        Assert.NotNull(Picture(shell, door).Source);
    });

    [Fact]
    public Task A_mod_someone_made_opens_on_its_own_pictures() => Run(BuiltInMods.CCPDefaultId, shell =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rail-");
        try
        {
            var png = Path.Combine(dir.FullName, "door.png");
            using (var bmp = new WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96))) bmp.Save(png);
            CoreModArt.OverridePathProvider = p => p is "nav/door_play.png" or "nav/door_social.png" ? png : null;
            void Wear(bool builtIn)
            {
                var package = new ModPackage(new ModManifest { Id = "someones-mod" }, dir.FullName, builtIn);
                CoreMods.ActiveModPackageProvider = () => package;
                CoreMods.RaiseModChanged(null, package);
                Settle(shell);
            }

            CoreMods.ActiveModIdProvider = () => "someones-mod";
            Wear(builtIn: false);
            Pictures(shell);
            Assert.Equal(new PixelSize(128, 64), ((Bitmap)Picture(shell, "Play").Source!).PixelSize);
            Assert.Equal(new PixelSize(128, 64), ((Bitmap)Picture(shell, "Social").Source!).PixelSize);
            Assert.False(shell.Named<Border>("ShadeDoorSocial")!.IsVisible);

            // A picture that will not open leaves ours, never an empty door.
            File.WriteAllText(png, "not a picture");
            Wear(builtIn: false);
            Pictures(shell);

            // Its wearer asks for neon: every sign, over the mod's own pictures too.
            NeonIcons.Set(true);
            Settle(shell);
            Assert.All(Doors, d => Assert.NotNull(Sign(shell, d)));
            Assert.All(Doors, d => Assert.False(Picture(shell, d).IsVisible));
            NeonIcons.Set(false);
            Settle(shell);
            Pictures(shell);
        }
        finally { dir.Delete(true); }
    });

    /// <summary>The eight signs large, then at the rail's size over the Studio menu's for weight and brightness.</summary>
    [Fact]
    public Task The_eight_signs_draw() => Run(BuiltInMods.CCPDefaultId, _ =>
    {
        var keys = Doors.Select(d => NeonTile.DoorSign(d.ToLowerInvariant())).ToArray();
        StackPanel Line(params Control[] kids)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.AddRange(kids);
            return line;
        }
        var sheet = new StackPanel { Background = new SolidColorBrush(Color.Parse("#0E0B18")), Spacing = 10 };
        sheet.Children.Add(Line(keys.Take(4).Select(k => (Control)new NeonChip(k, 170, 20, 10)).ToArray()));
        sheet.Children.Add(Line(keys.Skip(4).Select(k => (Control)new NeonChip(k, 170, 20, 10)).ToArray()));
        sheet.Children.Add(Line(keys.Select(k => (Control)new NeonChip(k, 52, 13, 5)).ToArray()));
        sheet.Children.Add(Line(new[] { "flash", "video", "spiral", "visuals", "bubbles", "lockcard", "haptics", "scheduler" }
            .Select(k => (Control)new NeonChip(StudioTabView.SignFor(k), StudioTabView.SignSize)).ToArray()));
        var size = new Size(704, 480);
        sheet.Measure(size);
        sheet.Arrange(new Rect(size));
        using var bmp = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height), new Vector(96, 96));
        bmp.Render(sheet);
        if (Dump is { } dir) bmp.Save(Path.Combine(dir, "rail-signs.png"), PngBitmapEncoderOptions.Default);
    });

    private static string? Dump
    {
        get
        {
            if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return null;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static void Rail(MainShellWindow shell, string name, double scale)
    {
        if (Dump is not { } dir) return;
        using var frame = shell.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(dir, name + "-window.png"), PngBitmapEncoderOptions.Default);
        int width = (int)(150 * scale), height = frame.PixelSize.Height;
        using var rail = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        using (var dc = rail.CreateDrawingContext())
            dc.DrawImage(frame, new Rect(0, 0, 150, frame.Size.Height), new Rect(0, 0, width, height));
        rail.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static void Hover(MainShellWindow shell, string door)
    {
        Settle(shell);
        var button = shell.Named<Button>("Door" + door)!;
        shell.MouseMove(button.TranslatePoint(new Point(button.Bounds.Width / 2, 28), shell)!.Value, RawInputModifiers.None);
        Settle(shell);
    }

    private static void Scale(MainShellWindow shell, double scale)
    {
        var impl = shell.PlatformImpl!;
        impl.GetType().GetInterface("IHeadlessWindow")!.GetMethod("SetRenderScaling")!.Invoke(impl, new object[] { scale });
        Settle(shell);
    }

    private static void Settle(MainShellWindow shell)
    {
        Dispatcher.UIThread.RunJobs();
        shell.UpdateLayout();
        HeadlessFrame.Publish(shell);
        Dispatcher.UIThread.RunJobs();
    }

    private static Task Run(string modId, Action<MainShellWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        using var coreMods = new CoreModsSnapshot();
        var oldArt = CoreModArt.OverridePathProvider;
        var oldMotion = CoreSettings.Current.MotionLevel;
        var oldNeon = (CoreSettings.Current.NeonIconsOnDefault, CoreSettings.Current.NeonIconsMod);
        (CoreSettings.Current.NeonIconsOnDefault, CoreSettings.Current.NeonIconsMod) = (true, "");
        var oldMods = AvApp.Mods;
        if (oldMods is null) AvApp.StartMods();
        var mods = AvApp.Mods!;
        var startId = mods.ActiveModId;
        mods.ActivateMod(modId);
        Assert.Equal(modId, mods.ActiveModId);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        Dispatcher.UIThread.RunJobs();
        var shell = new MainShellWindow { Width = 1200, Height = 860 };
        try
        {
            shell.Show();
            Settle(shell);
            body(shell);
        }
        finally
        {
            shell.Close();
            CoreModArt.OverridePathProvider = oldArt;
            CoreSettings.Current.MotionLevel = oldMotion;
            (CoreSettings.Current.NeonIconsOnDefault, CoreSettings.Current.NeonIconsMod) = oldNeon;
            if (mods.ActiveModId != startId) mods.ActivateMod(startId);
            Dispatcher.UIThread.RunJobs();
            typeof(AvApp).GetProperty(nameof(AvApp.Mods), BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, oldMods);
        }
        return Task.CompletedTask;
    });
}
