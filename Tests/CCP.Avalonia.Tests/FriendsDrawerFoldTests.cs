using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF FriendsDrawer.Dares.cs (:19, :92-157, :233-239) and FriendsDrawer.Folds.cs (:115, :203-221, :280-301):
/// Dares fold collapse/expand and dismiss persistence, badge pop on new unseen items, open rise-in motion/open guards,
/// and clean teardown on close, window close, and panic without leaking BeatLoops or touching real user data.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FriendsDrawerFoldTests
{
    private static readonly DateTimeOffset FoldNow = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeDares : IDaresService
    {
        public event Action? Changed;
        public DaresSnapshot Snapshot { get; private set; }
        public bool IsPreview => false;
        public TaskCompletionSource<DareActResult>? HoldAct;

        public FakeDares(params DareBet[] bets) => Snapshot = new DaresSnapshot(true, new DaresMe(null, true, true, 0), bets);

        public void Push(params DareBet[] bets)
        {
            Snapshot = new DaresSnapshot(true, new DaresMe(null, true, true, 0), bets);
            Changed?.Invoke();
        }

        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DareCreateOutcome> CreateAsync(string friendId, DareSlip slip, CancellationToken ct = default)
            => Task.FromResult(new DareCreateOutcome(DareCreateStatus.Sent));
        public Task<DareActResult> ActAsync(string betId, DareOp op, CancellationToken ct = default)
            => HoldAct?.Task ?? Task.FromResult(DareActResult.Done);
    }

    private sealed class FakeLeash : ILeashService
    {
        public bool Available => true;
        public LeashSnapshot Snapshot { get; private set; } = LeashSnapshot.Empty;
        public bool ReceiptsSupported { get; set; }
        public event Action<LeashSnapshot>? SnapshotChanged;
        public event Action? ReceiptsChanged { add { } remove { } }
        public event Action<LeashEvent>? EventArrived { add { } remove { } }
        public Punishment? GateDue => null;
        public void Push(LeashSnapshot snap) { Snapshot = snap; SnapshotChanged?.Invoke(snap); }
        public void NoteShown(string? id) { }
        public IReadOnlyList<LeashSentItem> SentTo(string id) => Array.Empty<LeashSentItem>();
        public Task<LeashSendResult> OfferAsync(string id) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> AssignAsync(string id, AssignKind k, int size, LeashWatch? w = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> PunishAsync(string id, PunishKind k, int size, LeashWatch? w = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> RewardAsync(string id, RewardKind k, string? t = null, int? size = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> TugAsync(string id) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<bool> ReleaseAsync(string id) => Task.FromResult(true);
        public Task CutAsync() => Task.CompletedTask;
        public Task SetIntensityAsync(LeashIntensity level) => Task.CompletedTask;
        public Task SetDndAsync(LeashDnd dnd) => Task.CompletedTask;
        public Task SetVideoMaxAsync(int max) => Task.CompletedTask;
        public Task SetRemoteModeAsync(LeashRemoteMode mode) => Task.CompletedTask;
        public Task CompleteAsync(string id) => Task.CompletedTask;
        public Task<bool> PardonAsync(string id) => Task.FromResult(false);
        public Task<LeashAnswerResult> AnswerAsync(string id, bool accept, LeashIntensity level) => Task.FromResult(LeashAnswerResult.Done);
    }

    private static DareBet Bet(string id, DareSide me = DareSide.From, DareState state = DareState.Running,
        DateTimeOffset? at = null, DateTimeOffset? settledAt = null)
    {
        var when = at ?? FoldNow;
        return new DareBet(id, me, new DareFriend("f", "Fen", null), DareType.Cant,
            new DareWhat(DareKind.Pics, "100"), DareDeadline.ThreeHours, when.AddHours(3), false,
            new DareStake(DareStakeKind.Sp, 50), new DareStake(DareStakeKind.Sp, 50),
            Array.Empty<DareSeal>(), state, null, 0, 0, null, null, null, when, when, settledAt, null);
    }

    private static DareBet[] SampleBets() => new[]
    {
        Bet("off", me: DareSide.To, state: DareState.Sent, at: FoldNow.AddMinutes(-10)),
        Bet("run", at: FoldNow.AddHours(-2)),
        Bet("s0", state: DareState.Passed, at: FoldNow.AddHours(-5), settledAt: FoldNow.AddHours(-1)),
        Bet("s1", state: DareState.Passed, at: FoldNow.AddHours(-6), settledAt: FoldNow.AddHours(-3)),
    };

    private static T? Find<T>(Control root, string tag) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Tag as string == tag);

    private static void Click(Control root, string tag) =>
        Find<Button>(root, tag)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static bool OwnedByDrawer(BeatLoop loop, FriendsDrawer drawer) =>
        ReferenceEquals(loop.Owner, drawer) || loop.Owner.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, drawer));

    private static LeashSnapshot LeashSnap(Assignment? task = null, LeashOffer? offer = null)
    {
        var person = new LeashPerson("juno", "Juno", null);
        var me = new MyLeash(person, LeashIntensity.Standard, FoldNow.AddDays(-2), 2, null, LeashRemoteMode.Ask,
            Array.Empty<Punishment>(), task, 0, Array.Empty<Sticker>());
        return new LeashSnapshot(me, Array.Empty<HeldLeash>(), offer == null ? Array.Empty<LeashOffer>() : new[] { offer });
    }

    [Fact]
    public Task DaresFoldStateAndDismissalsPersistAcrossRecreateAndReloadWithoutTouchingRealProfile() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ccp-friends-fold-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var foldFile = Path.Combine(tempDir, "friends_folds.json");
        var realProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ConditioningControlPanel", "friends_folds.json");
        DateTime? realBefore = File.Exists(realProfile) ? File.GetLastWriteTimeUtc(realProfile) : null;

        var oldLoad = FriendsFold.Load;
        var oldSave = FriendsFold.Save;
        var oldDares = FriendsDrawer.DaresSource;
        var (svc, _) = FriendsDrawerTests.Service();
        try
        {
            FriendsFold.Load = () => File.Exists(foldFile)
                ? JsonSerializer.Deserialize<FriendsFoldState>(File.ReadAllText(foldFile)) ?? new FriendsFoldState()
                : new FriendsFoldState();
            FriendsFold.Save = s => File.WriteAllText(foldFile, JsonSerializer.Serialize(s));
            FriendsFold.ClearCache();

            var dares = new FakeDares(SampleBets());
            FriendsDrawer.DaresSource = () => dares;
            await svc.RefreshAsync();

            // First drawer starts folded: one top row + "3 more".
            var first = new FriendsDrawer(svc);
            Assert.False(first.DaresListOpen);
            Assert.Equal(new[] { "off" }, first.DareRowIds);
            Assert.NotNull(Find<Button>(first.DaresStrip, "dares-more"));

            // Expanding persists DaresOpen and lists every bet newest first; only settled rows wear dismiss x.
            Click(first.DaresStrip, "dares-more");
            Assert.True(first.DaresListOpen);
            Assert.Equal(new[] { "off", "s0", "run", "s1" }, first.DareRowIds);
            Assert.Equal(2, first.DaresStrip.GetLogicalDescendants().OfType<Button>().Count(b => b.Tag as string == "dares-dismiss"));

            // Dismissing a settled row persists DaresDismissed.
            first.DismissDare("s0");
            Assert.Equal(new[] { "off", "run", "s1" }, first.DareRowIds);
            Assert.True(File.Exists(foldFile));

            // Simulate a fresh process reload and a new FriendsDrawer instance.
            FriendsFold.ClearCache();
            var second = new FriendsDrawer(svc);
            Assert.True(second.DaresListOpen);
            Assert.Equal(new[] { "off", "run", "s1" }, second.DareRowIds);

            // Collapsing persists DaresOpen = false across reload too.
            Click(second.DaresStrip, "friends-fold-toggle:dares");
            Assert.False(second.DaresListOpen);
            Assert.Equal(new[] { "off" }, second.DareRowIds);

            FriendsFold.ClearCache();
            var third = new FriendsDrawer(svc);
            Assert.False(third.DaresListOpen);
            Assert.Equal(new[] { "off" }, third.DareRowIds);

            // Dismissing every remaining settled row with no open bets hides the strip.
            dares.Push(SampleBets()[2], SampleBets()[3]);
            third.DismissDare("s1");
            Assert.False(third.DaresStrip.IsVisible);

            // Real ~/.local/share/ConditioningControlPanel was never mutated.
            DateTime? realAfter = File.Exists(realProfile) ? File.GetLastWriteTimeUtc(realProfile) : null;
            Assert.Equal(realBefore, realAfter);
        }
        finally
        {
            FriendsDrawer.DaresSource = oldDares;
            FriendsFold.Load = oldLoad;
            FriendsFold.Save = oldSave;
            FriendsFold.UseMemory();
            svc.Dispose();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    });

    [Theory]
    [InlineData(MotionLevel.Full, true, 1.0)]
    [InlineData(MotionLevel.Reduced, true, 0.5)]
    [InlineData(MotionLevel.Full, false, 0.5)] // OS ReduceMotion caps Full to Reduced
    [InlineData(MotionLevel.Off, true, 0.0)]
    public Task FoldBadgePopsOnNewItemInOpenDrawerAndRespectsMotionAndClosedState(MotionLevel level, bool osAnim, double expectedK) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var settings = CoreSettings.Current;
            var oldMotion = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
            var oldTime = BeatLoop.Time;
            var oldLeash = LeashHead.Service;
            var oldTables = GoonOpenTables.Fetch;
            var time = new SteppedTime();
            BeatLoop.Time = time;
            FriendsFold.UseMemory();
            GoonOpenTables.Fetch = _ => new TaskCompletionSource<OpenTablesReply>().Task;
            var leash = new FakeLeash();
            LeashHead.Service = leash;
            var (svc, _) = FriendsDrawerTests.Service();
            var drawer = new FriendsDrawer(svc);
            var host = new Window { Width = 360, Height = 640, Content = drawer };
            try
            {
                settings.MotionLevel = level;
                settings.GentleVisuals = false;
                UiMotionPreference.OsProbe = () => osAnim;
                UiMotionPreference.CacheStamp = long.MinValue;

                await svc.RefreshAsync();
                host.Show();
                Dispatcher.UIThread.RunJobs();

                // First look while open takes existing items as seen (no badge yet).
                drawer.OnOpened();
                leash.Push(LeashSnap());
                time.Advance(TimeSpan.FromSeconds(1));
                BeatLoop.StepAll();
                Assert.Equal(0, drawer.LeashBadge);
                Assert.Null(Find<Border>(drawer.LeashFold, "friends-fold-badge"));

                // New task arrives while open and folded: badge appears and pops when k > 0.
                var task1 = new Assignment("a1", AssignKind.Minutes, 15, null, "20261122", AssignStatus.Open, FoldNow);
                leash.Push(LeashSnap(task: task1));
                Assert.Equal(1, drawer.LeashBadge);
                var badge = Assert.IsType<Border>(Find<Border>(drawer.LeashFold, "friends-fold-badge"));
                Assert.Equal(1, badge.BoxShadow.Count);

                if (expectedK > 0)
                {
                    var scale = Assert.IsType<ScaleTransform>(badge.RenderTransform);
                    Assert.Equal(0.4, scale.ScaleX, 5);
                    Assert.Contains(BeatLoop.Running, l => ReferenceEquals(l.Owner, badge));
                    // Mid-pop at 130 ms overshoots past 1.0 with BackEase amplitude 0.6 * k.
                    time.Advance(TimeSpan.FromMilliseconds(130));
                    BeatLoop.StepAll();
                    Assert.True(scale.ScaleX > 1.0, $"Expected overshoot > 1.0, got {scale.ScaleX}");
                    // Settles cleanly at 1.0 by 260 ms and stops the BeatLoop.
                    time.Advance(TimeSpan.FromMilliseconds(150));
                    BeatLoop.StepAll();
                    Assert.Equal(1.0, scale.ScaleX, 5);
                    Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, badge));
                }
                else
                {
                    Assert.Null(badge.RenderTransform);
                    Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, badge));
                }

                // Closed drawer never pops a badge even when FillLeashFold rebuilds the header with a badge.
                drawer.OnClosed();
                drawer.Render();
                var closedBadge = Assert.IsType<Border>(Find<Border>(drawer.LeashFold, "friends-fold-badge"));
                Assert.NotSame(badge, closedBadge);
                Assert.Null(closedBadge.RenderTransform);
                Assert.DoesNotContain(BeatLoop.Running, l => ReferenceEquals(l.Owner, closedBadge));
            }
            finally
            {
                drawer.OnClosed();
                host.Close();
                LeashHead.Service = oldLeash;
                GoonOpenTables.Fetch = oldTables;
                GoonOpenTables.ResetForTests(); // the never-answering fetch above stays in flight otherwise and hangs the next RefreshAsync caller
                FriendsFold.UseMemory();
                svc.Dispose();
                (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = oldMotion;
                UiMotionPreference.CacheStamp = long.MinValue;
                time.Advance(TimeSpan.FromSeconds(5));
                BeatLoop.StepAll();
                BeatLoop.Time = oldTime;
            }
        });

    [Theory]
    [InlineData(MotionLevel.Full, true)]
    [InlineData(MotionLevel.Reduced, true)]
    [InlineData(MotionLevel.Off, false)]
    public Task OpenRiseInStaggersDaresFeedAndLeashOnlyWhenOpenAndMotionAllows(MotionLevel level, bool shouldRise) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var settings = CoreSettings.Current;
            var oldMotion = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
            var oldTime = BeatLoop.Time;
            var oldDares = FriendsDrawer.DaresSource;
            var oldLeash = LeashHead.Service;
            var oldTables = GoonOpenTables.Fetch;
            var time = new SteppedTime();
            BeatLoop.Time = time;
            FriendsFold.UseMemory();
            GoonOpenTables.Fetch = _ => new TaskCompletionSource<OpenTablesReply>().Task;
            var dares = new FakeDares(SampleBets());
            FriendsDrawer.DaresSource = () => dares;
            var leash = new FakeLeash();
            LeashHead.Service = leash;
            var feed = new FriendsFeed(() => "u_me");
            var t0 = DateTime.UtcNow.AddMinutes(-10);
            feed.Add(new FriendEvent(FriendEventKind.PokeReceived, "u_on", "Mia", t0, "f1", Detail: PokeSet.Shipped[0]));
            feed.Add(new FriendEvent(FriendEventKind.PokeReceived, "u_on", "Mia", t0.AddMinutes(1), "f2", Detail: PokeSet.Shipped[0]));
            feed.Add(new FriendEvent(FriendEventKind.PokeReceived, "u_on", "Mia", t0.AddMinutes(2), "f3", Detail: PokeSet.Shipped[0]));

            var (svc, _) = FriendsDrawerTests.Service();
            var drawer = new FriendsDrawer(svc) { FeedSource = () => feed };
            var host = new Window { Width = 360, Height = 640, Content = drawer };
            try
            {
                settings.MotionLevel = level;
                settings.GentleVisuals = false;
                UiMotionPreference.OsProbe = () => true;
                UiMotionPreference.CacheStamp = long.MinValue;

                await svc.RefreshAsync();
                host.Show();
                Dispatcher.UIThread.RunJobs();

                // Closed drawer: ToggleDares never starts a rise-in animation.
                drawer.ToggleDares();
                Assert.True(drawer.DaresListOpen);
                var closedRow = Find<Border>(drawer.DaresStrip, "dares-row:off")!;
                Assert.Equal(1.0, closedRow.Opacity);
                Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));
                drawer.ToggleDares(); // fold back before opening drawer

                // Open the drawer and settle entrance.
                drawer.OnOpened();
                leash.Push(LeashSnap());
                time.Advance(TimeSpan.FromSeconds(1));
                BeatLoop.StepAll();

                // Opening Dares rises its rows in when transitions are allowed.
                drawer.ToggleDares();
                var dareRow = Find<Border>(drawer.DaresStrip, "dares-row:off")!;
                if (shouldRise)
                {
                    Assert.Equal(0.0, dareRow.Opacity);
                    Assert.Equal(10.0, Assert.IsType<TranslateTransform>(dareRow.RenderTransform).Y, 5);
                    time.Advance(TimeSpan.FromMilliseconds(500));
                    BeatLoop.StepAll();
                    Assert.Equal(1.0, dareRow.Opacity);
                    Assert.Equal(0.0, Assert.IsType<TranslateTransform>(dareRow.RenderTransform).Y, 5);
                }
                else
                {
                    Assert.Equal(1.0, dareRow.Opacity);
                    Assert.Null(dareRow.RenderTransform);
                }

                // Folding Dares back does NOT rise rows in.
                drawer.ToggleDares();
                var foldedRow = Find<Border>(drawer.DaresStrip, "dares-row:off")!;
                Assert.Equal(1.0, foldedRow.Opacity);
                Assert.Null(foldedRow.RenderTransform);

                // Opening Feed rises its rows in when transitions are allowed.
                drawer.ToggleFeed();
                var feedRow = Find<Border>(drawer.FeedSection, "friends-feed-line:f3")!;
                if (shouldRise)
                {
                    Assert.Equal(0.0, feedRow.Opacity);
                    Assert.Equal(10.0, Assert.IsType<TranslateTransform>(feedRow.RenderTransform).Y, 5);
                    time.Advance(TimeSpan.FromMilliseconds(500));
                    BeatLoop.StepAll();
                    Assert.Equal(1.0, feedRow.Opacity);
                }
                else
                {
                    Assert.Equal(1.0, feedRow.Opacity);
                }

                // Incoming leash offer auto-opens the folded leash and rises its body in.
                var body = (Border)drawer.LeashSection!.Parent!;
                Assert.False(body.IsVisible);
                var offer = new LeashOffer(new LeashPerson("kit", "Kit", null), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5)) { Id = "o1" };
                leash.Push(LeashSnap(offer: offer));
                Assert.True(body.IsVisible);
                if (shouldRise)
                {
                    Assert.Equal(0.0, body.Opacity);
                    Assert.Equal(10.0, Assert.IsType<TranslateTransform>(body.RenderTransform).Y, 5);
                    time.Advance(TimeSpan.FromMilliseconds(500));
                    BeatLoop.StepAll();
                    Assert.Equal(1.0, body.Opacity);
                    Assert.Equal(0.0, Assert.IsType<TranslateTransform>(body.RenderTransform).Y, 5);
                }
                else
                {
                    Assert.Equal(1.0, body.Opacity);
                }
            }
            finally
            {
                drawer.OnClosed();
                host.Close();
                FriendsDrawer.DaresSource = oldDares;
                LeashHead.Service = oldLeash;
                GoonOpenTables.Fetch = oldTables;
                GoonOpenTables.ResetForTests(); // the never-answering fetch above stays in flight otherwise and hangs the next RefreshAsync caller
                FriendsFold.UseMemory();
                svc.Dispose();
                (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = oldMotion;
                UiMotionPreference.CacheStamp = long.MinValue;
                time.Advance(TimeSpan.FromSeconds(5));
                BeatLoop.StepAll();
                BeatLoop.Time = oldTime;
            }
        });

    [Fact]
    public Task CloseWindowCloseAndPanicStopAllFoldLoopsAndIgnoreMidFlightDareContinuations() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = CoreSettings.Current;
        var oldMotion = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        var oldTime = BeatLoop.Time;
        var oldDares = FriendsDrawer.DaresSource;
        var oldLeash = LeashHead.Service;
        var oldTables = GoonOpenTables.Fetch;
        var time = new SteppedTime();
        BeatLoop.Time = time;
        FriendsFold.UseMemory();
        GoonOpenTables.Fetch = _ => new TaskCompletionSource<OpenTablesReply>().Task;
        var dares = new FakeDares(SampleBets());
        FriendsDrawer.DaresSource = () => dares;
        var leash = new FakeLeash();
        LeashHead.Service = leash;
        var (svc, _) = FriendsDrawerTests.Service();
        var drawer = new FriendsDrawer(svc);
        var host = new Window { Width = 360, Height = 640, Content = drawer };
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            settings.GentleVisuals = false;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;

            await svc.RefreshAsync();
            host.Show();
            Dispatcher.UIThread.RunJobs();
            drawer.OnOpened();
            leash.Push(LeashSnap());
            time.Advance(TimeSpan.FromSeconds(1));
            BeatLoop.StepAll();

            // Start badge pop, dares rise-in, and dismiss fade-away simultaneously.
            leash.Push(LeashSnap(task: new Assignment("a1", AssignKind.Minutes, 10, null, "20261122", AssignStatus.Open, FoldNow)));
            drawer.ToggleDares();
            var settledRow = Find<Border>(drawer.DaresStrip, "dares-row:s0")!;
            drawer.DismissDare("s0", settledRow);
            Assert.Contains(BeatLoop.Running, l => OwnedByDrawer(l, drawer));

            // OnClosed stops every active BeatLoop and unhooks dares immediately.
            drawer.OnClosed();
            Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));
            Assert.DoesNotContain("s0", FriendsFold.State.DaresDismissed); // cancelled mid-fade, no late repaint

            // Re-open, start loops again, then close the host Window directly (without explicit OnClosed).
            drawer.OnOpened();
            drawer.ToggleDares(); // fold
            drawer.ToggleDares(); // open with rise-in
            Assert.Contains(BeatLoop.Running, l => OwnedByDrawer(l, drawer));

            // Mid-flight DareActAsync interrupted by panic stays silent and does not repaint.
            dares.HoldAct = new TaskCompletionSource<DareActResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var actTask = drawer.DareActAsync("run", DareOp.Cancel);
            PanicAftermath.ArmQuiet();
            PanicSurfaces.All.Single(s => s.Id == "dares-cards").Stop(null!);
            host.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));
            dares.HoldAct.SetResult(DareActResult.TryLater);
            Assert.Equal(DareActResult.TryLater, await actTask);
            Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));
        }
        finally
        {
            drawer.OnClosed();
            if (host.PlatformImpl != null) host.Close();
            FriendsDrawer.DaresSource = oldDares;
            LeashHead.Service = oldLeash;
            GoonOpenTables.Fetch = oldTables;
            GoonOpenTables.ResetForTests(); // the never-answering fetch above stays in flight otherwise and hangs the next RefreshAsync caller
            FriendsFold.UseMemory();
            svc.Dispose();
            (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = oldMotion;
            UiMotionPreference.CacheStamp = long.MinValue;
            time.Advance(TimeSpan.FromSeconds(5));
            BeatLoop.StepAll();
            BeatLoop.Time = oldTime;
        }
    });

    [Fact]
    public Task DetachStopsDaresRepaintsResultTimersOutliveTheFoldUndrawnAndPostClosePlayLinkFxIsNoOp() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = CoreSettings.Current;
        var oldMotion = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        var oldTime = BeatLoop.Time;
        var oldDares = FriendsDrawer.DaresSource;
        var oldTables = GoonOpenTables.Fetch;
        var time = new SteppedTime();
        BeatLoop.Time = time;
        FriendsFold.UseMemory();
        GoonOpenTables.Fetch = _ => new TaskCompletionSource<OpenTablesReply>().Task;
        var dares = new FakeDares(SampleBets());
        FriendsDrawer.DaresSource = () => dares;
        var (svc, wire) = FriendsDrawerTests.Service();
        wire.ActSucceeds = false;
        var timers = new List<(Action Fire, bool[] Dead)>();
        var drawer = new FriendsDrawer(svc)
        {
            After = (fire, _) =>
            {
                var dead = new bool[1];
                timers.Add((fire, dead));
                return new ActionDisposable(() => dead[0] = true);
            },
        };
        var host = new Window { Width = 360, Height = 640, Content = drawer };
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            settings.GentleVisuals = false;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;

            await svc.RefreshAsync();
            host.Show();
            Dispatcher.UIThread.RunJobs();
            drawer.OnOpened();
            Assert.Equal(new[] { "off" }, drawer.DareRowIds);

            // Schedule a ShowTimed result timer while open.
            await drawer.AnswerRequestAsync(svc.Snapshot.Incoming[0], "accept");
            Assert.NotEmpty(timers);
            Assert.All(timers, t => Assert.False(t.Dead[0]));

            // Detaching from the visual tree runs full OnClosed cleanup; the result's 5 s hold outlives the fold
            // (WPF FriendsDrawer.cs:203-213 OnClosed leaves _resultTimers alone; lane y46 item 16).
            host.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.All(timers, t => Assert.False(t.Dead[0]));
            Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));

            // The hold ending while folded must not call Render() or re-subscribe dares.
            foreach (var (fire, _) in timers) fire();
            var freshBet = Bet("late", me: DareSide.To, state: DareState.Sent, at: FoldNow.AddMinutes(5));
            dares.Push(freshBet);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "off" }, drawer.DareRowIds);

            // Re-attaching and opening re-subscribes cleanly and picks up the new dare.
            host.Content = drawer;
            Dispatcher.UIThread.RunJobs();
            drawer.OnOpened();
            Assert.Equal(new[] { "late" }, drawer.DareRowIds);

            // Close the host window directly (PlatformImpl becomes null while TopLevel stays non-null).
            host.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(host.PlatformImpl);

            // Post-close PlayLinkFx is a no-op and appends no LinkBurst children or BeatLoops.
            drawer.PlayLinkFx(new Border(), true);
            Assert.Equal(0, drawer.LinkFxCount);
            Assert.DoesNotContain(BeatLoop.Running, l => OwnedByDrawer(l, drawer));

            // Post-close OnDaresChanged push does not repaint the strip.
            dares.Push(Bet("after-close", me: DareSide.To, state: DareState.Sent, at: FoldNow.AddMinutes(10)));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "late" }, drawer.DareRowIds);
        }
        finally
        {
            drawer.OnClosed();
            if (host.PlatformImpl != null) host.Close();
            FriendsDrawer.DaresSource = oldDares;
            GoonOpenTables.Fetch = oldTables;
            GoonOpenTables.ResetForTests(); // the never-answering fetch above stays in flight otherwise and hangs the next RefreshAsync caller
            FriendsFold.UseMemory();
            svc.Dispose();
            (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe) = oldMotion;
            UiMotionPreference.CacheStamp = long.MinValue;
            time.Advance(TimeSpan.FromSeconds(5));
            BeatLoop.StepAll();
            BeatLoop.Time = oldTime;
        }
    });

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    /// <summary>Lane y46 item 17, WPF FriendsDrawer.Dares.cs:175 FriendsLook.Avatar: a dare row shows a friend's full
    /// https picture, through the drawer's own avatar door (https or a proxy path only, the KnockCard fetch seam);
    /// a plain http address is never fetched.</summary>
    [Theory]
    [InlineData("https://pics.example/fen.png", true)]
    [InlineData("http://pics.example/fen.png", false)]
    public Task ADareRowShowsAnHttpsFriendPictureThroughTheDrawerDoor(string url, bool fetched) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldDares = FriendsDrawer.DaresSource;
        var oldFetch = global::ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture;
        var asked = new List<string>();
        FriendsFold.UseMemory();
        var bet = Bet("pic", me: DareSide.To, state: DareState.Sent, at: FoldNow.AddMinutes(-10)) with { Friend = new DareFriend("f", "Fen", url) };
        FriendsDrawer.DaresSource = () => new FakeDares(bet);
        byte[] png;
        using (var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(4, 4)))
        using (var ms = new MemoryStream()) { bmp.Save(ms); png = ms.ToArray(); }
        global::ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture = u => { asked.Add(u); return Task.FromResult(png); };
        var (svc, _) = FriendsDrawerTests.Service();
        var drawer = new FriendsDrawer(svc);
        var host = new Window { Width = 360, Height = 640, Content = drawer };
        try
        {
            await svc.RefreshAsync();
            host.Show();
            drawer.OnOpened();
            Assert.Equal(new[] { "pic" }, drawer.DareRowIds);
            for (int i = 0; i < 20 && fetched && !asked.Contains(url); i++) await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(fetched, asked.Contains(url));
            var row = Find<Border>(drawer, "dares-row:pic")!;
            var photo = row.GetLogicalDescendants().OfType<Border>().Any(b => b.Background is ImageBrush);
            Assert.Equal(fetched, photo);
        }
        finally
        {
            drawer.OnClosed(); host.Close(); svc.Dispose();
            FriendsDrawer.DaresSource = oldDares;
            global::ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture = oldFetch;
        }
    });
}
