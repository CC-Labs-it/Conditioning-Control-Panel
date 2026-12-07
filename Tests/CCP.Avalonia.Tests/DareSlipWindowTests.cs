using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Dares;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Dialogs/Dares/DareSlipWindow.cs and FriendsDrawer.Dares.cs:40-64: the slip, its Dare door, and the
/// panic stop that closes it (stricter than WPF).</summary>
public sealed class DareSlipWindowTests
{
    private static Control? Find(Control root, string tag) => root.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => Equals(c.Tag, tag));
    private static void Click(Control root, string tag) => Assert.IsType<Button>(Find(root, tag)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task Run(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        PanicSurfacesTests.EnsureApp();
        var saved = (DareIntro.Seen, DareIntro.MarkSeen, DareSlipWindow.IAmSub);
        (DareIntro.Seen, DareIntro.MarkSeen, DareSlipWindow.IAmSub) = (() => true, () => { }, () => false);
        try { await body(); }
        finally
        {
            DareSlipWindow.CloseForPanic();
            (DareIntro.Seen, DareIntro.MarkSeen, DareSlipWindow.IAmSub) = saved;
        }
    });

    private static DareSlipWindow Slip(FakeService svc, bool named = true) =>
        new(svc, named ? new DareFriend("f", "Fen", null) : null, new[] { new DareFriend("f", "Fen", null) }, null);

    [Fact]
    public Task Composes_a_duel_and_sends_it_as_a_writing_slip() => Run(async () =>
    {
        var svc = new FakeService();
        var w = Slip(svc, named: false);
        try
        {
            foreach (var tag in new[] { "dares-who:f", "dares-tile:duel", "dares-tile:bubbles", "dares-when:today", "dares-stake:sp", "dares-amount:50", "dares-stake:sp", "dares-amount:50" })
                Click(w, tag);
            Assert.NotNull(Find(w, "dares-send"));
            Assert.Equal(DareCreateStatus.Writing, (await w.SendAsync())!.Status);
            Assert.Equal(("f", DareKind.Bubbles), (svc.To, svc.Sent!.What.Kind));
            Assert.NotNull(Find(w, "dares-write-line"));
            Assert.NotNull(Find(w, "dares-stamp"));
            Assert.IsNotType<Button>(Find(w, "dares-chip:Who"));   // WPF :96: read only once sent
        }
        finally { w.Close(); }
    });

    // WPF :230-239: an amount above the balance is greyed, never hidden, and says the balance.
    [Fact]
    public Task Short_amounts_are_greyed_with_the_balance() => Run(() =>
    {
        var w = Slip(new FakeService { Sparkles = 60 });
        try
        {
            foreach (var tag in new[] { "dares-tile:duel", "dares-tile:bubbles", "dares-when:today", "dares-stake:sp" }) Click(w, tag);
            var chip = Assert.IsType<Button>(Find(w, "dares-amount:100:short"));
            var have = Loc.GetF("dares_sp_have", 60);
            Assert.False(chip.IsEnabled);
            Assert.Equal(0.45, chip.Opacity);
            Assert.True(ToolTip.GetShowOnDisabled(chip));
            Assert.Equal(have, ToolTip.GetTip(chip));
            Assert.Equal(have, AutomationProperties.GetHelpText(chip));
            Assert.True(Assert.IsType<Button>(Find(w, "dares-amount:50")).IsEnabled);
            // A fill taps open its blank again (WPF :130-135).
            Click(w, "dares-chip:How");
            Assert.NotNull(Find(w, "dares-tray:How"));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    // Stricter than WPF (its slip stays up): every stop route that runs "dares-cards" (panic key, tray, safe word,
    // the 6-blink stop) closes an open slip in the same call, with no fade.
    [Fact]
    public Task Panic_closes_an_open_slip_at_once() => Run(async () =>
    {
        Assert.Null(DareHead.Service);
        using var dares = Live(out _);
        DareHead.Service = dares;
        try
        {
            await dares.RefreshAsync();
            DareSlipWindow.Present(null, null, Array.Empty<DareFriend>());
            var slip = Assert.IsType<DareSlipWindow>(DareSlipWindow.Open);
            var closed = false;
            slip.Closed += (_, _) => closed = true;
            PanicSurfaces.All.Single(s => s.Id == "dares-cards").Stop(null);
            Assert.True(closed);
            Assert.Null(DareSlipWindow.Open);
        }
        finally { DareHead.Service = null; DareHead.Resume(); }
    });

    // WPF :65-67: no service or a dark server, no slip.
    [Fact]
    public Task Present_does_nothing_while_dares_is_dark() => Run(() =>
    {
        Assert.Null(DareHead.Service);
        DareSlipWindow.Present(null, null, Array.Empty<DareFriend>());
        Assert.Null(DareSlipWindow.Open);
        return Task.CompletedTask;
    });

    // WPF DareIntro.cs:74: the intro's button is the green Go (DareBig.Go), and it comes before the slip once.
    [Fact]
    public Task Intro_comes_first_with_a_green_go() => Run(() =>
    {
        var seen = false;
        (DareIntro.Seen, DareIntro.MarkSeen) = (() => seen, () => seen = true);
        var w = Slip(new FakeService());
        try
        {
            Assert.Null(Find(w, "dares-sentence"));
            var go = Assert.IsType<Button>(Find(w, "dares-intro-go"));
            Assert.Contains(go.GetLogicalDescendants().OfType<Border>(), b => b.Background is ISolidColorBrush { Color: var c } && c == Color.FromRgb(0x2F, 0xD3, 0x9A));
            Click(w, "dares-intro-go");
            Assert.True(seen);
            Assert.NotNull(Find(w, "dares-sentence"));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    // WPF :89, DareLook.cs:1168-1174: the cross fades out first; with motion off it closes now.
    [Fact]
    public Task Close_with_motion_off_closes_at_once() => Run(() =>
    {
        var s = CoreSettings.Current;
        var old = s.MotionLevel;
        s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
        var w = Slip(new FakeService());
        try
        {
            w.Show();
            var closed = false;
            w.Closed += (_, _) => closed = true;
            Click(w, "dares-close");
            Assert.True(closed);
        }
        finally { s.MotionLevel = old; w.Close(); }
        return Task.CompletedTask;
    });

    // WPF FriendsDrawer.Dares.cs:40-64, Pickers.cs:367-408: "Dare" leads the menu while Dares is open, opens the slip with
    // the friend filled in, and is shut with the date while a renounce ban runs.
    [Fact]
    public Task Menu_dare_opens_the_slip_and_is_shut_while_banned() => Run(async () =>
    {
        Assert.Null(DareHead.Service);
        using var dares = Live(out var api);
        var (friends, _) = FriendsDrawerTests.Service();
        try
        {
            await friends.RefreshAsync();
            var d = new FriendsDrawer(friends);
            MenuItem? Dare() => Assert.IsType<Border>(Find(d, "friends-row:u_on")).ContextMenu!.ItemsSource!.OfType<MenuItem>()
                .FirstOrDefault(i => Equals(i.Tag, "friends-menu-item:dare"));
            Assert.Null(Dare());   // dark: no door
            DareHead.Service = dares;
            await dares.RefreshAsync();
            d.Render();
            var item = Assert.IsType<MenuItem>(Dare());
            Assert.True(item.IsEnabled);
            await d.RunMenuAsync(friends.Snapshot.Friends.Single(f => f.Id == "u_on"), "dare");
            Assert.Equal("u_on", Assert.IsType<DareSlipWindow>(DareSlipWindow.Open).Draft.Who!.Id);
            api.BannedUntil = "2099-01-01T00:00:00Z";
            await dares.RefreshAsync();
            d.Render();
            Assert.False(Assert.IsType<MenuItem>(Dare()).IsEnabled);
        }
        finally { DareHead.Service = null; friends.Dispose(); }
    });

    // --render-all builds the slip through its parameterless constructor; it is never the open one.
    [Fact]
    public Task Render_constructor_draws_a_slip_to_the_sample_friend() => Run(() =>
    {
        var w = new DareSlipWindow();
        try
        {
            Assert.Equal("render-moth", w.Draft.Who!.Id);
            Assert.NotNull(Find(w, "dares-tray:How"));
            Assert.Null(DareSlipWindow.Open);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    private static DaresService Live(out Api api)
    {
        var host = new DarePanicTests.Host();
        api = new Api();
        return new DaresService(api, host, new DareMeter(), new DareLockdownKeeper(host, new DareLockdownKeeper.MemoryStore()));
    }

    internal sealed class Api : IDaresApi
    {
        internal string? BannedUntil;
        // A string token: JObject.Parse would turn an ISO date into a Date token, which DaresParse.Str ignores.
        public Task<JObject?> CallAsync(string op, JObject body, CancellationToken ct = default) =>
            Task.FromResult<JObject?>(new JObject { ["ok"] = true, ["me"] = BannedUntil == null ? new JObject() : new JObject { ["banned_until"] = BannedUntil }, ["bets"] = new JArray() });
    }

    private sealed class FakeService : IDaresService
    {
        public int? Sparkles { get; init; }
        public event Action? Changed { add { } remove { } }
        public DaresSnapshot Snapshot => new(true, new DaresMe(null, true, true, 0), Array.Empty<DareBet>());
        public bool IsPreview => false;
        public string? To { get; private set; }
        public DareSlip? Sent { get; private set; }
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DareCreateOutcome> CreateAsync(string friendId, DareSlip slip, CancellationToken ct = default)
        { (To, Sent) = (friendId, slip); return Task.FromResult(new DareCreateOutcome(DareCreateStatus.Writing, WriteCode: "ABC")); }
        public Task<DareActResult> ActAsync(string betId, DareOp op, CancellationToken ct = default) => Task.FromResult(DareActResult.Done);
    }
}
