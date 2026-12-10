using System;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Companion;
namespace ConditioningControlPanel.Avalonia.Platform;
/// <summary>The app half of Core <see cref="Avatar3dLookSync"/>: her look record follows the account through
/// <c>/v2/equip</c> family <c>avatar3d</c> (dark until the server's <c>SHOP_AV3D</c> is on; until then every call answers
/// <c>unavailable</c> and the local look stays). The same sandbox rule as <see cref="RainLookSyncHead"/>: with
/// CCP_USERDATA_DIR set only a loopback CCP_BACKROOM_BASE_URL is called, with none nothing syncs.</summary>
internal static class Avatar3dLookSyncHead
{
    private static string? _pulledFor;
    private static Avatar3dLookSync? _client;
    private static bool _built;

    /// <summary>Null in a sandbox without a loopback proxy. Tests set it (and restore it).</summary>
    internal static Avatar3dLookSync? Client
    {
        get
        {
            if (!_built)
            {
                _built = true;
                var url = FriendsHead.BaseUrl(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                    Environment.GetEnvironmentVariable(V2PurchaseHead.EnvVar));
                _client = url == null ? null : new Avatar3dLookSync(null, Hooks(url));
            }
            return _client;
        }
        set { _built = true; _client = value; }
    }

    /// <summary>An adopted look reaches an open dressing room (<see cref="Views.Games.DressingRoomHost.Refresh"/>, on the
    /// UI thread; tests replace it). Null = no room listens.</summary>
    internal static Action? Adopted { get; set; } = () => global::Avalonia.Threading.Dispatcher.UIThread.Post(Views.Games.DressingRoomHost.Refresh);

    /// <summary>Test cleanup: the next pull is a first pull again.</summary>
    internal static void ForgetPulled() => _pulledFor = null;

    internal static Avatar3dLookSync.Hooks Hooks(string baseUrl) => new()
    {
        Identity = BackRoomApi.AppIdentity,
        Local = () => (CoreSettings.Current.Avatar3dLook, CoreSettings.Current.Avatar3dLookPushOwed, CoreSettings.Current.Avatar3dLookAgreedUtc),
        Agreed = (look, at) =>
        {
            var s = CoreSettings.Current;
            if (string.Equals(Avatar3dLookSync.Canon(s.Avatar3dLook), Avatar3dLookSync.Canon(look), StringComparison.Ordinal))
                s.Avatar3dLookPushOwed = false;
            s.Avatar3dLookAgreedUtc = at;
            CoreSettings.Save();
        },
        Adopt = Adopt,
        Log = line => Serilog.Log.Information("Avatar3dLookSync: {Line}", line),
        BaseUrl = baseUrl,
    };

    /// <summary>A validate prizes block landed for this account (queued behind its snapshot by
    /// <see cref="PrizeOwnership"/>): pull once per account per run. UI thread.</summary>
    internal static void OnAccountReady(string? account)
    {
        if (string.IsNullOrEmpty(account) || string.Equals(account, _pulledFor, StringComparison.Ordinal)) return;
        if (!string.Equals(account, BackRoomApi.AppIdentity()?.UnifiedId, StringComparison.Ordinal)) return;
        if (Client is not { } client) return;
        _pulledFor = account;
        _ = client.SyncAsync();
    }

    /// <summary>The room saved a new look on this PC: the server owes a copy. UI thread.</summary>
    internal static void NoteLocalChange()
    {
        CoreSettings.Current.Avatar3dLookPushOwed = true;
        CoreSettings.Save();
        if (Client is { } client) _ = client.SyncAsync();
    }

    /// <summary>Take the server's copy, clamped to what this account may wear.</summary>
    internal static void Adopt(string serverLook, DateTime? at)
    {
        var s = CoreSettings.Current;
        s.Avatar3dLook = Avatar3dShop.ClampStored(serverLook, Avatar3dCatalog.Shipped, PrizeOwnership.KnownGrants()) ?? "";
        s.Avatar3dLookPushOwed = false;
        s.Avatar3dLookAgreedUtc = at;
        CoreSettings.Save();
        try { Adopted?.Invoke(); } catch (Exception ex) { Serilog.Log.Debug("Avatar3dLookSync: room refresh: {E}", ex.Message); }
    }
}
