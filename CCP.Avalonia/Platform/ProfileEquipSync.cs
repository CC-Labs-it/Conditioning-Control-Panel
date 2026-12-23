using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.ProfileEquip;
using static ConditioningControlPanel.Services.ProfileEquip.ProfileEquipRules;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Serilog;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Account-wide profile edits. Older servers understand just the two portrait slots.
/// A Studio-capable server supplies a separate revision, since updatedAt also moves on unrelated purchases.</summary>
public static class ProfileEquipSync
{
    public const string Family = "profile";
    public const string Path = "/v2/equip";

    internal static HttpClient Http = new(new global::ConditioningControlPanel.Services.AccountTransport()) { Timeout = TimeSpan.FromSeconds(10) };
    private static string? _pulledFor;
    private static readonly SemaphoreSlim Writes = new(1, 1);
    // Checked under Writes. An older server may accept just the portrait slots. Keep that
    // Studio edit on disk and retry on the next launch or a new save, never on every heartbeat.
    private static (string Account, long Stamp)? _deferredStudio;
    private static CancellationTokenSource _pending = new();
    internal static Action<Action>? PostForTests;
    internal static Func<string, bool>? ReadyForTests;
    internal static string? RecoveryRootForTests;
    // The sync answer has filled an empty loadout for this account first (SyncPush.CosmeticsAccount): an adoption
    // before it would make the loadout non-empty and lose the account's banner, accent and pins (WPF order:
    // the sync precedes ProfileLoaded there).
    private static bool Ready(string account) => ReadyForTests?.Invoke(account) ?? (AccountSeed.Sync?.CosmeticsAccount == account);

    /// <summary>Tests only: drop in-flight requests and queued settlements, and forget the per-run pull.
    /// No panic hook on purpose: WPF ProfileEquipSync has none (a stop stricter than WPF is a policy call).</summary>
    internal static void ResetForTests()
    {
        EndSession();
        _deferredStudio = null; PostForTests = null; ReadyForTests = null;
    }

    private static void EndSession()
    {
        _pulledFor = null;
        try { Interlocked.Exchange(ref _pending, new CancellationTokenSource()).Cancel(); }
        catch (Exception ex) { Log.Warning(ex, "Profile equip cancellation failed"); }
    }

    private static string ShelfFor(string? account) =>
        ProfileStudioDraft.FileFor(RecoveryRootForTests ?? CorePaths.UserData, account);

    internal static void DeleteShelf(string account) => ProfileStudioRecovery.DeleteAccount(ShelfFor(account));

    private static void PreserveEdit(string? account, ProfileCosmetics look)
    {
        try { ProfileStudioRecovery.Store(ShelfFor(account), look); }
        catch (Exception ex) { Log.Warning(ex, "Cannot preserve unsent Profile Studio edit"); }
    }

    /// <summary>Called before a logout or switch resets the local account. Do not retry the old
    /// write on the next login. The user can explicitly reapply it from their own saved looks.</summary>
    internal static void LeaveAccount(string? account, bool deleted = false)
    {
        EndSession();
        if (string.IsNullOrEmpty(account)) return;
        if (deleted)
        {
            DeleteShelf(account);
            return;
        }
        var s = CoreSettings.Current;
        if (s.ProfileStudioPushOwed && s.ProfileEquipAccount == account)
            PreserveEdit(account, s.ProfileCosmetics);
    }

    // An expired session or a provider handoff can leave the stored look as the only
    // account-scoped state we can identify. Detach it even when the profile read fails.
    internal static void PrepareAccount(string? incoming)
    {
        var s = CoreSettings.Current;
        var owner = s.ProfileEquipAccount;
        if (string.IsNullOrEmpty(incoming) || owner == incoming) return;
        if (string.IsNullOrEmpty(owner))
        {
            // A guest Studio look belongs to the offline shelf. Keep the legacy
            // two-slot first-run import for profiles that have never used Studio.
            if (!s.ProfileStudioPushOwed) return;
            PreserveEdit(null, s.ProfileCosmetics);
        }
        else LeaveAccount(owner);
        DetachLook(s);
    }

