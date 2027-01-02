using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class MacLighterEffectsTests
{
    [Fact]
    public void ThePlatformDefaultDoesNotDependOnTheTestTierOverride() =>
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), SoftwareRender.SupportsLighterEffects);

    [Fact]
    public Task TheUnansweredMacSurfaceUsesTheChosenModeAndWaitsForAFrame() =>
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
            window = new Window { Content = section, Width = 700, Height = 1400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var row = section.FindControl<Grid>("RowLighterEffects")!;
            var picker = section.FindControl<ComboBox>("CmbLighterEffects")!;
            Assert.True(row.IsEffectivelyVisible);
            Assert.Equal(0, picker.SelectedIndex);
            Assert.False(SoftwareRender.Decide(settings.LighterEffects, SoftwareRender.AutoDetected));
            picker.SelectedIndex = 1;
            Assert.Equal(LighterEffectsMode.On, settings.LighterEffects);
            Assert.True(SoftwareRender.Decide(settings.LighterEffects, false));
            picker.SelectedIndex = 2;
            Assert.Equal(LighterEffectsMode.Off, settings.LighterEffects);
            SoftwareRender.Report(true);
            Assert.False(SoftwareRender.Decide(settings.LighterEffects, SoftwareRender.AutoDetected));
            picker.SelectedIndex = 0;
            Assert.True(SoftwareRender.Decide(settings.LighterEffects, SoftwareRender.AutoDetected));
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
