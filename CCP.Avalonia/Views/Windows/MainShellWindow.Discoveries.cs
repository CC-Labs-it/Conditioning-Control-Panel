using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private DiscoveryBook? _discoveries;
    private Border? _exploreHome, _exploreStep;
    private string? _exploreIdentity;
    private int _guideGeneration;
    private IDisposable? _targetWatch;
    private Action? _unhookDiscovery;
    private StreetMap? _openBook;
    private StreetStrip? _street;
    private StreetStep? _guide;
    // Signs finished since Home was last on screen. They light up there first.
    private readonly HashSet<int> _freshSigns = new();
    private bool _changingPage;
    private DateTime _suggestionDate;
    private DispatcherTimer? _discoveryClock;
    private DateTime _payAsked;

    private void StartDiscoveryGuide(object? sender, EventArgs e)
    {
        if (_exploreHome != null) return;
        _exploreHome = Dash?.FindControl<Border>("DiscoveryHome");
        _exploreStep = this.FindControl<Border>("DiscoveryStep");
        if (_exploreHome == null || _exploreStep == null) return;
        CoreAccount.UnifiedIdentityChanged += DiscoveryIdentityChanged;
        LocalizationManager.Instance.LanguageChanged += DiscoveryIdentityChanged;
        _discoveryClock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _discoveryClock.Tick += (_,_) =>
        {
            if (IsVisible && CurrentTab=="settings" && _suggestionDate != DateTime.Today) RefreshDiscoveries();
        };
        _discoveryClock.Start();
        Activated += DiscoveryActivated;
        Closed += (_,_) =>
        {
            _discoveryClock.Stop();
            Activated -= DiscoveryActivated;
            CoreAccount.UnifiedIdentityChanged -= DiscoveryIdentityChanged;
            LocalizationManager.Instance.LanguageChanged -= DiscoveryIdentityChanged;
            EndDiscovery();
            _exploreHome = null;
        };
        RefreshDiscoveries();
    }

    private void DiscoveryActivated(object? sender, EventArgs e)
    {
        if (CurrentTab=="settings" && _openBook==null && _exploreStep?.IsVisible!=true) RefreshDiscoveries();
    }

    private void DiscoveryIdentityChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_exploreHome == null) return;
        _openBook?.Close();
        EndDiscovery();
        _street = null; // its words are made once
        RefreshDiscoveries();
    });

    private DiscoveryPlan CurrentPlan()
    {
        var s = CoreSettings.Current;
        bool games = !LeashBlocksGames && !PanelDoorLink.RefusedNow("play");
        bool prime = CoreEntitlement.HasLab, basic = prime || CoreEntitlement.HasPremium;
        bool Available(string id) => games && CoreAccount.IsLoggedIn && LauncherWindow.CanStartGame(id)
            && LauncherWindow.Destinations.TryGetValue(id, out var game) && !game.Locked();
        return new(basic, prime, s.BubblesClickable && !CoreSession.IsEngineRunning,
            s.FlashClickable, Screens.All.Count>1, games,
            (basic || CoreEntitlement.IsFreeToday("dtrh")) && Available("dtrh"),
            prime && Available("race"),prime && Available("arcademy"),s.UserPresets.Count>0,CoreSession.IsEngineRunning);
    }

    private void RefreshDiscoveries(bool swap=false)
    {
        if (_exploreHome==null) return;
        try
        {
            var id = CoreAccount.UnifiedUserId ?? "";
            if (_discoveries==null || _exploreIdentity!=id)
            {
                EndDiscovery();
                _freshSigns.Clear();
                var file = id.Length==0 ? "local" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
                _exploreIdentity = id;
                _discoveries = DiscoveryBook.Load(RenderProof.Rendering || !CoreSettings.HasProvider ? "" :
                    Path.Combine(CorePaths.UserData,"discoveries",file+".json"));
                _payAsked = default;
                if (CoreSettings.HasProvider && !RenderProof.Rendering && id.Length > 0)
                    _discoveries.TakeOver(DiscoveryBook.Load(Path.Combine(CorePaths.UserData,"discoveries","local.json")));
                if (CoreSettings.HasProvider)
                    _discoveries.OnFirstVisit(() => DiscoveryPlan.Recognize(_discoveries, CoreSettings.Current));
            }

            var book = _discoveries;
            AskDiscoveryPay(book,id);
            _suggestionDate = DateTime.Today;
            _exploreHome.IsVisible = !book.Hidden && _exploreStep?.IsVisible!=true && !IsSessionFeatureLockActive;
            if (!_exploreHome.IsVisible) return;
            if (CurrentTab!="settings") return;
            var plan = CurrentPlan();
            int slot = plan.Suggest(book,_suggestionDate,swap);
            if (_street==null)
            {
                _street = new StreetStrip();
                _street.Go += BeginDiscovery;
                _street.Map += at => ShowDiscoveryBook(at);
                _street.Swap += () => RefreshDiscoveries(true);
            }
            if (!ReferenceEquals(_exploreHome.Child,_street)) _exploreHome.Child = _street;
            _street.Show(book,plan,slot,_freshSigns.ToArray(),walk:swap);
            _freshSigns.Clear();
        }
        catch (Exception ex)
        {
            _exploreHome.IsVisible=false;
            Log.Warning(ex,"Could not show the discovery card");
        }
    }

    // Once per start and account, then again only while something is still owed: which steps are paid, and pays the rest.
    private async void AskDiscoveryPay(DiscoveryBook book, string id)
    {
        if (id.Length==0 || DiscoveryRewards.Offline || RenderProof.Rendering || !CoreSettings.HasProvider) return;
        if (_payAsked != default && (book.Owed.Length==0 || DateTime.UtcNow - _payAsked < TimeSpan.FromMinutes(10))) return;
        _payAsked = DateTime.UtcNow;
        int Shown() => Enumerable.Range(0,30).Sum(i=>DiscoveryRewards.Pending(book,i));
        int before = Shown();
        await DiscoveryRewards.SettleAsync(book,id);
        if (ReferenceEquals(book,_discoveries) && _exploreHome!=null && Shown()!=before && _guide==null && _openBook==null &&
            CurrentTab=="settings" && _street?.Busy!=true) RefreshDiscoveries();
    }

    private void DiscoveryPageChanged()
    {
        if (_changingPage || _exploreHome==null) return;
        EndDiscovery();
        if (CurrentTab=="settings") RefreshDiscoveries();
        else _street?.Rest();
    }

    private void OpenDiscoveryHelp(object? sender, RoutedEventArgs e)
    {
        CloseTutorialOverlay();
        ShowDiscoveryBook();
    }

    private async void ShowDiscoveryBook(int? at=null)
    {
        if (_openBook!=null || _discoveries is not { } book) return;
        try
        {
            var plan = CurrentPlan();
            // A gate that was left before it opened opens now.
            int gate = book.NextGate();
            var dialog = new StreetMap(book,plan,at ?? plan.Suggest(book,DateTime.Today),book.Hidden,gate,at);
            _openBook = dialog;
            await dialog.ShowDialogSafe(this);
            if (!ReferenceEquals(book,_discoveries) || _exploreHome==null) return;
            if (dialog.ToggleHome) book.Hidden = !book.Hidden;
            if (dialog.Selected is int slot) BeginDiscovery(slot);
            else RefreshDiscoveries();
        }
        catch (Exception ex) { Log.Warning(ex,"Could not open discoveries"); }
        finally { _openBook=null; }
    }

    private void EndDiscovery()
    {
        _guideGeneration++;
        _targetWatch?.Dispose();
        _targetWatch=null;
        _unhookDiscovery?.Invoke();
        _unhookDiscovery=null;
        _guide?.Dispose();
        _guide=null;
        if (_exploreStep!=null) { _exploreStep.IsVisible=false; _exploreStep.Child=null; }
    }

    internal void BeginDiscovery(int slot)
    {
        if (_exploreStep==null || _exploreHome==null || _discoveries is not { } book || slot<0 || slot>=30) return;
        if (this.FindControl<Grid>("RootGrid") is not { } shellRoot) return;
        bool follows = _guide != null;
        EndDiscovery();
        var plan = CurrentPlan();
        slot = plan.StartSlot(slot);
        var item = plan.At(slot);
        int generation = _guideGeneration;
        bool Active() => generation==_guideGeneration && _exploreIdentity==(CoreAccount.UnifiedUserId ?? "");
        void Leave() { EndDiscovery(); RefreshDiscoveries(); }
        void Home() { EndDiscovery(); ShowTab("settings"); RefreshDiscoveries(); }
        void Follow(bool swap)
        {
            int next = CurrentPlan().Suggest(book,DateTime.Today,swap);
            if (next<0 || (swap && next==slot)) Home();
            else BeginDiscovery(next);
        }
        // The map lights these itself, so Home does not play them a second time underneath.
        void Street() { _freshSigns.Clear(); Home(); ShowDiscoveryBook(); }
        var guide = new StreetStep(_exploreStep,shellRoot,book,item,slot,
            new(()=>Follow(true),Home,()=>Follow(false),_=>Street(),Street,liked=>book.RememberPreference(slot,liked),
                BeginDiscovery,stop=>StreetPlan.Name(plan.At(stop))),follows);
        _guide = guide;
        void Tried(Func<bool>? undo)
        {
            if (!Active()) return;
            if (!item.IsStudio || item.Key=="center")
            {
                _targetWatch?.Dispose();
                _targetWatch=null;
            }
            // The slider may still be in use: the first finish stays, only what Undo gives back moves on.
            if (guide.Finished) { guide.Again(undo); return; }
            bool learned = book.Complete(slot);
            bool pays = DiscoveryRewards.Pending(book,slot) > 0;
            var pay = DiscoveryRewards.EarnAsync(book,_exploreIdentity ?? "",slot);
            if (learned) _freshSigns.Add(slot);
            int next = CurrentPlan().Suggest(book,DateTime.Today);
            guide.Coming = next<0 ? null : StreetPlan.Name(CurrentPlan().At(CurrentPlan().StartSlot(next)));
            guide.Finish(learned || pays,pay,undo);
        }
        guide.Asked += () => Tried(null);
        _exploreHome.IsVisible=false;
        _exploreStep.IsVisible=true;
        if (IsSessionFeatureLockActive || (CoreSession.IsEngineRunning && item.Rack!=null))
        {
            guide.Unavailable();
            return;
        }
        try
        {
            _changingPage=true;
            if (item.Rack!=null) OpenStudioModule(item.Rack);
            else if (item.Key=="monitor" && SettingsPaletteIndex.ById("set.content_monitor") is { } display)
                SettingsPaletteWindow.Navigate(this,display);
            else if (item.Page=="play")
            {
                if (!PanelDoorLink.Open(PanelDoorLink.Games)) { guide.Unavailable(); return; }
            }
            else ShowTab(item.Page);
        }
        finally { _changingPage=false; }

        Dispatcher.UIThread.Post(() =>
        {
            if (!Active()) return;
            try
            {
                if (item.Rack!=null && StudioRackIfCreated is { } studio)
                {
                    studio.DiscoveryRackChanged += Leave;
                    _unhookDiscovery = () => studio.DiscoveryRackChanged -= Leave;
                }
                var alreadyCentered = item.Key=="center" && CoreSettings.Current.FlashAvoidCenter;
                if (item.IsStudio)
                {
                    _targetWatch = FocusDiscovery(item.Key,Tried,guide.Charge,guide.Aim);
                    if (_targetWatch==null) { if (alreadyCentered) guide.OfferDone(); else guide.Unavailable(); }
                    else if (alreadyCentered) guide.OfferDone();
                    return;
                }
                var root = item.Page=="play" ? null : TabRoot(item.Page);
                Control? target = item.Anchor==null ? null : item.Key=="shop"
                    ? this.FindControl<Control>(item.Anchor) : root?.FindControl<Control>(item.Anchor);
                if (item.Key=="look")
                    target = StudioRackIfCreated?.FindControl<Control>("PanelBubblePop")?.FindControl<Control>("BubbleLookRow");
                if (target is { IsEffectivelyVisible:true })
                {
                    target.BringIntoView();
                    guide.Aim(target,null,null);
                }
                if (item.SavePreset && root is PresetsTabView presets)
                {
                    void Saved() => Tried(null);
                    presets.DiscoveryPresetCreated += Saved;
                    _unhookDiscovery = () => presets.DiscoveryPresetCreated -= Saved;
                    return;
                }
                guide.OfferDone();
            }
            catch(Exception ex) { Log.Warning(ex,"Discovery target unavailable: {Key}",item.Key); guide.Unavailable(); }
        },DispatcherPriority.Background);
    }
}