    // A cached id alone can survive a rejected or missing token. An authenticated
    // offline session still owns its changes until it reconnects.
    internal static string? StudioAccount
    {
        get
        {
            var s = CoreSettings.Current;
            if (string.IsNullOrEmpty(s.UnifiedId)) return null;
            if (!string.IsNullOrWhiteSpace(s.AuthToken)) return s.UnifiedId;
            return s.UnifiedId == CoreAccount.UnifiedUserId && (AccountSeed.Patreon?.IsAuthenticated == true
                || AccountSeed.Discord?.IsAuthenticated == true || AccountSeed.SubscribeStar?.IsAuthenticated == true)
                ? s.UnifiedId : null;
        }
    }

    internal static void ExpireAccount(string account)
    {
        LeaveAccount(account);
        var s = CoreSettings.Current;
        if (s.ProfileEquipAccount == account) DetachLook(s);
    }

    private static void DetachLook(AppSettings s)
    {
        s.ProfileCosmetics = new ProfileCosmetics();
        s.ProfileEquipAccount = null;
        s.ProfileEquipUpdatedMs = 0;
        s.ProfileStudioRevision = 0;
        s.ProfileEquipPushOwed = false;
        s.ProfileStudioPushOwed = false;
    }

    /// <summary>Raised on the UI thread when an adoption changed a slot: repaint the card.</summary>
    public static event Action? Adopted;

    /// <summary>A newer account revision took precedence over this edit. Raised on the UI thread.</summary>
    internal static event Action? StudioConflict;

    /// <summary>WPF OwnProfileLook.Changed: the own frame or picture changed (a save here or an adoption). UI thread.</summary>
    public static event Action? OwnLookChanged;
    internal static void RaiseOwnLook()
    {
        try { OwnLookChanged?.Invoke(); }
        catch (Exception ex) { Log.Debug("ProfileEquipSync own look listeners failed: {E}", ex.Message); }
    }

    /// <summary>Mark a deliberate edit pending before publishing the local look to any background sync.</summary>
    public static void SavedLook(ProfileCosmetics before, ProfileCosmetics chosen)
    {
        var s = CoreSettings.Current;
        if (s == null) return;
        if (JToken.DeepEquals(JObject.FromObject(before), JObject.FromObject(chosen)))
        {
            s.ProfileCosmetics = chosen;
            CoreSettings.Save();
            return;
        }
        if (StudioAccount == null && s.ProfileEquipAccount is { Length: > 0 } previous)
            ExpireAccount(previous);
        if (!string.IsNullOrEmpty(s.UnifiedId) && s.ProfileEquipAccount != s.UnifiedId)
            s.ProfileStudioRevision = 0;
        s.ProfileStudioPushOwed = true;
        s.ProfileCosmetics = chosen;
        Send(chosen);
    }

    /// <summary>Older two-slot callers and pending picks retain their partial-write semantics.</summary>
    public static void Saved(ProfileSlots before, ProfileCosmetics chosen)
    {
        if (ProfileSlots.Of(chosen) != before) Send(chosen);
    }

    private static void Send(ProfileCosmetics chosen)
    {
        try
        {
            var now = ProfileSlots.Of(chosen);
            var s = CoreSettings.Current;
            if (s == null) return;
            s.ProfileEquipAccount = StudioAccount;
            var stamp = MarkOwed(s);
            CoreSettings.Save();
            if (s.ProfileEquipAccount is { } account && Ready(account)) _ = PutAsync(now, stamp);
            RaiseOwnLook();
        }
        catch (Exception ex) { Log.Debug("ProfileEquipSync save failed: {E}", ex.Message); }
    }

