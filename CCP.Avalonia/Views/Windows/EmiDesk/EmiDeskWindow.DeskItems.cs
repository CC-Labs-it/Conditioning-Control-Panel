using System;
using System.Collections.Generic;
using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.EmiDesk;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

// WPF EmiDeskWindow.DeskItems.cs: overlays above outfit and face, one cached frame per pose.
public partial class EmiDeskWindow
{
    private static readonly HttpClient EquipHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    internal static Func<HttpClient?>? DeskEquipHttp { get; set; }
    internal static Func<string?> DeskEquipBaseUrl { get; set; } = () => FriendsHead.BaseUrl(
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
        Environment.GetEnvironmentVariable(V2PurchaseHead.EnvVar));
    private DeskEquipmentSync? _equip;
    private readonly Dictionary<string, Bitmap> _deskFrames = new();
    private readonly HashSet<string> _deskBroken = new();
    public DeskEquipmentLook DeskItems { get; private set; } = DeskEquipmentLook.Empty;
    internal static IEnumerable<string>? DeskGrants() => PrizeOwnership.KnownDeskGrants();
    internal static DeskEquipmentLook CurrentDeskItems() => DeskEquipment.Clamp(
        new(CoreSettings.Current.EmiDeskHat, CoreSettings.Current.EmiDeskToy), DeskGrants());
    private void HookDeskItems()
    {
        var url = DeskEquipBaseUrl();
        if (url != null)
        {
            _equip = new(DeskEquipHttp?.Invoke() ?? EquipHttp, () => CoreSettings.Current, () => CoreSettings.Save(), FriendsHead.Identity,
                DeskGrants, a => Dispatcher.UIThread.Post(a), url);
            _equip.Adopted += RefreshDeskItems;
        }
        PrizeOwnership.DeskGrantsChanged += OnDeskGrantsChanged;
    }
    private void OnDeskGrantsChanged() => Dispatcher.UIThread.Post(() => { if (!_closingForGood) RefreshDeskItems(); });
    public void RefreshDeskItems()
    {
        DeskItems = CurrentDeskItems();
        PaintDeskItems();
        if (_equip != null) _ = _equip.PullOnceAsync();
    }
    private static readonly EmiOutfitLocker OutfitLocker = new();
    internal void StartDeskEquipment()
    {
        SetOutfit(OutfitLocker.Read(System.IO.Path.Combine(CorePaths.UserData, "arcademy_meta.json")));
        _equip?.Resume(); RefreshDeskItems();
    }
    internal void StopDeskEquipment() => _equip?.Stop();
    internal void PickDeskItem(string slot, string? id)
    {
        var now = CurrentDeskItems();
        var next = slot == DeskEquipment.HatSlot ? now with { Hat = id } : now with { Toy = id };
        if (_equip != null) _ = _equip.SaveAsync(next);
        else SaveDeskLocal(DeskEquipment.Clamp(next, DeskGrants()));
        RefreshDeskItems();
    }
    /// <summary>WPF DeskEquipSync.WearFromCounter: put on an owned desk hat or toy from the Prize Counter.</summary>
    internal static bool WearDeskFromCounter(string itemId)
    {
        var item = DeskEquipment.Find(itemId);
        if (item == null) return false;
        var now = CurrentDeskItems();
        var next = item.Slot == DeskEquipment.HatSlot ? now with { Hat = item.Id } : now with { Toy = item.Id };
        var clean = DeskEquipment.Clamp(next, DeskGrants());
        if ((item.Slot == DeskEquipment.HatSlot ? clean.Hat : clean.Toy) != item.Id) return false;
        var open = EmiDeskService.Instance.Window;
        if (open is { _closingForGood: false, _equip: not null }) _ = open._equip.SaveAsync(next);
        else if (DeskEquipBaseUrl() is { } url)
        {
            var sync = new DeskEquipmentSync(DeskEquipHttp?.Invoke() ?? EquipHttp, () => CoreSettings.Current, () => CoreSettings.Save(),
                FriendsHead.Identity, DeskGrants, a => Dispatcher.UIThread.Post(a), url);
            _ = PushDeskAndDisposeAsync(sync, next);
        }
        else SaveDeskLocal(clean);
        if (open is { _closingForGood: false }) open.RefreshDeskItems();
        return true;
    }
    private static async System.Threading.Tasks.Task PushDeskAndDisposeAsync(DeskEquipmentSync sync, DeskEquipmentLook next)
    {
        try { await sync.SaveAsync(next).ConfigureAwait(false); }
        catch (Exception ex) { Diag.Swallowed(ex); }
        finally { Dispatcher.UIThread.Post(() => { try { sync.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); } }); }
    }
    private static void SaveDeskLocal(DeskEquipmentLook clean)
    {
        var s = CoreSettings.Current;
        s.EmiDeskHat = clean.Hat; s.EmiDeskToy = clean.Toy;
        s.EmiDeskEquipUpdatedMs = Math.Max(s.EmiDeskEquipUpdatedMs + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        s.EmiDeskEquipPushOwed = true; CoreSettings.Save();
    }
    private void PaintDeskItems()
    {
        PaintDeskLayer(this.FindControl<Image>("DeskHatOverImage")!, DeskItems.Hat);
        PaintDeskLayer(this.FindControl<Image>("DeskToyOverImage")!, DeskItems.Toy);
    }
    private void PaintDeskLayer(Image layer, string? id)
    {
        layer.Source = null; layer.IsVisible = false;
        if (id == null || _deskBroken.Contains(id)) return;
        try
        {
            var key = id + "/" + _pose;
            if (!_deskFrames.TryGetValue(key, out var bitmap))
            {
                var path = DeskEquipment.OverPath(id, _pose);
                if (path == null) { _deskBroken.Add(id); return; }
                _deskFrames[key] = bitmap = new Bitmap(path);
            }
            layer.Source = bitmap; layer.IsVisible = true;
        }
        catch { _deskBroken.Add(id); }
    }
    private void UnhookDeskItems()
    {
        PrizeOwnership.DeskGrantsChanged -= OnDeskGrantsChanged;
        _equip?.Dispose();
        _equip = null;
        foreach (var bitmap in _deskFrames.Values) bitmap.Dispose();
        _deskFrames.Clear();
    }
}
