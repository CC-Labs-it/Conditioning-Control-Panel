using System;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>
/// WPF Services/Season/WinterGiftButton.cs: the present on the panel title bar, drawn in code. Opened today = the lid
/// sits up and the box goes quiet. MOUNT: the shell constructor puts it in <c>WinterTopBarSlot</c>; no slot = one
/// log line, nothing shown. MOTION: a short wiggle every few seconds while today's gift is unopened and
/// <see cref="WinterGiftHead.Wiggles"/> (re-read on <see cref="WinterSeason.Changed"/>, which the stand-down and
/// motion gates raise); shows and hides fade 300 ms. Panic stops the wiggle at once and holds it off for
/// <see cref="PanicHold"/> (stricter than WPF, which let the engine-stop change restart it at once).
/// </summary>
public sealed class WinterGiftButton : Button
{
    public const string SlotName = "WinterTopBarSlot";
    private const double Size = 26;
    private static readonly TimeSpan WiggleEvery = TimeSpan.FromSeconds(4.5);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(300);
    /// <summary>The WinterLayer panic cool-down (WPF WinterLayer PanicCooldownSecs).</summary>
    internal static readonly TimeSpan PanicHold = TimeSpan.FromSeconds(20);
    private static bool _loggedMissing;

    private readonly Canvas _art;
    private readonly Control _lid;
    private readonly DispatcherTimer _wiggle, _panicHold;
    private CancellationTokenSource? _shake;
    private bool _shown;
    private string? _failNote;

    /// <summary>The present on the panel, once mounted.</summary>
    internal static WinterGiftButton? Current { get; private set; }

