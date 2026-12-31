using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// "Jump to me" as WPF 7.4.5 does it (MainWindow.Leaderboard.cs:108-712): a centred glide and a flare on your row when
/// it is on the loaded board; off it, a glide to the end, an 18 px rubber band, the you-bar flare and the
/// "outside the top 200" status line. Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class LeaderboardJumpToMeTests
{
    private sealed class BoardWire : HttpMessageHandler
    {
        public string Response = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Response) });
    }

    private sealed class Time : TimeProvider
    {
        private long _ticks;
        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(double seconds) { _ticks += TimeSpan.FromSeconds(seconds).Ticks; BeatLoop.StepAll(); Dispatcher.UIThread.RunJobs(); }
    }

    private static string Board(int count, int? yourRank, int? yourTotal) => JsonConvert.SerializeObject(new
    {
        entries = Enumerable.Range(1, count).Select(i => new
        {
            unified_id = "jm" + i, display_name = "Subject " + i, total_xp_earned = 100_000 - i * 10,
        }),
        total_users = 900,
        your_rank = yourRank,
        your_total = yourTotal,
    });

    [Fact]
    public void The_curves_follow_the_WPF_keyframes()
    {
        Assert.Equal((0d, 0d), LeaderboardTabView.PulseAt(0, 34));
        var (blur, opacity) = LeaderboardTabView.PulseAt(.13, 34);
        Assert.Equal(34, blur, 3); Assert.Equal(.95, opacity, 3);
        (blur, opacity) = LeaderboardTabView.PulseAt(.34, 34);
        Assert.Equal(34 * .3, blur, 3); Assert.Equal(.40, opacity, 3);
        (blur, opacity) = LeaderboardTabView.PulseAt(.52, 34);
        Assert.Equal(34, blur, 3); Assert.Equal(.95, opacity, 3);
        Assert.Equal((0d, 0d), LeaderboardTabView.PulseAt(.98, 34));
        Assert.Equal(1.22, LeaderboardTabView.PopAt(.13, .22), 3);
        Assert.Equal(1, LeaderboardTabView.PopAt(.52, .22), 3);
        Assert.Equal(1, LeaderboardTabView.PopAt(.2, 0), 3);
        Assert.Equal(0, LeaderboardTabView.BounceY(0), 3);
        Assert.Equal(-LeaderboardTabView.BounceOvershootPx, LeaderboardTabView.BounceY(.11), 3);
        Assert.Equal(0, LeaderboardTabView.BounceY(.62), 3);
        // the elastic settle overshoots back past rest before it lands
        Assert.Contains(Enumerable.Range(12, 49).Select(i => LeaderboardTabView.BounceY(i / 100.0)), y => y > 0.5);
    }

    [Fact]
    public Task On_the_board_the_row_glides_to_the_centre_and_flares() => Run(async (tab, window, time) =>
    {
        CoreAccount.UnifiedUserId = "jm40";
        await Load(tab, window, Board(60, 40, 900));
        var list = tab.FindControl<ListBox>("LstLeaderboard")!;
        var sv = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.Equal(0, sv.Offset.Y);
        tab.JumpToMe();
        Assert.Equal("centred", tab.LastJumpOutcome);
        var me = tab.RankedPage!.Entries!.Single(r => r.UnifiedId == "jm40");
        Assert.Same(me, list.SelectedItem);
        Assert.Equal(0, sv.Offset.Y, 1);           // the glide starts where the user was
        time.Advance(.26);
        Assert.InRange(sv.Offset.Y, 1, 10_000);      // mid-glide
        time.Advance(.30);                            // lands at .52 s
        window.UpdateLayout();
        var row = (ListBoxItem)list.ContainerFromItem(me)!;
        var top = row.TranslatePoint(new Point(0, 0), sv)!.Value.Y;
        Assert.InRange(top + row.Bounds.Height / 2 - sv.Viewport.Height / 2, -2, 2);   // centred
        var card = row.GetVisualDescendants().OfType<Border>().First(b => b.Name == "LbRowCard");
        time.Advance(.13);
        Assert.Equal(1, card.BoxShadow.Count); var shadow = card.BoxShadow[0];
        Assert.Equal(34, shadow.Blur, 1);
        Assert.True(shadow.Color.A > 200);
        Assert.IsType<ScaleTransform>(row.RenderTransform);
        Assert.Null(card.Effect);                     // never an Effect on a row
        Save(window, "leaderboard-jump-to-me-row.png");
        time.Advance(1);
        Assert.Equal(0, card.BoxShadow.Count);
        Assert.Null(row.RenderTransform as ScaleTransform);
    });

    [Fact]
    public Task Off_the_board_it_bounces_at_the_end_flares_the_you_bar_and_says_where_you_are() => Run(async (tab, window, time) =>
    {
        CoreAccount.UnifiedUserId = "far-away";
        await Load(tab, window, Board(60, 350, 900));
        var sv = tab.FindControl<ListBox>("LstLeaderboard")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        tab.JumpToMe();
        Assert.Equal("bounced", tab.LastJumpOutcome);
        var status = tab.FindControl<TextBlock>("TxtLeaderboardStatus")!;
        Assert.Equal(Loc.GetF("label_rank_outside_board_3", 350, 900, 200), status.Text);
        Assert.Contains("outside the top 200", status.Text);
        time.Advance(.5);                             // the glide to the end lands
        var max = sv.Extent.Height - sv.Viewport.Height;
        Assert.Equal(max, sv.Offset.Y, 1);
        var content = (Control)sv.Content!;
        time.Advance(.11);
        Assert.Equal(-LeaderboardTabView.BounceOvershootPx, ((TranslateTransform)content.RenderTransform!).Y, 1);
        Assert.True(sv.ClipToBounds);
        time.Advance(.52);                            // the bounce lands, the you-bar flare starts
        Assert.IsNotType<TranslateTransform>(content.RenderTransform);
        var bar = tab.FindControl<Border>("YouBar")!;
        var rank = tab.FindControl<TextBlock>("TxtYouRankNumber")!;
        time.Advance(.13);
        Assert.Equal(1, bar.BoxShadow.Count); Assert.Equal(30, bar.BoxShadow[0].Blur, 1);
        Assert.Equal(1.22, ((ScaleTransform)rank.RenderTransform!).ScaleX, 2);
        // WPF MainWindow.Leaderboard.cs:500-518 glows the rank 20 with a DropShadowEffect; here that glow is baked once
        // at radius 20 onto the glyph's sibling layer and the beat moves its opacity (P82: no live Effect under a loop).
        var rankGlow = tab.FindControl<Image>("TxtYouRankNumberGlow")!;
        Assert.Null(rank.Effect);
        Assert.NotNull(rankGlow.Source);
        Assert.Equal(-20, rankGlow.Margin.Left, 1);
        Assert.Equal(.95, rankGlow.Opacity, 2);
        Assert.Equal(1.22, ((ScaleTransform)rankGlow.RenderTransform!).ScaleX, 2);
        Save(window, "leaderboard-jump-to-me-outside.png");
        time.Advance(1);
        Assert.Equal(0, bar.BoxShadow.Count);
        Assert.Null(rank.Effect);
        Assert.Null(rankGlow.Source);
        Assert.Equal(0, rankGlow.Opacity);
    });

    [Fact]
    public Task With_no_server_rank_it_says_so_and_does_not_bounce() => Run(async (tab, window, time) =>
    {
        CoreAccount.UnifiedUserId = "far-away";
        await Load(tab, window, Board(60, null, null));
        tab.JumpToMe();
        Assert.Equal("status", tab.LastJumpOutcome);
        Assert.Equal(Loc.Get("label_your_rank_unavailable"), tab.FindControl<TextBlock>("TxtLeaderboardStatus")!.Text);
    });

    [Fact]
    public Task Motion_Off_lands_at_once_and_flares_nothing() => Run(async (tab, window, time) =>
    {
        CoreAccount.UnifiedUserId = "jm40";
        await Load(tab, window, Board(60, 40, 900));
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var list = tab.FindControl<ListBox>("LstLeaderboard")!;
        var sv = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        tab.JumpToMe();
        Assert.True(sv.Offset.Y > 0);
        var row = (ListBoxItem)list.ContainerFromItem(tab.RankedPage!.Entries!.Single(r => r.UnifiedId == "jm40"))!;
        time.Advance(.13);
        Assert.Equal(0, row.GetVisualDescendants().OfType<Border>().First(b => b.Name == "LbRowCard").BoxShadow.Count);
    });

    /// <summary>Desk run 1210 item 6 (lane zdesk1): WPF LeaderboardTabView.xaml.cs:185-242 walks the roster three
    /// measured rows a notch; a held modifier leaves the notch to the list's own viewer (48 DIP, WPF's step).</summary>
    [Fact]
    public Task The_wheel_walks_the_roster_three_rows_a_notch() => Run(async (tab, window, _) =>
    {
        await Load(tab, window, Board(60, null, null));
        var list = tab.FindControl<ListBox>("LstLeaderboard")!;
        var sv = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var row = list.ContainerFromIndex(4)!;
        double pitch = tab.RosterRowPitch();
        Assert.True(pitch > 12 && pitch != 52, $"pitch {pitch}");
        Assert.Equal(Enumerable.Range(0, 12).Select(i => list.ContainerFromIndex(i)?.Bounds.Height ?? 0).Max(), pitch, 6);
        PointerWheelEventArgs Wheel(double dy, KeyModifiers mods = KeyModifiers.None) =>
            new(row, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), window, default, 0, default, mods, new Vector(0, dy));

        var notch = Wheel(-1);
        row.RaiseEvent(notch);
        Assert.True(notch.Handled);
        Assert.Equal(3 * pitch, sv.Offset.Y, 3);
        row.RaiseEvent(Wheel(1));
        Assert.Equal(0, sv.Offset.Y, 3);

        row.RaiseEvent(Wheel(-1, KeyModifiers.Control));
        Assert.Equal(ConditioningControlPanel.Avalonia.Controls.WpfWheelStep.WpfStep, sv.Offset.Y, 3);
    });

    private static async Task Load(LeaderboardTabView tab, Window window, string board)
    {
        var wire = new BoardWire { Response = board };
        LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
        await tab.RefreshLeaderboardAsync();
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static Task Run(Func<LeaderboardTabView, Window, Time, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("fonts:Inter#Inter"), FontStyle.Normal, FontWeight.Bold), out _))
            FontManager.Current.AddFontCollection(new global::Avalonia.Fonts.Inter.InterFontCollection());
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.PerformanceMode, settings.OfflineMode, LeaderboardTabView.NewClient, BeatLoop.Time, CoreAccount.UnifiedUserId);
        var path = Path.Combine(CorePaths.UserData, "leaderboard_ranks.json");
        var saved = File.Exists(path) ? File.ReadAllText(path) : null;
        Window? window = null;
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            settings.PerformanceMode = settings.OfflineMode = false;
            var time = new Time();
            BeatLoop.Time = time;
            var tab = new LeaderboardTabView();
            window = new Window { Content = tab, Width = 1200, Height = 850 };
            window.Show(); window.Activate(); Dispatcher.UIThread.RunJobs();
            await body(tab, window, time);
        }
        finally
        {
            window?.Close();
            (settings.MotionLevel, settings.PerformanceMode, settings.OfflineMode, LeaderboardTabView.NewClient, BeatLoop.Time, CoreAccount.UnifiedUserId) = old;
            if (saved == null) File.Delete(path); else File.WriteAllText(path, saved);
            LeaderboardRankSnapshotService.ResetForTests();
        }
    });
}
