using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Serilog;
using static ConditioningControlPanel.Avalonia.Views.Windows.ExploreArt;
using static ConditioningControlPanel.Avalonia.Views.Windows.DiscoveryStrip;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private DiscoveryBook? _discoveries;
    private Border? _exploreHome, _exploreStep;
    private string? _exploreIdentity;
    private int _guideGeneration;
    private IDisposable? _targetWatch;
    private Action? _unhookDiscovery;
    private DiscoveryWindow? _openBook;
    private bool _changingPage;
    private DateTime _suggestionDate;
    private DispatcherTimer? _discoveryClock;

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
                var file = id.Length==0 ? "local" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
                _exploreIdentity = id;
                _discoveries = DiscoveryBook.Load(RenderProof.Rendering || !CoreSettings.HasProvider ? "" :
                    Path.Combine(CorePaths.UserData,"discoveries",file+".json"));
                if (CoreSettings.HasProvider)
                    _discoveries.OnFirstVisit(() => DiscoveryPlan.Recognize(_discoveries, CoreSettings.Current));
            }

            var book = _discoveries;
            _suggestionDate = DateTime.Today;
            _exploreHome.IsVisible = !book.Hidden && _exploreStep?.IsVisible!=true && !IsSessionFeatureLockActive;
            if (!_exploreHome.IsVisible) return;
            var plan = CurrentPlan();
            int slot = plan.StartSlot(plan.Suggest(book,_suggestionDate,swap));
            var open = ActionButton("book",IconKind.BookOpen,ShowDiscoveryBook,onlyIcon:_exploreHome.Bounds.Width<740);
            if (slot<0)
            {
                bool finished=book.Count==30;
                int replay = plan.StartSlot(plan.Replay(book,_suggestionDate));
                if (replay>=0)
                {
                    _exploreHome.Child = Card(T("trophy"),plan.At(replay).Title,DiscoveryRewards.Pending(replay),open,
                        Button(T("replay"),()=>BeginDiscovery(replay),true));
                    return;
                }
                _exploreHome.Child = Card(T(finished ? "trophy" : "title"), T(finished ? "ready" : "paused"),
                    Button(T("book"),ShowDiscoveryBook,true));
                return;
            }
            var other = ActionButton("swap",IconKind.ArrowShuffle,()=>RefreshDiscoveries(true),onlyIcon:true);
            var item = plan.At(slot);
            _exploreHome.Child = Card($"{T("title")}    {book.Count}/30",item.Title,DiscoveryRewards.Pending(slot),open,other,
                ActionButton("show",IconKind.Play,()=>BeginDiscovery(slot),true));
        }
        catch (Exception ex)
        {
            _exploreHome.IsVisible=false;
            Log.Warning(ex,"Could not show the discovery card");
        }
    }

    private void DiscoveryPageChanged()
    {
        if (_changingPage || _exploreHome==null) return;
        EndDiscovery();
        if (CurrentTab=="settings") RefreshDiscoveries();
    }

    private void OpenDiscoveryHelp(object? sender, RoutedEventArgs e)
    {
        CloseTutorialOverlay();
        ShowDiscoveryBook();
    }

    private async void ShowDiscoveryBook()
    {
        if (_openBook!=null || _discoveries is not { } book) return;
        try
        {
            var plan = CurrentPlan();
            var dialog = new DiscoveryWindow(book,plan,plan.Suggest(book,DateTime.Today),book.Hidden);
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
        if (_exploreStep!=null) { _exploreStep.IsVisible=false; _exploreStep.Child=null; }
    }

    internal void BeginDiscovery(int slot)
    {
        if (_exploreStep==null || _exploreHome==null || _discoveries is not { } book || slot<0 || slot>=30) return;
        EndDiscovery();
        var plan = CurrentPlan();
        slot = plan.StartSlot(slot);
        var item = plan.At(slot);
        int generation = _guideGeneration;
        bool Active() => generation==_guideGeneration && _exploreIdentity==(CoreAccount.UnifiedUserId ?? "");
        void Return(bool swap=false)
        {
            EndDiscovery();
            ShowTab("settings");
            if (swap) RefreshDiscoveries(true);
        }
        void Skip() => Return(true);
        void Later() { EndDiscovery(); RefreshDiscoveries(); }
        void Unavailable() => _exploreStep.Child = Card(T("title"),T("paused"),Button(T("swap"),Skip,true),Button(T("later"),Later));
        int reward = DiscoveryRewards.Pending(slot);
        bool performed = false;
        Func<bool>? restore = null;
        void Tried(Func<bool>? undo)
        {
            if (!Active()) return;
            if (!item.IsStudio || item.Key=="center")
            {
                _targetWatch?.Dispose();
                _targetWatch=null;
            }
            bool celebrate = false;
            if (!performed)
            {
                performed = true;
                bool learned = book.Complete(slot);
                reward = DiscoveryRewards.Earn(slot);
                celebrate = learned || reward > 0;
            }
            else if ((restore == null) == (undo == null))
            {
                // Keep EMI's jump and the first receipt alive while the slider is still in use.
                restore = undo;
                return;
            }
            restore = undo;
            void Rate(bool liked)
            {
                book.RememberPreference(slot, liked);
                Return();
            }
            string heading = book.Count==30 ? T("trophy") : book.IsChapterComplete(slot/6)
                ? T("c"+(slot/6+1)) : T("done");
            var yes = ActionButton("liked",IconKind.Heart,()=>Rate(true),true);
            var no = ActionButton("disliked",IconKind.Dismiss,()=>Rate(false));
            void Restore()
            {
                if (!Active()) return;
                if (restore?.Invoke()==true) Return();
                else Tried(null);
            }
            var buttons = undo==null ? new[] {yes,no} : new[] {ActionButton("undo",IconKind.History,Restore),yes,no};
            _exploreStep.Child = Guide(item,book.Count,heading,reward,celebrate,buttons);
        }
        _exploreHome.IsVisible=false;
        _exploreStep.IsVisible=true;
        if (IsSessionFeatureLockActive || (CoreSession.IsEngineRunning && item.Rack!=null))
        {
            Unavailable();
            return;
        }
        Control[] Actions() => [ActionButton("skip",IconKind.Next,Skip),ActionButton("later",IconKind.Clock,Later)];
        _exploreStep.Child = Guide(item,book.Count,null,reward,false,Actions());
        try
        {
            _changingPage=true;
            if (item.Rack!=null) OpenStudioModule(item.Rack);
            else if (item.Key=="monitor" && SettingsPaletteIndex.ById("set.content_monitor") is { } display)
                SettingsPaletteWindow.Navigate(this,display);
            else if (item.Page=="play")
            {
                if (!PanelDoorLink.Open(PanelDoorLink.Games)) { Unavailable(); return; }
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
                    studio.DiscoveryRackChanged += Later;
                    _unhookDiscovery = () => studio.DiscoveryRackChanged -= Later;
                }
                var alreadyCentered = item.Key=="center" && CoreSettings.Current.FlashAvoidCenter;
                if (item.IsStudio && !alreadyCentered)
                {
                    _targetWatch = FocusDiscovery(item.Key,Tried);
                    if (_targetWatch==null) Unavailable();
                    return;
                }
                var root = item.Page=="play" ? null : TabRoot(item.Page);
                Control? target = item.Anchor==null ? null : item.Key=="shop"
                    ? this.FindControl<Control>(item.Anchor) : root?.FindControl<Control>(item.Anchor);
                if (item.Key=="look")
                    target = StudioRackIfCreated?.FindControl<Control>("PanelBubblePop")?.FindControl<Control>("BubbleLookRow");
                if (alreadyCentered)
                    _targetWatch = FocusDiscovery(item.Key,Tried);
                if (target is { IsEffectivelyVisible:true })
                {
                    target.BringIntoView();
                    _targetWatch = DiscoveryMotion.Mark(target);
                    if (_targetWatch==null) NavGlow.Once(target,Color.Parse("#FFCC71"),why:item.Key);
                }
                if (item.SavePreset && root is PresetsTabView presets)
                {
                    void Saved() => Tried(null);
                    presets.DiscoveryPresetCreated += Saved;
                    _unhookDiscovery = () => presets.DiscoveryPresetCreated -= Saved;
                    return;
                }
                _exploreStep.Child = Guide(item,book.Count,null,reward,false,
                    [ActionButton("finish",IconKind.Checkmark,()=>Tried(null),true),..Actions()]);
            }
            catch(Exception ex) { Log.Warning(ex,"Discovery target unavailable: {Key}",item.Key); Unavailable(); }
        },DispatcherPriority.Background);
    }
}
