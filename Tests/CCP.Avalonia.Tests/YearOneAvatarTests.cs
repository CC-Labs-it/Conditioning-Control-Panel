using System;
using System.IO;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c27 item 11: the Year One frame preview takes the picture in memory first, else the avatar file
/// (WPF PromoCardWindow.YearOne.cs:276-298, HolidayCardModel.Avatar), else a plum disc.</summary>
public sealed class YearOneAvatarTests
{
    [Fact]
    public void TheFramePreviewFallsBackToTheAvatarFile() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var path = Path.Combine(Path.GetTempPath(), "ccp-y1-avatar-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using (var bmp = new SKBitmap(64, 64))
            {
                bmp.Erase(new SKColor(0xE0, 0x40, 0x90));
                using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
                File.WriteAllBytes(path, data.ToArray());
            }
            var face = Assert.IsType<ImageBrush>(PromoCardWindow.AvatarFace(new HolidayCardModel { Avatar = () => path }));
            Assert.Equal(Stretch.UniformToFill, face.Stretch);
            Assert.IsType<SolidColorBrush>(PromoCardWindow.AvatarFace(new HolidayCardModel()));   // nothing: the plum disc
            Assert.IsType<SolidColorBrush>(PromoCardWindow.AvatarFace(new HolidayCardModel { Avatar = () => path + ".missing" }));
        }
        finally { try { File.Delete(path); } catch { } }
    });
}
