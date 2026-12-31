using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LeashHolderCard.cs:240-249, 474-480, 526-533, 620-628, 751-760: header avatar/dot/heart tag
/// swing, sheet stagger, preset/sticker pop and sparks, and tug wobble.</summary>
public sealed class LeashHolderFxTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    private static HeldLeash Held(string? id = null, bool online = true, string? avatarUrl = null) => new(
        new LeashPerson(id ?? Guid.NewGuid().ToString("N"), "Friend", avatarUrl), online, LeashIntensity.Strict, DateTimeOffset.UtcNow, 3, null,
        new("20261023", 30, 2, 3, 5, true, null, 900, false, DateTimeOffset.UtcNow),
        new[] { new WeekDay("20261023", WeekMark.Today) }, Array.Empty<Punishment>(), null, 0);

    private sealed class FakeService : ILeashService
    {
        public bool Available => true;
        public LeashSnapshot Snapshot => LeashSnapshot.Empty;
        public bool ReceiptsSupported => false;
        public event Action<LeashSnapshot>? SnapshotChanged { add { } remove { } }
        public event Action? ReceiptsChanged { add { } remove { } }
        public event Action<LeashEvent>? EventArrived { add { } remove { } }
        public Punishment? GateDue => null;
        public TaskCompletionSource<LeashSendResult>? Hold;
        public void NoteShown(string? id) { }
        public IReadOnlyList<LeashSentItem> SentTo(string id) => Array.Empty<LeashSentItem>();
        private Task<LeashSendResult> Send() => Hold?.Task ?? Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> OfferAsync(string id) => Send();
        public Task<LeashSendResult> AssignAsync(string id, AssignKind k, int size, LeashWatch? watch = null) => Send();
        public Task<LeashSendResult> PunishAsync(string id, PunishKind k, int size, LeashWatch? watch = null) => Send();
        public Task<LeashSendResult> RewardAsync(string id, RewardKind k, string? token = null, int? size = null) => Send();
        public Task<LeashSendResult> TugAsync(string id) => Send();
        public Task<bool> ReleaseAsync(string id) => Task.FromResult(true);
        public Task CutAsync() => Task.CompletedTask;
        public Task SetIntensityAsync(LeashIntensity i) => Task.CompletedTask;
        public Task SetDndAsync(LeashDnd d) => Task.CompletedTask;
        public Task SetVideoMaxAsync(int n) => Task.CompletedTask;
        public Task SetRemoteModeAsync(LeashRemoteMode m) => Task.CompletedTask;
        public Task CompleteAsync(string id) => Task.CompletedTask;
        public Task<bool> PardonAsync(string id) => Task.FromResult(false);
        public Task<LeashAnswerResult> AnswerAsync(string id, bool yes, LeashIntensity i) => Task.FromResult(LeashAnswerResult.Done);
    }

    private static void Setup()
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static T Find<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().Single(c => c.Tag as string == tag);
    private static bool HasResult(Control card) => card.GetLogicalDescendants().OfType<Control>().Any(c => c.Tag as string == "leash-holder-result");
    private static void Click(Control root, string tag)
    {
        var b = Find<Button>(root, tag); Assert.True(b.IsEffectivelyEnabled);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Step(SteppedTime time, double ms) { time.Advance(TimeSpan.FromMilliseconds(ms)); BeatLoop.StepAll(); }

    private static void RunWithMotion(Action<SteppedTime> body) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var s = CoreSettings.Current;
        var oldSettings = (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode);
        var (oldTime, oldProbe, time) = (BeatLoop.Time, UiMotionPreference.OsProbe, new SteppedTime());
        try
        {
            SoftwareRender.ResetForTests();
            UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
            BeatLoop.Time = time;
            (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode) = (MotionLevel.Full, false, false, false);
            body(time);
        }
        finally
        {
            (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode) = oldSettings;
            BeatLoop.Time = oldTime; UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
            SoftwareRender.ResetForTests();
        }
    });

    [Fact]
    public Task HeaderShowsAvatarPhotoOnlineDotAndHeartTag() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var id = Guid.NewGuid().ToString("N");
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromResult(Png); };
        var window = new Window { Width = 360, Height = 640 };
        try
        {
            var held = Held(id, online: true, avatarUrl: $"/img/holder-{id}.png");
            var card = new LeashHolderCard(held, () => new FakeService());
            window.Content = card; window.Show(); Dispatcher.UIThread.RunJobs();
            var header = Find<Grid>(card, "leash-holder-header");
            var disc = header.GetLogicalDescendants().OfType<Border>().Single(b => b.CornerRadius.TopLeft == 23);
            for (var i = 0; i < 40 && disc.Background is not ImageBrush; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.IsType<ImageBrush>(disc.Background); Assert.Single(fetched);
            Assert.Contains(header.GetLogicalDescendants().OfType<Ellipse>(), e => ReferenceEquals(e.Fill, FriendsDrawer.Mint));
            Assert.Equal(22, Find<Viewbox>(header, "leash-tag").Height);
            Assert.NotNull(Find<TextBlock>(header, "leash-holder-day"));
            Assert.NotNull(Find<TextBlock>(header, "leash-holder-state"));
            card.Update(held with { Online = false }); Dispatcher.UIThread.RunJobs();
            header = Find<Grid>(card, "leash-holder-header");
            Assert.Contains(header.GetLogicalDescendants().OfType<Ellipse>(), e => ReferenceEquals(e.Fill, FriendsDrawer.OfflineDot));
            Assert.DoesNotContain(header.GetLogicalDescendants().OfType<Ellipse>(), e => ReferenceEquals(e.Fill, FriendsDrawer.Mint));
        }
        finally { window.Close(); KnockCard.FetchPicture = oldFetch; }
    });

    [Fact]
    public void HeartTagSwingsOnlyAtFullMotionAndStopsOnDetachOrRebuild() => RunWithMotion(time =>
    {
        var s = CoreSettings.Current; var held = Held();
        var card = new LeashHolderCard(held, () => new FakeService());
        var window = new Window { Content = card, Width = 360, Height = 640 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var tag = Find<Control>(card, "leash-tag");
            var rot = Assert.IsType<RotateTransform>(tag.RenderTransform);
            Assert.Single(BeatLoop.Running, l => ReferenceEquals(l.Owner, tag));
            Assert.Equal(-8, rot.Angle, 3);
            Step(time, 750); Assert.Equal(0, rot.Angle, 3);
            Step(time, 750); Assert.Equal(8, rot.Angle, 3);
            card.Update(held with { Day = held.Day + 1 });
            var nextTag = Find<Control>(card, "leash-tag");
            Assert.NotSame(tag, nextTag);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, tag));
            Assert.Single(BeatLoop.Running, l => ReferenceEquals(l.Owner, nextTag));
            window.Content = null; Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, nextTag));
            foreach (var (level, gentle) in new[] { (MotionLevel.Reduced, false), (MotionLevel.Off, false), (MotionLevel.Full, true) })
            {
                (s.MotionLevel, s.GentleVisuals) = (level, gentle);
                var still = new LeashHolderCard(held, () => new FakeService());
                window.Content = still; Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, Find<Control>(still, "leash-tag")));
                window.Content = null; Dispatcher.UIThread.RunJobs();
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void OpeningSheetStaggersInUnlessMotionOff_AndSurvivesRebuildCleanly() => RunWithMotion(time =>
    {
        var s = CoreSettings.Current; var held = Held();
        var card = new LeashHolderCard(held, () => new FakeService());
        var window = new Window { Content = card, Width = 360, Height = 640 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Click(card, "leash-btn:assign");
            var sheet = Find<Control>(card, "leash-sheet:assign");
            var move = Assert.IsType<TranslateTransform>(sheet.RenderTransform);
            Assert.Equal(0, sheet.Opacity, 3); Assert.Equal(10, move.Y, 3);
            Assert.Single(BeatLoop.Running, l => ReferenceEquals(l.Owner, sheet));
            Step(time, 110); Assert.InRange(sheet.Opacity, 0.1, 0.99); Assert.InRange(move.Y, 0.1, 9.9);
            Step(time, 150); Assert.Equal(1, sheet.Opacity, 3); Assert.Equal(0, move.Y, 3); Assert.Null(sheet.RenderTransform);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, sheet));
            card.Update(held);
            var rebuilt = Find<Control>(card, "leash-sheet:assign");
            Assert.Equal(1, rebuilt.Opacity, 3);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, rebuilt));
            // Detaching mid-stagger settles opacity and clears RenderTransform so reattaching never leaves a hidden/offset sheet.
            Click(card, "leash-btn:punish");
            var mid = Find<Control>(card, "leash-sheet:punish");
            Step(time, 50); Assert.True(mid.Opacity < 1);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            window.Content = card; Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, mid.Opacity, 3); Assert.Null(mid.RenderTransform);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, mid));
            s.GentleVisuals = true; Click(card, "leash-btn:reward");
            var gentleSheet = Find<Control>(card, "leash-sheet:reward");
            Step(time, 220); Assert.True(gentleSheet.Opacity < 1);
            Step(time, 80); Assert.Equal(1, gentleSheet.Opacity, 3); Assert.Null(gentleSheet.RenderTransform);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, gentleSheet));
            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Off, false);
            Click(card, "leash-btn:punish");
            var stillSheet = Find<Control>(card, "leash-sheet:punish");
            Assert.Equal(1, stillSheet.Opacity, 3);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, stillSheet));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PresetChipAndStickerPopAndEmitSparksThatCleanUp() => RunWithMotion(time =>
    {
        var s = CoreSettings.Current; var svc = new FakeService();
        var card = new LeashHolderCard(Held(), () => svc);
        var window = new Window { Content = card, Width = 360, Height = 640 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var fx = Find<Canvas>(card, "leash-holder-fx");
            Assert.False(fx.IsHitTestVisible); Assert.False(fx.ClipToBounds);
            Click(card, "leash-btn:punish"); svc.Hold = new TaskCompletionSource<LeashSendResult>();
            var chip = Find<Button>(card, "leash-punish:lines:5");
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var scale = Assert.IsType<ScaleTransform>(chip.RenderTransform);
            var sparks = fx.Children.OfType<Ellipse>().ToList();
            Assert.Equal(8, sparks.Count);
            Assert.All(sparks, d => Assert.True(ReferenceEquals(d.Fill, FriendsDrawer.Red) || ReferenceEquals(d.Fill, FriendsDrawer.Gold)));
            Step(time, 100); Assert.Equal(1.18, scale.ScaleX, 3); Assert.Equal(1.18, scale.ScaleY, 3);
            Step(time, 260); Assert.Equal(1, scale.ScaleX, 3); Assert.False(ReferenceEquals(chip.RenderTransform, scale));
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, chip));
            svc.Hold.SetResult(new LeashSendResult(LeashSendStatus.Sent)); svc.Hold = null; Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(fx.Children);
            Step(time, 900); Assert.Empty(fx.Children); Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, fx));

            s.MotionLevel = MotionLevel.Reduced; Click(card, "leash-btn:assign"); svc.Hold = new TaskCompletionSource<LeashSendResult>();
            var assignChip = Find<Button>(card, "leash-assign:minutes:30");
            assignChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, fx.Children.OfType<Ellipse>().Count());
            Step(time, 100); Assert.Equal(1.09, Assert.IsType<ScaleTransform>(assignChip.RenderTransform).ScaleX, 3);
            svc.Hold.SetResult(new LeashSendResult(LeashSendStatus.Sent)); svc.Hold = null; Step(time, 900); Assert.Empty(fx.Children);

            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Full, true); Click(card, "leash-btn:reward"); svc.Hold = new TaskCompletionSource<LeashSendResult>();
            var pardonChip = Find<Button>(card, "leash-reward:pardon");
            pardonChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, fx.Children.OfType<Ellipse>().Count()); Step(time, 100); Assert.Equal(1.09, Assert.IsType<ScaleTransform>(pardonChip.RenderTransform).ScaleX, 3);
            svc.Hold.SetResult(new LeashSendResult(LeashSendStatus.Sent)); svc.Hold = null; Step(time, 900); Assert.Empty(fx.Children);

            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Off, false); Click(card, "leash-btn:reward"); svc.Hold = new TaskCompletionSource<LeashSendResult>();
            var stillChip = Find<Button>(card, "leash-reward:pardon");
            stillChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Empty(fx.Children); Assert.True(stillChip.RenderTransform is not ScaleTransform st || st.ScaleX == 1);
            svc.Hold.SetResult(new LeashSendResult(LeashSendStatus.Sent)); svc.Hold = null; Dispatcher.UIThread.RunJobs();

            s.MotionLevel = MotionLevel.Full; Click(card, "leash-btn:reward"); svc.Hold = new TaskCompletionSource<LeashSendResult>();
            var sticker = Find<Button>(card, "leash-reward:sticker:star");
            sticker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var stickerSparks = fx.Children.OfType<Ellipse>().ToList();
            Assert.Equal(10, stickerSparks.Count);
            Assert.All(stickerSparks, d => Assert.True(ReferenceEquals(d.Fill, FriendsDrawer.Gold) || ReferenceEquals(d.Fill, FriendsDrawer.Mint)));
            Assert.IsType<ScaleTransform>(sticker.RenderTransform);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            Assert.Empty(fx.Children);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, fx) || ReferenceEquals(l.Owner, sticker));
            svc.Hold.SetResult(new LeashSendResult(LeashSendStatus.Sent)); Dispatcher.UIThread.RunJobs();
            window.Content = card; Dispatcher.UIThread.RunJobs();
            Assert.True(HasResult(card));
            Assert.True(card.ResultTimer.IsEnabled); Assert.Equal(TimeSpan.FromSeconds(3), card.ResultTimer.Interval);
            // Headless MainLoop never fires DispatcherTimers, so fire the 3 s one by hand (FrameClockTests).
            typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(card.ResultTimer, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(HasResult(card));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void TugWobblesCardOnlyWhenSentAndMotionOn() => RunWithMotion(time =>
    {
        var s = CoreSettings.Current; var prior = new ScaleTransform(1, 1);
        var card = new LeashHolderCard(Held(), () => new FakeService()) { RenderTransform = prior };
        var window = new Window { Content = card, Width = 360, Height = 640 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Click(card, "leash-btn:tug");
            var group = Assert.IsType<TransformGroup>(card.RenderTransform); Assert.Same(prior, group.Children[0]);
            var (turn, move) = (Assert.IsType<RotateTransform>(group.Children[1]), Assert.IsType<TranslateTransform>(group.Children[2]));
            Step(time, 156); Assert.Equal(-12, move.X, 3); Assert.Equal(-2.2, turn.Angle, 3);
            Step(time, 156); Assert.Equal(5, move.X, 3); Assert.Equal(1.1, turn.Angle, 3);
            Step(time, 208); Assert.Same(prior, card.RenderTransform);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, card));
            Click(card, "leash-btn:tug"); Assert.Same(prior, card.RenderTransform); // throttled: no wobble
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, card));

            s.MotionLevel = MotionLevel.Reduced;
            var reduced = new LeashHolderCard(Held(), () => new FakeService()) { RenderTransform = prior };
            window.Content = reduced; Dispatcher.UIThread.RunJobs();
            Click(reduced, "leash-btn:tug");
            var rGroup = Assert.IsType<TransformGroup>(reduced.RenderTransform);
            Step(time, 156); Assert.Equal(-6, Assert.IsType<TranslateTransform>(rGroup.Children[2]).X, 3);
            Assert.Equal(-1.1, Assert.IsType<RotateTransform>(rGroup.Children[1]).Angle, 3);
            window.Content = null; Dispatcher.UIThread.RunJobs();
            Assert.Same(prior, reduced.RenderTransform); Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, reduced));

            s.MotionLevel = MotionLevel.Off;
            var still = new LeashHolderCard(Held(), () => new FakeService()) { RenderTransform = prior };
            window.Content = still; Dispatcher.UIThread.RunJobs();
            Click(still, "leash-btn:tug"); Assert.Same(prior, still.RenderTransform);
            Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, still));
        }
        finally { window.Close(); }
    });
}
