using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.EmiDesk;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c27 item 3 (WPF Services/EmiDesk/DeskEquipSync.cs:62-96): the Prize Counter's Wear on a desk hat or toy
/// with the desk closed saves locally with the push owed and PUTs family <c>desk</c> at once, and the landed PUT clears the
/// owed flag; nothing waits for the desk to open.</summary>
public sealed class DeskEquipClosedWearTests
{
    private sealed class Wire : HttpMessageHandler
    {
        internal readonly List<(string Method, string Url, string Body)> Calls = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.Method.Method, request.RequestUri!.ToString(), request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct)));
            var reply = new JObject { ["ok"] = true, ["equip"] = new JObject { ["desk"] = new JObject(), ["updatedAt"] = 1 } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply.ToString()) };
        }
    }

    [Fact]
    public void ACounterWearWithTheDeskClosedSavesAndPutsAtOnce() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var keep = (s.UnifiedId, s.OfflineMode, s.EmiDeskHat, s.EmiDeskToy, s.EmiDeskEquipUpdatedMs, s.EmiDeskEquipPushOwed);
        var (oldHttp, oldUrl, oldSecrets) = (EmiDeskWindow.DeskEquipHttp, EmiDeskWindow.DeskEquipBaseUrl, CoreSecrets.RetrieveProvider);
        using var wire = new Wire();
        using var http = new HttpClient(wire);
        try
        {
            PrizeOwnership.ResetHeld();   // no snapshot yet: stored picks are kept, as WPF's KnownGrants null
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "test-token" : null;
            (s.UnifiedId, s.OfflineMode) = ("desk-owner", false);
            (s.EmiDeskHat, s.EmiDeskEquipPushOwed) = (null, false);
            EmiDeskWindow.DeskEquipHttp = () => http;
            EmiDeskWindow.DeskEquipBaseUrl = () => "http://equip.test";
            EmiDeskWindow.ResetClosedDeskEquipment();
            Assert.Null(EmiDeskService.Instance.Window);   // the desk is closed
            var hat = DeskEquipment.InSlot(DeskEquipment.HatSlot).First();

            Assert.True(EmiDeskWindow.WearDeskItemFromCounter(hat.Id));
            Assert.Equal(hat.Id, s.EmiDeskHat);
            Assert.True(s.EmiDeskEquipPushOwed);   // local first
            var put = EmiDeskWindow.ClosedDeskWearPut;
            var end = DateTime.UtcNow.AddSeconds(5);
            while (!put.IsCompleted && DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            Dispatcher.UIThread.RunJobs();
            var call = Assert.Single(wire.Calls);
            Assert.Equal("PUT", call.Method);
            Assert.Equal("http://equip.test/v2/equip", call.Url);
            var body = JObject.Parse(call.Body);
            Assert.Equal("desk", (string?)body["family"]);
            Assert.Equal(hat.Id, (string?)body["value"]!["hat"]);
            Assert.False(s.EmiDeskEquipPushOwed);   // landed: nothing waits for the desk to open
        }
        finally
        {
            EmiDeskWindow.ResetClosedDeskEquipment();
            (EmiDeskWindow.DeskEquipHttp, EmiDeskWindow.DeskEquipBaseUrl) = (oldHttp, oldUrl);
            CoreSecrets.RetrieveProvider = oldSecrets;
            (s.UnifiedId, s.OfflineMode, s.EmiDeskHat, s.EmiDeskToy, s.EmiDeskEquipUpdatedMs, s.EmiDeskEquipPushOwed) = keep;
        }
    });
}
