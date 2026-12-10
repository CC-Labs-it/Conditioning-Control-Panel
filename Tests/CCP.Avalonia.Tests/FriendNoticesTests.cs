using System;
using ConditioningControlPanel;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class FriendNoticesTests
{
    private static void Platform() {
        if (Application.Current == null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    [Fact]
    public Task RepeatsActOnNewestPayloadAndNeverFileMissed() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        object? acted = null;
        int missed = 0;
        try {
            var at = DateTimeOffset.UtcNow;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "f", "Friend", at, 6000, "old"), new NoticeLook());
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "f", "Friend", at.AddSeconds(1), 6000, "new"),
                new NoticeLook { Act = p => acted = p, Missed = _ => missed++ });
            var w = FriendNotices.Current!;
            var n = Assert.Single(w.Stack.All);
            Assert.Equal(2, n.Count);
            Assert.False(w.ShowActivated);
            w.Dismiss(n, true);
            Assert.Equal("new", acted);
            Assert.Equal(0, missed);
            w.Advance(140);
            Assert.Null(FriendNotices.Current);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Full)]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Reduced)]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Off)]
    public Task DismissalFadesOnceAndSurvivesExpiry(global::ConditioningControlPanel.Models.MotionLevel level) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var settings = CoreSettings.Current;
        var (oldLevel, oldGentle, oldProbe, oldTime) = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe, BeatLoop.Time);
        try
        {
            BeatLoop.Time = new SteppedTime();
            UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
            settings.MotionLevel = level; settings.GentleVisuals = false;
            int actions = 0, missed = 0;
            var at = DateTimeOffset.UtcNow;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "A", at, 6000), new NoticeLook { Act = _ => actions++ });
            var w = FriendNotices.Current!;
            w.Advance(260);
            var n = Assert.Single(w.Stack.All);
            var card = ((StackPanel)w.Content!).Children.OfType<Border>().Single();
            w.Dismiss(n, true); w.Dismiss(n, true);
            Assert.Equal(1, actions);
            if (level == global::ConditioningControlPanel.Models.MotionLevel.Off)
                Assert.Null(FriendNotices.Current);
            else
            {
                Assert.Same(w, FriendNotices.Current);
                w.Advance(70);
                Assert.Equal(0.5, card.Opacity, 5);
                FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "b", "B", at, 1), new NoticeLook { Missed = _ => missed++ });
                w.Advance(1);
                Assert.Equal(1, missed);
                Assert.Contains(card, ((StackPanel)w.Content!).Children);
                w.Advance(68);
                Assert.Same(w, FriendNotices.Current);
                w.Advance(1);
                Assert.Null(FriendNotices.Current);
            }
        }
        finally
        {
            FriendNotices.CloseAll(); BeatLoop.Time = oldTime;
            settings.MotionLevel = oldLevel; settings.GentleVisuals = oldGentle;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });
    // House rule (Gentle visuals): a rise never beats the 300 ms floor and a fade only lengthens (restack b151 review).
    [Fact]
    public Task GentleVisualsSlowTheArrivalAndLengthenTheDismissFade() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var (oldProvider, oldProbe, oldTime) = (CoreSettings.ServiceProvider, UiMotionPreference.OsProbe, BeatLoop.Time);
        var service = new ConditioningControlPanel.Services.SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => service;
            var settings = CoreSettings.Current;
            BeatLoop.Time = new SteppedTime();
            UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
            settings.MotionLevel = global::ConditioningControlPanel.Models.MotionLevel.Full; settings.GentleVisuals = true;
            settings.GentleFadeSeconds = 0.75;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "A", DateTimeOffset.UtcNow, 6000), new NoticeLook());
            var w = FriendNotices.Current!;
            var card = ((StackPanel)w.Content!).Children.OfType<Border>().Single();
            w.Advance(200);
            Assert.True(card.Opacity < 0.7, $"rise {card.Opacity} at 200 ms");
            w.Advance(100);
            Assert.Equal(1, card.Opacity);
            Assert.True(FriendNotices.DismissFadeMs > 140);
            w.Dismiss(Assert.Single(w.Stack.All), false);
            w.Advance(140);
            Assert.Same(w, FriendNotices.Current);
            Assert.True(card.Opacity > 0);
            w.Advance(FriendNotices.DismissFadeMs);
            Assert.Null(FriendNotices.Current);
        }
        finally
        {
            FriendNotices.CloseAll(); BeatLoop.Time = oldTime;
            CoreSettings.ServiceProvider = oldProvider;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });
    [Fact]
    public Task ClosingDuringDismissalDoesNotRepeatTheAction() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var settings = CoreSettings.Current;
        var (oldLevel, oldGentle, oldProbe) = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        try
        {
            UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
            settings.MotionLevel = global::ConditioningControlPanel.Models.MotionLevel.Full; settings.GentleVisuals = false;
            int actions = 0;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "A", DateTimeOffset.UtcNow, 6000), new NoticeLook { Act = _ => actions++ });
            var w = FriendNotices.Current!;
            var n = Assert.Single(w.Stack.All);
            w.Dismiss(n, true);
            Assert.Same(w, FriendNotices.Current);
            FriendNotices.CloseAll();
            w.Advance(140);
            w.Dismiss(n, true);
            Assert.Equal(1, actions);
            Assert.Null(FriendNotices.Current);
        }
        finally
        {
            FriendNotices.CloseAll(); settings.MotionLevel = oldLevel; settings.GentleVisuals = oldGentle;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });
    // WPF FriendNotices.cs:101-108,234-245,395-411. Only the fresh card moves.
    [Theory]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Full)]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Reduced)]
    [InlineData(global::ConditioningControlPanel.Models.MotionLevel.Off)]
    public Task ArrivalAndRepeatFollowTheMotionSetting(global::ConditioningControlPanel.Models.MotionLevel level) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var settings = CoreSettings.Current;
        var oldLevel = settings.MotionLevel;
        var oldGentle = settings.GentleVisuals;
        var oldProbe = UiMotionPreference.OsProbe;
        var oldTime = BeatLoop.Time;
        try
        {
            BeatLoop.Time = new SteppedTime();
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            settings.MotionLevel = level;
            settings.GentleVisuals = false;
            var at = DateTimeOffset.UtcNow;
            FriendNotice Notice(string id) => new(NoticeKind.Poke, id, "Friend", at, 6000);
            FriendNotices.Present(null, Notice("a"), new NoticeLook());
            var w = FriendNotices.Current!;
            Border Card() => ((StackPanel)w.Content!).Children.OfType<Border>().Last();
            var card = Card();
            Assert.Equal(new Thickness(16, 0, 0, 8), card.Margin); // WPF :376 leaves room for the nudge
            var shift = (TranslateTransform)card.RenderTransform!;
            Assert.Equal(level == global::ConditioningControlPanel.Models.MotionLevel.Full ? 28 : 0, shift.X);
            Assert.Equal(level == global::ConditioningControlPanel.Models.MotionLevel.Off ? 1 : 0, card.Opacity);
            w.Advance(140);
            if (level == global::ConditioningControlPanel.Models.MotionLevel.Reduced) Assert.Equal(1, card.Opacity);
            if (level == global::ConditioningControlPanel.Models.MotionLevel.Full)
            {
                Assert.Equal(0.7, card.Opacity, 5);
                Assert.NotEqual(0, shift.X);
            }
            w.Advance(120);
            Assert.Equal(0, shift.X, 5);
            Assert.Equal(1, card.Opacity);

            FriendNotices.Present(null, Notice("a"), new NoticeLook());
            card = Card();
            shift = (TranslateTransform)card.RenderTransform!;
            Assert.Equal(level == global::ConditioningControlPanel.Models.MotionLevel.Full ? -6 : 0, shift.X, 5);
            Assert.Equal(1, card.Opacity);
            w.Advance(110);
            if (level == global::ConditioningControlPanel.Models.MotionLevel.Full) Assert.NotEqual(0, shift.X);
            w.Advance(110);
            Assert.Equal(0, shift.X, 5);
        }
        finally
        {
            FriendNotices.CloseAll(); BeatLoop.Time = oldTime;
            settings.MotionLevel = oldLevel; settings.GentleVisuals = oldGentle;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });

    // WPF FriendNotices.cs:101-108,395-411: motion begins with this arrival, not the preceding tick.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DelayedBeatStartsArrivalAndRepeatAtTheirOwnTimes(bool repeat) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var settings = CoreSettings.Current;
        var oldTime = BeatLoop.Time;
        var (oldLevel, oldGentle, oldProbe) = (settings.MotionLevel, settings.GentleVisuals, UiMotionPreference.OsProbe);
        var time = new SteppedTime();
        try
        {
            BeatLoop.Time = time;
            UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
            settings.MotionLevel = global::ConditioningControlPanel.Models.MotionLevel.Full; settings.GentleVisuals = false;
            FriendNotice Notice(string id) => new(NoticeKind.Poke, id, "Friend", DateTimeOffset.UtcNow, 30000);
            FriendNotices.Present(null, Notice("a"), new NoticeLook());
            var w = FriendNotices.Current!;
            Assert.True(w.IsVisible);
            Assert.Contains(BeatLoop.Running, loop => ReferenceEquals(loop.Owner, w));
            time.Advance(TimeSpan.FromSeconds(5)); // no beat since the first card appeared
            FriendNotices.Present(null, Notice(repeat ? "a" : "b"), new NoticeLook());
            var card = ((StackPanel)w.Content!).Children.OfType<Border>().First();
            time.Advance(TimeSpan.FromMilliseconds(110));
            BeatLoop.StepAll();
            Assert.Equal(repeat ? 1 : 0.55, card.Opacity, 5);
            Assert.NotEqual(0, ((TranslateTransform)card.RenderTransform!).X);
        }
        finally
        {
            FriendNotices.CloseAll(); BeatLoop.Time = oldTime;
            settings.MotionLevel = oldLevel; settings.GentleVisuals = oldGentle;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HoverPausesAndOnlyUnseenDeparturesFileInbox(bool hold) => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        int missed = 0, left = 0;
        try {
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "f", "Friend", DateTimeOffset.UtcNow, 6000),
                new NoticeLook { Missed = _ => missed++, Left = _ => left++ });
            var w = FriendNotices.Current!;
            w.Stack.Paused = true;
            w.Advance(10000);
            Assert.Single(w.Stack.All);
            Assert.Equal(0, missed);
            w.Stack.Paused = false;
            if (hold) FriendNotices.CloseAll(fold: true); else w.Advance(10000);
            Assert.Equal(1, missed);
            Assert.Equal(1, left);
            Assert.Null(FriendNotices.Current);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task PanicCloseAllClosesNoticesCreatedDuringFold() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        try {
            var at = DateTimeOffset.UtcNow;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "A", at, 6000),
                new NoticeLook { Left = _ => {
                    FriendNotices.CloseAll();
                    FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "b", "B", at, 6000), new NoticeLook());
                } });
            PanicSurfaces.All.Single(s => s.Id == "friend-notices").Stop(null);
            Assert.Null(FriendNotices.Current);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    /// <summary>WPF FriendNotices.cs:344-379: the time bar is lilac at 0xCC (pink only for a pink poke), rounded,
    /// and the card floats on a shadow with a hand cursor. This head drew every bar solid pink with no shadow.</summary>
    [Fact]
    public Task CardsWearWpfsBarColourAndShadow() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        try {
            var at = DateTimeOffset.UtcNow;
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "A", at, 6000), new NoticeLook { Pink = false });
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "b", "B", at, 6000), new NoticeLook { Pink = true });
            var cards = ((StackPanel)FriendNotices.Current!.Content!).Children.OfType<Border>().ToList();
            Assert.Equal(2, cards.Count);
            Color BarOf(Border card) => ((ISolidColorBrush)((StackPanel)card.Child!).Children.OfType<Border>().Single().Background!).Color;
            var bars = cards.Select(BarOf).ToList();
            Assert.Contains(Color.FromArgb(0xCC, 0xB9, 0x9C, 0xFF), bars);
            Assert.Contains(Color.FromArgb(0xCC, 0xFF, 0x5F, 0xB4), bars);
            Assert.All(cards, c => Assert.Equal(FriendNotices.CardShadow, c.BoxShadow));
            Assert.All(cards, c => Assert.Equal(new CornerRadius(1), ((StackPanel)c.Child!).Children.OfType<Border>().Single().CornerRadius));
            if (Directory.Exists("C:/Projects"))
            {
                var w = FriendNotices.Current!;
                w.Advance(600); Dispatcher.UIThread.RunJobs();
                Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y19");
                var size = new PixelSize((int)Math.Ceiling(w.Bounds.Width), (int)Math.Ceiling(w.Bounds.Height));
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(w);
                rtb.Save("C:/Projects/ccp-p9-proof/y19/friend-notices.png");
            }
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task CloseAndBodyClickAreSeenDepartures() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        int opened = 0, missed = 0;
        try {
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "f", "Friend", DateTimeOffset.UtcNow, 6000),
                new NoticeLook { Open = _ => opened++, Missed = _ => missed++ });
            var w = FriendNotices.Current!;
            w.Dismiss(w.Stack.All.Single(), false, open: true);
            Assert.Equal(1, opened);
            Assert.Equal(0, missed);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task OverflowFilesTheOldestAndOnlyTheVisibleTimersRun() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        int missed = 0;
        try {
            for (int i = 0; i < 13; i++) FriendNotices.Present(null,
                new FriendNotice(NoticeKind.Poke, i.ToString(), "Friend", DateTimeOffset.UtcNow, 6000),
                new NoticeLook { Missed = _ => missed++ });
            var w = FriendNotices.Current!;
            Assert.Equal(12, w.Stack.All.Count);
            Assert.Equal(12 - ConditioningControlPanel.Services.Friends.FriendNoticeRules.MaxVisible, w.Stack.Hidden);   // corner notices draw 2 at most since 7.4
            Assert.Equal(1, missed);
            var hidden = w.Stack.All[3];
            w.Advance(1000);
            Assert.Equal(1, hidden.Fraction);
            Assert.True(w.Stack.All[0].Fraction < 1);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task RequestBellAndWaitingSummaryFollowWpf() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        var bell = CoreSettings.Current.FriendNotificationsEnabled;
        try {
            var request = new FriendRequest("request", "Friend", null, null, DateTimeOffset.UtcNow);
            CoreSettings.Current.FriendNotificationsEnabled = false;
            FriendsLanding.FileRequest(request);
            Assert.True(StartupLadder.Inbox.Contains("friends-request:request"));
            FriendsLanding.AnnounceRequest(request, false);
            Assert.Null(FriendNotices.Current);
            FriendsLanding.Waiting(new[] { request }, false, false);
            Assert.Equal("Friend", StartupLadder.Inbox.Items.Single(i => i.Key == "friends-requests-waiting").Title);
            FriendsLanding.Waiting(new[] { request, request with { Id = "other" } }, false, false);
            Assert.Equal(string.Format(ConditioningControlPanel.Localization.Loc.Get("friends_land_waiting_many"), 2),
                StartupLadder.Inbox.Items.Single(i => i.Key == "friends-requests-waiting").Title);
            var host = new Window { Content = new InboxFlyout() }; try
            {
                host.Show(); Dispatcher.UIThread.RunJobs();
                var icons = host.GetVisualDescendants().OfType<IconGlyph>().Where(g => g.Emoji == IconMap.FriendRequest).ToArray();
                Assert.Equal(2, icons.Length); Assert.All(icons, g => { Assert.Equal(FluentIcons.Common.Symbol.Mail, g.Kind); Assert.False(g.IsFallback); });
            } finally { host.Close(); }
            FriendsLanding.Waiting(Array.Empty<FriendRequest>(), false, false);
            Assert.False(StartupLadder.Inbox.Contains("friends-requests-waiting"));
        }
        finally {
            CoreSettings.Current.FriendNotificationsEnabled = bell;
            StartupLadder.Inbox.Remove("friends-request:request");
            StartupLadder.Inbox.Remove("friends-requests-waiting");
            FriendNotices.CloseAll();
        }
        return Task.CompletedTask;
    });
    // WPF FriendNotices.cs:278; LandingChrome.cs:35-77. Exercise the request delivery path.
    [Theory]
    [InlineData("/friends/avatar/u_req.png", true)]
    [InlineData("https://elsewhere.example/a.png", false)]
    [InlineData(null, false)]
    [InlineData("/friends/avatar/broken.png", false)]
    public Task RequestNoticeUsesOnlyProxyPicturesAndKeepsInitials(string? path, bool loads) =>
        AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var panel = new Window();
        var urls = new List<string>();
        byte[] png;
        using (var stream = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(
            LandingRules.KnockArt(new InboxItem(
                "x", SendKind.Invite, "f", "Friend", null, null, InviteDestination.Ramp, null, null,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5)))))
        using (var ms = new MemoryStream()) { stream.CopyTo(ms); png = ms.ToArray(); }
        var previousFetch = KnockCard.FetchPicture;
        var previousAnchor = FriendsLanding.Anchor;
        var settings = CoreSettings.Current;
        var previousBell = settings.FriendNotificationsEnabled;
        try
        {
            KnockCard.FetchPicture = url =>
            {
                urls.Add(url);
                return path?.Contains("broken") == true
                    ? Task.FromException<byte[]>(new IOException("unavailable")) : Task.FromResult(png);
            };
            panel.Show();
            FriendsLanding.Anchor = () => panel;
            CoreSettings.Current.FriendNotificationsEnabled = true;
            FriendsLanding.AnnounceRequest(new FriendRequest("req", "Friend", path, null, DateTimeOffset.UtcNow), false);
            var w = Assert.IsType<FriendNotices>(FriendNotices.Current);
            Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "F");
            var face = w.GetVisualDescendants().OfType<Ellipse>().SingleOrDefault(e => e.Fill is ImageBrush);
            Assert.Equal(loads, face != null);
            if (face != null) { Assert.Equal(1, face.Opacity); Assert.Equal(34, face.Width); }
            Assert.Equal(path?.StartsWith('/') == true ? 1 : 0, urls.Count);
            if (urls.Count > 0) Assert.Equal("https://codebambi-proxy.vercel.app" + path, urls[0]);
        }
        finally
        {
            KnockCard.FetchPicture = previousFetch;
            FriendsLanding.Anchor = previousAnchor;
            settings.FriendNotificationsEnabled = previousBell;
            FriendNotices.CloseAll();
            panel.Close();
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AvatarTestRestoresItsStateEvenWhenItFails(bool fail)
    {
        var previousFetch = KnockCard.FetchPicture;
        var previousAnchor = FriendsLanding.Anchor;
        var settings = CoreSettings.Current;
        var previousBell = settings.FriendNotificationsEnabled;
        Func<string, Task<byte[]>> fetch = _ => Task.FromResult(Array.Empty<byte>());
        Func<Window?> anchor = () => null;
        try
        {
            KnockCard.FetchPicture = fetch;
            FriendsLanding.Anchor = anchor;
            settings.FriendNotificationsEnabled = false;
            if (fail)
                await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => RequestNoticeUsesOnlyProxyPicturesAndKeepsInitials(null, true));
            else
                await RequestNoticeUsesOnlyProxyPicturesAndKeepsInitials(null, false);
            Assert.Same(fetch, KnockCard.FetchPicture);
            Assert.Same(anchor, FriendsLanding.Anchor);
            Assert.False(settings.FriendNotificationsEnabled);
        }
        finally
        {
            KnockCard.FetchPicture = previousFetch;
            FriendsLanding.Anchor = previousAnchor;
            settings.FriendNotificationsEnabled = previousBell;
        }
    }

    // WPF FriendNotices.cs:283-325: a repeat keeps its time in the heading and accents the count.
    [Fact]
    public Task NoticeTimeSharesTheHeadingAndOnlyWordAndCountAreAccented() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        try
        {
            var at = DateTimeOffset.UtcNow.AddMinutes(-2);
            for (int i = 0; i < 2; i++)
                FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "f", "Friend", at, 6000),
                    new NoticeLook { Line = "poked you:", Word = "hello", Pink = true });
            var w = FriendNotices.Current!;
            var name = w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Friend");
            var heading = Assert.IsType<DockPanel>(name.Parent);
            Assert.Equal(FontWeight.SemiBold, name.FontWeight);
            var ago = Assert.IsType<TextBlock>(heading.Children[0]);
            Assert.Equal(Dock.Right, DockPanel.GetDock(ago));
            Assert.Equal(10.5, ago.FontSize);
            Assert.Equal(new Thickness(6, 0, 0, 0), ago.Margin);
            var line = w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Inlines?.OfType<Run>().Any() == true);
            var runs = line.Inlines!.OfType<Run>().ToArray();
            Assert.Equal(3, runs.Length);
            Assert.Equal("poked you:", runs[0].Text);
            Assert.Equal(FriendsDrawer.Muted, line.Foreground);
            Assert.Equal(" hello", runs[1].Text);
            Assert.Equal(FriendsDrawer.Pink, runs[1].Foreground);
            Assert.Equal(FontWeight.SemiBold, runs[1].FontWeight);
            Assert.Equal(FriendNoticeRules.CountSuffix(2), runs[2].Text);
            Assert.Equal(FriendsDrawer.Gold, runs[2].Foreground);
            Assert.Equal(FontWeight.SemiBold, runs[2].FontWeight);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public Task WaitingNoticeUsesAvatarOnlyForOneRequest(int count, int expectedFetches) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var panel = new Window();
        var previousFetch = KnockCard.FetchPicture;
        var previousAnchor = FriendsLanding.Anchor;
        var bell = CoreSettings.Current.FriendNotificationsEnabled;
        var fetches = 0;
        try
        {
            KnockCard.FetchPicture = _ => { fetches++; return Task.FromException<byte[]>(new IOException()); };
            panel.Show();
            FriendsLanding.Anchor = () => panel;
            CoreSettings.Current.FriendNotificationsEnabled = true;
            var request = new FriendRequest("waiting", "Friend", "/friends/avatar/waiting.png", null, DateTimeOffset.UtcNow);
            FriendsLanding.Waiting(Enumerable.Repeat(request, count).ToArray(), true, false);
            Assert.NotNull(FriendNotices.Current);
            Assert.Equal(expectedFetches, fetches);
        }
        finally
        {
            KnockCard.FetchPicture = previousFetch;
            FriendsLanding.Anchor = previousAnchor;
            CoreSettings.Current.FriendNotificationsEnabled = bell;
            StartupLadder.Inbox.Remove("friends-requests-waiting");
            FriendNotices.CloseAll();
            panel.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ScaleChangeRepositionsNoticeAfterPlatformMove() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        try
        {
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Request, "scale", "Friend", DateTimeOffset.UtcNow, 8000), new NoticeLook());
            var notice = FriendNotices.Current!;
            Dispatcher.UIThread.RunJobs();
            var expected = notice.Position;
            typeof(TopLevel).GetMethod("HandleScalingChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(notice, new object[] { 2.0 });
            notice.Position = new PixelPoint(0, 0);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, notice.Position);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });

    private static Point Centre(Control c, Window w) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
    private static Control Tagged(Window w, string tag) => w.GetVisualDescendants().OfType<Control>().First(c => Equals(c.Tag, tag));
    private static string PillText(Control pill) => ((TextBlock)((Button)pill).Content!).Text!;
    /// <summary>Real pointer input: hit testing reads the last rendered frame, so render first.</summary>
    private static void Press(Window w, Point p, MouseButton button)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        w.MouseMove(p, RawInputModifiers.None);
        w.MouseDown(p, button);
        w.MouseUp(p, button);
        Dispatcher.UIThread.RunJobs();
    }
    [Fact]
    public Task RealInputActsOpensOnLeftOnlyAndHoverPauses() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        int acted = 0, opened = 0;
        try {
            NoticeLook Look() => new() { Line = "poked you:", ActionLabel = "Poke back", Act = _ => acted++, Open = _ => opened++ };
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "a", "Friend", DateTimeOffset.UtcNow, 6000), Look());
            var w = FriendNotices.Current!;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("friends_notice_close"), AutomationProperties.GetName(Tagged(w, "friend-notice-close")));
            var onName = Centre(w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Friend"), w);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            w.MouseMove(onName, RawInputModifiers.None);
            Assert.True(w.Stack.Paused);
            w.MouseMove(new Point(-40, -40), RawInputModifiers.None);
            Assert.False(w.Stack.Paused);
            Press(w, onName, MouseButton.Right);
            Assert.Equal(0, opened);
            Assert.Single(w.Stack.All);
            Press(w, onName, MouseButton.Left);
            Assert.Equal(1, opened);
            w.Advance(140);
            Assert.Null(FriendNotices.Current);
            FriendNotices.Present(null, new FriendNotice(NoticeKind.Poke, "b", "Friend", DateTimeOffset.UtcNow, 6000), Look());
            w = FriendNotices.Current!;
            Dispatcher.UIThread.RunJobs();   // laid out before the point is read
            Press(w, Centre(Tagged(w, "friend-notice-action"), w), MouseButton.Left);
            Assert.Equal(1, acted);
            Assert.Equal(1, opened);
            w.Advance(140);
            Assert.Null(FriendNotices.Current);
        }
        finally { FriendNotices.CloseAll(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task RequestAcceptAndSafetyTeardown() => AvaloniaTestDispatcher.RunAsync(async () => {
        Platform();
        var (svc, wire) = FriendsDrawerTests.Service();
        var bell = CoreSettings.Current.FriendNotificationsEnabled;
        var panel = new Window();
        try {
            panel.Show();
            await svc.RefreshAsync();
            FriendsLanding.Service = () => svc;
            FriendsLanding.Anchor = () => panel;
            FriendsLanding.World = () => new LandingWorld(false, false, false, true, false, false, false);
            CoreSettings.Current.FriendNotificationsEnabled = true;
            FriendsLanding.Tick();
            FriendNotices.CloseAll();
            var request = new FriendRequest("u_req", "Friend", null, null, DateTimeOffset.UtcNow);
            FriendsLanding.Router!.OnRequestArrived(request);
            Assert.True(StartupLadder.Inbox.Contains("friends-request:u_req"));
            var w = FriendNotices.Current!;
            Dispatcher.UIThread.RunJobs();
            w.Dismiss(Assert.Single(w.Stack.All), true);
            await FriendsDrawerTests.Until(() => wire.Ops.Contains("accept"));
            Assert.Contains("accept", wire.Ops);
            FriendsLanding.Router!.OnRequestGone(request.Id);
            Assert.False(StartupLadder.Inbox.Contains("friends-request:u_req"));
            FriendsLanding.AnnounceRequest(request, false);
            PanicSurfaces.All.Single(s => s.Id == "friend-notices").Stop(null);
            Assert.Null(FriendNotices.Current);
            FriendsLanding.AnnounceRequest(request, false);
            FriendsLanding.World = () => new LandingWorld(true, false, false, true, false, false, false);
            FriendsLanding.Tick();
            Assert.Null(FriendNotices.Current);
            FriendsLanding.AnnounceRequest(request, false);
            FriendsLanding.Stop();
            Assert.Null(FriendNotices.Current);
        }
        finally { CoreSettings.Current.FriendNotificationsEnabled = bell; FriendsLanding.Stop(); panel.Close(); }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OpenDrawerRaisesTheShellsRailChipOnTheFriend(bool fromLauncher) => AvaloniaTestDispatcher.RunAsync(() => {
        Platform();
        var (motion, performance) = (CoreSettings.Current.MotionLevel, CoreSettings.Current.PerformanceMode);
        var shell = new MainShellWindow();
        try {
            CoreSettings.Current.MotionLevel = global::ConditioningControlPanel.Models.MotionLevel.Full;
            CoreSettings.Current.PerformanceMode = false;
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var launcher = fromLauncher ? LauncherWindow.OpenFor(shell) : null;
            if (fromLauncher) shell.Hide();
            FriendsLanding.OpenDrawerIn(shell, "u_on");
            Dispatcher.UIThread.RunJobs();
            var chip = shell.FindControl<FriendsRailChip>("FriendsChip")!;
            if (launcher != null) {
                Assert.True(launcher.IsVisible); Assert.False(shell.IsVisible);
                Assert.False(chip.IsOpen);
                for (int i = 0; i < 30; i++) launcher.StepFx(0.02);
                Dispatcher.UIThread.RunJobs();
                Assert.False(launcher.IsVisible);
                Assert.True(shell.IsVisible);
                Assert.True(chip.Bounds.Width > 0);
            }
            Assert.True(chip.IsOpen);
            Assert.Equal("u_on", chip.Drawer.OpenId);
        }
        finally { (CoreSettings.Current.MotionLevel, CoreSettings.Current.PerformanceMode) = (motion, performance); LauncherWindow.Instance?.Close(); shell.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task OpenDrawerUsesTheVisiblePanelWithoutClosingTheLauncher() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var launcher = LauncherWindow.OpenFor(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsVisible);
            Assert.True(launcher.IsVisible);

            FriendsLanding.OpenDrawerIn(shell, "u_on");
            Dispatcher.UIThread.RunJobs();

            var chip = shell.FindControl<FriendsRailChip>("FriendsChip")!;
            Assert.True(chip.IsOpen);
            Assert.Equal("u_on", chip.Drawer.OpenId);
            launcher.FinishExit();
            Assert.True(launcher.IsVisible);
        }
        finally
        {
            LauncherWindow.Instance?.Close();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AClosedAnchorFallsBackWhenANoticeLeaves() => AvaloniaTestDispatcher.RunAsync(() => {
        Platform(); var anchor = new Window(); anchor.Show();
        try {
            for (int i = 0; i < 2; i++) FriendNotices.Present(anchor,
                new FriendNotice(NoticeKind.Request, i.ToString(), "Friend", DateTimeOffset.UtcNow, 8000), new NoticeLook());
            var notice = FriendNotices.Current!; notice.Stack.Paused = true; Dispatcher.UIThread.RunJobs(); var height = notice.Bounds.Height;
            anchor.Close(); notice.Dismiss(notice.Stack.All[0], false); notice.Advance(FriendNotices.DismissFadeMs);
            notice.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Single(notice.Stack.All); Assert.True(notice.Bounds.Height < height);
            var screen = notice.Screens.Primary!; var area = screen.WorkingArea; var scale = screen.Scaling;
            var (x, y) = FriendNoticeRules.Place(area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale, notice.Bounds.Width, notice.Bounds.Height);
            Assert.Equal(new PixelPoint((int)Math.Round(x * scale), (int)Math.Round(y * scale)), notice.Position);
        }
        finally { FriendNotices.CloseAll(); anchor.Close(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task ClosingTheShellStopsLandingImmediately() => AvaloniaTestDispatcher.RunAsync(async () => {
        Platform(); var (svc, _) = FriendsDrawerTests.Service(); var bell = CoreSettings.Current.FriendNotificationsEnabled;
        var shell = new MainShellWindow { TrayHostPresent = () => false }; try {
            CoreSettings.Current.FriendNotificationsEnabled = true; shell.Show(); await svc.RefreshAsync();
            FriendsLanding.Service = () => svc; FriendsLanding.Anchor = () => shell;
            FriendsLanding.World = () => new LandingWorld(false, false, false, true, false, false, false);
            FriendsLanding.Start(); Assert.NotNull(FriendsLanding.Router); FriendNotices.CloseAll();
            FriendsLanding.Router!.OnRequestArrived(new FriendRequest("closing", "Friend", null, null, DateTimeOffset.UtcNow));
            Assert.True(FriendNotices.Current?.IsVisible == true); FriendNotices.Current!.Stack.Paused = true; shell.Close();
            Assert.False(shell.IsVisible); Assert.Null(FriendNotices.Current); Assert.Null(FriendsLanding.Router);
        }
        finally { CoreSettings.Current.FriendNotificationsEnabled = bell; FriendsLanding.Stop(); shell.Close(); }
    });
}
