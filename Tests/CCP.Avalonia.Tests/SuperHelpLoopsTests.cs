using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.HelpLoops;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The eight V2 help loops (WPF Controls/HelpLoops/Scenes/SuperLoops.cs): each is registered under
/// "Super" + its effect (the id SuperDoor.Help hands the popover), carries three step chips with real
/// texts, plays through its steps in order, stands down on motion Off and when its card goes away,
/// and plays on the gold box's "?" card as WPF's SuperBox does.</summary>
public sealed class SuperHelpLoopsTests
{
    public static TheoryData<SuperEffect> Effects() => new(Enum.GetValues<SuperEffect>());

    /// <summary>WPF ids and their step keys (SuperLoops.cs: SuperLoopKit.Steps(key, ...)).</summary>
    private static readonly (SuperEffect Effect, string Key)[] Keys =
    {
        (SuperEffect.FlickerDeck, "help_loop_superdeck"), (SuperEffect.InnerBloom, "help_loop_superfroth"),
        (SuperEffect.Vortex, "help_loop_superwhirlpool"), (SuperEffect.Creep, "help_loop_supersteam"),
        (SuperEffect.Afterglow, "help_loop_superafterglow"), (SuperEffect.Scrawl, "help_loop_superscrawl"),
        (SuperEffect.LightsDown, "help_loop_superlightsdown"), (SuperEffect.Undertow, "help_loop_superundertow"),
    };

    [Theory]
    [MemberData(nameof(Effects))]
    public Task EachLoopIsRegisteredPlaysItsThreeStepsAndStandsDown(SuperEffect effect) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var id = SuperDoor.Help(effect).SectionId;
        Assert.Equal("Super" + effect, id);
        Assert.True(HelpLoopRegistry.Has(id), $"no V2 help loop for {effect}");
        Assert.True(HelpLoopRegistry.TryGet(id, out var scene));
        Assert.Equal(id, scene.Id);

