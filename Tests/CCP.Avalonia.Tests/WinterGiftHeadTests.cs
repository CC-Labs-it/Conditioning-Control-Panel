using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF WinterGiftService / WinterGiftButton on this head. The wire is a fake handler: no network.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class WinterGiftHeadTests
{
    private const string OpenStatus = "{\"ok\":true,\"on\":true,\"open\":true,\"claimed\":false,\"amount\":25,\"day\":\"2026-12-20\",\"to\":\"2026-12-31\",\"nextInMs\":3600000}";
    private const string Receipt = "{\"ok\":true,\"receipt\":{\"sp\":125,\"credited\":25}}";

    private sealed class Fake : HttpMessageHandler
    {
        public readonly Queue<string> Claims = new();
        public string Status = OpenStatus;
        public int ClaimCalls, StatusCalls, SeenCalls;
        public TaskCompletionSource? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string json;
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim"))
            {
                Interlocked.Increment(ref ClaimCalls);
                if (Gate != null) await Gate.Task;
                json = Claims.Count > 0 ? Claims.Dequeue() : Receipt;
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("/seen")) { Interlocked.Increment(ref SeenCalls); json = "{\"ok\":true}"; }
            else { Interlocked.Increment(ref StatusCalls); json = Status; }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly Func<DateTime> _clock = WinterSeason.Clock;
        private readonly Func<bool>? _ambient = WinterSeason.AllowAmbientLoopsProvider;
        private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
        private readonly Func<string, string?>? _secrets = CoreSecrets.RetrieveProvider;
        private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-winter-gift-" + Guid.NewGuid().ToString("N"));
        private readonly SettingsService _settings;
        public readonly Fake Http = new();
        public readonly List<SparklePointAward> Awards = new();

        public Scope()
        {
            if (Application.Current is null)
                Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            System.IO.Directory.CreateDirectory(_dir);
            _settings = new SettingsService(System.IO.Path.Combine(_dir, "settings.json"));
            CoreSettings.ServiceProvider = () => _settings;
            CoreSecrets.RetrieveProvider = key => key == CoreSecrets.AuthToken ? "test-token" : null;
            var s = CoreSettings.Current;
            (s.OfflineMode, s.UnifiedId, s.WinterLook, s.SkillPoints) = (false, "u_me", true, 100);
            WinterSeason.Clock = () => new DateTime(2026, 12, 20, 12, 0, 0);
            WinterSeason.AllowAmbientLoopsProvider = () => true;
            WinterSeason.SetServer(true, null, null);
            WinterGiftHead.Reset();
            WinterGiftHead.UseApi(new WinterGiftApi(new HttpClient(Http), () => ("u_me", "test-token"), "https://gift.test"));
            SparklePointRewards.Awarded += OnAward;
        }

        private void OnAward(object? sender, SparklePointAward a) => Awards.Add(a);

        public void Dispose()
        {
            SparklePointRewards.Awarded -= OnAward;
            WinterGiftHead.Reset();
            WinterGiftHead.UtcNow = () => DateTime.UtcNow;
            // Signed out wire: a later season change in another test never reaches the network.
            WinterGiftHead.UseApi(new WinterGiftApi(identity: () => null));
            WinterSeason.Clock = _clock;
            WinterSeason.AllowAmbientLoopsProvider = _ambient;
            WinterSeason.SetServer(true, null, null);
            CoreSecrets.RetrieveProvider = _secrets;
            _settings.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = _provider;
            try { System.IO.Directory.Delete(_dir, true); } catch { }
        }
    }

    /// <summary>WPF WinterGiftButton.cs:186-192: each of the wiggle's keyframe segments runs its own SineEase
    /// EaseInOut, so every cue is reached on time and the curve inside a segment is the segment's sine, not one
    /// SineEaseInOut stretched over all 640 ms.</summary>
    [Fact]
    public void TheWiggleEasesEachKeyframeSegmentAsWpf()
    {
        var anim = WinterGiftButton.BuildWiggle();
        Assert.Equal(TimeSpan.FromMilliseconds(640), anim.Duration);
        Assert.Equal(WinterGiftButton.WiggleCues, System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(anim.Children, k => k.Cue.CueValue)));
        var ease = Assert.IsType<WinterGiftButton.SegmentSineEase>(anim.Easing);
        static double WpfSineInOut(double p) => 0.5 - Math.Cos(Math.PI * p) / 2;
        var cues = WinterGiftButton.WiggleCues;
        for (var i = 1; i < cues.Length; i++)
        {
            double a = cues[i - 1], b = cues[i];
            Assert.Equal(a, ease.Ease(a), 9);
            Assert.Equal(b, ease.Ease(b), 9);
            foreach (var p in new[] { 0.1, 0.25, 0.5, 0.8 })
                Assert.Equal(a + (b - a) * WpfSineInOut(p), ease.Ease(a + (b - a) * p), 9);
        }
        // The old curve: one SineEaseInOut over the whole run moves the first segment's quarter point elsewhere.
        var t = 0.12 + 0.14 * 0.25;
        Assert.NotEqual(new global::Avalonia.Animation.Easings.SineEaseInOut().Ease(t), ease.Ease(t), 3);
    }

    [Fact]
    public Task BuildWiggleRunsOnAvaloniaWithoutMissingAnimatorException() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var target = new global::Avalonia.Controls.Border { RenderTransform = new global::Avalonia.Media.RotateTransform() };
        using var cts = new System.Threading.CancellationTokenSource();
        global::Avalonia.Threading.DispatcherTimer.RunOnce(cts.Cancel, TimeSpan.FromMilliseconds(20));
        await WinterGiftButton.BuildWiggle().RunAsync(target, cts.Token);
    });

    [Fact]
    public Task BusyRetryAndReplayedReceiptCreditTheWalletOnce() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        scope.Http.Claims.Enqueue("{\"ok\":false,\"reason\":\"busy\"}");
        await WinterGiftHead.RefreshAsync();
        Assert.True(WinterGiftHead.Visible);

        await WinterGiftHead.ClaimAsync();
        Assert.Equal(2, scope.Http.ClaimCalls);   // the busy lock was retried once by the Core wire
        Assert.Equal(125, CoreSettings.Current.SkillPoints);
        Assert.Single(scope.Awards);
        Assert.True(WinterGiftHead.Status is { Open: false, Claimed: true });

        // Opened today: a second click sends nothing.
        await WinterGiftHead.ClaimAsync();
        Assert.Equal(2, scope.Http.ClaimCalls);

        // A stale status reopens the present and the server replays the same receipt: the wallet does not move.
        await WinterGiftHead.RefreshAsync();
        await WinterGiftHead.ClaimAsync();
        Assert.Equal(3, scope.Http.ClaimCalls);
        Assert.Equal(125, CoreSettings.Current.SkillPoints);
        Assert.Single(scope.Awards);
    });

    [Fact]
    public Task DoubleClickWhileClaimingSendsOneClaim() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        await WinterGiftHead.RefreshAsync();
        scope.Http.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = WinterGiftHead.ClaimAsync();
        Assert.True(WinterGiftHead.Claiming);
        var second = WinterGiftHead.ClaimAsync();
        scope.Http.Gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(1, scope.Http.ClaimCalls);
        Assert.Equal(125, CoreSettings.Current.SkillPoints);
        Assert.Single(scope.Awards);
    });

    [Fact]
    public Task OtherAccountOrSignOutGetsNoCredit() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        await WinterGiftHead.RefreshAsync();
        CoreSettings.Current.UnifiedId = "u_other";   // switched account while the claim was out
        await WinterGiftHead.ClaimAsync();
        Assert.Equal(100, CoreSettings.Current.SkillPoints);
        Assert.Empty(scope.Awards);

        scope.Http.Status = "{\"ok\":false,\"reason\":\"signin\"}";
        WinterGiftHead.Reset();
        await WinterGiftHead.RefreshAsync();
        Assert.False(WinterGiftHead.Visible);
    });

    [Fact]
    public Task ARefreshLandingAfterStopMakesNoPollTimer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var timer = typeof(WinterGiftHead).GetField("_timer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        WinterGiftHead.Stop();   // app exit while a refresh is still out
        await WinterGiftHead.RefreshAsync();
        Assert.Null(timer.GetValue(null));
    });

    // ---------------------------------------------------------------- Year One (WPF WinterGiftService :44, :85-88, :174-226)

    private const string Owed = "{\"sparkles\":1000,\"prime_until\":\"2027-01-05T10:30:00.000Z\",\"set\":true,\"set_by\":\"2027-01-14T23:59:59.999Z\",\"card\":\"owed\"}";

    private static void WaitSeen(Scope scope, int n) =>
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref scope.Http.SeenCalls) == n, 5000), $"seen calls {scope.Http.SeenCalls}, wanted {n}");

    [Fact]
    public Task YearOneFromTheClaimIsOwedUntilShownThenStampedAndNeverOwedAgain() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var granted = PrizeOwnership.IsGranted;
        PrizeOwnership.IsGranted = _ => true;   // the set's grants are here: no wallet read
        try
        {
            await WinterGiftHead.RefreshAsync();
            scope.Http.Claims.Enqueue("{\"ok\":true,\"receipt\":{\"sp\":1125,\"credited\":1025},\"year_one\":" + Owed + "}");
            await WinterGiftHead.ClaimAsync();
            Assert.True(WinterGiftHead.YearOne is { Sparkles: 1000, Set: true });
            Assert.True(WinterGiftHead.YearOneCardOwed);
            Assert.Equal(0, scope.Http.SeenCalls);

            WinterGiftHead.YearOneShown();
            Assert.False(WinterGiftHead.YearOneCardOwed);
            Assert.Equal("u_me:set", CoreSettings.Current.InboxStamps[YearOneRules.StampKey]);
            WaitSeen(scope, 1);

            // A status that still says owed (the seen call was lost): not owed on this PC, the server is told again.
            scope.Http.Status = OpenStatus.Replace("\"open\":true", "\"open\":false").Replace("}", ",\"year_one\":" + Owed + "}");
            await WinterGiftHead.RefreshAsync();
            Assert.False(WinterGiftHead.YearOneCardOwed);
            WaitSeen(scope, 2);
        }
        finally { PrizeOwnership.IsGranted = granted; }
    });

    [Fact]
    public Task AnOrdinaryClaimOrAnotherAccountsReplyHoldsNoYearOne() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        await WinterGiftHead.RefreshAsync();
        scope.Http.Claims.Enqueue("{\"ok\":true,\"receipt\":{\"sp\":1125,\"credited\":1025},\"year_one\":" + Owed + "}");
        CoreSettings.Current.UnifiedId = "u_other";   // switched account while the claim was out
        await WinterGiftHead.ClaimAsync();
        Assert.Null(WinterGiftHead.YearOne);
        Assert.False(WinterGiftHead.YearOneCardOwed);

        // Nothing held: the shown hook stamps nothing and tells the server nothing.
        WinterGiftHead.YearOneShown();
        Assert.False(CoreSettings.Current.InboxStamps.ContainsKey(YearOneRules.StampKey));
        await Task.Delay(100);
        Assert.Equal(0, scope.Http.SeenCalls);
    });

    [Fact]
    public Task TheServerIsAskedInTheYearOneWindowWithTheLookOff() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        CoreSettings.Current.WinterLook = false;
        WinterGiftHead.UtcNow = () => new DateTime(2026, 12, 21, 23, 0, 0, DateTimeKind.Utc);
        await WinterGiftHead.RefreshAsync();
        Assert.Equal(0, scope.Http.StatusCalls);

        WinterGiftHead.UtcNow = () => new DateTime(2027, 1, 20, 12, 0, 0, DateTimeKind.Utc);
        await WinterGiftHead.RefreshAsync();
        Assert.Equal(1, scope.Http.StatusCalls);
        Assert.False(WinterGiftHead.Visible);   // the present still needs the look

        WinterGiftHead.UtcNow = () => new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        await WinterGiftHead.RefreshAsync();
        Assert.Equal(1, scope.Http.StatusCalls);
    });

    [Fact]
    public Task PresentMountsInSlotShowsStateAndPanicStopsWiggle() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        Assert.False(WinterGiftButton.Mount(new Window { Content = new StackPanel() }));
        var slot = new StackPanel { Name = WinterGiftButton.SlotName };
        var host = new Window { Content = new Border { Child = slot } };
        host.Show();
        try
        {
            Assert.True(WinterGiftButton.Mount(host));
            Assert.True(WinterGiftButton.Mount(host));
            var button = Assert.IsType<WinterGiftButton>(Assert.Single(slot.Children));
            // Mount started the head (a shell from another test may have started it first, so ask once more).
            await WinterGiftHead.RefreshAsync();
            for (var i = 0; i < 200 && WinterGiftHead.Status == null; i++) await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
            Assert.True(button.IsVisible && button.IsEnabled);
            Assert.Contains("25", ToolTip.GetTip(button) as string);
            Assert.True(button.WiggleArmed);

            // Stand-down (engine or session running): the gate change stops the wiggle, and it comes back after.
            WinterSeason.AllowAmbientLoopsProvider = () => false;
            WinterSeason.RaiseChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.False(button.WiggleArmed);
            WinterSeason.AllowAmbientLoopsProvider = () => true;
            WinterSeason.RaiseChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.True(button.WiggleArmed);

            // Panic stops it, and the engine-stop change that follows a panic does not restart it.
            WinterSeason.RaisePanic();
            Assert.False(button.WiggleArmed);
            WinterSeason.RaiseChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.False(button.WiggleArmed);

            await WinterGiftHead.ClaimAsync();
            Assert.False(button.IsEnabled);   // opened today
            Assert.False(button.WiggleArmed);
        }
        finally { host.Close(); }
    });
}
