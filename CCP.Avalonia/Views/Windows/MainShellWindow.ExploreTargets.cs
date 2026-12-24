using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    // Called after OpenStudioModule. Each panel owns a namescope and several share slider names.
    // A null result leaves the caller free to offer another activity.
    // charge: how far the player's move has gone, 0 to 1. aim: the control to light up, once it is in view.
    internal IDisposable? FocusDiscovery(string key, Action<Func<bool>?> tried, Action<double>? charge = null,
        Action<Control, ScrollViewer, EffectPreview?>? aim = null)
    {
        var rack = StudioRackIfCreated;
        var settings = CoreSettings.Current;
        (string Module, string Name, Func<double>? Read) spec = key switch
        {
            "pop"       => ("bubbles", "SideArt", null),
            "rate"      => ("bubbles", "SliderFreq", () => settings.BubblesFrequency),
            "size"      => ("bubbles", "SliderSize", () => settings.BubblesSize),
            "speed"     => ("bubbles", "SliderSpeed", () => settings.BubbleSpeedBoost),
            "sound"     => ("bubbles", "SliderVolume", () => settings.BubblesVolume),
            "triggers"  => ("bubbles", "ChkTriggers", () => settings.BubbleTriggersEnabled ? 1 : 0),
            "froth"     => ("bubbles", "SuperBoxMain", null),
            "center"    => ("flash", "ChkFlashAvoidCenter", () => settings.FlashAvoidCenter ? 1 : 0),
            "deck"      => ("flash", "SuperBoxMain", null),
            "flash"     => ("flash", "SliderFrequency", () => settings.FlashFrequency),
            "bounce"    => ("bouncingtext", "SliderSpeed", () => settings.BouncingTextSpeed),
            "sub"       => ("subliminal", "SliderPerMin", () => settings.SubliminalFrequency),
            "pink"      => ("pinkfilter", "SliderOpacity", () => settings.PinkFilterOpacity),
            "spiral"    => ("spiral", "SliderOpacity", () => settings.SpiralOpacity),
            "wipe"      => ("mindwipe", "SliderFreq", () => settings.MindWipeFrequency),
            "drain"     => ("braindrain", "SliderIntensity", () => settings.BrainDrainIntensity),
            "ramp"      => ("ramp", "SliderDuration", () => settings.RampDurationMinutes),
            "scheduler" => ("scheduler", "TxtStart", null),
            _           => ("", "", null)
        };
        var (module, name, read) = spec;
        if (rack == null || rack.SelectedRackKey != module ||
            rack.HostFor(module) is not ScrollViewer { Content: UserControl panel } host) return null;
        var page = panel switch
        {
            RampRackPanel r => r.Inner,
            SchedulerRackPanel s => s.Inner,
            _ => panel
        };
        var target = page.FindControl<Control>(name);
        if (target == null || !target.IsEffectivelyEnabled) return null;
        if (target is Border { Child: EffectPreview preview }) target = preview;
        if (target is SuperBox box && !SuperAccess.IsUnlocked(box.Kind)) return null;
        var expanded = false;
        foreach (var ancestor in target.GetVisualAncestors())
        {
            if (ancestor is MoreFold fold) fold.IsOpen = true;
            if (ancestor is OptionSection { IsOpen: false } section)
            {
                expanded = true;
                section.IsOpen = true; // Leave the user's saved section preference alone.
            }
        }

        bool Available() => CurrentTab == "studio" && rack.SelectedRackKey == module && target.IsEffectivelyVisible &&
            target.IsEffectivelyEnabled && ReferenceEquals(settings, CoreSettings.Current);
        if (!Available()) return null;
        var watch = new DiscoveryWatch();
        void Done(Func<bool>? undo = null)
        {
            if (watch.Disposed || !Available()) return;
            watch.FinishHint();
            if (target is not Slider) watch.Dispose();
            tried(undo);
        }

        switch (target)
        {
            case EffectPreview { PageWideEnough: true, SceneInstance: BubblesPreviewScene bubbles } desktop:
                if (!settings.BubblesClickable || EffectPreview.GateNow().PanelQuiet) return null;
                desktop.Poke();
                int hits = 0;
                void Hit()
                {
                    charge?.Invoke(++hits / (double)BubblesToPop);
                    if (hits >= BubblesToPop) Done();
                }
                bubbles.BubbleHit += Hit;
                // One poke plays for ten seconds. Another window on top, or a look elsewhere, outlasts it and
                // left the hand over an empty desktop.
                var keep = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                keep.Tick += (_, _) =>
                {
                    if (!watch.HintFinished && Available() && NeedsBubble(desktop.Driver?.Pace ?? PreviewPace.Hold, bubbles.InView))
                        desktop.Poke();
                };
                keep.Start();
                watch.Unhook = () => { keep.Stop(); bubbles.BubbleHit -= Hit; };
                break;
            case Slider slider when read != null:
                watch.Unhook = WatchDiscoverySlider(slider, read, Available, Done, charge);
                break;
            case CheckBox toggle when read != null:
                var before = read();
                void Toggled(object? sender, RoutedEventArgs e)
                {
                    if (toggle.IsChecked == (read() != 0) && (key=="center" ? read()!=0 : read()!=before)) Done();
                }
                toggle.Click += Toggled;
                watch.Unhook = () => toggle.Click -= Toggled;
                break;
            case SuperBox extra:
                var rows = extra.GetLogicalDescendants().OfType<SuperOptionRows>().FirstOrDefault();
                void Adjusted()
                {
                    if (SuperAccess.IsSelected(extra.Kind)) Done();
                }
                void Switched(object? sender, RoutedEventArgs e)
                {
                    if (SuperAccess.IsUnlocked(extra.Kind) && SuperAccess.IsShownOn(extra.Kind))
                        Done();
                }
                extra.Star.Click += Switched;
                extra.V2Toggle.Click += Switched;
                if (rows != null) rows.SliderEdited += Adjusted;
                watch.Unhook = () =>
                {
                    extra.Star.Click -= Switched;
                    extra.V2Toggle.Click -= Switched;
                    if (rows != null) rows.SliderEdited -= Adjusted;
                };
                break;
            case TextBox time:
                var start = settings.SchedulerStartTime;
                void Committed(object? sender, RoutedEventArgs e)
                {
                    if (settings.SchedulerStartTime != start && settings.SchedulerStartTime == time.Text &&
                        global::ConditioningControlPanel.Helpers.SchedulerTime.TryParse(time.Text, out _)) Done();
                }
                time.LostFocus += Committed;
                watch.Unhook = () => time.LostFocus -= Committed;
                break;
            default:
                return null;
        }

        void Reveal()
        {
            if (watch.HintFinished || !Available()) return;
            // With room under it: EMI stands on the bar, right below the page.
            if (target is not EffectPreview && (target is SuperBox super ? super.V2Toggle : target) is { } row)
                row.BringIntoView(new global::Avalonia.Rect(0,-24,row.Bounds.Width,row.Bounds.Height+24+140));
            aim?.Invoke(target, host, page.GetVisualDescendants().OfType<EffectPreview>().FirstOrDefault(p => p.IsEffectivelyVisible));
        }
        if (expanded)
            DispatcherTimer.RunOnce(Reveal, TimeSpan.FromMilliseconds(OptionSection.DurationMs(
                OptionSection.OpenMs, OptionSection.MotionNow, GentleVisuals.On)));
        else Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Background);
        return watch;
    }

    /// <summary>Three pops light the first sign, one part each.</summary>
    internal const int BubblesToPop = 3;

    /// <summary>While the hand asks for a bubble the preview keeps playing. Without motion it only moves on until a
    /// bubble stands there, then holds still.</summary>
    internal static bool NeedsBubble(PreviewPace pace, int inView)
        => pace == PreviewPace.Live || (pace == PreviewPace.Still && inView == 0);

    // Observe completed gestures. A settings rebind also raises ValueChanged, and a single drag
    // can produce dozens of intermediate values before the user releases the thumb.
    private Action WatchDiscoverySlider(Slider slider, Func<double> read, Func<bool> available, Action<Func<bool>?> done,
        Action<double>? charge)
    {
        bool CanRestore() => available() && !CoreSession.IsEngineRunning && !IsSessionFeatureLockActive &&
            !LockdownActive && (!RemoteControlTabView.Relay.IsValueCreated || !RemoteControlTabView.Relay.Value.IsActive);
        double? original = null;
        double? first = null, last = null;
        bool safe = false;
        void Begin()
        {
            original = available() && (int)slider.Value == read() ? read() : null;
            safe = CanRestore();
            if (!safe || original != last) first=null;
        }
        void Finish()
        {
            if (original is not double old || !available()) return;
            original = null;
            double accepted = read();
            if (accepted == old || (int)slider.Value != accepted) return;
            first ??= old;
            last = accepted;
            double restoreTo = first.Value;
            bool used = false;
            bool Restore()
            {
                if (used || !CanRestore() || read() != accepted || (int)slider.Value != accepted ||
                    restoreTo < slider.Minimum || restoreTo > slider.Maximum) return false;
                used = true;
                // Use the feature's own validation, refresh and save handlers.
                slider.SetCurrentValue(RangeBase.ValueProperty, restoreTo);
                return read() == restoreTo;
            }
            done(safe && CanRestore() && accepted != restoreTo ? Restore : null);
        }
        void Press(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) Begin();
        }
        void Release(object? sender, PointerReleasedEventArgs e) => Dispatcher.UIThread.Post(Finish);
        void Wheel(object? sender, PointerWheelEventArgs e)
        {
            Begin();
            Dispatcher.UIThread.Post(Finish);
        }
        static bool Adjustment(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down
            or Key.PageUp or Key.PageDown or Key.Home or Key.End;
        void KeyPress(object? sender, KeyEventArgs e)
        {
            if (original == null && Adjustment(e.Key)) Begin();
        }
        void KeyRelease(object? sender, KeyEventArgs e)
        {
            if (Adjustment(e.Key)) Dispatcher.UIThread.Post(Finish);
        }
        // A quarter of the track fills the sign. Letting go anywhere new finishes it.
        void Follow(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (charge == null || original is not double old || slider.Maximum <= slider.Minimum) return;
            charge(Math.Abs(e.NewValue - old) / (slider.Maximum - slider.Minimum) * 4);
        }
        slider.ValueChanged += Follow;
        slider.AddHandler(PointerPressedEvent, Press, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerReleasedEvent, Release, RoutingStrategies.Tunnel, true);
        slider.AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel, true);
        slider.AddHandler(KeyDownEvent, KeyPress, RoutingStrategies.Tunnel, true);
        slider.AddHandler(KeyUpEvent, KeyRelease, RoutingStrategies.Tunnel, true);
        return () =>
        {
            original = null;
            slider.ValueChanged -= Follow;
            slider.RemoveHandler(PointerPressedEvent, Press);
            slider.RemoveHandler(PointerReleasedEvent, Release);
            slider.RemoveHandler(PointerWheelChangedEvent, Wheel);
            slider.RemoveHandler(KeyDownEvent, KeyPress);
            slider.RemoveHandler(KeyUpEvent, KeyRelease);
        };
    }

    private sealed class DiscoveryWatch : IDisposable
    {
        internal Action? Unhook;
        internal bool HintFinished { get; private set; }
        internal void FinishHint() => HintFinished = true;
        internal bool Disposed { get; private set; }
        public void Dispose()
        {
            Disposed = true;
            FinishHint();
            Unhook?.Invoke();
            Unhook = null;
        }
    }
}
