using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.PieceByPiece;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
namespace ConditioningControlPanel.Avalonia.Views.Games;
internal sealed partial class GameWindow
{
    // WPF PieceByPieceHostService.Wardrobe.cs:61-78, 154-208. The counter door is in GameWindow.Pbp.cs.
    private readonly CancellationTokenSource _pbpEquipLifetime = new();
    private readonly SemaphoreSlim _pbpEquipWrites = new(1, 1);
    internal Task PbpEquipPending { get; private set; } = Task.CompletedTask;
    internal Task PbpStockPending { get; private set; } = Task.CompletedTask;
    private CancellationTokenSource? _pbpOwnershipLifetime;
    private DateTime _pbpOwnershipDue;
    internal Task PbpOwnershipPending { get; private set; } = Task.CompletedTask;
    private void CancelPbpOwnership()
    { try { _pbpOwnershipLifetime?.Cancel(); } catch (ObjectDisposedException) { } }
    private void OnPbpIdentityChanged(object? sender, EventArgs e)
    {
        CancelPbpOwnership();
        PrizeOwnership.ResetHeld();
        OnPbpGrantsChanged();
        _pbpOwnershipDue = DateTime.MinValue;
        Dispatcher.UIThread.Post(RefreshPbpOwnership);
    }
    private void RefreshPbpOwnership()
    {
        if (_closing || !_pbpOpen || !IsReady || DateTime.UtcNow < _pbpOwnershipDue) return;
        _pbpOwnershipDue = DateTime.UtcNow.AddMinutes(10);
        PbpOwnershipPending = ReadPbpOwnership();
    }
    // WPF PrizeCounterHostService.RefreshWalletInBackground: read grants without opening a shop.
    private async Task ReadPbpOwnership()
    {
        var id = FriendsHead.Identity();
        var url = PbpServerBase()?.TrimEnd('/');
        if (id == null || id.Value.UnifiedId != CoreAccount.UnifiedUserId || string.IsNullOrEmpty(url)) return;
        CancelPbpOwnership();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_pbpEquipLifetime.Token);
        _pbpOwnershipLifetime = lifetime;
        lifetime.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = lifetime.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url + "/v2/shop/state?unified_id=" + Uri.EscapeDataString(id.Value.UnifiedId));
            request.Headers.Add(PbpNetRelay.TokenHeader, id.Value.Token);
            using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) { if (!ct.IsCancellationRequested && CoreAccount.UnifiedUserId == id.Value.UnifiedId) _pbpOwnershipDue = DateTime.UtcNow.AddSeconds(30); return; }
            var body = JObject.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _closing || CoreAccount.UnifiedUserId != id.Value.UnifiedId) return;
                _pbpOwnershipDue = DateTime.UtcNow.AddSeconds(30);
                if (body["ok"]?.Type != JTokenType.Boolean || !(bool)body["ok"]!
                    || body["prizes"] is not JObject prizes || prizes["revision"]?.Type != JTokenType.Integer
                    || prizes["grants"] is not JArray grants) return;
                PrizeOwnership.ApplySnapshot(id.Value.UnifiedId, (long)prizes["revision"]!,
                    grants.Where(g => g.Type == JTokenType.String).Values<string>().Select(g => g!).ToArray());
                _pbpOwnershipDue = DateTime.UtcNow.AddMinutes(10);
            });
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: ownership read failed: {E}", ex.Message); if (!_pbpEquipLifetime.IsCancellationRequested && CoreAccount.UnifiedUserId == id.Value.UnifiedId && ReferenceEquals(_pbpOwnershipLifetime, lifetime)) _pbpOwnershipDue = DateTime.UtcNow.AddSeconds(30); }
        finally { if (ReferenceEquals(_pbpOwnershipLifetime, lifetime)) _pbpOwnershipLifetime = null; }
    }
    private static string[] PbpChessGrants() => PbpLookRules.Catalog.Values.SelectMany(v => v)
        .Select(PbpLookRules.GrantOf).Where(PrizeOwnership.IsGranted).ToArray();
    private void OnPbpGrantsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_closing && _pbpOpen && IsReady) PostPbpWardrobe();
    });
    private void PostPbpWardrobe()
    {
        if (_closing || !_pbpOpen) return;
        var grants = PbpChessGrants();
        Post(PbpLookRules.OwnedFrame(grants));
        Post(PbpLookRules.LookFrame(PbpLookRules.Clamp(PbpLookRules.Read(CoreSettings.Current.ChessLook).Look, grants)));
    }
    // WPF PieceByPieceHostService.Wardrobe.cs:141-158: away chess rows and their return dates.
    private async Task PullPbpStock()
    {
        var uid = CoreAccount.UnifiedUserId;
        var token = PbpAuthToken();
        var url = PbpServerBase()?.TrimEnd('/');
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(token) || string.IsNullOrEmpty(url)) return;
        var ct = _pbpEquipLifetime.Token;
        try
        {
            using var request = PrizeCounterRelay.BuildRequest(PrizeCounterRelay.OpState, (uid, token), null, null, url);
            using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            var frame = PbpLookRules.StockFrame(JToken.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!ct.IsCancellationRequested && !_closing && _pbpOpen && CoreAccount.UnifiedUserId == uid)
                    Post(frame);
            });
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: stock pull failed: {E}", ex.Message); }
    }
    private void PickPbpLook(JObject message)
    {
        var s = CoreSettings.Current;
        var look = PbpLookRules.Clamp(PbpLookRules.Normal(message["look"]), PbpChessGrants());
        if (PbpLookRules.Read(s.ChessLook).Look == look && !string.IsNullOrEmpty(s.ChessLook)) return;
        s.ChessLook = PbpLookRules.Write(look, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), owed: true);
        try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
        PbpEquipPending = PutPbpEquip(look);
    }
    /// <summary>WPF PieceByPieceHostService.Wardrobe.cs:85: wear an owned chess item from the counter.</summary>
    internal static bool WearChessItemFromCounter(string itemId)
    {
        if (PbpLookRules.SlotOf(itemId) is not string slot) return false;
        var s = CoreSettings.Current;
        var grants = PbpChessGrants();
        var (was, _) = PbpLookRules.Read(s.ChessLook);
        var look = PbpLookRules.Clamp(PbpLookRules.With(was, itemId), grants);
        if (!WearsChessSlot(look, slot, itemId)) return false;
        GameWindow? board;
        lock (Open) board = Open.FirstOrDefault(w => w.Spec.Id == PbpId && w._pbpOpen && !w._closing);
        if (!was.Equals(look) || string.IsNullOrEmpty(s.ChessLook))
        {
            s.ChessLook = PbpLookRules.Write(look, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), owed: true);
            try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
            if (board != null) board.PbpEquipPending = board.PutPbpEquip(look);
        }
        board?.PostPbpWardrobe();
        Log.Information("PieceByPiece: wearing {Id} from the counter", itemId);
        return true;
    }
    private static bool WearsChessSlot(ChessLook look, string slot, string id) => slot switch
    {
        "set" => look.Set == id,
        "banner" => look.Banner == id,
        "insignia" => look.Insignia == id,
        _ => false,
    };
    private HttpRequestMessage PbpEquipRequest(HttpMethod method, string url, string uid, string token, ChessLook look)
    {
        var request = new HttpRequestMessage(method, url + "/v2/equip" +
            (method == HttpMethod.Get ? "?unified_id=" + Uri.EscapeDataString(uid) : ""));
        request.Headers.Add(PbpNetRelay.TokenHeader, token);
        request.Headers.Add(PbpNetRelay.VersionHeader, CoreReleaseContent.AppVersion);
        if (method == HttpMethod.Put)
            request.Content = new StringContent(PbpLookRules.EquipBody(uid, look).ToString(Formatting.None), Encoding.UTF8, "application/json");
        return request;
    }
    private async Task PullPbpEquip()
    {
        var uid = CoreAccount.UnifiedUserId;
        var token = PbpAuthToken();
        var url = PbpServerBase()?.TrimEnd('/');
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(token) || string.IsNullOrEmpty(url)) return;
        var ct = _pbpEquipLifetime.Token;
        try
        {
            using var request = PbpEquipRequest(HttpMethod.Get, url, uid, token, ChessLook.Empty);
            using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            var (server, at) = PbpLookRules.FromEquip(JObject.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
            ChessLook? push = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _closing || CoreAccount.UnifiedUserId != uid) return;
                var s = CoreSettings.Current;
                var (local, localAt) = PbpLookRules.Read(s.ChessLook);
                var (look, adopt, shouldPush) = PbpLookRules.Reconcile(local, localAt, server, at, PbpLookRules.IsOwed(s.ChessLook));
                if (adopt)
                {
                    s.ChessLook = PbpLookRules.Write(look, at);
                    try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
                    PostPbpWardrobe();
                }
                else if (shouldPush) push = look;
            });
            if (push is {} value && CoreAccount.UnifiedUserId == uid) await PutPbpEquip(value).ConfigureAwait(false);
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: equip pull kept local look: {E}", ex.Message); }
    }
    private async Task PutPbpEquip(ChessLook look)
    {
        var sent = CoreSettings.Current.ChessLook;
        var uid = CoreAccount.UnifiedUserId;
        var token = PbpAuthToken();
        var url = PbpServerBase()?.TrimEnd('/');
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(token) || string.IsNullOrEmpty(url)) return;
        var ct = _pbpEquipLifetime.Token;
        try
        {
            await _pbpEquipWrites.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (CoreAccount.UnifiedUserId != uid) return;
                using var request = PbpEquipRequest(HttpMethod.Put, url, uid, token, look);
                using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var s = CoreSettings.Current;
                    if (ct.IsCancellationRequested || _closing || CoreAccount.UnifiedUserId != uid
                        || s.ChessLook != sent || !PbpLookRules.IsOwed(sent)) return;
                    var (now, at) = PbpLookRules.Read(sent);
                    if (now != look) return;
                    s.ChessLook = PbpLookRules.Write(now, at);
                    try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
                });
            }
            finally { _pbpEquipWrites.Release(); }
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: equip push kept local look: {E}", ex.Message); }
    }
}
