using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit d9 item 4. WPF AwarenessPrivacyView (xaml.cs:72 and :194): under Companion v2 the dormant block's
/// one-shot shimmer never sweeps on a card that is not on screen, and a load while hidden does not spend
/// the intro, so the next load on screen plays it.
/// </summary>
public sealed class AwarenessIntroVisibilityTests
{
    [Fact]
    public Task DormantShimmerSweepsOnlyOnAVisibleCard() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        Assert.True(ConditioningControlPanel.Services.Companion.CompanionExperience.IsV2Enabled);
        var card = new AwarenessPrivacyView { ViewModel = AwarenessPrivacyViewModel.CreatePreview(null, "Dormant") };
        var holder = new Border { IsVisible = false, Child = card };
        var window = new Window { Width = 900, Height = 900, Content = holder };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var shimmer = card.FindControl<Border>("DormantShimmer")!;
            Assert.True(card.IsLoaded);
            Assert.False(card.IsEffectivelyVisible);
            Assert.Equal(0, shimmer.Opacity);          // loaded hidden: no sweep
            card.PlayIntro();
            Assert.Equal(0, shimmer.Opacity);          // asked directly while hidden: still none

            // Shown later: the intro was not spent, so the next load on screen plays it (WPF Loaded again).
            holder.IsVisible = true;
            holder.Child = null;
            Dispatcher.UIThread.RunJobs();
            holder.Child = card;
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsEffectivelyVisible);
            Assert.Equal(1, shimmer.Opacity);
            if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                System.IO.Directory.CreateDirectory(evidence);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(System.IO.Path.Combine(evidence, "awareness-dormant-shown.png"));
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
