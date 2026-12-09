using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class HeaderQuestStampsTests
{
    private static Task Shell(Action<MainShellWindow, QuestService> check,
        MotionLevel motion = MotionLevel.Off, Action<QuestService>? beforeShow = null) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldQuests = AvApp.Quests;
        var oldSettings = CoreSettings.ServiceProvider;
        // Signed out, WPF's XP login veil covers the stamps (MainWindow.xaml:2002); these tests are about the stamps.
        var oldLogin = CoreAccount.IsLoggedInProvider;
        CoreAccount.IsLoggedInProvider = () => true;
        var dir = Directory.CreateTempSubdirectory("ccp-header-stamps-").FullName;
        var quests = new QuestService(null, dir);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.PerformanceMode = true;
        CoreSettings.Current.PerkEffects = ConditioningControlPanel.Models.PerkEffectsMode.NoCards;
        CoreSettings.Current.MotionLevel = motion;
        quests.Progress.DailyQuests = new List<ActiveQuest> { new("pop_parade_d"), new("flash_rush_d"), new("spiral_sink_d") };
        quests.Progress.WeeklyQuest = new ActiveQuest("flash_monsoon_w");
        beforeShow?.Invoke(quests);
        AvApp.Quests = quests;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            check(shell, quests);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            AvApp.Quests = oldQuests;
            CoreSettings.ServiceProvider = oldSettings;
            CoreAccount.IsLoggedInProvider = oldLogin;
            quests.Dispose();
            Directory.Delete(dir, recursive: true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicDismissesTheHoveredStampCard() => Shell((shell, _) =>
    {
        var popup = Hover(shell, "d0");
        Assert.True(popup.IsOpen);
        PanicSurfaces.All.Single(s => s.Id == "quest-stamps").Stop(shell);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public Task HeaderShowsThreeDailyStampsAndTheLargerWeeklyStamp() => Shell((shell, _) =>
    {
        var host = shell.Named<Grid>("QuestStampHost")!;
        Assert.True(host.IsVisible);
        var cells = host.Children.OfType<Panel>().ToArray();
        Assert.Equal(new[] { "d0", "d1", "d2", "w" }, cells.Select(x => x.Tag));
        Assert.Equal(new[] { 20d, 20d, 20d, 23d }, cells.Select(x => x.Width));
        Assert.Equal(22, host.Height);
        Assert.All(cells, c => Assert.IsType<ImageBrush>(c.Children.OfType<Rectangle>().First().Fill));
    });
    private static Panel Cell(MainShellWindow shell, string key) =>
        shell.Named<Grid>("QuestStampHost")!.Children.OfType<Panel>().Single(c => Equals(c.Tag, key));

    private static Popup Hover(MainShellWindow shell, string key)
    {
        shell.MouseMove(new Point(500, 250));
        Dispatcher.UIThread.RunJobs();
        var point = Cell(shell, key).TranslatePoint(new Point(8, 8), shell)!.Value;
        shell.MouseMove(point);
        Dispatcher.UIThread.RunJobs();
        return shell.Named<Grid>("QuestStampHost")!.Children.OfType<Popup>().Single();
    }

    [Fact]
    public Task HoverTracksProgressCompletionAndPoseWithoutEffects() => Shell((shell, quests) =>
    {
        var definition = QuestDefinition.DailyQuests.Find(d => d.Id == "pop_parade_d")!;
        var popup = Hover(shell, "d0");
        void AssertReward()
        {
            var expected = QuestService.ScaledQuestXp(definition.XPReward, CoreSettings.Current,
                quests.StreakPaidOn(definition.Type, CoreSettings.Current));
            Assert.Contains(popup.Child!.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Inlines?.OfType<Run>().Any(r => r.Text == $" {expected} XP") == true);
        }
        AssertReward();
        Assert.True(popup.IsOpen);
        Assert.Same(ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.GetQuestArt(definition),
            popup.Child!.GetVisualDescendants().OfType<Image>().Single(i => !Equals(i.Tag, "stamp-tick-shadow")).Source);
        var transforms = (TransformGroup)Cell(shell, "d0").RenderTransform!;
        Assert.Equal(1.5, ((ScaleTransform)transforms.Children[0]).ScaleX);
        Assert.Equal(-1, ((RotateTransform)transforms.Children[1]).Angle);
        quests.TrackBubblesPopped(1);
        Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsOpen);
        Assert.Contains(popup.Child.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == $"{definition.TargetValue - 1} to go");
        quests.TrackBubblesPopped(definition.TargetValue);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Cell(shell, "d0").Children, c => c is IconGlyph { Kind: FluentIcons.Common.Symbol.Checkmark });
        Assert.Contains(popup.Child.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "done");
        // WPF MainWindow.QuestStamps.cs:674: Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 2 }
        // (Direction 315, Opacity 1 by default), baked under the crisp tick rather than run live under the fading card.
        Assert.Contains("Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 2 }",
            WpfMotionParityTests.Wpf("MainWindow/MainWindow.QuestStamps.cs"));
        var tickShadow = popup.Child.GetVisualDescendants().OfType<Image>().Single(g => Equals(g.Tag, "stamp-tick-shadow"));
        Assert.True(tickShadow.IsEffectivelyVisible);
        Assert.NotNull(tickShadow.Source);
        Assert.Equal(1, tickShadow.Opacity);
        if (Environment.GetEnvironmentVariable("CCP_J9_PROOF_DIR") is { Length: > 0 } proof)
            ((global::Avalonia.Media.Imaging.Bitmap)tickShadow.Source!).Save(System.IO.Path.Combine(proof, "b-stamp-tick-shadow.png"));
        var shadow = ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.StampTickShadowEffect();
        Assert.Equal(Colors.Black, shadow.Color);
        Assert.Equal(8, shadow.BlurRadius);
        Assert.Equal(1, shadow.Opacity);
        Assert.Equal(2 * Math.Cos(315 * Math.PI / 180), shadow.OffsetX, 6);    // WPF ShadowDepth 2 at Direction 315
        Assert.Equal(-2 * Math.Sin(315 * Math.PI / 180), shadow.OffsetY, 6);   // WPF's y grows up, Avalonia's down
        Assert.Same(tickShadow.Parent, popup.Child.GetVisualDescendants().OfType<IconGlyph>()
            .Single(g => g.Kind == FluentIcons.Common.Symbol.Checkmark).Parent);
        AssertReward();
        Assert.DoesNotContain(shell.Named<Grid>("QuestStampHost")!.GetVisualDescendants(), v => v.Effect != null);
        shell.MouseMove(new Point(500, 250));
        Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsOpen);
        transforms = (TransformGroup)Cell(shell, "d0").RenderTransform!;
        Assert.Equal(1, ((ScaleTransform)transforms.Children[0]).ScaleX);
        Assert.Equal(-4, ((RotateTransform)transforms.Children[1]).Angle);
    });

    [Fact]
    public Task RefreshRerollLanguageModAndCloseKeepTheHeaderCurrent() => Shell((shell, quests) =>
    {
        var first = Cell(shell, "d1");
        shell.ShowTab("quests");
        var tab = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView>("QuestsTab")!;
        var budget = quests.GetRemainingDailyRerolls();
        tab.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.DailyQuestCard>("DailyCard1")!
            .FindControl<Button>("BtnReroll")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(budget - 1, quests.GetRemainingDailyRerolls());
        Dispatcher.UIThread.RunJobs();
        Assert.NotSame(first, Cell(shell, "d1"));
        var oldArt = ((ImageBrush)Cell(shell, "d0").Children.OfType<Rectangle>().First().Fill!).Source;
        var popup = Hover(shell, "d0");
        CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
        Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsOpen); // WPF RestoreStampHover repaints/reopens while the pointer remains over the cluster.
        Assert.NotSame(oldArt, ((ImageBrush)Cell(shell, "d0").Children.OfType<Rectangle>().First().Fill!).Source);
        var loc = ConditioningControlPanel.Localization.LocalizationManager.Instance;
        var oldLanguage = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage(oldLanguage == "de" ? "en" : "de");
            Dispatcher.UIThread.RunJobs();
            popup = Hover(shell, "d0");
            Assert.Contains(popup.Child!.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == (ConditioningControlPanel.Localization.Loc.Get("quest_daily") + " 1").ToUpperInvariant());
        }
        finally { loc.SetLanguage(oldLanguage); }
        shell.Close();
        var cells = shell.Named<Grid>("QuestStampHost")!.Children.ToArray();
        quests.TrackBubblesPopped(1);
        Dispatcher.UIThread.RunJobs();
        Assert.False(popup.IsOpen);
        Assert.Equal(cells, shell.Named<Grid>("QuestStampHost")!.Children.ToArray());
    });

    [Fact]
    public Task GhostsAndMissingServiceCollapseAndOnlyLeftClickNavigates() => Shell((shell, quests) =>
    {
        var before = shell.CurrentTab;
        var point = Cell(shell, "d0").TranslatePoint(new Point(8, 8), shell)!.Value;
        shell.MouseDown(point, MouseButton.Right);
        shell.MouseUp(point, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, shell.CurrentTab);
        shell.MouseDown(point, MouseButton.Left);
        shell.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("quests", shell.CurrentTab);
        quests.Progress.DailyQuests.Clear();
        quests.Progress.WeeklyQuest = null;
        shell.RefreshQuestStamps();
        Assert.Equal(4, shell.Named<Grid>("QuestStampHost")!.Children.OfType<Panel>().Count());
        Assert.All(shell.Named<Grid>("QuestStampHost")!.Children.OfType<Panel>(),
            c => Assert.NotEmpty(c.Children.OfType<Rectangle>().First().StrokeDashArray!));
        var ghostCard = Hover(shell, "w").Child!;
        var ghostName = ghostCard.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "No weekly quest yet");
        // WPF :851 blanks the icon's text but keeps its 6 px right margin, so the ghost title sits 6 px in
        Assert.Contains("_stampPopIcon!.Text = \"\";", WpfMotionParityTests.Wpf("MainWindow/MainWindow.QuestStamps.cs"));
        Assert.Equal(6, ghostName.TranslatePoint(new Point(0, 0), ghostName.Parent as Visual ?? ghostName)!.Value.X, 1);
        AvApp.Quests = null;
        shell.InitializeQuestStamps();
        Assert.False(shell.Named<Grid>("QuestStampHost")!.IsVisible);
    });

    private sealed class StampClock : TimeProvider
    {
        private long _now;
        public override long GetTimestamp() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(MainShellWindow shell, double ms)
        {
            _now += TimeSpan.FromMilliseconds(ms).Ticks;
            shell.StepStampAnimations();
        }
    }

    private static Task AnimatedShell(Action<MainShellWindow, QuestService, StampClock> check) => Shell((shell, quests) =>
    {
        var previous = MainShellWindow.StampTime;
        var clock = new StampClock();
        MainShellWindow.StampTime = clock;
        try { check(shell, quests, clock); }
        finally
        {
            shell.StopQuestStampsForPanic();
            MainShellWindow.StampTime = previous;
        }
    }, MotionLevel.Reduced); // interaction motion still runs when ambient loops are disabled

    private static ScaleTransform Scale(Panel cell) =>
        (ScaleTransform)((TransformGroup)cell.RenderTransform!).Children[0];

    [Theory]
    [InlineData("d0")]
    [InlineData("w")]
    public Task CompletionPopsOnceAndDetachesTheGoldFlashAt650Ms(string key) => AnimatedShell((shell, quests, clock) =>
    {
        Assert.False(shell.StampAnimationsRunning);
        if (key == "d0")
            quests.TrackBubblesPopped(QuestDefinition.DailyQuests.Find(d => d.Id == "pop_parade_d")!.TargetValue);
        else
        {
            quests.Progress.WeeklyQuest!.CurrentProgress = quests.GetCurrentWeeklyDefinition()!.TargetValue - 1;
            quests.TrackFlashImage(); // daily progress + weekly completion arrive in the same turn
        }
        Dispatcher.UIThread.RunJobs();
        var cell = Cell(shell, key);
        var flash = cell.Children.OfType<Border>().Single(b => Equals(b.Tag, "stamp-flash"));
        Assert.Equal(0.7, Scale(cell).ScaleX, 6);
        Assert.Equal(0.9, flash.Opacity, 6);
        Assert.Equal(16, flash.BoxShadow[0].Blur);
        Assert.True(shell.StampAnimationsRunning);
        clock.Advance(shell, 94.5);
        Assert.True(Scale(cell).ScaleX > 1.35); // BackEase amplitude 0.6 on the first segment
        clock.Advance(shell, 94.5);
        Assert.Equal(1.35, Scale(cell).ScaleX, 6); // 45% of 420 ms
        clock.Advance(shell, 231);
        Assert.Equal(1, Scale(cell).ScaleX, 6);
        Assert.Equal(0.9 * (1 - 420d / 650), flash.Opacity, 6);
        clock.Advance(shell, 230);
        Assert.DoesNotContain(flash, cell.Children);
        Assert.False(shell.StampAnimationsRunning);
        shell.RefreshQuestStamps();
        Assert.DoesNotContain(Cell(shell, key).Children, c => Equals(c.Tag, "stamp-flash"));
        Assert.False(shell.StampAnimationsRunning); // finished state on a later paint never celebrates again
    });

    /// <summary>Gentle visuals: the gold flash rises over the 300 ms floor (it never appears at 0.9 in one
    /// frame), then fades over at least the normal 650 ms and detaches. Nov 4 review fix for #3598.</summary>
    [Fact]
    public Task GentleVisualsRaiseTheGoldFlashOverTheRiseFloor() => AnimatedShell((shell, quests, clock) =>
    {
        bool old = CoreSettings.Current.GentleVisuals;
        CoreSettings.Current.GentleVisuals = true;
        try
        {
            quests.TrackBubblesPopped(QuestDefinition.DailyQuests.Find(d => d.Id == "pop_parade_d")!.TargetValue);
            Dispatcher.UIThread.RunJobs();
            var cell = Cell(shell, "d0");
            var flash = cell.Children.OfType<Border>().Single(b => Equals(b.Tag, "stamp-flash"));
            Assert.Equal(0, flash.Opacity, 6);
            clock.Advance(shell, 150);
            Assert.Equal(0.45, flash.Opacity, 6);
            clock.Advance(shell, 150);
            Assert.Equal(0.9, flash.Opacity, 6);
            int fadeMs = Math.Max(650, ConditioningControlPanel.Services.Safety.GentleVisuals.FadeMs(650));
            clock.Advance(shell, fadeMs / 2.0);
            Assert.Equal(0.45, flash.Opacity, 6);
            clock.Advance(shell, fadeMs / 2.0);
            Assert.DoesNotContain(flash, cell.Children);
        }
        finally { CoreSettings.Current.GentleVisuals = old; }
    });

    [Fact]
    public Task AlreadyCompletedFirstPaintAndMotionOffNeverCelebrate() => Shell((shell, quests) =>
    {
        Assert.Equal(1, Scale(Cell(shell, "d0")).ScaleX);
        Assert.DoesNotContain(Cell(shell, "d0").Children, c => Equals(c.Tag, "stamp-flash"));
        Dispatcher.UIThread.RunJobs();
        var popup = Hover(shell, "d1");
        Assert.Equal(1, popup.Child!.Opacity);
        Assert.Equal(0, Assert.IsType<TranslateTransform>(popup.Child.RenderTransform).Y);
        Assert.Equal(1.5, Scale(Cell(shell, "d1")).ScaleX);
        Assert.False(shell.StampAnimationsRunning);
        for (int i = 0; i < 40; i++) quests.TrackFlashImage();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(Cell(shell, "d1").Children, c => Equals(c.Tag, "stamp-flash"));
        Assert.False(shell.StampAnimationsRunning);
    }, beforeShow: quests => quests.Progress.DailyQuests[0].IsCompleted = true);

    [Fact]
    public Task HoverHostAndPopupFollowWpfTimingsAndSwitchingDoesNotReplayEntrance() => AnimatedShell((shell, _, clock) =>
    {
        var popup = Hover(shell, "d0");
        var visual = Assert.IsType<Panel>(popup.Child);
        var slide = Assert.IsType<TranslateTransform>(visual.RenderTransform);
        var cell = Cell(shell, "d0");
        var hostScale = Assert.IsType<ScaleTransform>(shell.Named<Grid>("QuestStampHost")!.RenderTransform);
        Assert.Equal(0, visual.Opacity);
        Assert.Equal(-7, slide.Y);
        Assert.Equal(1, Scale(cell).ScaleX);
        clock.Advance(shell, 75);
        Assert.Equal(0.5, visual.Opacity, 6);
        Assert.Equal(1.015, hostScale.ScaleX, 6); // quadratic ease-out, 150 ms
        Assert.Equal(1 + 0.5 * (1 - Math.Pow(1 - 75d / 170, 3)), Scale(cell).ScaleX, 6);
        clock.Advance(shell, 75);
        Assert.Equal(1, visual.Opacity);
        Assert.Equal(1.02, hostScale.ScaleX, 6);
        clock.Advance(shell, 20);
        Assert.Equal(1.5, Scale(cell).ScaleX, 6);
        Assert.Equal(-1, ((RotateTransform)((TransformGroup)cell.RenderTransform!).Children[1]).Angle, 6);
        clock.Advance(shell, 10);
        Assert.Equal(0, slide.Y, 6);
        Assert.False(shell.StampAnimationsRunning);
        var shadow = visual.Children.OfType<Border>().Single(b => Equals(b.Tag, "stamp-card-shadow"));
        Assert.Equal(20, shadow.BoxShadow[0].Blur);
        Assert.Equal(5 / Math.Sqrt(2), shadow.BoxShadow[0].OffsetX, 6);
        Assert.Equal(5 / Math.Sqrt(2), shadow.BoxShadow[0].OffsetY, 6); // WPF default direction 315 degrees
        Assert.Equal(140, shadow.BoxShadow[0].Color.A);
        Assert.All(visual.GetVisualDescendants(), v => Assert.Null(v.Effect));

        // Exit d0 and enter d1 in one input turn: the same popup stays open and settled.
        cell.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, cell,
            new Pointer(2, PointerType.Mouse, true), shell, default, 0, new PointerPointProperties(), KeyModifiers.None));
        var next = Cell(shell, "d1");
        next.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, next,
            new Pointer(2, PointerType.Mouse, true), shell, default, 0, new PointerPointProperties(), KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
        Assert.True(popup.IsOpen);
        Assert.Equal(1, visual.Opacity);
        Assert.Equal(0, slide.Y);
        clock.Advance(shell, 100);
        Assert.Equal(1.0625, Scale(cell).ScaleX, 6); // cubic ease-out to 1 over 200 ms
        clock.Advance(shell, 100);
        Assert.Equal(1, Scale(cell).ScaleX);
        Assert.False(shell.StampAnimationsRunning);
    });

    [Fact]
    public Task SwitchingStampsMidEntranceContinuesTheOriginalFadeAndSlide() => AnimatedShell((shell, _, clock) =>
    {
        var popup = Hover(shell, "d0");
        var visual = Assert.IsType<Panel>(popup.Child);
        var slide = Assert.IsType<TranslateTransform>(visual.RenderTransform);
        clock.Advance(shell, 75);
        double y = slide.Y;
        var next = Cell(shell, "d1");
        next.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, next,
            new Pointer(2, PointerType.Mouse, true), shell, default, 0, new PointerPointProperties(), KeyModifiers.None));
        Assert.True(popup.IsOpen);
        Assert.Equal(0.5, visual.Opacity, 6);
        Assert.Equal(y, slide.Y);
        clock.Advance(shell, 105);
        Assert.Equal(1, visual.Opacity);
        Assert.Equal(0, slide.Y, 6);
        clock.Advance(shell, 95);
        Assert.False(shell.StampAnimationsRunning);
    });

    [Fact]
    public Task RefreshCloseAndPanicCancelFiniteWorkAndDismissTheCard() => AnimatedShell((shell, quests, clock) =>
    {
        var def = QuestDefinition.DailyQuests.Find(d => d.Id == "pop_parade_d")!;
        quests.TrackBubblesPopped(def.TargetValue);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.StampAnimationsRunning);
        shell.RefreshQuestStamps();
        Assert.False(shell.StampAnimationsRunning); // the discarded cell has no remaining clock
        var popup = Hover(shell, "d0");
        Assert.True(shell.StampAnimationsRunning);
        clock.Advance(shell, 100); // mid-zoom and mid-lift, so the resets below are not vacuous
        var hostScale = Assert.IsType<ScaleTransform>(shell.Named<Grid>("QuestStampHost")!.RenderTransform);
        Assert.True(Scale(Cell(shell, "d0")).ScaleX > 1);
        Assert.True(hostScale.ScaleX > 1);
        Assert.Equal(20, Cell(shell, "d0").ZIndex);
        var surface = PanicSurfaces.All.Single(s => s.Id == "quest-stamps");
        Assert.Null(surface.OwnsTheScreen);
        surface.Stop(shell);
        Assert.False(popup.IsOpen);
        Assert.False(shell.StampAnimationsRunning);
        Assert.Equal(1, Scale(Cell(shell, "d0")).ScaleX);
        Assert.Equal(1, hostScale.ScaleX);
        Assert.Equal(0, Cell(shell, "d0").ZIndex);
        popup = Hover(shell, "d1");
        shell.Close();
        Assert.False(popup.IsOpen);
        Assert.False(shell.StampAnimationsRunning);
        clock.Advance(shell, 1000);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public Task PanicRepaintsQueuedCompletionWithoutPostponingItsPop() => AnimatedShell((shell, quests, _) =>
    {
        quests.TrackBubblesPopped(QuestDefinition.DailyQuests.Find(d => d.Id == "pop_parade_d")!.TargetValue);
        shell.StopQuestStampsForPanic();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Cell(shell, "d0").Children, c => c is IconGlyph { Kind: FluentIcons.Common.Symbol.Checkmark });
        Assert.False(shell.StampAnimationsRunning);
        Assert.DoesNotContain(Cell(shell, "d0").Children, c => Equals(c.Tag, "stamp-flash"));
        shell.RefreshQuestStamps(); // unrelated later repaint must not rediscover the pre-panic completion
        Assert.False(shell.StampAnimationsRunning);
        Assert.DoesNotContain(Cell(shell, "d0").Children, c => Equals(c.Tag, "stamp-flash"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task HostAndStampEachEaseAtTheirOwnDuration(bool host) => AnimatedShell((shell, _, clock) =>
    {
        Hover(shell, "d0");
        clock.Advance(shell, 75);
        var scale = host ? Assert.IsType<ScaleTransform>(shell.Named<Grid>("QuestStampHost")!.RenderTransform)
            : Scale(Cell(shell, "d0"));
        Assert.Equal(host ? 1.015 : 1 + 0.5 * (1 - Math.Pow(1 - 75d / 170, 3)), scale.ScaleX, 6);
    });

    [Fact]
    public Task PopupShadowMatchesWpfWithoutMotion() => Shell((shell, _) =>
    {
        var popup = Hover(shell, "d0");
        var visual = Assert.IsType<Panel>(popup.Child);
        var shadow = visual.Children.OfType<Border>().Single(b => Equals(b.Tag, "stamp-card-shadow"));
        Assert.Equal(20, shadow.BoxShadow[0].Blur);
        Assert.Equal(5 / Math.Sqrt(2), shadow.BoxShadow[0].OffsetX, 6);
        Assert.Equal(5 / Math.Sqrt(2), shadow.BoxShadow[0].OffsetY, 6);
        Assert.Equal(140, shadow.BoxShadow[0].Color.A);
        Assert.Equal(24, visual.Margin.Left);
        // Compare actual card placement against the same popup without its shadow margin.
        // Disable screen-edge corrections so they cannot hide a horizontal anchor regression.
        popup.PlacementConstraintAdjustment = global::Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.None;
        var card = visual.Children.OfType<Border>().Single(b => !ReferenceEquals(b, shadow));
        PixelPoint CardCentre() => card.PointToScreen(new Point(card.Bounds.Width / 2, 0));
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            visual.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        Layout();
        var padded = CardCentre();
        visual.Margin = default;
        // WPF MainWindow.QuestStamps.cs:809-811, and the original Avalonia card anchor.
        popup.HorizontalOffset = -6;
        popup.VerticalOffset = 10;
        Layout();
        var unpadded = CardCentre();
        Assert.InRange(padded.X - unpadded.X, -1, 1);
        Assert.InRange(padded.Y - unpadded.Y, -1, 1);
    });

    [Fact]
    public Task CachedRemoteArtWinsAndModOverridesPrecedeLegacySwaps() => Shell((_, _) =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-stamp-art-");
        var mod = System.IO.Path.Combine(dir.FullName, "mod.png");
        var remote = System.IO.Path.Combine(dir.FullName, "logo.png");
        using (var bmp = new WriteableBitmap(new PixelSize(5, 3), new Vector(96, 96))) bmp.Save(mod);
        using (var bmp = new WriteableBitmap(new PixelSize(7, 3), new Vector(96, 96))) bmp.Save(remote);
        var previous = CoreModArt.OverridePathProvider;
        var def = new QuestDefinition { ImagePath = "pack://application:,,,/Resources/logo.png" };
        try
        {
            CoreSettings.Current.ActiveModId = BuiltInMods.SissyHypnoId;
            CoreModArt.OverridePathProvider = resource => resource == "logo.png" ? mod : null;
            ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.ClearQuestArtCache();
            Assert.Equal(5, ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.GetQuestArt(def)!.PixelSize.Width);
            def.CachedImagePath = remote;
            var image = ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.GetQuestArt(def)!;
            Assert.Equal(7, image.PixelSize.Width);
            Assert.Same(image, ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.GetQuestArt(def));
        }
        finally
        {
            CoreModArt.OverridePathProvider = previous;
            ConditioningControlPanel.Avalonia.Views.Tabs.QuestsTabView.ClearQuestArtCache();
            dir.Delete(true);
        }
    });

}
