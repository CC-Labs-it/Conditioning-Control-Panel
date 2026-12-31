using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion.V2;

/// <summary>
/// PORTED from WPF V2/ConversationPage.xaml.cs. The Companion tab mounts it beside the collapsed room and calls
/// <see cref="Resume"/>/<see cref="Park"/> from its effective-visibility watch (WPF IsVisibleChanged). The fallback sheet is not ported: WPF OpenSheet navigates to the
/// Companion pages whenever they are registered, which is always in the real app.
/// </summary>
public partial class ConversationPage : UserControl
{
    private bool _followBottom = true;
    private global::Avalonia.Media.Color? _ink;
    internal ConversationPageVm Vm { get; }
    private CompanionRoomView? _room;
    /// <summary>Set by the tab constructor; the bindings start then, so Hero is never a null path.</summary>
    internal CompanionRoomView? Room { get => _room; set { _room = value; DataContext = Vm; } }
    public ConversationPage()
    {
        InitializeComponent();
        StageDust.StartLayers(new global::ConditioningControlPanel.Avalonia.Controls.AmbientFxConfig
        {
            Layers = global::ConditioningControlPanel.Avalonia.Controls.AmbientFxLayers.DustField, Intensity = 0.8, DustDensity = 0.65,
            Tint = global::Avalonia.Media.Color.FromRgb(244, 134, 211)
        });
        Vm = new ConversationPageVm(() => Room?.HeroZone.ViewModel, () => Room?.EngineZone.DataContext as EngineRoomVm);
        Vm.Turns.CollectionChanged += TurnsChanged;
        SizeChanged += (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        // The one ink that reads on the mod's accent: near black on a light accent, white on a deep one.
        this.GetResourceObservable("PinkBrush").Subscribe(new global::Avalonia.Reactive.AnonymousObserver<object?>(brush =>
        {
            if (brush is not global::Avalonia.Media.ISolidColorBrush { Color: var c }) return;
            var ink = InkOn(c);
            if (_ink == ink) return;   // writing the resource raises this very observable again
            _ink = ink;
            Resources["CompInk"] = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(ink);
        }));
        Composer.AddHandler(KeyDownEvent, Composer_KeyDown, RoutingStrategies.Tunnel);
        Transcript.ScrollChanged += (_, e) =>
        {
            if (Math.Abs(e.ExtentDelta.Y) < .1) _followBottom = Transcript.Offset.Y >= Transcript.ScrollBarMaximum.Y - 24;
        };
    }
    /// <summary>A narrow page narrows the companion's half, and the starters stand under each other when three do not fit.</summary>
    private void Fit(double width, double height)
    {
        double side = width >= 1000 ? 380 : width >= 900 ? 340 : width >= 760 ? 280 : 240;
        Halves.ColumnDefinitions[0].Width = new GridLength(side);
        // What the switches and the seven doors leave free goes to the portrait.
        Portrait.Height = Math.Clamp(height - 560, 88, 228);
        DoorsTitle.IsVisible = height >= 640;
        bool row = width - side < 560;
        Starters.Columns = row ? 1 : 3;
        Switches.Columns = side < 340 ? 1 : 3;
        foreach (var one in Switches.Children) one.Classes.Set("tall", side >= 340);
        foreach (var starter in Starters.Children) starter.Classes.Set("tall", !row);
    }
    internal static global::Avalonia.Media.Color InkOn(global::Avalonia.Media.Color back)
    {
        static double Part(byte v) { double c = v / 255d; return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
        double light = .2126 * Part(back.R) + .7152 * Part(back.G) + .0722 * Part(back.B);
        return light > .18 ? global::Avalonia.Media.Color.FromRgb(0x1B, 0x0A, 0x18) : global::Avalonia.Media.Colors.White;
    }
    internal void Resume() { StageDust.Resume(); Vm.Resume(); }
    internal void Park() { StageDust.Pause(); Vm.Detach(); }
    // A closed shell does not detach its tree (MainShellWindow unsubscribes statics on Closed), so
    // both edges release the static subscriptions (CoreAccount, the ask service, the brain's session).
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { Release(); base.OnDetachedFromVisualTree(e); }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Services.Companion.Asks.CompanionAskService.Instance.FocusChatRequested -= FocusComposer;
        Services.Companion.Asks.CompanionAskService.Instance.FocusChatRequested += FocusComposer;
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window != null) _window.Closed += WindowClosed;
        // Right-click pins a page to the Home favourites, as its chip in the top strip did before the doors replaced the chips.
        if (_window is MainShellWindow shell)
            foreach (var one in Doors.Children)
                if (one is SignButton { ContextMenu: null, Tag: string kind } door && PageFor(kind) is { } page && MainShellWindow.PinIdFor("tab." + page) is { } id)
                    shell.AttachPinMenu(door, id);
    }
    private Window? _window;
    private void WindowClosed(object? sender, EventArgs e) => Release();
    internal void StopForPanic() { Vm.Stop(); StageDust.Pause(); }