        var key = Keys.Single(k => k.Effect == effect).Key;
        Assert.Equal(new[] { key + "_1", key + "_2", key + "_3" }, scene.Steps.Select(s => s.LocKey));
        for (int i = 0; i < 3; i++)
        {
            var text = Loc.Get(scene.Steps[i].LocKey);
            Assert.False(string.IsNullOrEmpty(text) || text.StartsWith("help_loop_"), $"{scene.Steps[i].LocKey} has no text");
            if (i > 0) Assert.Equal(scene.Steps[i - 1].EndMs, scene.Steps[i].StartMs);
        }

        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var clock = new SteppedClock();
        HelpLoopView.Time = clock;
        HelpLoopView.RequestAnimationFrame = (_, _) => { };
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var view = new HelpLoopView(scene);
        var steps = new HelpLoopSteps(view, Brushes.HotPink);
        var host = new Window { Width = 480, Height = 400, Content = new StackPanel { Children = { view, steps } } };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.IsRunning);
            Assert.Equal(scene.StillMs, view.CurrentTime);
            long elapsed = 0;
            for (int i = 0; i < 3; i++)
            {
                var mid = (scene.Steps[i].StartMs + scene.Steps[i].EndMs) / 2;
                var target = (mid - scene.StillMs + scene.DurationMs) % scene.DurationMs;
                while (target < elapsed) target += scene.DurationMs;
                clock.Now += TimeSpan.FromMilliseconds(target - elapsed).Ticks;
                elapsed = (long)target;
                view.Tick();
                Assert.Equal(mid, view.CurrentTime, 3);
                host.CaptureRenderedFrame();
                Assert.False(view.Failed, $"{id} threw drawing t={mid}");
                for (int j = 0; j < 3; j++)
                    Assert.True(j == i == steps.IsLit(j), $"{id} t={mid}: chip {j} lit={steps.IsLit(j)}");
            }

            // Motion Off: the next frame stops the clock and the still frame comes back, drawn once.
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            view.Tick();
            Assert.False(view.IsRunning, $"{id} kept ticking with motion Off");
            view.UpdateRunning();
            Assert.Equal(scene.StillMs, view.CurrentTime);
            host.CaptureRenderedFrame();
            Assert.False(view.Failed);

            // Back on, then the card goes away: detaching stops it outright.
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            view.UpdateRunning();
            Assert.True(view.IsRunning);
            host.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsRunning, $"{id} kept ticking after its card closed");
        }
        finally
        {
            host.Content = null;
            host.Close();
            HelpLoopView.Time = TimeProvider.System;
            HelpLoopView.RequestAnimationFrame = (top, cb) => top.RequestAnimationFrame(cb);
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [MemberData(nameof(Effects))]
    public Task TheGoldBoxQuestionCardPlaysItsLoop(SuperEffect effect) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var clock = new SteppedClock();
        HelpLoopView.Time = clock;
        HelpLoopView.RequestAnimationFrame = (_, _) => { };
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var box = new SuperBox { Kind = effect };
        var host = new Window { Width = 900, Height = 700, Content = box };
        host.Show();
        Button? help = null;
        try
        {
            Dispatcher.UIThread.RunJobs();
            help = box.GetVisualDescendants().OfType<Button>().Single(b => HelpPopover.SectionOf(b) == "Super" + effect);
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(HelpPopover.IsOpen(help));
            var view = HelpPopover.PopupContent(help)!.GetVisualDescendants().OfType<HelpLoopView>().Single();
            Assert.Equal("Super" + effect, view.Scene.Id);
            Assert.True(view.IsRunning, $"the {effect} loop did not start on the gold box card");
            var steps = HelpPopover.PopupContent(help)!.GetVisualDescendants().OfType<HelpLoopSteps>().Single();
            var chipTexts = steps.Children.OfType<Border>().Select(b => ((TextBlock)b.Child!).Text).ToArray();
            Assert.Equal(3, chipTexts.Length);
            Assert.All(chipTexts, t => Assert.False(string.IsNullOrEmpty(t) || t.StartsWith("help_loop_"), t));

            HelpPopover.CloseActive();
            // The card fades out over WPF's 150 ms first (WPF Controls/HelpPopover.cs:111 PopupAnimation.Fade, ported
            // as FadePopup); the loop plays on through that fade as WPF's does. End the fade here as its timer would.
            global::ConditioningControlPanel.Avalonia.Controls.FadePopup.SettleAll();
            Dispatcher.UIThread.RunJobs();
            view.Tick();
            Assert.False(view.IsRunning, "the loop kept ticking behind a closed card");
        }
        finally
        {
            HelpPopover.CloseActive();
            if (help is not null) HelpPopover.Clear(help);
            host.Close();
            HelpLoopView.Time = TimeProvider.System;
            HelpLoopView.RequestAnimationFrame = (top, cb) => top.RequestAnimationFrame(cb);
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    /// <summary>Proof stills: with CCP_SUPER_LOOP_STILLS set to a folder, each loop is drawn at the middle
    /// of each step (960x540) as Super{Effect}-{step}.png. Without it the test only checks the frames draw.</summary>
    [Fact]
    public Task StillsOfEveryStep() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var dir = Environment.GetEnvironmentVariable("CCP_SUPER_LOOP_STILLS");
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        foreach (var effect in Enum.GetValues<SuperEffect>())
        {
            Assert.True(HelpLoopRegistry.TryGet("Super" + effect, out var scene));
            for (int i = 0; i < 3; i++)
            {
                var at = (scene.Steps[i].StartMs + scene.Steps[i].EndMs) / 2;
                var view = new HelpLoopView(new FixedAt(scene, at));
                var host = new Window { Width = 960, Height = 540, Content = view };
                host.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    var bmp = host.CaptureRenderedFrame()!;
                    Assert.False(view.Failed, $"Super{effect} threw at t={at}");
                    if (!string.IsNullOrEmpty(dir)) bmp.Save(Path.Combine(dir, $"Super{effect}-{i + 1}.png"));
                }
                finally
                {
                    host.Content = null;
                    host.Close();
                }
            }
        }
        return Task.CompletedTask;
    });

    private sealed class FixedAt(HelpLoopScene inner, double at) : HelpLoopScene
    {
        public override string Id => "";
        public override double DurationMs => inner.DurationMs;
        public override double StillMs => 0;
        public override System.Collections.Generic.IReadOnlyList<HelpLoopStep> Steps => inner.Steps;
        public override void Draw(LoopFrame f, double t) => inner.Draw(f, at);
    }

    private static void EnsureAvalonia()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private sealed class SteppedClock : TimeProvider
    {
        public long Now;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