    public WinterGiftButton()
    {
        Width = Size;
        Height = Size;
        Margin = new Thickness(0, 0, 10, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = false;
        Opacity = 0;
        IsVisible = false;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Fade }];
        Template = new FuncControlTemplate<Button>((b, _) => new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            [!ContentPresenter.ContentProperty] = b[!ContentProperty],
        });
        AutomationProperties.SetAutomationId(this, "WinterGiftButton");
        ToolTip.SetShowDelay(this, 250);
        ToolTip.SetShowOnDisabled(this, true);   // opened today = disabled, the note still shows

        (_art, _lid) = DrawPresent();
        _art.RenderTransformOrigin = new RelativePoint(0.5, 0.85, RelativeUnit.Relative);
        _art.RenderTransform = new RotateTransform();
        Content = _art;

        _wiggle = new DispatcherTimer(DispatcherPriority.Normal) { Interval = WiggleEvery };
        _wiggle.Tick += (_, _) => WiggleOnce();
        _panicHold = new DispatcherTimer(DispatcherPriority.Normal) { Interval = PanicHold };
        _panicHold.Tick += (_, _) => { _panicHold.Stop(); Sync(); };

        Click += (_, _) => { _failNote = null; WinterGiftHead.Claim(); };
        AttachedToVisualTree += (_, _) => Attach();
        DetachedFromVisualTree += (_, _) => Detach();
    }

    // ------------------------------------------------------------------ mount

    /// <summary>Adds the present to the window's slot once. False when the slot is missing.</summary>
    internal static bool Mount(Control window)
    {
        if (window.GetLogicalDescendants().OfType<Panel>().FirstOrDefault(p => p.Name == SlotName) is not { } slot)
        {
            if (!_loggedMissing) { _loggedMissing = true; Serilog.Log.Information("Winter gift: no {Slot} in the panel title bar, present skipped", SlotName); }
            return false;
        }
        if (slot.Children.OfType<WinterGiftButton>().FirstOrDefault() is { } existing) { Current = existing; return true; }
        var button = new WinterGiftButton();
        slot.Children.Add(button);
        Current = button;
        WinterGiftHead.Start();
        return true;
    }

    // ------------------------------------------------------------------ state

    private void Attach()
    {
        WinterGiftHead.Changed += Sync;
        WinterGiftHead.ClaimFailed += OnClaimFailed;
        WinterSeason.Changed += SyncFromAnyThread;
        WinterSeason.Panic += OnPanic;
        Sync();
    }

    private void Detach()
    {
        WinterGiftHead.Changed -= Sync;
        WinterGiftHead.ClaimFailed -= OnClaimFailed;
        WinterSeason.Changed -= SyncFromAnyThread;
        WinterSeason.Panic -= OnPanic;
        _panicHold.Stop();
        StopWiggle();
        if (ReferenceEquals(Current, this)) Current = null;
    }

    private void SyncFromAnyThread() => Dispatcher.UIThread.Post(Sync);

    private void OnPanic()
    {
        if (Dispatcher.UIThread.CheckAccess()) HoldForPanic(); else Dispatcher.UIThread.Post(HoldForPanic, DispatcherPriority.Send);
    }

    private void HoldForPanic()
    {
        StopWiggle();
        _panicHold.Stop();
        _panicHold.Start();
    }

    private void OnClaimFailed(string reason)
    {
        _failNote = Loc.Get("winter_gift_failed");
        Sync();
    }

    internal void Sync()
    {
        var s = WinterGiftHead.Status;
        var visible = WinterGiftHead.Visible;
        if (visible != _shown) { _shown = visible; FadeTo(visible); }
        if (!visible) { StopWiggle(); return; }

        var opened = s is { Claimed: true };
        IsEnabled = !opened && !WinterGiftHead.Claiming;
        _art.Opacity = opened ? 0.6 : 1;
        _lid.RenderTransform = new TranslateTransform(0, opened ? -4 : 0);
        var tip = _failNote ?? (opened
            ? Loc.Get(s!.IsLastDay ? "winter_gift_tip_last" : "winter_gift_tip_done")
            : Loc.GetF("winter_gift_tip_open", s?.Amount ?? 0));
        ToolTip.SetTip(this, tip);
        AutomationProperties.SetName(this, tip);

        if (WinterGiftHead.Wiggles && !_panicHold.IsEnabled) { if (!_wiggle.IsEnabled) _wiggle.Start(); }
        else StopWiggle();
    }

    internal bool WiggleArmed => _wiggle.IsEnabled;

    private void FadeTo(bool show)
    {
        if (show) { IsVisible = true; Opacity = 1; return; }
        Opacity = 0;
        DispatcherTimer.RunOnce(() => { if (!_shown) IsVisible = false; }, Fade);
    }

    // ------------------------------------------------------------------ the wiggle (a short shake, then still)

    private void WiggleOnce()
    {
        if (!WinterGiftHead.Wiggles || _panicHold.IsEnabled) { StopWiggle(); return; }
        _shake?.Cancel();
        _shake = new CancellationTokenSource();
        _ = RunWiggleAsync(_shake.Token);
    }

    private async System.Threading.Tasks.Task RunWiggleAsync(CancellationToken ct)
    {
        try { await BuildWiggle().RunAsync(_art, ct); }
        catch (OperationCanceledException) { }
    }

    /// <summary>WPF WinterGiftButton.cs:186-192: 640 ms, eight keyframes, SineEase EaseInOut on EACH segment
    /// (not one curve over the whole 640 ms). Animates RotateTransform.AngleProperty because Avalonia 12 has no
    /// built-in KeyFrame animator for Visual.RenderTransformProperty.</summary>
    internal static Animation BuildWiggle()
    {
        double[] at = WiggleCues;
        double[] deg = { 0, -9, 8, -6, 4, -2, 1, 0 };
        var anim = new Animation { Duration = TimeSpan.FromMilliseconds(640), Easing = new SegmentSineEase(at) };
        for (var i = 0; i < at.Length; i++)
            anim.Children.Add(new KeyFrame
            {
                Cue = new Cue(at[i]),
                Setters = { new Setter(RotateTransform.AngleProperty, deg[i]) },
            });
        return anim;
    }

    internal static readonly double[] WiggleCues = { 0, 0.12, 0.26, 0.40, 0.54, 0.68, 0.82, 1.0 };

    /// <summary>WPF's EasingDoubleKeyFrame with SineEase EaseInOut: each segment between two cues is eased on its own
    /// (0.5 - cos(pi p) / 2 of the segment's progress p). Avalonia keyframes interpolate linearly on the animation's
    /// progress, so remapping that progress segment by segment gives exactly WPF's per-segment curve.</summary>
    internal sealed class SegmentSineEase : Easing
    {
        private readonly double[] _cues;
        public SegmentSineEase(double[] cues) => _cues = cues;
        public override double Ease(double progress)
        {
            if (progress <= _cues[0] || progress >= _cues[^1]) return progress;
            for (var i = 1; i < _cues.Length; i++)
            {
                if (progress > _cues[i]) continue;
                double a = _cues[i - 1], b = _cues[i], span = b - a;
                if (span <= 0) return b;
                var p = (progress - a) / span;
                return a + span * (0.5 - Math.Cos(Math.PI * p) / 2);
            }
            return progress;
        }
    }

    private void StopWiggle()
    {
        _wiggle.Stop();
        _shake?.Cancel();
        _shake = null;
        _art.RenderTransform = null;
    }

    // ------------------------------------------------------------------ drawing

    private static (Canvas Art, Control Lid) DrawPresent()
    {
        IBrush box = new ImmutableSolidColorBrush(Color.FromRgb(0xE0, 0x4E, 0x7A));     // berry
        IBrush boxShade = new ImmutableSolidColorBrush(Color.FromRgb(0xB8, 0x36, 0x60));
        IBrush ribbon = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x80));  // the Sparkles gold
        IBrush edge = new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x1A, 0x10, 0x24));

        var art = new Canvas { Width = 22, Height = 22, IsHitTestVisible = false };
        art.Children.Add(At(new Rectangle { Width = 16, Height = 11, Fill = box, Stroke = edge, StrokeThickness = 0.8, RadiusX = 1.5, RadiusY = 1.5 }, 3, 10));
        art.Children.Add(At(new Rectangle { Width = 16, Height = 2, Fill = boxShade }, 3, 10));
        art.Children.Add(At(new Rectangle { Width = 3, Height = 11, Fill = ribbon }, 9.5, 10));

        // Lid + bow: one group so the opened state can lift it.
        var lid = new Canvas { Width = 22, Height = 10 };
        lid.Children.Add(At(new Rectangle { Width = 18, Height = 4, Fill = box, Stroke = edge, StrokeThickness = 0.8, RadiusX = 1.2, RadiusY = 1.2 }, 2, 6));
        lid.Children.Add(At(new Rectangle { Width = 3, Height = 4, Fill = ribbon }, 9.5, 6));
        lid.Children.Add(Loop(ribbon, edge, 11, 6, -1));
        lid.Children.Add(Loop(ribbon, edge, 11, 6, 1));
        lid.Children.Add(At(new Ellipse { Width = 3, Height = 3, Fill = ribbon, Stroke = edge, StrokeThickness = 0.6 }, 9.5, 4));
        art.Children.Add(lid);
        return (art, lid);
    }

    private static Path Loop(IBrush fill, IBrush edge, double cx, double cy, int side) => new()
    {
        // A bow loop from the knot out and back, mirrored by side; invariant so a comma-decimal culture parses it.
        Data = Geometry.Parse(FormattableString.Invariant($"M {cx},{cy - 0.5} C {cx + side * 2},{cy - 5} {cx + side * 7},{cy - 4} {cx + side * 4.5},{cy - 0.5} Z")),
        Fill = fill, Stroke = edge, StrokeThickness = 0.6,
    };

    private static T At<T>(T e, double x, double y) where T : Control
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }
}
