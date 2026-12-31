using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y28 proof stills: written only when Y28_STILLS names a folder (a desk run), a no-op otherwise.</summary>
public sealed class PromoCardY28StillsTests
{
    private static readonly string? Dir = Environment.GetEnvironmentVariable("Y28_STILLS");

    private static void Save(Window w, string name)
    {
        // the cards fade in through Transitions on the render clock, which a headless run only moves when ticked
        for (int i = 0; i < 90; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(Dir!, name));
    }

    [Fact]
    public void Stills() => AvaloniaTestDispatcher.Run(() =>
    {
        if (string.IsNullOrEmpty(Dir)) return;
        Directory.CreateDirectory(Dir);
        using var scope = new WinterSettingsCardTests.WinterScope(new DateTime(2026, 12, 20, 21, 0, 0));
        var s = CoreSettings.Current; (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.GentleVisuals) = (true, true, false, false);
        WinterSeason.AllowAmbientLoopsProvider = () => true;

        // the promo card with every part (countdown tag turned about its top-left, the ink cross)
        var promo = new PromoCardWindow("y28", "For you", "Message", PromoCardWindowTests.Promo(true, DateTimeOffset.UtcNow), () => DateTimeOffset.UtcNow);
        promo.Show(); promo.Opacity = 1; Save(promo, "promo-card.png"); promo.Close();

        // the holiday card
        var holiday = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => new DateTime(2026, 12, 20), Status = () => null, Body = () => null, Snow = false });
        holiday.Show(); holiday.Opacity = 1;
        for (int i = 0; i < 40; i++) Dispatcher.UIThread.RunJobs();
        Save(holiday, "holiday-card.png"); holiday.Close();

        // Home with the winter dressing: snow settled on the tiles and falling
        var shell = new MainShellWindow { Width = 1400, Height = 900 };
        shell.Show(); Dispatcher.UIThread.RunJobs();
        var layer = shell.FindControl<Grid>("RootGrid")!.Children.OfType<WinterLayer>().Single();
        double now = 100; layer.Clock = () => now; layer.Wake(show: true);
        for (int i = 0; i < 150; i++) { now += 1 / 30.0; layer.Tick(1 / 30f); if (i % 10 == 0) Dispatcher.UIThread.RunJobs(); }
        Save(shell, "home-winter.png");
        shell.Close(); Dispatcher.UIThread.RunJobs();
    });
}