    /// <summary>Retry an owed push or pull once per account after the loadout arrives.</summary>
    public static async Task PullOnceAsync()
    {
        var id = BackRoomApi.AppIdentity();
        if (id == null) return;
        var account = id.Value.UnifiedId;
        if (CoreSettings.Current?.UnifiedId != account || !Ready(account)) return;
        PrepareAccount(account);
        var token = _pending.Token;
        if (_pulledFor == account && !CoreSettings.Current.ProfileStudioPushOwed) return;
        _pulledFor = account;
        try
        {
            var s = CoreSettings.Current;
            if (s == null) return;
            if (s.ProfileEquipPushOwed && (s.ProfileEquipAccount == null || s.ProfileEquipAccount == account))
            {
                if (!await PutAsync(OwnSlots(s), s.ProfileEquipUpdatedMs).ConfigureAwait(false) && _pulledFor == account)
                    _pulledFor = null;
                return;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{BackRoomApi.BaseUrl}{Path}?unified_id={Uri.EscapeDataString(account)}");
            req.Headers.Add("X-Auth-Token", id.Value.Token);
            using var res = await Http.SendAsync(req, token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) { _pulledFor = null; return; }
            var o = ParseObject(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!IsEquipReply(o)) { _pulledFor = null; return; }
            var server = ReadProfile(o);
            var studio = ReadStudio(o);
            UiPost(() => { if (!token.IsCancellationRequested) Settle(account, server?.Slots, server?.UpdatedMs ?? 0, studio); });
        }
        catch (Exception ex)
        {
            if (_pulledFor == account) _pulledFor = null;
            Log.Debug("ProfileEquipSync GET failed soft: {E}", ex.Message);
        }
    }

    private static void Settle(string account, ProfileSlots? server, long serverMs,
        (ProfileCosmetics Look, long Revision)? studio)
    {
        try
        {
            var s = CoreSettings.Current;
            if (s == null || !Ready(account) || BackRoomApi.AppIdentity()?.UnifiedId != account) return;
            PrepareAccount(account);
            if (s.ProfileEquipAccount != null && s.ProfileEquipAccount != account)
            {
                s.ProfileStudioRevision = 0;
                s.ProfileStudioPushOwed = false;
                s.ProfileEquipPushOwed = false;
            }
            if (studio is { } full)
            {
                if (!s.ProfileEquipPushOwed && !s.ProfileStudioPushOwed && full.Revision >= s.ProfileStudioRevision)
                {
                    AdoptStudio(s, account, full.Look, full.Revision, serverMs);
                    CoreSettings.Save();
                }
                return;
            }
            var step = Decide(s.ProfileEquipAccount, account, s.ProfileEquipPushOwed, OwnSlots(s), server, serverMs, s.ProfileEquipUpdatedMs);
            if (step == ProfileEquipStep.Push && !s.ProfileEquipPushOwed)
            {
                // A refused first-run push leaves no pending clear.
                _ = PutAsync(OwnSlots(s), s.ProfileEquipUpdatedMs, firstRun: true);
                return;
            }
            if (s.ProfileEquipAccount != account)
            {
                if (s.ProfileEquipAccount != null) { s.ProfileEquipUpdatedMs = 0; s.ProfileEquipPushOwed = false; }
                s.ProfileEquipAccount = account;
            }
            if (step == ProfileEquipStep.Adopt) Adopt(s, server!.Value, serverMs);
            else if (step == ProfileEquipStep.Push)
            {
                var stamp = MarkOwed(s);
                _ = PutAsync(OwnSlots(s), stamp);
            }
            CoreSettings.Save();
        }
        catch (Exception ex) { Log.Debug("ProfileEquipSync settle failed: {E}", ex.Message); }
    }

    private static void AdoptStudio(AppSettings s, string account, ProfileCosmetics look, long revision, long serverMs)
    {
        s.ProfileCosmetics = MainShellWindow.SanitizeOwnWardrobe(look);
        s.ProfileStudioRevision = revision;
        s.ProfileEquipAccount = account;
        s.ProfileEquipPushOwed = false;
        s.ProfileStudioPushOwed = false;
        if (serverMs > 0) s.ProfileEquipUpdatedMs = serverMs;
        Adopted?.Invoke();
        RaiseOwnLook();
    }

    /// <summary>Through SanitizeOwn, on the two slots alone, so nothing else in the loadout can be dropped.</summary>
    private static void Adopt(AppSettings s, ProfileSlots server, long serverMs)
    {
        var clean = ProfileSlots.Of(MainShellWindow.SanitizeOwnWardrobe(new ProfileCosmetics { FrameId = server.FrameId, AvatarId = server.AvatarId }));
        var changed = clean != ProfileSlots.Of(s.ProfileCosmetics);
        if (changed) s.ProfileCosmetics = WithSlots(s.ProfileCosmetics, clean);
        // A slot this PC refused (grants lagging a buy elsewhere) keeps the old stamp, so the next launch reads it again.
        if (clean == server && serverMs > 0) s.ProfileEquipUpdatedMs = serverMs;
        if (!changed) return;
        Log.Information("Profile equip adopted: frame {Frame}, avatar {Avatar}", clean.FrameId ?? "none", clean.AvatarId ?? "none");
        Adopted?.Invoke();
        RaiseOwnLook();
    }

    private static ProfileSlots OwnSlots(AppSettings s) => ProfileSlots.Of(MainShellWindow.SanitizeOwnWardrobe(s.ProfileCosmetics));

    private static async Task<bool> PutAsync(ProfileSlots slots, long stamp, bool firstRun = false)
    {
        var id = BackRoomApi.AppIdentity();
        if (id == null) return false;
        var account = id.Value.UnifiedId;
        var token = _pending.Token;
        await Writes.WaitAsync();
        try
        {
            var state = CoreSettings.Current;
            if (token.IsCancellationRequested || state == null || state.UnifiedId != account || !Ready(account)
                || state.ProfileEquipUpdatedMs != stamp || (!firstRun && !state.ProfileEquipPushOwed)) return false;
            var full = !firstRun && state.ProfileStudioPushOwed;
            if (full && (state.ProfileEquipAccount != account || _deferredStudio == (account, stamp))) return false;
            var sentRevision = state.ProfileStudioRevision;
            var body = full
                ? BuildStudioPut(account, MainShellWindow.SanitizeOwnWardrobe(state.ProfileCosmetics), sentRevision)
                : BuildPut(account, slots, keepEmpty: firstRun);
            using var req = new HttpRequestMessage(HttpMethod.Put, BackRoomApi.BaseUrl + Path)
            {
                Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Auth-Token", id.Value.Token);
            using var res = await Http.SendAsync(req, token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                Log.Debug("ProfileEquipSync PUT answered {Status}; keeping the local pick", (int)res.StatusCode);
                return false;
            }
            var reply = ParseObject(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            var stale = (string?)reply?["reason"] == "studio_stale";
            var studio = ReadStudio(reply);
            var stored = ReadProfile(reply);
            if (full && (IsEquipReply(reply) || stale) && (studio == null || studio.Value.Revision <= sentRevision))
            {
                if (!token.IsCancellationRequested) _deferredStudio = (account, stamp);
                return false;
            }
            if (stored == null && !(stale && studio != null)) return false;
            // Settle before releasing the next queued save so the latter carries the new revision.
            void SettleWrite()
            {
                try
                {
                    var s = CoreSettings.Current;
                    // Unless the pick changed again while this PUT was out: that one still owes its own.
                    if (token.IsCancellationRequested || s == null || !Ready(account)
                        || BackRoomApi.AppIdentity()?.UnifiedId != account
                        || (s.ProfileEquipAccount != null && s.ProfileEquipAccount != account)) return;
                    if (s.ProfileEquipUpdatedMs != stamp)
                    {
                        if (!stale && studio is { } earlier && s.ProfileStudioPushOwed && s.ProfileEquipAccount == account)
                        {
                            s.ProfileStudioRevision = Math.Max(s.ProfileStudioRevision, earlier.Revision);
                            CoreSettings.Save();
                        }
                        return;
                    }
                    if (!firstRun && !s.ProfileEquipPushOwed) return;
                    if (stale && full) PreserveEdit(account, s.ProfileCosmetics);
                    // Settle on the server answer, including its clock.
                    if (studio is { } result)
                        AdoptStudio(s, account, result.Look, result.Revision, stored?.UpdatedMs ?? 0);
                    else if (stored is { } legacy)
                    {
                        s.ProfileEquipPushOwed = false;
                        s.ProfileEquipAccount = account;
                        Adopt(s, legacy.Slots, legacy.UpdatedMs);
                    }
                    CoreSettings.Save();
                    if (stale && full) StudioConflict?.Invoke();
                }
                catch (Exception ex) { Log.Debug("ProfileEquipSync PUT settle failed: {E}", ex.Message); }
            }
            if (PostForTests is { } post) post(SettleWrite);
            else await Dispatcher.UIThread.InvokeAsync(SettleWrite);
            return true;
        }
        catch (Exception ex) { Log.Debug("ProfileEquipSync PUT failed soft: {E}", ex.Message); return false; }
        finally { Writes.Release(); }
    }

    private static void UiPost(Action a)
    {
        try { if (PostForTests is { } post) post(a); else Dispatcher.UIThread.Post(a); }
        catch { }
    }

}
