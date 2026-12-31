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
    // WPF PieceByPieceHostService.Wardrobe.cs:30-78, 85-108, 180-235. The counter door is in GameWindow.Pbp.cs.
    // The /v2/equip PUT is static, as WPF's: a pick sends it at once from any door (the board's wardrobe, the counter's
    // Wear with or without a board open) and it finishes after the board window closes; the owed flag stays the guard.
    private static readonly SemaphoreSlim PbpEquipWrites = new(1, 1);
    internal Task PbpEquipPending { get; private set; } = Task.CompletedTask;
    internal Task PbpStockPending { get; private set; } = Task.CompletedTask;
    /// <summary>The last chess look PUT sent from any door (tests).</summary>
    internal static Task PbpEquipPut { get; private set; } = Task.CompletedTask;
    // WPF has no board-side grants read: the page's grants come from the app's ownership (fed by the wallet read) and are
    // re-sent on every ownership change (WPF Wardrobe.cs:30-45). An identity change clears what the last account held.
    private void OnPbpIdentityChanged(object? sender, EventArgs e)
    {
        PrizeOwnership.ResetHeld();
        OnPbpGrantsChanged();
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
        var ct = CancellationToken.None;   // WPF PullStockAsync: never cancelled, posts only to an open board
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
    /// <summary>WPF OnLookPicked (Wardrobe.cs:62): an older page can change clothes without clearing a finish, board or
    /// companion it does not send (PagePick); clamp, save locally with the push owed, PUT at once.</summary>
    private void PickPbpLook(JObject message)
    {
        if (message["look"] is not JObject pick) return;
        var s = CoreSettings.Current;
        var (was, _) = PbpLookRules.Read(s.ChessLook);
        var look = PbpLookRules.PagePick(pick, was, PbpChessGrants());
        if (was == look && !string.IsNullOrEmpty(s.ChessLook)) return;
        PbpEquipPending = SaveAndPushPbpLook(look);
    }
    /// <summary>WPF SaveAndPush (Wardrobe.cs:73): local first with the push owed, then the PUT clears the flag.</summary>
    private static Task SaveAndPushPbpLook(ChessLook look)
    {
        var s = CoreSettings.Current;
        s.ChessLook = PbpLookRules.Write(look, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), owed: true);
        try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
        return PbpEquipPut = PutPbpEquip(look);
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
            var put = SaveAndPushPbpLook(look);   // WPF :93: saved and PUT whether a board is open or not
            if (board != null) board.PbpEquipPending = put;
        }
        board?.PostPbpWardrobe();
        Log.Information("PieceByPiece: wearing {Id} from the counter", itemId);
        return true;
    }
    /// <summary>WPF Wears (Wardrobe.cs:99): all six slots the board draws.</summary>
    internal static bool WearsChessSlot(ChessLook look, string slot, string id) => slot switch
    {
        "set" => look.Set == id,
        "banner" => look.Banner == id,
        "insignia" => look.Insignia == id,
        "finish" => look.Finish == id,
        "board" => look.Board == id,
        "companion" => look.Companion == id,
        _ => false,
    };
    private static HttpRequestMessage PbpEquipRequest(HttpMethod method, string url, string uid, string token, ChessLook look)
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
        var ct = CancellationToken.None;   // WPF PullEquipAsync: an adoption lands even after the board closes
        try
        {
            using var request = PbpEquipRequest(HttpMethod.Get, url, uid, token, ChessLook.Empty);
            using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            var (server, at) = PbpLookRules.FromEquip(JObject.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)));
            ChessLook? push = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (CoreAccount.UnifiedUserId != uid) return;
                var s = CoreSettings.Current;
                var (local, localAt) = PbpLookRules.Read(s.ChessLook);
                var (look, adopt, shouldPush) = PbpLookRules.Reconcile(local, localAt, server, at, PbpLookRules.IsOwed(s.ChessLook));
                if (adopt)
                {
                    s.ChessLook = PbpLookRules.Write(look, at);
                    try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
                    if (!_closing) PostPbpWardrobe();
                }
                else if (shouldPush) push = look;
            });
            if (push is {} value && CoreAccount.UnifiedUserId == uid) await (PbpEquipPut = PutPbpEquip(value)).ConfigureAwait(false);
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: equip pull kept local look: {E}", ex.Message); }
    }
    /// <summary>WPF PutEquipAsync (Wardrobe.cs:213): static and never cancelled, so a pick made just before the board
    /// closes still lands; a landed PUT clears the owed flag only while the same account still holds the same look.</summary>
    private static async Task PutPbpEquip(ChessLook look)
    {
        var sent = CoreSettings.Current.ChessLook;
        var uid = CoreAccount.UnifiedUserId;
        var token = PbpAuthToken();
        var url = PbpServerBase()?.TrimEnd('/');
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(token) || string.IsNullOrEmpty(url)) return;
        var ct = CancellationToken.None;
        try
        {
            await PbpEquipWrites.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (CoreAccount.UnifiedUserId != uid) return;
                using var request = PbpEquipRequest(HttpMethod.Put, url, uid, token, look);
                using var response = await PbpHttpClient().SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var s = CoreSettings.Current;
                    if (CoreAccount.UnifiedUserId != uid
                        || s.ChessLook != sent || !PbpLookRules.IsOwed(sent)) return;
                    var (now, at) = PbpLookRules.Read(sent);
                    if (now != look) return;
                    s.ChessLook = PbpLookRules.Write(now, at);
                    try { CoreSettings.Service?.Save(); } catch (Exception ex) { Diag.Swallowed(ex); }
                });
            }
            finally { PbpEquipWrites.Release(); }
        }
        catch (Exception ex) { Log.Debug("PieceByPiece: equip push kept local look: {E}", ex.Message); }
    }
}
