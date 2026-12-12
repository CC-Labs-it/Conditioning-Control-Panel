using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;
using Xunit;
using Runner = ConditioningControlPanel.Controls.Leash.ILeashTaskRunner;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class LeashCardsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly LeashPerson Person = new("friend", "Friend", null);
    private static MyLeash Me(Assignment? task = null) => new(Person, LeashIntensity.Standard, Now, 2, null, LeashRemoteMode.Ask,
        Array.Empty<Punishment>(), task, 1, new[] { new Sticker("star", Person, Now) });
    private static Assignment TaskVideo => new("a1", AssignKind.Video, 1, new("ht", "123", null), DateTime.Today.ToString("yyyyMMdd"), AssignStatus.Open, Now);
    private static HeldLeash Held(LeashIntensity level = LeashIntensity.Standard, bool linked = false) => new(Person, true, level, Now, 2, null,
        new("20261023", 30, 2, 3, 5, linked, null, linked ? 900 : null, false, Now),
        new[] { new WeekDay("20261023", WeekMark.Today) }, Array.Empty<Punishment>(), null, 0);
    private sealed class Service : ILeashService
    {
        public bool Available => true;
        public LeashSnapshot Snapshot { get; private set; } = LeashSnapshot.Empty;
        public readonly List<string> Calls = new(), Seen = new();
        public LeashSendStatus Reply = LeashSendStatus.Sent;
        public LeashWatch? Watch;
        public bool ReceiptsSupported { get; set; }
        public event Action<LeashSnapshot>? SnapshotChanged;
        public event Action? ReceiptsChanged;
        public event Action<LeashEvent>? EventArrived { add { } remove { } }
        public Punishment? GateDue => null;
        public void Push(MyLeash? me, params HeldLeash[] held) { Snapshot = new(me, held, Array.Empty<LeashOffer>()); SnapshotChanged?.Invoke(Snapshot); }
        public void Receipts() => ReceiptsChanged?.Invoke();
        public void PushOffer(LeashOffer o) { Snapshot = Snapshot with { Offers = new[] { o } }; SnapshotChanged?.Invoke(Snapshot); }
        public void NoteShown(string? id) { if (id != null) Seen.Add(id); }
        public IReadOnlyList<LeashSentItem> SentTo(string id) => new[] { new LeashSentItem("l1", LeashItemKind.Tug, id, null, LeashStep.Seen, Now, Now) };
        public bool Throw;
        private Task<LeashSendResult> Send(string call, LeashWatch? watch = null) { if (Throw) throw new InvalidOperationException("down"); Calls.Add(call); Watch = watch; return System.Threading.Tasks.Task.FromResult(new LeashSendResult(Reply)); }
        public Task<LeashSendResult> OfferAsync(string id) => Send("offer");
        public Task<LeashSendResult> AssignAsync(string id, AssignKind k, int size, LeashWatch? watch = null) => Send($"assign:{k}:{size}", watch);
        public Task<LeashSendResult> PunishAsync(string id, PunishKind k, int size, LeashWatch? watch = null) => Send($"punish:{k}:{size}", watch);
        public Task<LeashSendResult> RewardAsync(string id, RewardKind k, string? token = null, int? size = null) => Send($"reward:{k}:{token}:{size}");
        public Task<LeashSendResult> TugAsync(string id) => Send("tug");
        public bool ReleaseOk = true;
        public Task<bool> ReleaseAsync(string id) { Calls.Add("release"); return System.Threading.Tasks.Task.FromResult(ReleaseOk); }
        public Task CutAsync() { Calls.Add("cut"); Push(null); return System.Threading.Tasks.Task.CompletedTask; }
        public Task SetIntensityAsync(LeashIntensity i) { Calls.Add("level:" + i); return System.Threading.Tasks.Task.CompletedTask; }
        public Task SetDndAsync(LeashDnd d) { Calls.Add("dnd:" + d); return System.Threading.Tasks.Task.CompletedTask; }
        public Task SetVideoMaxAsync(int n) { Calls.Add("cap:" + n); return System.Threading.Tasks.Task.CompletedTask; }
        public Task SetRemoteModeAsync(LeashRemoteMode m) => System.Threading.Tasks.Task.CompletedTask;
        public Task CompleteAsync(string id) => System.Threading.Tasks.Task.CompletedTask;
        public Task<bool> PardonAsync(string id) => System.Threading.Tasks.Task.FromResult(false);
        public Task<LeashAnswerResult> AnswerAsync(string id, bool yes, LeashIntensity i) => System.Threading.Tasks.Task.FromResult(LeashAnswerResult.Done);
    }
    /// <summary>Signed in, no network (KnockCardTests.FakeFriends).</summary>
    private sealed class FakeFriends : IFriendsService
    {
        public bool Available => true;
        public FriendsSnapshot Snapshot => FriendsSnapshot.Empty;
        public bool PresenceShared { get; set; }
        public event Action<FriendsSnapshot>? SnapshotChanged { add { } remove { } }
        public event Action<InboxItem>? Delivered;
        public event Action<SendKind, Friend>? Sent { add { } remove { } }
        public event Action<FriendRequest>? RequestArrived { add { } remove { } }
        public event Action<string>? RequestGone { add { } remove { } }
        public void Deliver(InboxItem item) => Delivered?.Invoke(item);
        public void ReportReceipt(ReceiptReport report) { }
        public Task<SendResult> PokeAsync(string friendId, string pokeId) => throw new NotSupportedException();
        public Task<SendResult> InviteAsync(string friendId, string destination, string? code) => throw new NotSupportedException();
        public Task<SendResult> SendWatchAsync(string friendId, WatchRef watch) => throw new NotSupportedException();
        public Task<AddResult> AddByCodeAsync(string code) => throw new NotSupportedException();
        public Task<ActResult> AcceptAsync(string requesterId) => throw new NotSupportedException();
        public Task<ActResult> DeclineAsync(string requesterId) => throw new NotSupportedException();
        public Task<ActResult> CancelRequestAsync(string targetId) => throw new NotSupportedException();
        public Task<ActResult> RemoveAsync(string friendId) => throw new NotSupportedException();
        public Task<ActResult> BlockAsync(string friendId) => throw new NotSupportedException();
        public Task<ActResult> UnblockAsync(string friendId) => throw new NotSupportedException();
        public Task<ActResult> SetSquelchAsync(string friendId, bool on) => throw new NotSupportedException();
        public Task<ActResult> ReportAsync(string friendId, string reason) => throw new NotSupportedException();
        public void SetActivity(PresenceActivity activity) { }
        public void SetDrawerOpen(bool open) { }
        public Task RefreshAsync() => Task.CompletedTask;
    }
    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        body();
    });
    private static T Find<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().Single(c => c.Tag as string == tag);
    private static IEnumerable<Control> Tagged(Control root, string tag) => root.GetLogicalDescendants().OfType<Control>().Where(c => c.Tag as string == tag);
    [Fact] // WPF LeashHolderCard.cs:264-266: holder help opens the no-offer explainer.
    public void HolderHelp_OpensExplainerWithGotIt() => Run(() =>
    {
        var card = new LeashHolderCard(Held(), () => new Service());
        Assert.Equal(Loc.Get("leash_help"), ToolTip.GetTip(Find<Button>(card, "leash-holder-help")));
        Click(card, "leash-holder-help");
        var intro = Assert.IsType<LeashHolderIntro>(card.Intro);
        try
        {
            Assert.Equal(Loc.Get("leash_explain_title"), intro.Title);
            Assert.Equal(Loc.Get("leash_explain_got_it"), Assert.IsType<TextBlock>(Find<Button>(intro, "leash-explain-not-now").Content).Text);
            Assert.Empty(Tagged(intro, "leash-explain-offer"));
        }
        finally { intro.Close(); }
    });
    [Fact] // WPF LeashHolderCard.cs:307, 443-471, 566-645, LeashLook.cs:393: actions, rows and Let go carry a "?"; Today is an outlined ring.
    public void HolderHostsHelpOnActionsRowsAndLetGo_AndOutlinesToday() => Run(() =>
    {
        var card = new LeashHolderCard(Held(LeashIntensity.Strict, true), () => new Service());
        var today = (global::Avalonia.Controls.Shapes.Ellipse)Find<StackPanel>(card, "leash-week:Today").Children[0];
        Assert.Equal(global::Avalonia.Media.Brushes.Transparent, today.Fill); Assert.NotNull(today.Stroke); Assert.NotNull(today.StrokeDashArray);
        foreach (var id in new[] { "assign", "reward", "punish", "tug" }) Assert.Single(Tagged(card, "leash-slip-help:" + id));
        Assert.Single(Tagged(Release(card), "leash-slip-help:letgo"));   // Let go carries its "?" inside the "..." menu (WPF :293-304)
        Click(card, "leash-btn:punish"); Assert.Single(Tagged(card, "leash-slip-help:video")); Click(card, "leash-btn:reward"); Assert.Single(Tagged(card, "leash-slip-help:pardon"));
    });
    private static ContextMenu Menu(LeashHolderCard card) => Find<Button>(card, "leash-holder-more").ContextMenu!;
    private static MenuItem Release(LeashHolderCard card) => (MenuItem)Menu(card).Items[1]!;
    private static void Click(Control root, string tag)
    {
        var b = Find<Button>(root, tag);
        Assert.True(b.IsEffectivelyEnabled);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    [Fact]
    public void PreviewIsReadOnlyAndHasNoInventedWeek() => Run(() =>
    {
        var svc = new Service(); var card = new LeashSelfCard(Me(), () => svc);
        Click(card, "leash-preview-toggle");
        var preview = Find<LeashHolderCard>(card, "leash-preview");
        Assert.Empty(preview.GetLogicalDescendants().OfType<Button>());
        Assert.Empty(Find<global::Avalonia.Controls.Primitives.UniformGrid>(preview, "leash-week").Children);
        Assert.Empty(svc.Calls);
        Click(card, "leash-preview-toggle");
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<LeashHolderCard>(), _ => true);
    });
    [Fact]
    public void HolderShowsReportTaskAndOnlyTheLastSevenWeekMarks() => Run(() =>
    {
        var held = Held() with { Assignment = TaskVideo,
            Week = Enumerable.Range(1, 9).Select(i => new WeekDay("202610" + i.ToString("00"), WeekMark.Did)).ToArray() };
        var card = new LeashHolderCard(held, () => null);
        Assert.Equal("30", Find<TextBlock>(card, "leash-ring-figure").Text);
        Assert.Equal(360, Find<global::Avalonia.Controls.Shapes.Arc>(card, "leash-ring-arc").SweepAngle);
        // WPF LeashHolderCard.cs:362-368: "2" big, "/3" a smaller Dim run after it.
        var quests = Find<Border>(card, "leash-fig-quests").GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Inlines is { Count: 2 });
        var runs = quests.Inlines!.OfType<global::Avalonia.Controls.Documents.Run>().ToArray();
        Assert.Equal(("2", "/3"), (runs[0].Text, runs[1].Text));
        Assert.Equal(runs[0].FontSize * 0.7, runs[1].FontSize, 3);
        Assert.Equal(7, Find<global::Avalonia.Controls.Primitives.UniformGrid>(card, "leash-week").Children.Count);
        Assert.Equal(Loc.GetF("leash_task_open", Loc.Get("leash_assign_video_n")), Find<TextBlock>(card, "leash-holder-task").Text);
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<Border>(), t => t.Tag as string == "leash-fig-lock");
        card.Update(Held(linked: true));
        Assert.NotNull(Find<Border>(card, "leash-fig-lock"));
    });
    [Theory]
    [InlineData(AssignStatus.Open, "#FFFFCF6B")]
    [InlineData(AssignStatus.Done, "#FF5FFFD0")]
    [InlineData(AssignStatus.Missed, "#FFFF5F7A")]
    public void HolderAssignmentShowsStatusColorAndTaskIcon(AssignStatus status, string color) => Run(() =>
    {
        var card = new LeashHolderCard(Held() with { Assignment = TaskVideo with { Status = status } }, () => null);
        var label = Find<TextBlock>(card, "leash-holder-task");
        Assert.Equal(Color.Parse(color), Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
        var row = Assert.IsType<StackPanel>(label.Parent);
        var icon = Assert.IsType<IconGlyph>(row.Children[0]);
        Assert.Equal(IconKind.TaskList, icon.Kind);
        Assert.Equal(Color.Parse(color), Assert.IsAssignableFrom<ISolidColorBrush>(icon.Foreground).Color);
    });
    [Fact]
    public void HolderCardUsesGoldVioletGradientAndHighlightsOnlyOpenSheet() => Run(() =>
    {
        var card = new LeashHolderCard(Held(), () => null);
        var gradient = Assert.IsAssignableFrom<ILinearGradientBrush>(card.Background);
        Assert.Equal(Color.Parse("#FF2A1D12"), gradient.GradientStops[0].Color);
        Assert.Equal(Color.Parse("#FF1F1528"), gradient.GradientStops[1].Color);
        Assert.Equal(Color.Parse("#FF6B5320"), Assert.IsAssignableFrom<ISolidColorBrush>(card.BorderBrush).Color);
        foreach (var id in new[] { "assign", "reward", "punish" })
        {
            card.ToggleSheet(id);
            foreach (var other in new[] { "assign", "reward", "punish", "tug" })
                Assert.Equal(other == id, Assert.IsAssignableFrom<ISolidColorBrush>(Find<Button>(card, "leash-btn:" + other).BorderBrush).Color == Color.Parse("#FFF1EAFF"));
        }
        card.ToggleSheet("punish");
        Assert.NotEqual(Color.Parse("#FFF1EAFF"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<Button>(card, "leash-btn:punish").BorderBrush).Color);
    });
    [Fact]
    public void MissingReportKeepsAllThreeFiguresUnknownAndTheRingEmpty() => Run(() =>
    {
        var card = new LeashHolderCard(Held() with { Report = null }, () => null);
        var figures = Find<global::Avalonia.Controls.Primitives.UniformGrid>(card, "leash-figures");
        Assert.Equal(3, figures.Columns); Assert.Equal(3, figures.Children.Count);
        foreach (var tag in new[] { "leash-fig-minutes", "leash-fig-quests", "leash-fig-streak" })
            Assert.Contains(Find<Border>(card, tag).GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "-");
        Assert.DoesNotContain(figures.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.GetF("leash_fig_streak", 0));
        Assert.Empty(figures.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Arc>());
    });
    [Theory]
    [InlineData(AssignKind.Minutes, AssignStatus.Open, 60, 180)]
    [InlineData(AssignKind.Minutes, AssignStatus.Open, 120, 90)]
    [InlineData(AssignKind.Minutes, AssignStatus.Open, 15, 360)]
    [InlineData(AssignKind.Minutes, AssignStatus.Done, 60, 360)]
    [InlineData(AssignKind.Minutes, AssignStatus.Missed, 60, 360)]
    [InlineData(AssignKind.Quests, AssignStatus.Open, 60, 360)]
    public void MinutesRingUsesOnlyAnOpenMinutesAssignmentGoal(AssignKind kind, AssignStatus status, int goal, double sweep) => Run(() =>
    {
        var card = new LeashHolderCard(Held() with { Assignment = TaskVideo with { Kind = kind, Status = status, Size = goal } }, () => null);
        var arc = Find<global::Avalonia.Controls.Shapes.Arc>(card, "leash-ring-arc");
        Assert.Equal(-90, arc.StartAngle); Assert.Equal(sweep, arc.SweepAngle);
        Assert.Equal("30", Find<TextBlock>(card, "leash-ring-figure").Text);
    });
    [Theory]
    [InlineData(LeashIntensity.Soft, false, 2)]
    [InlineData(LeashIntensity.Standard, false, 5)]
    [InlineData(LeashIntensity.Strict, true, 6)]
    public void PunishRowsFollowIntensityAndChaster_AndPresetReachesTheService(LeashIntensity level, bool linked, int kinds) => Run(() =>
    {
        var svc = new Service(); var card = new LeashHolderCard(Held(level, linked), () => svc);
        Click(card, "leash-btn:punish");
        var count = card.GetLogicalDescendants().OfType<Button>().Select(b => b.Tag as string).Where(t => t?.StartsWith("leash-punish:") == true).Select(t => t!.Split(':')[1]).Distinct().Count();
        Assert.Equal(kinds, count); // Video shows a Pick chip (WPF :560).
        Click(card, "leash-punish:lines:5"); Assert.Equal("punish:Lines:5", svc.Calls.Single());
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<Border>(), p => p.Tag as string == "leash-sheet:punish");
        Assert.Equal(Loc.GetF("leash_done_punish", Person.Name), Find<TextBlock>(card, "leash-holder-result").Text);
    });
    /// <summary>WPF LeashHolderCard.SizeRow :522-528 and :93-100: every sheet chip (sizes, Pick, Give) is mono 11.5
    /// semibold, at least 40 wide on the button ground; the quiet line is lilac 11.5. This head drew them as the big
    /// action pills (12.5 display) and the quiet line at 12.5.</summary>
    [Fact]
    public void SheetChipsAndQuietLineWearWpfsSizes() => Run(() =>
    {
        var held = Held(LeashIntensity.Strict, false);
        var card = new LeashHolderCard(held with { DndUntil = Now.AddHours(1) }, () => new Service());
        var dnd = Find<TextBlock>(card, "leash-holder-dnd");
        Assert.Equal(11.5, dnd.FontSize); Assert.Equal(TextWrapping.Wrap, dnd.TextWrapping);
        card.Update(held);
        Click(card, "leash-btn:punish");
        foreach (var tag in new[] { "leash-punish:lines:5", "leash-punish:video:1" })
        {
            var chip = Find<Button>(card, tag);
            var face = Assert.IsType<TextBlock>(chip.Content);
            Assert.Equal(11.5, face.FontSize); Assert.Equal(FontWeight.SemiBold, face.FontWeight);
            Assert.Equal(40, chip.MinWidth);
        }
        StillOf(card, "holder-punish-sheet.png");
        Click(card, "leash-btn:reward");
        Assert.Equal(11.5, Assert.IsType<TextBlock>(Find<Button>(card, "leash-reward:pardon").Content).FontSize);
        StillOf(card, "holder-reward-sheet.png");
    });

    /// <summary>Lane y19's proof still: the card in a 380 px dark window, saved under ccp-p9-proof/y19.</summary>
    private static void StillOf(Control card, string name)
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        var host = new Window { Width = 380, SizeToContent = SizeToContent.Height, Background = new SolidColorBrush(Color.Parse("#160E29")), Content = card };
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y19");
            var size = new PixelSize((int)Math.Ceiling(host.Bounds.Width), (int)Math.Ceiling(host.Bounds.Height));
            using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96, 96));
            rtb.Render(host);
            rtb.Save("C:/Projects/ccp-p9-proof/y19/" + name);
        }
        finally { host.Content = null; host.Close(); }
    }
    [Fact]
    public void QuietStillAllowsRewards_DailyCapHidesPunishments_AndFailuresKeepTheSheet() => Run(() =>
    {
        var svc = new Service { Reply = LeashSendStatus.Dnd };
        var held = Held(); var card = new LeashHolderCard(held with { DndUntil = Now.AddHours(1) }, () => svc);
        foreach (var id in new[] { "assign", "punish", "tug" }) Assert.False(Find<Button>(card, "leash-btn:" + id).IsEnabled);
        Assert.Equal(Loc.GetF("leash_holder_dnd", Person.Name, ConditioningControlPanel.Controls.Leash.LeashUiRules.DndUntilText(Now.AddHours(1))),
            Find<TextBlock>(card, "leash-holder-dnd").Text);
        Click(card, "leash-btn:reward"); Click(card, "leash-reward:pardon");
        Assert.NotNull(Find<Border>(card, "leash-sheet:reward"));
        Assert.Equal(Loc.Get("leash_res_dnd"), Find<TextBlock>(card, "leash-holder-result").Text);
        card.Update(held with { PunishedToday = 3 }); Click(card, "leash-btn:punish");
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<Button>(), b => (b.Tag as string)?.StartsWith("leash-punish:") == true);
    });
    [Fact]
    public void AssignRewardVideoAndReleaseButtonsSendTheWpfGrammar() => Run(() =>
    {
        var svc = new Service(); var held = Held(LeashIntensity.Strict, true) with { VideoMax = 12 }; var card = new LeashHolderCard(held, () => svc);
        Click(card, "leash-btn:assign"); Assert.Empty(Tagged(card, "leash-video-picker")); Click(card, "leash-assign:video:1"); Find<Control>(card, "leash-video-picker");
        Click(card, "leash-assign:video:1"); Assert.Empty(Tagged(card, "leash-video-picker")); Click(card, "leash-assign:minutes:30");
        Click(card, "leash-btn:assign"); Click(card, "leash-assign:quests:2");
        foreach (var tag in new[] { "sticker:star", "praise:proud", "pardon", "credit:900" })
        { Click(card, "leash-btn:reward"); Click(card, "leash-reward:" + tag); }
        Click(card, "leash-btn:punish");
        Click(card, "leash-punish:video:1"); card.Update(held); // the open picker survives a poll
        var cap = Find<LeashCapSlider>(card, "leash-video-cap");
        Assert.Equal(12, cap.Ceiling); Assert.Equal(12, cap.Value);
        Assert.Equal(Loc.Get("leash_video_max_hint"), ToolTip.GetTip(cap));
        cap.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.PageDown });
        Assert.Equal(7, cap.Value);
        Find<TextBox>(card, "leash-ht-box").Text = "12x34";
        Assert.Equal("1234", Find<TextBox>(card, "leash-ht-box").Text);
        Click(card, "leash-video-send"); Assert.Equal("punish:Video:7", svc.Calls.Last()); Assert.Equal("1234", svc.Watch!.Id);
        var release = Release(card);
        Assert.Equal("leash-release", release.Tag);
        release.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
        Assert.Equal("punish:Video:7", svc.Calls.Last());   // WPF asks first
        var confirm = LeashCutConfirmWindow.Current!;
        Assert.Equal(Loc.Get("leash_release_confirm_yes"), ((TextBlock)confirm.YesButton.Content!).Text);
        confirm.YesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
        Assert.Equal("release", svc.Calls.Last()); Assert.Null(LeashCutConfirmWindow.Current);
        Assert.Contains("assign:Minutes:30", svc.Calls); Assert.Contains("assign:Quests:2", svc.Calls);
        Assert.Contains("reward:Sticker:star:", svc.Calls); Assert.Contains("reward:Praise:proud:", svc.Calls);
        Assert.Contains("reward:Pardon::", svc.Calls); Assert.Contains("reward:Credit::900", svc.Calls);
    });
    [Theory]
    [InlineData(LeashSendStatus.Sent, true)]
    [InlineData(LeashSendStatus.Queued, true)]
    [InlineData(LeashSendStatus.Dnd, false)]
    [InlineData(LeashSendStatus.Failed, false)]
    [InlineData(LeashSendStatus.TooFast, false)]
    public void SendResultUsesMintForSuccessAndGoldForRefusal(LeashSendStatus status, bool good) => Run(() =>
    {
        var svc = new Service { Reply = status }; var card = new LeashHolderCard(Held(), () => svc);
        Click(card, "leash-btn:reward"); Click(card, "leash-reward:pardon");
        Assert.Equal("reward:Pardon::", Assert.Single(svc.Calls));
        Assert.Same(good ? FriendsDrawer.Mint : FriendsDrawer.Gold, Find<TextBlock>(card, "leash-holder-result").Foreground);
    });
    [Fact] // WPF FriendsDrawer.cs:189-218,395 and LeashDrawerSection.cs:113-150.
    public void FriendsDrawerTracksAndFoldsLiveLeashCardsOnlyWhileOpen() => Run(() =>
    {
        var old = LeashHead.Service; var svc = new Service(); LeashHead.Service = svc;
        try
        {
            var drawer = new FriendsDrawer(null);
            using var cleanup = new WindowCleanup(new Window { Content = drawer });
            drawer.OnOpened(); svc.Push(Me(), Held());
            Assert.NotNull(drawer.LeashSection);
            Assert.NotNull(Find<LeashSelfCard>(drawer, "leash-self-card"));
            var card = Find<LeashHolderCard>(drawer, "leash-holder-card:friend");
            Click(card, "leash-btn:reward"); svc.ReceiptsSupported = true; svc.Receipts();
            Assert.Same(card, Find<LeashHolderCard>(drawer, "leash-holder-card:friend"));
            Assert.NotNull(Find<LeashSentList>(card, "leash-sent"));
            var replacement = new Service(); replacement.Push(Me(), Held()); LeashHead.Service = replacement;
            svc.Push(null); Assert.Same(card, Find<LeashHolderCard>(drawer, "leash-holder-card:friend"));
            drawer.OnClosed();
            Assert.DoesNotContain(card.GetLogicalDescendants().OfType<Border>(), p => p.Tag as string == "leash-sheet:reward");
            replacement.Push(null); Assert.Same(card, Find<LeashHolderCard>(drawer, "leash-holder-card:friend"));
            LeashHead.Service = new Service(); Assert.Same(card, Find<LeashHolderCard>(drawer, "leash-holder-card:friend"));
            drawer.OnOpened(); Assert.DoesNotContain(drawer.GetLogicalDescendants().OfType<LeashHolderCard>(), _ => true);
            drawer.OnClosed(); Assert.Null(new FriendsDrawer(null, asPage: true).LeashSection);
        }
        finally { LeashHead.Service = old; }
    });
    [Fact] // WPF FriendsDrawer.Folds.cs:28-35,225-301 and FriendsDrawer.cs:395-397.
    public void FriendsDrawerFoldsTheLeashWithSummaryBadgeAndOfferOpen() => Run(() =>
    {
        var old = LeashHead.Service; var svc = new Service(); LeashHead.Service = svc;
        ConditioningControlPanel.Services.Friends.FriendsFold.UseMemory();
        var tables = ConditioningControlPanel.Services.GoonGame.GoonOpenTables.Fetch;
        ConditioningControlPanel.Services.GoonGame.GoonOpenTables.Fetch = _ => new TaskCompletionSource<ConditioningControlPanel.Services.GoonGame.OpenTablesReply>().Task; // OnOpened polls tables: never the network
        var drawer = new FriendsDrawer(new FakeFriends());
        try
        {
            using var cleanup = new WindowCleanup(new Window { Content = drawer });
            drawer.OnOpened(); svc.Push(Me(), Held());
            Border Body() => (Border)drawer.LeashSection!.Parent!;
            Assert.True(drawer.LeashFold.IsVisible);
            Assert.False(Body().IsVisible); // folded by default
            Assert.Equal(0, drawer.LeashBadge); // the first look takes what is there as seen
            var summary = Find<TextBlock>(drawer.LeashFold, "friends-fold-summary").Text;
            Assert.Equal(Loc.GetF("friends_leash_held_by", "Friend") + "  ·  " + Loc.GetF("friends_leash_holding", "Friend"), summary);
            svc.Push(Me(TaskVideo), Held());
            Assert.Equal(1, drawer.LeashBadge);
            Assert.NotNull(Find<Border>(drawer.LeashFold, "friends-fold-badge"));
            Assert.NotNull(Find<Button>(drawer.LeashFold, "friends-fold-toggle:leash")); // a press also plays FriendsSfx
            Assert.DoesNotContain("a1", svc.Seen);
            drawer.ToggleLeash();
            Assert.True(Body().IsVisible);
            Assert.Contains("a1", svc.Seen); // WPF LeashDrawerSection.cs:41: opening the fold notes today's task
            Assert.Equal(0, drawer.LeashBadge);
            Assert.DoesNotContain(drawer.LeashFold.GetLogicalDescendants().OfType<TextBlock>(), t => t.Tag as string == "friends-fold-summary");
            drawer.ToggleLeash(); Assert.False(Body().IsVisible);
            // A live offer opens the fold without touching the stored switch; folding over it keeps it folded.
            svc.PushOffer(new LeashOffer(Person, Now, DateTimeOffset.UtcNow.AddMinutes(5)) { Id = "o1" });
            Assert.True(Body().IsVisible);
            Assert.Contains("o1", svc.Seen);
            Assert.False(ConditioningControlPanel.Services.Friends.FriendsFold.State.LeashOpen);
            drawer.ToggleLeash(); svc.Push(Me(TaskVideo), Held()); svc.PushOffer(new LeashOffer(Person, Now, DateTimeOffset.UtcNow.AddMinutes(5)) { Id = "o1" });
            Assert.False(Body().IsVisible);
        }
        finally { drawer.OnClosed(); ConditioningControlPanel.Services.GoonGame.GoonOpenTables.Fetch = tables; ConditioningControlPanel.Services.GoonGame.GoonOpenTables.ResetForTests(); LeashHead.Service = old; ConditioningControlPanel.Services.Friends.FriendsFold.UseMemory(); }
    });
    [Fact] // WPF LeashHolderCard.cs:432-443,505-539,594-645.
    public void HolderActionsUseFourColoredIconCellsAndSheetsHaveLabeledRows() => Run(() =>
    {
        var card = new LeashHolderCard(Held(LeashIntensity.Strict, true), () => new Service());
        var actions = Find<global::Avalonia.Controls.Primitives.UniformGrid>(card, "leash-holder-actions");
        Assert.Equal(4, actions.Columns); Assert.Equal(4, actions.Children.Count);
        foreach (var (id, icon, top, bottom) in new[] { ("assign", IconKind.TaskList, "#FFE3A0", "#FFCF6B"), ("reward", IconKind.Star, "#A8FFE6", "#5FFFD0"),
            ("punish", IconKind.Flash, "#FF8A9E", "#FF5F7A"), ("tug", IconKind.HandRight, "#2E2046", "#261A3C") })
        {
            var button = Find<Button>(card, "leash-btn:" + id);
            var gradient = Assert.IsType<global::Avalonia.Media.LinearGradientBrush>(button.Background);
            Assert.Equal(global::Avalonia.Media.Color.Parse(top), gradient.GradientStops[0].Color);
            Assert.Equal(global::Avalonia.Media.Color.Parse(bottom), gradient.GradientStops[1].Color);
            Assert.Equal(icon, button.GetLogicalDescendants().OfType<IconGlyph>().Single().Kind);
        }
        void CheckRow(string tag)
        {
            var row = Find<Grid>(card, tag); Assert.Equal(2, row.Children.Count);
            Assert.Equal(0, Grid.GetColumn(row.Children[0])); Assert.Equal(1, Grid.GetColumn(row.Children[1]));
        }
        Click(card, "leash-btn:assign"); CheckRow("leash-row:assign:Minutes"); CheckRow("leash-row:assign:Video");
        Click(card, "leash-btn:punish"); CheckRow("leash-row:punish:Lines"); CheckRow("leash-row:punish:Video");
        Click(card, "leash-btn:reward"); CheckRow("leash-row:reward:praise"); CheckRow("leash-row:reward:pardon"); CheckRow("leash-row:reward:credit");
    });
    [Fact] // WPF LeashHolderCard.cs:505-519: the row icon itself carries its help badge.
    public void HolderSheetRowsUseColoredBadgedIcons() => Run(() =>
    {
        var card = new LeashHolderCard(Held(LeashIntensity.Strict, true), () => new Service());
        void Check(string rowTag, IconKind kind, global::Avalonia.Media.IBrush color)
        {
            var row = Find<Grid>(card, rowTag);
            var help = row.GetLogicalDescendants().OfType<Button>().Single(b => (b.Tag as string)?.StartsWith("leash-slip-help:") == true);
            var icon = Assert.Single(help.GetLogicalDescendants().OfType<IconGlyph>());
            Assert.Equal(kind, icon.Kind); Assert.Equal(color, icon.Foreground);
            var badge = Assert.Single(help.GetLogicalDescendants().OfType<Border>().Where(b => (string?)b.Tag == "leash-slip-badge"));
            Assert.False(help.Focusable);
            // Lane y46 (z18 note), WPF LeashHelpSlip.cs:455-497: a bare ContentPresenter button, not a pill (no hover wash,
            // no lift), the help cursor, and the badge rim at 0xAA with its "?" nudged up 1.
            Assert.DoesNotContain(FriendsDrawer.PillClass, help.Classes);
            Assert.Null(help.RenderTransform);
            Assert.Equal(new global::Avalonia.Input.Cursor(global::Avalonia.Input.StandardCursorType.Help).ToString(), help.Cursor?.ToString());
            Assert.Equal(global::Avalonia.Media.Color.FromArgb(0xAA, 0xB9, 0x9C, 0xFF), ((global::Avalonia.Media.ISolidColorBrush)badge.BorderBrush!).Color);
            Assert.Equal(new global::Avalonia.Thickness(0, -1, 0, 0), ((TextBlock)badge.Child!).Margin);
        }
        Click(card, "leash-btn:assign");
        Check("leash-row:assign:Minutes", IconKind.Clock, FriendsDrawer.Gold);
        Check("leash-row:assign:Quests", IconKind.TaskList, FriendsDrawer.Gold);
        Check("leash-row:assign:Video", IconKind.Play, FriendsDrawer.Gold);
        Click(card, "leash-btn:punish");
        Check("leash-row:punish:Lines", IconKind.LockClosed, FriendsDrawer.Red);
        Check("leash-row:punish:Pink", IconKind.Eye, FriendsDrawer.Red);
        Check("leash-row:punish:Bubbles", IconKind.BubbleMultiple, FriendsDrawer.Red);
        Check("leash-row:punish:Detention", IconKind.Clock, FriendsDrawer.Red);
        Check("leash-row:punish:Video", IconKind.Play, FriendsDrawer.Red);
        Check("leash-row:punish:Chaster", IconKind.Flash, FriendsDrawer.Red);
        Click(card, "leash-btn:reward");
        Check("leash-row:reward:praise", IconKind.Heart, FriendsDrawer.Pink);
        Check("leash-row:reward:pardon", IconKind.Cut, FriendsDrawer.Lilac);
        Check("leash-row:reward:credit", IconKind.LockClosed, FriendsDrawer.Mint);
        if (FriendsDrawerStills.Dir != null)
        {
            var w = new Window { Width = 340, Height = 900, Content = card, Background = FriendsDrawer.Foot, SizeToContent = SizeToContent.Height };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            // WPF :455-497: the badge hangs outside the icon's box, so nothing between it and the card may clip it.
            var badge = card.GetLogicalDescendants().OfType<Border>().First(b => (string?)b.Tag == "leash-slip-badge");
            for (var v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(badge); v != null && !ReferenceEquals(v, card);
                 v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(v))
                Assert.False(v.ClipToBounds, $"{v.GetType().Name} {(v as Control)?.Tag} clips the row badge");
            FriendsDrawerStills.Save(w, null, "y46-holder-badged-rows.png");
            w.Close();
        }
    });

    [Fact] // Lane y46 (z18 note), WPF LeashHelpSlip.cs:433-447: the plain "?" is a FriendsLook.Pill, so it wears the hand.
    public void PlainHelpButtonWearsThePillsHandCursor() => Run(() =>
    {
        var help = LeashHelpButton.Create(LeashHelpCatalog.Get("tug")!, () => "Vex");
        Assert.Contains(FriendsDrawer.PillClass, help.Classes);
        Assert.Equal(new global::Avalonia.Input.Cursor(global::Avalonia.Input.StandardCursorType.Hand).ToString(), help.Cursor?.ToString());
    });

    [Fact] // A panic closes the new badge slip through the existing leash-task surface.
    public void HolderRowHelpClosesOnPanic() => Run(() =>
    {
        var card = new LeashHolderCard(Held(), () => new Service());
        var window = new Window { Content = card, Width = 600, Height = 700 };
        using var cleanup = new WindowCleanup(window);
        window.Show(); Click(card, "leash-btn:assign");
        var row = Find<Grid>(card, "leash-row:assign:Minutes");
        var help = row.GetLogicalDescendants().OfType<Button>().Single(b => (b.Tag as string)?.StartsWith("leash-slip-help:") == true);
        help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(LeashHelpButton.IsPinned(help)); Assert.True(LeashHelpButton.IsOpen(help));
        PanicSurfaces.All.Single(s => s.Id == "leash-task").Stop(null);
        Assert.False(LeashHelpButton.IsOpen(help));
    });
    [Fact] // WPF LeashHolderCard.cs:790-794: feedback expires even if the card leaves the tree.
    public void DetachedAndReattachedHolderDoesNotKeepStaleFeedback() => Run(() =>
    {
        var svc = new Service(); var card = new LeashHolderCard(Held(), () => svc); var window = new Window { Content = card };
        using var cleanup = new WindowCleanup(window);
        Click(card, "leash-btn:reward"); Click(card, "leash-reward:pardon");
        Assert.NotNull(Find<TextBlock>(card, "leash-holder-result"));
        window.Content = null; Dispatcher.UIThread.RunJobs(); window.Content = card; Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<TextBlock>(), t => t.Tag as string == "leash-holder-result");
    });
    [Fact] // WPF LeashHolderCard.cs:613-634 and LeashLook.cs:351-383: artwork buttons and names.
    public void StickerDiscsShowArtworkAndTooltipsAndSendEachSticker() => Run(() =>
    {
        var svc = new Service(); var card = new LeashHolderCard(Held(), () => svc);
        foreach (var id in new[] { "good", "star", "pet", "heart", "wow" })
        {
            Click(card, "leash-btn:reward"); var button = Find<Button>(card, "leash-reward:sticker:" + id);
            Assert.Equal(Loc.Get("leash_rew_sticker_" + id), ToolTip.GetTip(button));
            var disc = Assert.IsType<Grid>(button.Content); Assert.Equal("leash-sticker:" + id, disc.Tag);
            Assert.Equal(36, disc.Width); Assert.Equal(36, disc.Height);
            Assert.Contains(disc.Children, c => c is global::Avalonia.Controls.Shapes.Ellipse);
            if (id is "star" or "heart") Assert.Contains(disc.Children, c => c is IconGlyph);
            else Assert.Contains(disc.Children, c => c is TextBlock t && t.Text == id.ToUpperInvariant());
            Click(card, "leash-reward:sticker:" + id); Assert.Equal("reward:Sticker:" + id + ":", svc.Calls.Last());
        }
    });
    [Fact] // WPF LeashHolderCard.cs:614-621, LeashSelfCard.cs:258, LeashLook.cs:383.
    public void StickersUseReadableDiscsOnShelfAndRewardRow() => Run(() =>
    {
        var self = new LeashSelfCard(Me(), () => null);
        var shelf = Find<StackPanel>(self, "leash-shelf");
        var shelfDisc = Assert.Single(shelf.GetLogicalDescendants().OfType<Grid>().Where(c => (string?)c.Tag == "leash-sticker:star"));
        Assert.Equal(36, shelfDisc.Width);
        Assert.Equal(36, shelfDisc.Height);

        var card = new LeashHolderCard(Held(), () => new Service());
        Click(card, "leash-btn:reward");
        var button = Find<Button>(card, "leash-reward:sticker:good");
        Assert.IsType<WrapPanel>(button.Parent);
        Assert.Equal(new Thickness(0, 0, 3, 0), button.Margin);
        var disc = Assert.IsType<Grid>(button.Content);
        Assert.Equal(36, disc.Width);
        Assert.Equal(36, disc.Height);
        Assert.Equal(10.8, Assert.Single(disc.Children.OfType<TextBlock>()).FontSize, 5);
    });
    [Fact]
    public void PageKeepsHeldCardsAndSheetsAcrossPollsAndReceipts_AndFoldsOnHide() => Run(() =>
    {
        var svc = new Service(); var page = new LeashTabView(() => svc);
        using var cleanup = new WindowCleanup(new Window { Content = page });
        page.OnShown(); Assert.True(page.ShowingEmpty);
        svc.Push(null, Held()); Assert.False(page.ShowingEmpty);
        var card = Find<LeashHolderCard>(page, "leash-holder-card:friend");
        Click(card, "leash-btn:reward"); svc.Push(null, Held());
        svc.ReceiptsSupported = true; svc.Receipts();
        Assert.Same(card, Find<LeashHolderCard>(page, "leash-holder-card:friend"));
        Assert.NotNull(Find<Border>(card, "leash-sheet:reward"));
        Assert.NotNull(Find<LeashSentList>(card, "leash-sent"));
        page.IsVisible = false;
        Assert.DoesNotContain(card.GetLogicalDescendants().OfType<Border>(), p => p.Tag as string == "leash-sheet:reward");
        svc.Push(null); Assert.False(page.ShowingEmpty);
        page.IsVisible = true; page.OnShown(); Assert.True(page.ShowingEmpty);
    });
    [Fact] // WPF LeashHolderCard.cs:119-128: feedback precedes the sent receipts.
    public void HolderShowsResultBeforeReceipts() => Run(() =>
    {
        var svc = new Service { ReceiptsSupported = true };
        var card = new LeashHolderCard(Held(), () => svc);
        Click(card, "leash-btn:reward"); Click(card, "leash-reward:pardon");
        var result = Find<TextBlock>(card, "leash-holder-result");
        var receipts = Find<LeashSentList>(card, "leash-sent");
        var body = Assert.IsType<StackPanel>(result.Parent);
        Assert.Same(body, receipts.Parent);
        Assert.True(body.Children.IndexOf(result) < body.Children.IndexOf(receipts));
    });
    [Fact]
    public void TugThrottleIsPerFriend_AndReceiptsUseHonestSentWording() => Run(() =>
    {
        var svc = new Service { ReceiptsSupported = true };
        var card = new LeashHolderCard(Held() with { Who = Person with { Id = Guid.NewGuid().ToString() } }, () => svc);
        Click(card, "leash-btn:tug"); Assert.Equal(Loc.Get("leash_res_sent"), Find<TextBlock>(card, "leash-holder-result").Text);
        Click(card, "leash-btn:tug"); Assert.Single(svc.Calls);
        Assert.Equal(Loc.Get("leash_res_too_fast"), Find<TextBlock>(card, "leash-holder-result").Text);
        // WPF LeashHolderCard.cs:722: a punishment always names the friend, even with receipts on.
        Click(card, "leash-btn:punish"); Click(card, "leash-punish:lines:5");
        Assert.Equal(Loc.GetF("leash_done_punish", Person.Name), Find<TextBlock>(card, "leash-holder-result").Text);
        svc.Reply = LeashSendStatus.Queued; Click(card, "leash-btn:punish"); Click(card, "leash-punish:lines:5");
        Assert.Equal(Loc.GetF("leash_done_punish_queued", Person.Name), Find<TextBlock>(card, "leash-holder-result").Text);
    });
    // restack b226 (#4589): WPF LeashHolderCard.Guarded / TugAsync (:751-780): Sent when the server took it, Denied on
    // TooFast / Dnd / Failed or a throw; a tug jingles as it goes out and a throttled tug is Denied.
    [Fact]
    public void HolderSendAndTugCuesFollowTheResult() => Run(() =>
    {
        var svc = new Service();
        var card = new LeashHolderCard(Held() with { Who = Person with { Id = Guid.NewGuid().ToString() } }, () => svc);
        var cues = new List<LeashCue>();
        card.PlayCue = cues.Add;
        Click(card, "leash-btn:assign"); Click(card, "leash-assign:quests:2");
        Assert.Equal(new[] { LeashCue.Sent }, cues); cues.Clear();
        foreach (var status in new[] { LeashSendStatus.TooFast, LeashSendStatus.Dnd, LeashSendStatus.Failed })
        {
            svc.Reply = status;
            Click(card, "leash-btn:reward"); Click(card, "leash-reward:pardon");
            Assert.Equal(new[] { LeashCue.Denied }, cues); cues.Clear();
            Click(card, "leash-btn:reward");   // the failed send keeps the sheet open: fold it for the next round
        }
        svc.Throw = true;
        Click(card, "leash-btn:punish"); Click(card, "leash-punish:lines:5");
        Assert.Equal(new[] { LeashCue.Denied }, cues); cues.Clear();
        svc.Throw = false; svc.Reply = LeashSendStatus.Sent;
        Click(card, "leash-btn:tug");
        Assert.Equal(new[] { LeashCue.Jingle }, cues); cues.Clear();
        Click(card, "leash-btn:tug");
        Assert.Equal(new[] { LeashCue.Denied }, cues);
    });
    private sealed class WindowCleanup : IDisposable
    {
        private readonly Window _window;
        internal WindowCleanup(Window window) { _window = window; window.Show(); Dispatcher.UIThread.RunJobs(); }
        public void Dispose() => _window.Close();
    }

    // WPF LeashHolderCard.cs:264-318: the "..." pill opens the menu below it, Replay then Let go; the Let go help slip
    // is a chromeless tooltip after 250 ms that closes after 60 s.
    [Fact]
    public void HolderMenuHasReplayAndLetGoWithTimedHelp() => Run(() =>
    {
        var card = new LeashHolderCard(Held(), () => new Service());
        var header = Find<Grid>(card, "leash-holder-header");
        Assert.Single(Tagged(header, "leash-holder-more"));
        var menu = Menu(card);
        Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);   // WPF Bottom: left edges level (lane zdesk2)
        Assert.Equal(2, menu.Items.Count);
        Assert.Equal(Loc.Get("leash_menu_replay"), Assert.IsType<MenuItem>(menu.Items[0]).Header);
        var release = Release(card);
        Assert.Equal(250, ToolTip.GetShowDelay(release));
        Assert.Equal(TimeSpan.FromSeconds(60), card.ReleaseHelpTimer!.Interval);
        var tip = Assert.IsType<ToolTip>(ToolTip.GetTip(release));
        Assert.IsType<LeashHelpSlip>(tip.Content);
        Assert.Equal(global::Avalonia.Media.Brushes.Transparent, tip.Background);
        Assert.Equal(PlacementMode.RightEdgeAlignedTop, ToolTip.GetPlacement(release));   // WPF Right: top edges level (lane zdesk2)
        Assert.Empty(Tagged(card, "leash-release"));   // no Let go button on the card any more
        Click(card, "leash-btn:assign");
        Assert.Single(Tagged(Find<Grid>(card, "leash-holder-header"), "leash-holder-more"));   // the header stays across sheets
    });

    // WPF LeashDrawerSection.cs:139, :153-156 (ReplaySnapRequested): the holder (me) on the left, this friend on the right.
    [Fact]
    public void ReplayOpensTheSnapForThisFriend() => Run(() =>
    {
        var oldRules = LeashSound.Rules;
        try
        {
            LeashSound.Rules = new LeashSfxRules();
            var card = new LeashHolderCard(Held(), () => new Service());
            ((MenuItem)Menu(card).Items[0]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var snap = Assert.IsType<LeashSnapCard>(LeashAskWindow.Current!.Body);
            Assert.Equal("me", snap.Holder.Id);
            Assert.Equal(Person.Name, snap.Leashed.Name);
        }
        finally { LeashAskWindow.CloseCurrent(); LeashSound.Rules = oldRules; }
    });

    // WPF LeashHolderCard.ReleaseAsync (:322-327): the cut cue only when the server took it, else Denied; then the line.
    [Theory]
    [InlineData(true, "leash-cut")]
    [InlineData(false, "leash-denied")]
    public void LetGoPlaysTheCueTheReplyEarned(bool ok, string cue) => Run(() =>
    {
        var (oldPlay, oldArt, oldMuted, oldRules) = (ConditioningControlPanel.CoreAudio.PlayOneShotProvider,
            ConditioningControlPanel.CoreModArt.AudioOverridePathProvider, ConditioningControlPanel.CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules);
        var (oldSettings, settings) = (ConditioningControlPanel.CoreSettings.ServiceProvider, new ConditioningControlPanel.Services.SettingsService());
        var file = System.IO.Path.GetTempFileName();
        var played = new List<string>();
        try
        {
            ConditioningControlPanel.CoreSettings.ServiceProvider = () => settings;
            ConditioningControlPanel.CoreSettings.Current.MasterVolume = 50;
            ConditioningControlPanel.CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => played.Add(tag);
            ConditioningControlPanel.CoreModArt.AudioOverridePathProvider = _ => file;
            ConditioningControlPanel.CoreAudio.IsOutputSuppressedProvider = () => false;
            LeashSound.Rules = new LeashSfxRules();
            var svc = new Service { ReleaseOk = ok };
            var card = new LeashHolderCard(Held(), () => svc);
            Release(card).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var confirm = LeashCutConfirmWindow.Current!;
            confirm.YesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Equal("release", svc.Calls.Last());
            Assert.Equal(new[] { cue }, played);
        }
        finally
        {
            LeashCutConfirmWindow.Current?.Close();
            (ConditioningControlPanel.CoreAudio.PlayOneShotProvider, ConditioningControlPanel.CoreModArt.AudioOverridePathProvider,
                ConditioningControlPanel.CoreAudio.IsOutputSuppressedProvider, LeashSound.Rules) = (oldPlay, oldArt, oldMuted, oldRules);
            ConditioningControlPanel.CoreSettings.ServiceProvider = oldSettings;
            System.IO.File.Delete(file);
        }
    });

    // restack b226 (#4211): the user's own cut prompt replaces an open Let go confirm, never the other way round,
    // so a held-open release dialog can never block (or stand in for) the escape from the user's own leash.
    [Fact]
    public void CutPromptAlwaysWinsOverTheReleaseConfirm() => Run(() =>
    {
        var svc = new Service();
        var card = new LeashHolderCard(Held(), () => svc);
        var cut = 0;
        try
        {
            Release(card).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var release = LeashCutConfirmWindow.Current!;
            Assert.Equal("leash-release-confirm:yes", release.YesButton.Tag);
            LeashCutConfirmWindow.Ask(Person.Name, () => cut++);
            var prompt = LeashCutConfirmWindow.Current!;
            Assert.NotSame(release, prompt);
            Assert.False(release.IsVisible);
            Assert.Equal("leash-cut-confirm:yes", prompt.YesButton.Tag);
            // A Let go request while the cut prompt is up must not replace it.
            Release(card).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Same(prompt, LeashCutConfirmWindow.Current);
            prompt.YesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, cut);
            Assert.Empty(svc.Calls);
            Assert.Null(LeashCutConfirmWindow.Current);
        }
        finally { LeashCutConfirmWindow.Current?.Close(); }
    });

    [Fact]
    public Task LetGoHelpClosesWhenItsTimerExpires() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var card = new LeashHolderCard(Held(), () => new Service());
        var window = new Window { Content = card, Width = 420, Height = 600 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            Click(card, "leash-holder-more");
            var release = Release(card);
            card.ReleaseHelpTimer!.Interval = TimeSpan.FromMilliseconds(20);
            ToolTip.SetIsOpen(release, true);
            Assert.True(card.ReleaseHelpTimer.IsEnabled);
            for (var i = 0; i < 100 && ToolTip.GetIsOpen(release); i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.False(ToolTip.GetIsOpen(release));
            Assert.False(card.ReleaseHelpTimer.IsEnabled);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void EverySheetIsTheWpfDarkCardHeadedByItsCaption_RewardIncluded() => Run(() =>
    {
        // WPF LeashHolderCard.cs:485-500 Sheet() and :610 RewardSheet (leash_sheet_reward).
        var held = Held(); var card = new LeashHolderCard(held, () => new Service());
        foreach (var (id, caption) in new[]
        {
            ("reward", Loc.Get("leash_sheet_reward")),
            ("assign", Loc.GetF("leash_sheet_assign", Person.Name)),
        })
        {
            Click(card, "leash-btn:" + id);
            var sheet = Find<Border>(card, "leash-sheet:" + id);
            Assert.Equal(Color.FromRgb(0x24, 0x18, 0x38), Assert.IsAssignableFrom<ISolidColorBrush>(sheet.Background).Color);
            Assert.Equal(new CornerRadius(12), sheet.CornerRadius);
            Assert.Equal(new Thickness(10), sheet.Padding);
            var head = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(sheet.Child).Children[0]);
            Assert.Equal(caption.ToUpperInvariant(), head.Text);
            Assert.Equal(9.5, head.FontSize);
            Assert.Equal(TextTrimming.CharacterEllipsis, head.TextTrimming);
            Click(card, "leash-btn:" + id);
        }
    });
}