    private void Release()
    {
        StageDust.Pause();
        if (_window != null) { _window.Closed -= WindowClosed; _window = null; }
        Vm.Stop();
        Vm.Detach();
        Services.Companion.Asks.CompanionAskService.Instance.FocusChatRequested -= FocusComposer;
    }
    private void TurnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_followBottom) Dispatcher.UIThread.Post(() => Transcript.ScrollToEnd(), DispatcherPriority.Normal);
    }
    internal async void Send_Click(object? sender, RoutedEventArgs e)
    {
        _followBottom = true;
        await Vm.SendAsync();
        if (IsEffectivelyVisible) Composer.Focus();
    }
    /// <summary>Enter sends, Shift+Enter is a new line (WPF Composer_KeyDown).</summary>
    private void Composer_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        e.Handled = true;
        Send_Click(sender, e);
    }
    private void Starter_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm.Busy || sender is not SignButton { Label: { Length: > 0 } label }) return;
        Vm.Draft = label;
        Composer.Focus();
    }
    private void Start_Click(object? sender, RoutedEventArgs e) { Vm.Start(); Composer.Focus(); }
    // The companion's window flips after the command; the button shows where it ended up.
    private void PopOut_Click(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(Vm.RefreshSwitches, DispatcherPriority.Background);
    private void Stop_Click(object? sender, RoutedEventArgs e) => Vm.Stop();
    private async void New_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is Window owner
                && await MessageDialog.ConfirmAsync(owner, Loc.Get("companion_v2_new"), Loc.Get("companion_v2_history_note")))
                Vm.NewChat();
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Companion new chat failed"); }
    }
    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            try { await clipboard.SetTextAsync(text); } catch (Exception ex) { Serilog.Log.Debug("Companion copy failed: {E}", ex.Message); }
    }
    private void Activity_Click(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: ConversationAction a }) Vm.OpenActivity(a); }
    private void AskChoice_Click(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: ConversationAskChoice c }) Vm.AnswerAsk(c); }
    private void Link_Click(object? sender, RoutedEventArgs e) { if (sender is Button { DataContext: ConversationLine l }) Vm.OpenLink(l); }
    private void FocusComposer()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(FocusComposer); return; }
        if (IsEffectivelyVisible) Composer.Focus();
        else AvatarTube.AvatarTubeWindow.Live?.OpenChatInput();
    }
    /// <summary>WPF OpenSheet: who/personality, permissions, videos, memory and connection are Companion pages.</summary>
    internal static string? PageFor(string? kind) => kind switch
    {
        "who" or "personality" => "personality",
        "permissions" => "permissions",
        "videos" => "companionlinks",
        "memory" or "connection" => "companionai",
        "companionlinks" or "companionai" or "bambitakeover" or "shelistening" or "awareness" => kind,
        _ => null
    };
    private void Sheet_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string kind } && PageFor(kind) is { } page)
            (TopLevel.GetTopLevel(this) as MainShellWindow)?.ShowTab(page);
    }
}
