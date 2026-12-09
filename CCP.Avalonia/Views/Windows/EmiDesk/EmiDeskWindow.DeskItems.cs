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
    private DeskEquipmentSync? _equip;
    private readonly Dictionary<string, Bitmap> _deskFrames = new();
    private readonly HashSet<string> _deskBroken = new();
    public DeskEquipmentLook DeskItems { get; private set; } = DeskEquipmentLook.Empty;
    internal static IEnumerable<string>? DeskGrants() => PrizeOwnership.KnownDeskGrants();
    internal static DeskEquipmentLook CurrentDeskItems() => DeskEquipment.Clamp(
        new(CoreSettings.Current.EmiDeskHat, CoreSettings.Current.EmiDeskToy), DeskGrants());
    private static event Action? DeskItemWorn;
    private void HookDeskItems()
    {
        var url = FriendsHead.BaseUrl(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
            Environment.GetEnvironmentVariable(V2PurchaseHead.EnvVar));
        if (url != null)
        {
            _equip = new(EquipHttp, () => CoreSettings.Current, () => CoreSettings.Save(), FriendsHead.Identity,
                DeskGrants, a => Dispatcher.UIThread.Post(a), url);
            _equip.Adopted += RefreshDeskItems;
        }
        PrizeOwnership.DeskGrantsChanged += OnDeskGrantsChanged;
        DeskItemWorn += OnDeskItemWorn;
    }
    private void OnDeskGrantsChanged() => Dispatcher.UIThread.Post(() => { if (!_closingForGood) RefreshDeskItems(); });
    private void OnDeskItemWorn() { if (!_closingForGood) RefreshDeskItems(); }
    public void RefreshDeskItems()
    {
        DeskItems = CurrentDeskItems();
        PaintDeskItems();
        if (_equip != null) _ = _equip.PullOnceAsync();
    }
    internal void StartDeskEquipment()
    {
        // WPF EmiDeskService.cs:319 RefreshOutfit on every way in: the live Arcademy store first, the save otherwise.
        SetOutfit(Games.GameWindow.ArcademyEquippedEmiOutfit());
        _equip?.Resume(); RefreshDeskItems();
    }

    /// <summary>WPF EmiDeskWindow.RefreshOutfit (xaml.cs:923): re-dress from what the Locker armed, on the UI thread.</summary>
    public void RefreshOutfit()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RefreshOutfit); return; }
        try { SetOutfit(Games.GameWindow.ArcademyEquippedEmiOutfit()); RefreshDeskItems(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] RefreshOutfit failed"); }
    }
    internal void StopDeskEquipment() => _equip?.Stop();
    internal void PickDeskItem(string slot, string? id)
    {
        var now = CurrentDeskItems();
        var next = slot == DeskEquipment.HatSlot ? now with { Hat = id } : now with { Toy = id };
        if (_equip != null) _ = _equip.SaveAsync(next);
        else SaveDeskLookLocal(DeskEquipment.Clamp(next, DeskGrants()));
        RefreshDeskItems();
    }
    /// <summary>WPF DeskEquipSync.WearFromCounter (:85): wear an owned desk hat or toy from the counter.</summary>
    internal static bool WearDeskItemFromCounter(string itemId)
    {
        var item = DeskEquipment.Find(itemId);
        if (item == null) return false;
        var now = CurrentDeskItems();
        var next = item.Slot == DeskEquipment.HatSlot ? now with { Hat = item.Id } : now with { Toy = item.Id };
        var clean = DeskEquipment.Clamp(next, DeskGrants());
        if ((item.Slot == DeskEquipment.HatSlot ? clean.Hat : clean.Toy) != item.Id) return false;
        if (EmiDeskService.Instance.Window is { _closingForGood: false } live)
            live.PickDeskItem(item.Slot, item.Id);
        else
            SaveDeskLookLocal(clean);
        try { DeskItemWorn?.Invoke(); } catch (Exception ex) { Serilog.Log.Debug("EmiDesk: wear repaint failed: {E}", ex.Message); }
        return true;
    }
    private static void SaveDeskLookLocal(DeskEquipmentLook clean)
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
        DeskItemWorn -= OnDeskItemWorn;
        _equip?.Dispose();
        foreach (var bitmap in _deskFrames.Values) bitmap.Dispose();
        _deskFrames.Clear();
    }
}
