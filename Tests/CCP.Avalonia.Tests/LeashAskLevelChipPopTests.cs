using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF Controls/Leash/LeashAskCard.cs:231-239, Controls/Leash/LeashFx.cs:68-73, :135-147.
public sealed class LeashAskLevelChipPopTests
{
    private sealed class StepClock : TimeProvider
    {
        private long _ticks;
        public override long GetTimestamp() => _ticks;
        public void AdvanceMs(double ms) => _ticks += (long)(ms * TimestampFrequency / 1000.0);
    }

    private static void Run(MotionLevel motion, Action<Window, LeashAskCard, StepClock> body) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            LocalizationManager.Instance.SetLanguage("en");
            var settings = CoreSettings.Current;
            var old = (settings.MotionLevel, settings.GentleVisuals, settings.LeashIntroSeenLeashed);
            var oldClock = BeatLoop.Time;
            var clock = new StepClock();
            Window? host = null;
            try
            {
                BeatLoop.Time = clock;
                settings.MotionLevel = motion;
                settings.GentleVisuals = false;
                settings.LeashIntroSeenLeashed = true;
                var offer = new LeashOffer(new LeashPerson("u_juno", "Juno", null), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7));
                var card = new LeashAskCard(offer, () => null);
                host = new Window { Content = card, Width = 440, Height = 720 };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                body(host, card, clock);
            }
            finally
            {
                host?.Close();
                Dispatcher.UIThread.RunJobs();
                BeatLoop.Time = oldClock;
                (settings.MotionLevel, settings.GentleVisuals, settings.LeashIntroSeenLeashed) = old;
            }
        });

    private static WrapPanel AllowedPanel(LeashAskCard card) =>
        card.GetLogicalDescendants().OfType<WrapPanel>().Single(p => p.Tag as string == "leash-ask-allowed");

    private static Border[] Chips(LeashAskCard card) =>
        AllowedPanel(card).Children.OfType<Border>().ToArray();

    private static bool IsOnChip(Border b) => (b.Tag as string)?.EndsWith(":on", StringComparison.Ordinal) == true;

    private static void ClickLevel(LeashAskCard card, int index)
    {
        var prefix = "leash-ask-level:" + index;
        var btn = card.GetLogicalDescendants().OfType<Button>()
            .Single(b => b.Tag is string s && (s == prefix || s == prefix + ":on"));
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static bool HasPopLoop(LeashAskCard card)
    {
        var allowed = AllowedPanel(card);
        return BeatLoop.Running.Any(l => ReferenceEquals(l.Owner, allowed) || ReferenceEquals(l.Owner, card));
    }

    [Theory]
    [InlineData(MotionLevel.Full, 1.18)]
    [InlineData(MotionLevel.Reduced, 1.09)]
    public void RaisingLevel_PopsOnlyAllowedChips_AndSettles(MotionLevel motion, double expectedPeak) =>
        Run(motion, (_, card, clock) =>
        {
            ClickLevel(card, 0); // Standard -> Soft
            ClickLevel(card, 1); // Soft -> Standard (5 on, 1 off)

            var chips = Chips(card);
            var onChips = chips.Where(IsOnChip).ToArray();
            var offChips = chips.Where(c => !IsOnChip(c)).ToArray();
            Assert.Equal(5, onChips.Length);
            Assert.Single(offChips);
            Assert.True(HasPopLoop(card));

            foreach (var chip in onChips)
            {
                Assert.Equal(RelativePoint.Center, chip.RenderTransformOrigin);
                Assert.IsType<ScaleTransform>(chip.RenderTransform);
            }
            Assert.Null(offChips[0].RenderTransform);

            clock.AdvanceMs(100);
            BeatLoop.StepAll();
            foreach (var chip in onChips)
            {
                var scale = Assert.IsType<ScaleTransform>(chip.RenderTransform);
                Assert.Equal(expectedPeak, scale.ScaleX, 3);
                Assert.Equal(expectedPeak, scale.ScaleY, 3);
            }
            Assert.Null(offChips[0].RenderTransform);

            clock.AdvanceMs(260); // 360 ms total
            BeatLoop.StepAll();
            foreach (var chip in onChips)
            {
                var scale = Assert.IsType<ScaleTransform>(chip.RenderTransform);
                Assert.Equal(1.0, scale.ScaleX, 3);
                Assert.Equal(1.0, scale.ScaleY, 3);
            }
            Assert.False(HasPopLoop(card));

            ClickLevel(card, 2); // Standard -> Strict (all 6 on)
            var strictChips = Chips(card);
            Assert.Equal(6, strictChips.Length);
            Assert.All(strictChips, c => Assert.True(IsOnChip(c)));
            Assert.True(HasPopLoop(card));
            clock.AdvanceMs(100);
            BeatLoop.StepAll();
            foreach (var chip in strictChips)
            {
                var scale = Assert.IsType<ScaleTransform>(chip.RenderTransform);
                Assert.Equal(expectedPeak, scale.ScaleX, 3);
                Assert.Equal(expectedPeak, scale.ScaleY, 3);
            }
            clock.AdvanceMs(260);
            BeatLoop.StepAll();
            Assert.False(HasPopLoop(card));
        });

    [Fact]
    public void LoweringOrRepeatingLevel_DoesNotPopAnyChip_AndCancelsActivePop() =>
        Run(MotionLevel.Full, (_, card, _) =>
        {
            ClickLevel(card, 1); // Standard -> Standard (same)
            Assert.All(Chips(card), c => Assert.Null(c.RenderTransform));
            Assert.False(HasPopLoop(card));

            ClickLevel(card, 0); // Standard -> Soft (down)
            Assert.All(Chips(card), c => Assert.Null(c.RenderTransform));
            Assert.False(HasPopLoop(card));

            ClickLevel(card, 1); // Soft -> Standard (up, starts pop)
            Assert.True(HasPopLoop(card));

            ClickLevel(card, 0); // Standard -> Soft mid-pop (down, cancels pop)
            Assert.All(Chips(card), c => Assert.Null(c.RenderTransform));
            Assert.False(HasPopLoop(card));
        });

    [Fact]
    public void RaisingLevel_WhenMotionOff_DoesNotPopAnyChip() =>
        Run(MotionLevel.Off, (_, card, clock) =>
        {
            ClickLevel(card, 0);
            ClickLevel(card, 1);
            Assert.All(Chips(card), c => Assert.Null(c.RenderTransform));
            Assert.False(HasPopLoop(card));

            ClickLevel(card, 2);
            clock.AdvanceMs(100);
            BeatLoop.StepAll();
            Assert.All(Chips(card), c => Assert.Null(c.RenderTransform));
            Assert.False(HasPopLoop(card));
        });

    [Fact]
    public void DetachingMidPop_StopsBeatLoop() =>
        Run(MotionLevel.Full, (host, card, _) =>
        {
            ClickLevel(card, 0);
            ClickLevel(card, 1);
            Assert.True(HasPopLoop(card));
            // The card closes by leaving its host while the window stays open (BeatLoop itself only stops on window close).
            host.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.False(HasPopLoop(card));
        });
}
