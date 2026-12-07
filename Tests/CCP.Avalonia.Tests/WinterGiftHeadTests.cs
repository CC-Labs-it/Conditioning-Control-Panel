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
public sealed class WinterGiftHeadTests
{
    private const string OpenStatus = "{\"ok\":true,\"on\":true,\"open\":true,\"claimed\":false,\"amount\":25,\"day\":\"2026-12-20\",\"to\":\"2026-12-31\",\"nextInMs\":3600000}";
    private const string Receipt = "{\"ok\":true,\"receipt\":{\"sp\":125,\"credited\":25}}";

    private sealed class Fake : HttpMessageHandler
    {
        public readonly Queue<string> Claims = new();
        public string Status = OpenStatus;
        public int ClaimCalls;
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
            else json = Status;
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
