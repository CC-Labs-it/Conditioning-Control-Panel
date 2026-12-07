using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Haptics;
using Xunit;
using App = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

// The FunScript playhead seed is App.SeedHapticPlaybackTime (#3288 as landed on port/7.2); the overlay's
// SubscribePlaybackTime is the one clock the effects lane and this seed share (FunScriptPlayheadTests).
public sealed class StartupServiceWiringTests
{
    // WPF App.xaml.cs:3376 seeds EmiDeskFire before AutoConnect (:3434): a toy that connects at launch reaches EMI.
    [Fact]
    public void HapticsMomentIsSeededBeforeTheDeskWires() => AvaloniaTestDispatcher.Run(() =>
    {
        var desk = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance;
        var (priorFire, priorClock) = (ConditioningControlPanel.Services.HapticService.EmiDeskFire, desk.ClockMoment);
        var seen = new System.Collections.Generic.List<string>();
        try
        {
            ConditioningControlPanel.Services.HapticService.EmiDeskFire = null;
            desk.ClockMoment = (name, _) => seen.Add(name);
            App.SeedHapticsMoment();
            ConditioningControlPanel.Services.HapticService.EmiDeskFire!("hapticsConnected", null);
            Assert.Equal(new[] { "hapticsConnected" }, seen);
        }
        finally { ConditioningControlPanel.Services.HapticService.EmiDeskFire = priorFire; desk.ClockMoment = priorClock; }
    });

    [Fact]
    public void HapticClockForwardsSeeksAndDetachesTheExactSubscriber() => AvaloniaTestDispatcher.Run(() =>
    {
        var prior = FunScriptService.SubscribePlaybackTime;
        Action? detach = null, detachOther = null;
        try
        {
            FunScriptService.SubscribePlaybackTime = null;
            App.SeedHapticPlaybackTime();
            long time = -1, otherTime = -1;
            detach = FunScriptService.SubscribePlaybackTime!(ms => time = ms);
            detachOther = FunScriptService.SubscribePlaybackTime!(ms => otherTime = ms);
            var video = MandatoryVideoOverlay.Instance;
            video.ReportPlaybackTime(4200);
            Assert.Equal(4200, time);
            video.ReportPlaybackTime(600); // a backwards seek is still an authoritative clock
            Assert.Equal(600, time);
            detach!();
            video.ReportPlaybackTime(9000);
            Assert.Equal(600, time);
            Assert.Equal(9000, otherTime); // detaching one subscriber leaves the other live
        }
        finally { detach?.Invoke(); detachOther?.Invoke(); FunScriptService.SubscribePlaybackTime = prior; }
    });

    [Fact]
    public Task CountdownRetriesWithoutAnAvatarThenDeliversScriptedPriorityCopy() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var builder = global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp();
        if (Application.Current is null)
            builder.UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        else
            builder.AfterSetupCallback(builder); // register shipped fonts if an earlier test omitted them
        AvatarTubeWindow? tube = null, live = null;
        // The finder stands in for AvatarTubeWindow.Live: a headless test cannot install a desktop
        // lifetime (Application.ApplicationLifetime is locked after init), so Live is always null here.
        using var countdown = App.CreateDescentCountdown(() => live);
        try
        {
            Assert.NotNull(countdown.Speaker);
            Assert.False(countdown.Speaker!("not yet"));
            tube = new AvatarTubeWindow();
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            live = tube;
            Assert.True(countdown.Speaker("startup scripted line"));
            while (tube.TypewriterFrame is { } typed) typed();   // priority lines type (WPF Speech.cs:373,515)
            Assert.Contains("startup scripted line", tube.FindControl<TextBlock>("TxtSpeech")!.Text);
            Assert.False(tube.FindControl<Border>("AiBadge")!.IsVisible);
            tube.Close();
            live = null;
            Assert.False(countdown.Speaker("gone"));
        }
        finally { tube?.Close(); }
        return Task.CompletedTask;
    });
}
