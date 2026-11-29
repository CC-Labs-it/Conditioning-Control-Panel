using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Vault;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // WPF GoonHostService.cs:828-830 and FunnelPageMessage.cs:64-77:
    // the recap end card counts funnel events and opens only catalog plan checkouts,
    // never after exit starts or once the window is closing.
    [Fact]
    public void GoonFunnel_CountsAndOpensCatalogCheckoutOnlyWhileOpen() => Run((shell, _) =>
    {
        FunnelPageMessage.ResetForTests();
        var opened = new List<string>();
        var sent = new List<string>();
        var now = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        var offline = CoreSettings.Current.OfflineMode;
        try
        {
            CoreSettings.Current.OfflineMode = false;
            FunnelPageMessage.BaseUrlOverride = "http://127.0.0.1:9";
            FunnelPageMessage.SendOverride = (_, body) =>
            {
                lock (sent) sent.Add(body);
                return Task.CompletedTask;
            };
            FunnelPageMessage.OpenCheckout = url => { opened.Add(url); return true; };
            FunnelPageMessage.UtcNow = () => now;
            FunnelPageMessage.RefreshAccount = () => Task.CompletedTask;

            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.Web.OnNavigationCompleted(w.PageUrl);
            w.Web.OnWebMessage("{\"type\":\"ready\"}");

            const string gateShown = "{\"type\":\"funnel\",\"event\":\"gate_shown\",\"a\":\"goon_host\",\"b\":\"basic\"}";
            const string basicCta = "{\"type\":\"funnel\",\"event\":\"cta_clicked\",\"a\":\"goon_host\",\"b\":\"patreon\",\"plan\":\"basic\",\"url\":\"https://untrusted.invalid/\"}";
            const string primeWebCta = "{\"type\":\"funnel\",\"event\":\"cta_clicked\",\"a\":\"goon_host\",\"b\":\"web\",\"plan\":\"prime\"}";

            w.Web.OnWebMessage(gateShown);
            Assert.Empty(opened);

            w.Web.OnWebMessage(basicCta);
            Assert.Equal(new[] { PlanCatalog.Current.Basic.PatreonUrl }, opened);

            w.Web.OnWebMessage(basicCta); // throttled within 3s, still counted
            Assert.Single(opened);

            now = now.AddSeconds(4);
            w.Web.OnWebMessage(primeWebCta);
            Assert.Equal(
                new[] { PlanCatalog.Current.Basic.PatreonUrl, PlanCatalog.WebUrlFor(PlanCatalog.Current.Prime, "panel") },
                opened);

            now = now.AddSeconds(4);
            w.Web.OnWebMessage("{\"type\":\"exit\"}");
            w.Web.OnWebMessage(basicCta); // exiting: counted, no checkout open
            Assert.Equal(2, opened.Count);

            now = now.AddSeconds(4);
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
            w.HandleMessage(basicCta); // closed by panic: counted, no checkout open
            Assert.Equal(2, opened.Count);

            Assert.True(SpinWait.SpinUntil(() => { lock (sent) return sent.Count == 6; }, TimeSpan.FromSeconds(5)));
            lock (sent)
            {
                Assert.Equal(1, sent.Count(b => b == "gate_shown|panel|goon_host|basic"));
                Assert.Equal(4, sent.Count(b => b == "cta_clicked|panel|goon_host|patreon"));
                Assert.Equal(1, sent.Count(b => b == "cta_clicked|panel|goon_host|web"));
            }
        }
        finally
        {
            CoreSettings.Current.OfflineMode = offline;
            FunnelPageMessage.ResetForTests();
        }
    });

    [Fact]
    public void GoonFunnel_ClosedWindowCountsWithoutOpeningCheckout() => Run((_, _) =>
    {
        FunnelPageMessage.ResetForTests();
        var opened = new List<string>();
        var sent = new List<string>();
        var now = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        var offline = CoreSettings.Current.OfflineMode;
        try
        {
            CoreSettings.Current.OfflineMode = false;
            FunnelPageMessage.BaseUrlOverride = "http://127.0.0.1:9";
            FunnelPageMessage.SendOverride = (_, body) =>
            {
                lock (sent) sent.Add(body);
                return Task.CompletedTask;
            };
            FunnelPageMessage.OpenCheckout = url => { opened.Add(url); return true; };
            FunnelPageMessage.UtcNow = () => now;
            FunnelPageMessage.RefreshAccount = () => Task.CompletedTask;

            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server());
            w.Show();
            w.Close();

            w.HandleMessage("{\"type\":\"funnel\",\"event\":\"cta_clicked\",\"a\":\"goon_host\",\"b\":\"substar\",\"plan\":\"basic\"}");
            Assert.Empty(opened);
            Assert.True(SpinWait.SpinUntil(() => { lock (sent) return sent.Count == 1; }, TimeSpan.FromSeconds(5)));
            lock (sent) Assert.Equal("cta_clicked|panel|goon_host|substar", Assert.Single(sent));
        }
        finally
        {
            CoreSettings.Current.OfflineMode = offline;
            FunnelPageMessage.ResetForTests();
        }
    });
}
