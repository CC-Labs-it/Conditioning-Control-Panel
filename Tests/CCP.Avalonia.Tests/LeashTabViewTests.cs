using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LeashTabView + LeashDrawerSection parity on Social &gt; Leash.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashTabViewTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static LeashPerson Person(string id, string name, string? url = null, PlayerLook? look = null) =>
        new(id, name, url) { Look = look ?? PlayerLook.None };

    private static LeashOffer Offer(LeashPerson from, string id) =>
        new(from, Now.AddMinutes(-2), Now.AddDays(7)) { Id = id };

    private static Assignment OpenTask(string aid) =>
        new(aid, AssignKind.Minutes, 30, null, DateTime.Today.ToString("yyyyMMdd"), AssignStatus.Open, Now);

    private static Punishment PendingPunishment(string pid, LeashPerson from) =>
        new(pid, PunishKind.Lines, 5, null, from, Now, Now.AddHours(6));

    private static MyLeash Me(LeashPerson holder, Assignment? task = null, params Punishment[] pending) =>
        new(holder, LeashIntensity.Standard, Now, 1, null, LeashRemoteMode.Ask, pending, task, 0, Array.Empty<Sticker>());

    private static HeldLeash Held(LeashPerson who) =>
        new(who, true, LeashIntensity.Standard, Now, 1, null, null, Array.Empty<WeekDay>(), Array.Empty<Punishment>(), null, 0);

    private sealed class FakeLeashService : ILeashService
    {
        public bool Available { get; set; } = true;
        public LeashSnapshot Snapshot { get; set; } = LeashSnapshot.Empty;
        public bool ReceiptsSupported => false;
        public Punishment? GateDue => null;
        public readonly List<string> Seen = new();
        public bool ThrowOnNoteShown;
        public event Action<LeashSnapshot>? SnapshotChanged;
        public event Action? ReceiptsChanged { add { } remove { } }
        public event Action<LeashEvent>? EventArrived { add { } remove { } }

        public void Push(MyLeash? me, HeldLeash[]? holding = null, LeashOffer[]? offers = null)
        {
            Snapshot = new LeashSnapshot(me, holding ?? Array.Empty<HeldLeash>(), offers ?? Array.Empty<LeashOffer>());
            SnapshotChanged?.Invoke(Snapshot);
        }

        public void PushEmpty() => Push(null);

        public void NoteShown(string? id)
        {
            if (ThrowOnNoteShown) throw new InvalidOperationException("seen-boom");
            if (id != null) Seen.Add(id);
        }

        public IReadOnlyList<LeashSentItem> SentTo(string id) => Array.Empty<LeashSentItem>();
        public Task<LeashSendResult> OfferAsync(string id) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> AssignAsync(string id, AssignKind k, int size, LeashWatch? watch = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> PunishAsync(string id, PunishKind k, int size, LeashWatch? watch = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> RewardAsync(string id, RewardKind k, string? token = null, int? size = null) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
        public Task<LeashSendResult> TugAsync(string id) => Task.FromResult(new LeashSendResult(LeashSendStatus.Sent));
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

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        body();
    });

    private static Task RunAsync(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        await body();
    });

    private static T Tagged<T>(Control root, string tag) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().Single(c => c.Tag as string == tag);

    private static void Click(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void EmptyStateAndSectionHostVisibilityTrackOffersOwnCardAndHeldCards() => Run(() =>
    {
        var svc = new FakeLeashService();
        var page = new LeashTabView(() => svc);
        var host = new Window { Content = page, Width = 720, Height = 640 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var sectionHost = page.FindControl<StackPanel>("SectionHost")!;
            Assert.Equal("leash-section", sectionHost.Tag);
            Assert.True(page.ShowingEmpty);
            Assert.False(sectionHost.IsVisible);

            // Offer flips empty -> non-empty, clearing flips back.
            var juno = Person("u_juno", "Juno");
            svc.Push(null, offers: new[] { Offer(juno, "offer01") });
            Assert.False(page.ShowingEmpty);
            Assert.True(sectionHost.IsVisible);
            svc.PushEmpty();
            Assert.True(page.ShowingEmpty);
            Assert.False(sectionHost.IsVisible);

            // Own card (Me) flips empty -> non-empty, clearing flips back.
            svc.Push(Me(juno));
            Assert.False(page.ShowingEmpty);
            Assert.True(sectionHost.IsVisible);
            Assert.NotNull(page.SelfCard);
            svc.PushEmpty();
            Assert.True(page.ShowingEmpty);
            Assert.False(sectionHost.IsVisible);
            Assert.Null(page.SelfCard);

            // Held card (Holding) flips empty -> non-empty, clearing flips back.
            svc.Push(null, holding: new[] { Held(Person("u_mia", "Mia")) });
            Assert.False(page.ShowingEmpty);
            Assert.True(sectionHost.IsVisible);
            svc.PushEmpty();
            Assert.True(page.ShowingEmpty);
            Assert.False(sectionHost.IsVisible);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task OfferRowRendersSenderNameOpensAskAndPassesAvatarLookAndUrl() => RunAsync(async () =>
    {
        var photoId = Guid.NewGuid().ToString("N");
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromResult(Png); };
        var svc = new FakeLeashService();
        var avatarPreset = ShopCosmeticsRegistry.Avatars.First().Id;
        var frameId = ShopCosmeticsRegistry.Frames.First().Id;
        var lookOffer = Offer(Person("u_juno", "Juno", null, new PlayerLook(avatarPreset, frameId)), "offer_look");
        var photoOffer = Offer(Person("u_mia", "Mia", $"/img/{photoId}.png"), "offer_photo");
        svc.Snapshot = new LeashSnapshot(null, Array.Empty<HeldLeash>(), new[] { lookOffer, photoOffer });
        var page = new LeashTabView(() => svc);
        var host = new Window { Content = page, Width = 720, Height = 640 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            // Offer 1: sender name copy + Look preset/frame passed through to Avatar.
            var lookRow = Tagged<Border>(page, "leash-offer-row:u_juno");
            var copy = lookRow.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Inlines?.Count == 2);
            Assert.Equal("Juno", Assert.IsType<Run>(copy.Inlines![0]).Text);
            Assert.Equal(" " + Loc.Get("leash_ask_title"), Assert.IsType<Run>(copy.Inlines[1]).Text);
            var lookDisc = lookRow.GetLogicalDescendants().OfType<Border>().First(b => Math.Abs(b.CornerRadius.TopLeft - 17) < 0.01);
            Assert.IsType<ImageBrush>(lookDisc.Background);
            Assert.Null(lookDisc.Child);
            Assert.NotNull(Tagged<Image>(lookRow, "friends-frame"));

            // Offer 2: AvatarUrl fetched through the friends photo seam and painted onto the 34px disc.
            var photoRow = Tagged<Border>(page, "leash-offer-row:u_mia");
            var photoDisc = photoRow.GetLogicalDescendants().OfType<Border>().First(b => Math.Abs(b.CornerRadius.TopLeft - 17) < 0.01);
            await FriendsDrawerTests.Until(() => photoDisc.Background is ImageBrush);
            Assert.IsType<ImageBrush>(photoDisc.Background);
            Assert.Null(photoDisc.Child);
            Assert.Contains(ProviderSubscription.ProxyBaseUrl + $"/img/{photoId}.png", fetched);

            // Clicking Look opens LeashAskWindow for that offer.
            Click(Tagged<Button>(lookRow, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            Assert.True(ask.IsVisible);
            Assert.Equal("u_juno", ask.Card.Offer.From.Id);
        }
        finally
        {
            LeashAskWindow.CloseCurrent();
            host.Close();
            KnockCard.FetchPicture = oldFetch;
        }
    });

    [Fact]
    public void HelpHostButtonOpensLeashedExplainerAndPageNeverClaimsEscape() => Run(() =>
    {
        var svc = new FakeLeashService();
        var page = new LeashTabView(() => svc);
        var host = new Window { Content = page, Width = 720, Height = 640 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var helpHost = page.FindControl<Border>("HelpHost")!;
            var help = Assert.IsType<Button>(helpHost.Child);
            Assert.Same(help, page.Help);
            Assert.Equal("leash-help:leashed", help.Tag);
            Assert.Equal(Loc.Get("leash_help"), ToolTip.GetTip(help));

            Click(help);
            var explain = Assert.Single(host.OwnedWindows.OfType<LeashExplainWindow>());
            try
            {
                Assert.True(explain.IsVisible);
                Assert.Equal(Loc.Get("leash_explain_title"), explain.Title);
                Assert.Equal(4, explain.GetLogicalDescendants().OfType<Border>()
                    .Count(b => (b.Tag as string)?.StartsWith("leash-explain-panel:") == true));
            }
            finally { explain.Close(); }

            var esc = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            page.RaiseEvent(esc);
            Assert.False(esc.Handled);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void OnShownAndIsVisibleHideToShowResubscribeRepaintAndReportSeen() => Run(() =>
    {
        var svc = new FakeLeashService();
        var juno = Person("u_juno", "Juno");
        var mia = Person("u_mia", "Mia");
        svc.Snapshot = new LeashSnapshot(
            Me(juno, OpenTask("aid_1"), PendingPunishment("pid_1", juno)),
            Array.Empty<HeldLeash>(),
            new[] { Offer(mia, "offer_1") });

        var page = new LeashTabView(() => svc);
        var host = new Window { Content = page, Width = 720, Height = 640 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            // Initial show reported offer and open assignment, never the punishment (gate owns punishments).
            Assert.Contains("offer_1", svc.Seen);
            Assert.Contains("aid_1", svc.Seen);
            Assert.DoesNotContain("pid_1", svc.Seen);

            // Explicit OnShown() repaints and reports newly swapped snapshot.
            svc.Seen.Clear();
            svc.Snapshot = new LeashSnapshot(
                Me(juno, OpenTask("aid_2")),
                Array.Empty<HeldLeash>(),
                new[] { Offer(mia, "offer_2") });
            page.OnShown();
            Assert.Contains("offer_2", svc.Seen);
            Assert.Contains("aid_2", svc.Seen);

            // Hide: unsubscribes so updates while hidden neither repaint nor report seen.
            svc.Seen.Clear();
            page.IsVisible = false;
            svc.Push(
                Me(juno, OpenTask("aid_3")),
                offers: new[] { Offer(Person("u_zed", "Zed"), "offer_3") });
            Assert.Empty(svc.Seen);
            Assert.DoesNotContain(page.GetLogicalDescendants().OfType<Border>(), b => b.Tag as string == "leash-offer-row:u_zed");

            // Show again via IsVisible = true WITHOUT calling OnShown():
            // must re-subscribe, repaint the missed snapshot, report seen, and receive subsequent live pushes.
            page.IsVisible = true;
            Assert.NotNull(Tagged<Border>(page, "leash-offer-row:u_zed"));
            Assert.Contains("offer_3", svc.Seen);
            Assert.Contains("aid_3", svc.Seen);

            svc.Seen.Clear();
            svc.Push(
                Me(juno, OpenTask("aid_4")),
                offers: new[] { Offer(Person("u_ann", "Ann"), "offer_4") });
            Assert.NotNull(Tagged<Border>(page, "leash-offer-row:u_ann"));
            Assert.Contains("offer_4", svc.Seen);
            Assert.Contains("aid_4", svc.Seen);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void NullSnapshotOrThrowingNoteShownDoesNotBreakRender() => Run(() =>
    {
        var svc = new FakeLeashService { ThrowOnNoteShown = true };
        var page = new LeashTabView(() => svc);
        var host = new Window { Content = page, Width = 720, Height = 640 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            svc.Push(null, offers: new[] { Offer(Person("u_juno", "Juno"), "offer_boom") });
            Assert.False(page.ShowingEmpty);
            Assert.NotNull(Tagged<Border>(page, "leash-offer-row:u_juno"));

            svc.ThrowOnNoteShown = false;
            svc.Snapshot = null!;
            page.OnShown();
            Assert.True(page.ShowingEmpty);
        }
        finally { host.Close(); }
    });
}
