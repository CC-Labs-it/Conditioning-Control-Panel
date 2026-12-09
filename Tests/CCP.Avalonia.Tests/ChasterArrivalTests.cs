using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Views.Windows;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public class ChasterArrivalTests
{
    [Fact]
    public void VisibleCardsStaggerOnEveryVisitAndOffSnaps() => AvaloniaTestDispatcher.Run(() =>
    {
        var old = CoreSettings.Current.MotionLevel;
        var clock = new Clock();
        ChasterTabView.ArrivalTime = clock;
        Window? window = null;
        try
        {
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            var view = new ChasterTabView();
            window = new Window { Content = view, Width = 1200, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var hero = view.FindControl<Border>("HeroCard")!;
            var facts = view.FindControl<Panel>("FactRow")!;
            var stat = view.FindControl<Border>("StatTab")!;
            Assert.Equal(0, hero.Opacity);
            Assert.All(facts.Children, c => Assert.Equal(0, c.Opacity));
            Assert.Equal(1, stat.Opacity);
            clock.Now += TimeSpan.FromMilliseconds(100).Ticks;
            view.StepArrival();
            Assert.True(hero.Opacity > facts.Children.First().Opacity);
            Assert.InRange(((TranslateTransform)hero.RenderTransform!).Y, 3.78, 3.80);
            clock.Now += TimeSpan.FromSeconds(1).Ticks;
            view.StepArrival();
            Assert.All(facts.Children, c => Assert.Equal(1, c.Opacity));
            view.IsVisible = false;
            facts.IsVisible = false;
            view.FindControl<Control>("NumbersPanel")!.IsVisible = true;
            view.FindControl<Control>("AddedRow")!.IsVisible = true;
            stat.IsVisible = false;
            view.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, hero.Opacity);
            Assert.Equal(1, stat.Opacity);
            Assert.Equal(0, view.FindControl<Border>("StatToday")!.Opacity);
            Assert.Equal(0, view.FindControl<Control>("PricesHeader")!.Opacity);
            Assert.All(facts.Children, c => Assert.Equal(1, c.Opacity));
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            view.StepArrival();
            Assert.Equal(1, hero.Opacity);
            Assert.All(facts.Children, c => Assert.Equal(1, c.Opacity));
        }
        finally
        {
            window?.Close();
            ChasterTabView.ArrivalTime = TimeProvider.System;
            CoreSettings.Current.MotionLevel = old;
        }
    });

    [Fact]
    public void PanicStopsArrivalAndQueuedArrivalCannotRestart() => AvaloniaTestDispatcher.Run(() =>
    {
        var old = CoreSettings.Current.MotionLevel;
        var clock = new Clock();
        ChasterTabView.ArrivalTime = clock;
        Window? window = null;
        try
        {
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            var view = new ChasterTabView();
            window = new Window { Content = view, Width = 1200, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var hero = view.FindControl<Border>("HeroCard")!;
            Assert.Equal(0, hero.Opacity);
            Assert.Equal(10, ((TranslateTransform)hero.RenderTransform!).Y);
            PanicSurfaces.All.Single(x => x.Id == "chaster-trailer").Stop(null);
            Assert.Equal(1, hero.Opacity);
            Assert.Equal(0, ((TranslateTransform)hero.RenderTransform!).Y);
            view.IsVisible = false;
            view.IsVisible = true;
            PanicSurfaces.All.Single(x => x.Id == "chaster-trailer").Stop(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, hero.Opacity);
            Assert.Equal(0, ((TranslateTransform)hero.RenderTransform!).Y);
        }
        finally
        {
            window?.Close();
            ChasterTabView.ArrivalTime = TimeProvider.System;
            CoreSettings.Current.MotionLevel = old;
        }
    });

    // WPF ChasterTabView.Fx.cs:738-742 -> MotionFx.StaggerIn (MotionFx.cs:187-223): the consent card fades in over
    // 220 ms AND rises 10 px over 260 ms, because Fx.cs:99-107 gave it a translate at load.
    [Fact]
    public void TheConsentCardRisesAsItFadesIn() => AvaloniaTestDispatcher.Run(() =>
    {
        var old = CoreSettings.Current.MotionLevel;
        var clock = new Clock();
        ChasterTabView.ArrivalTime = clock;
        Window? window = null;
        try
        {
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            var view = new ChasterTabView();
            window = new Window { Content = view, Width = 1200, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            clock.Now += TimeSpan.FromSeconds(1).Ticks;
            view.StepArrival();
            var consent = view.FindControl<Border>("ConsentCard")!;
            consent.IsVisible = true;
            typeof(ChasterTabView).GetMethod("FxConsentShown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(view, null);
            TranslateTransform Slide() => consent.RenderTransform switch
            {
                TranslateTransform t => t,
                TransformGroup g => g.Children.OfType<TranslateTransform>().Last(),
                _ => throw new Xunit.Sdk.XunitException("no slide on the consent card"),
            };
            Assert.Equal(0, consent.Opacity);
            var slide = Slide();
            Assert.Equal(10, slide.Y);
            clock.Now += TimeSpan.FromMilliseconds(130).Ticks;
            view.StepArrival();
            Assert.InRange(slide.Y, 2.49, 2.51);
            Assert.InRange(consent.Opacity, 0.83, 0.84);
            clock.Now += TimeSpan.FromSeconds(1).Ticks;
            view.StepArrival();
            Assert.Equal(1, consent.Opacity);
            Assert.Equal(0, slide.Y);
        }
        finally
        {
            window?.Close();
            ChasterTabView.ArrivalTime = TimeProvider.System;
            CoreSettings.Current.MotionLevel = old;
        }
    });

    private sealed class Clock : TimeProvider
    {
        internal long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
