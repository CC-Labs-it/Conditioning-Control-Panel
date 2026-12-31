using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ModArt.BindFeaturePlates (the Studio pages dropped their plates on 2026-12-24, other tabs keep them): shipped art, a CoreMods.ModChanged
/// subscription while on screen, and the mod's art on a mod switch.</summary>
public sealed class FeaturePlateArtTests
{
    [Fact]
    public async Task PlatesRepaintOnModSwitch()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            LocalizationManager.Instance.SetLanguage("en");

            int before = ModChangedCount();
            Border heroPlate = new(), sidePlate = new();
            var card = new UserControl { Content = new Panel { Children = { heroPlate, sidePlate } } };
            global::ConditioningControlPanel.Avalonia.Helpers.ModArt.BindFeaturePlates(card, "features/Phrase_Lock.png", heroPlate, sidePlate);
            var window = new Window { Content = card, Width = 1100, Height = 780 };
            window.Show();
            Assert.Equal(before + 1, ModChangedCount());

            var hero = Assert.IsType<ImageBrush>(heroPlate.Background);
            var side = Assert.IsType<ImageBrush>(sidePlate.Background);
            Assert.Equal(0.9, hero.Opacity);
            Assert.Equal(AlignmentX.Right, hero.AlignmentX);
            Assert.Equal(Stretch.UniformToFill, side.Stretch);
            Assert.Same(hero.Source, side.Source); // default binding shares one 800px decode
            Assert.Equal(800, Width(hero)); // decoded to WPF's 800px cap
            Assert.NotEqual(400, Height(hero));

            var dir = Directory.CreateTempSubdirectory();
            var png = Path.Combine(dir.FullName, "mod.png");
            using (var bmp = new WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96)))
                bmp.Save(png);
            var previous = CoreModArt.OverridePathProvider;
            CoreModArt.OverridePathProvider = p => p == "features/Phrase_Lock.png" ? png : null;
            try
            {
                CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(400, Height((ImageBrush)heroPlate.Background!));
                Assert.Equal(400, Height((ImageBrush)sidePlate.Background!));

                window.Content = null; // off screen: unsubscribed
                Assert.Equal(before, ModChangedCount());
            }
            finally
            {
                CoreModArt.OverridePathProvider = previous;
                window.Close();
                dir.Delete(true);
            }
            return Task.CompletedTask;
        });
    }

    private static int Width(ImageBrush brush) => ((Bitmap)brush.Source!).PixelSize.Width;
    private static int Height(ImageBrush brush) => ((Bitmap)brush.Source!).PixelSize.Height;

    private static int ModChangedCount()
        => (typeof(CoreMods).GetField(nameof(CoreMods.ModChanged), BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;
}
