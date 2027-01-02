using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class MacPerfViewSurvey
{
    [Fact]
    public void ThePlatformDefaultDoesNotDependOnTheTestTierOverride() =>
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), SoftwareRender.SupportsLighterEffects);

    [Fact]
    public Task InspectTheRealRow() =>
        AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (!OperatingSystem.IsMacOS()) return Task.CompletedTask;
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();

        var settings = CoreSettings.Current;
        var mode = settings.LighterEffects;
        var available = SoftwareRender.LinuxTier;
        Window? window = null;
        try
        {
            SoftwareRender.ResetForTests();
            SoftwareRender.LinuxTier = SoftwareRender.SupportsLighterEffects;
            settings.LighterEffects = LighterEffectsMode.Auto;
            SoftwareRender.Armed = true;
            SoftwareRender.DetectEarly();
            Assert.Null(SoftwareRender.Active);
            Assert.Null(SoftwareRender.CurrentHardwareCapabilities());
            SoftwareRender.Armed = false;
            var section = new PerformanceSettingsSection();
            var panel = new Border { Child = section };
            panel.Bind(Border.BackgroundProperty, panel.GetResourceObservable("DarkerBgBrush"));
            window = new Window { Content = panel, Width = 700, Height = 1400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var row = section.FindControl<Grid>("RowLighterEffects")!;
            var picker = section.FindControl<ComboBox>("CmbLighterEffects")!;
            Assert.True(row.IsEffectivelyVisible);
            window.UpdateLayout();
            int width = (int)Math.Ceiling(row.Bounds.Width), height = (int)Math.Ceiling(row.Bounds.Height);
            Assert.InRange(width, 180, 1024);
            Assert.InRange(height, 16, 300);
            Assert.NotNull(panel.Background);
            var position = row.TranslatePoint(default, panel)!.Value;
            Assert.InRange(position.Y, 0, 1400 - height);
            using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(700, 1400));
            bmp.Render(panel);
            var root = Environment.GetEnvironmentVariable("CCP_TRAFFIC")!;
            using var output = new System.IO.FileStream(System.IO.Path.Combine(root, "performance.png"), System.IO.FileMode.CreateNew);
            bmp.Save(output);
        }
        finally
        {
            window?.Close();
            SoftwareRender.ResetForTests();
            SoftwareRender.LinuxTier = available;
            settings.LighterEffects = mode;
        }
        return Task.CompletedTask;
    });
}
