using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Services.Season;

/// <summary>
/// The present on the panel title bar (lane 5 GIFT, brief handoff-1201/WINTER-BRIEF.md). Drawn in code, no art
/// file: a small box with a ribbon and a bow; opened today = the lid sits up and the box goes quiet.
///
/// <para>MOUNT: the radio lane leaves <c>StackPanel x:Name="WinterTopBarSlot"</c> in MainWindow.xaml; this file
/// never edits that XAML. A class handler on <see cref="Window"/> Loaded (installed by a module initializer)
/// finds the slot by name in the main window and adds the present once. No slot = one log line, nothing shown.</para>
///
/// <para>MOTION: a short wiggle every few seconds while today's gift is unopened, only while
/// <see cref="WinterGiftService.Wiggles"/> (ambient loops allowed, Gentle visuals off, Motion not Off); it re-reads
/// that on <see cref="MotionFx.AmbientChanged"/> and <see cref="WinterSeason.Changed"/>. Every show and hide fades
/// (300 ms, the Gentle rise floor). Panic stops the wiggle at once.</para>
/// </summary>
public sealed class WinterGiftButton : Button
{
    public const string SlotName = "WinterTopBarSlot";
    private const double Size = 26;
    private static readonly TimeSpan WiggleEvery = TimeSpan.FromSeconds(4.5);
    private static readonly Duration Fade = new(TimeSpan.FromMilliseconds(300));
    private static bool _loggedMissing;

    private readonly RotateTransform _tilt = new();
    private readonly TranslateTransform _lidLift = new();
    private readonly Canvas _art;
    private readonly UIElement _lid;
    private readonly DispatcherTimer _wiggle;
    private bool _shown;
    private string? _failNote;

    /// <summary>The present on the panel, once mounted (where the stars could start from).</summary>
    public static WinterGiftButton? Current { get; private set; }

    public WinterGiftButton()
    {
        Width = Size;
        Height = Size;
        Margin = new Thickness(0, 0, 10, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Hand;
        Focusable = false;
        Opacity = 0;
        Visibility = Visibility.Collapsed;
        Template = BareTemplate();
        AutomationProperties.SetAutomationId(this, "WinterGiftButton");
        ToolTipService.SetInitialShowDelay(this, 250);
        ToolTipService.SetShowOnDisabled(this, true);   // opened today = disabled, the note still shows

        (_art, _lid) = DrawPresent();
        _art.RenderTransformOrigin = new Point(0.5, 0.85);
        _art.RenderTransform = _tilt;
        _lid.RenderTransform = _lidLift;
        Content = _art;

        _wiggle = new DispatcherTimer(DispatcherPriority.Normal) { Interval = WiggleEvery };
        _wiggle.Tick += (_, _) => WiggleOnce();

        Click += (_, _) =>
        {
            _failNote = null;
            WinterGiftService.Claim();
        };
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    // ------------------------------------------------------------------ mount

#pragma warning disable CA2255 // the app's own module: the class handler is the only way in without editing the panel's XAML
    [ModuleInitializer]
    internal static void InstallMountHook()
    {
        try { EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded)); }
        catch { /* never cost the app its start */ }
    }
#pragma warning restore CA2255

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not MainWindow w || !ReferenceEquals(e.OriginalSource, w) || Current != null) return;
        try { Mount(w); }
        catch (Exception ex) { App.Logger?.Debug("Winter gift mount: {E}", ex.Message); }
    }

    /// <summary>Adds the present to the window's slot once. False when the slot is missing.</summary>
    internal static bool Mount(FrameworkElement window)
    {
        if (window.FindName(SlotName) is not Panel slot)
        {
            if (!_loggedMissing) { _loggedMissing = true; App.Logger?.Information("Winter gift: no {Slot} in the panel title bar, present skipped", SlotName); }
            return false;
        }
        foreach (var child in slot.Children) if (child is WinterGiftButton) return true;
        var button = new WinterGiftButton();
        slot.Children.Add(button);
        Current = button;
        WinterGiftService.Start();
        return true;
    }

    // ------------------------------------------------------------------ state

    private void Attach()
    {
        WinterGiftService.Changed += Sync;
        WinterGiftService.ClaimFailed += OnClaimFailed;
        WinterSeason.Changed += SyncFromAnyThread;
        WinterSeason.Panic += OnPanic;
        MotionFx.AmbientChanged += SyncFromAnyThread;
        Sync();
    }

    private void Detach()
    {
        WinterGiftService.Changed -= Sync;
        WinterGiftService.ClaimFailed -= OnClaimFailed;
        WinterSeason.Changed -= SyncFromAnyThread;
        WinterSeason.Panic -= OnPanic;
        MotionFx.AmbientChanged -= SyncFromAnyThread;
        StopWiggle();
    }

    private void SyncFromAnyThread()
    {
        if (Dispatcher.CheckAccess()) Sync(); else Dispatcher.BeginInvoke(new Action(Sync));
    }

    private void OnPanic()
    {
        if (Dispatcher.CheckAccess()) StopWiggle(); else Dispatcher.BeginInvoke(new Action(StopWiggle));
    }

    private void OnClaimFailed(string reason)
    {
        _failNote = Loc.Get("winter_gift_failed");
        Sync();
    }

    private void Sync()
    {
        var s = WinterGiftService.Status;
        var visible = WinterGiftService.Visible;
        if (visible != _shown) { _shown = visible; FadeTo(visible); }
        if (!visible) { StopWiggle(); return; }

        var opened = s is { Claimed: true };
        IsEnabled = !opened && !WinterGiftService.Claiming;
        _art.Opacity = opened ? 0.6 : 1;
        _lidLift.Y = opened ? -4 : 0;
        ToolTip = _failNote ?? (opened
            ? Loc.Get(s!.IsLastDay ? "winter_gift_tip_last" : "winter_gift_tip_done")
            : Loc.GetF("winter_gift_tip_open", s?.Amount ?? 0));
        AutomationProperties.SetName(this, ToolTip as string ?? "");

        if (WinterGiftService.Wiggles) { if (!_wiggle.IsEnabled) _wiggle.Start(); }
        else StopWiggle();
    }

    private void FadeTo(bool show)
    {
        if (show) Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(show ? 1 : 0, Fade);
        if (!show)
        {
            anim.Completed += (_, _) => { if (!_shown) Visibility = Visibility.Collapsed; };
        }
        BeginAnimation(OpacityProperty, anim);
    }

    // ------------------------------------------------------------------ the wiggle (a short shake, then still)

    private void WiggleOnce()
    {
        if (!WinterGiftService.Wiggles) { StopWiggle(); return; }
        var k = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(640)) };
        double[] at = { 0, 0.12, 0.26, 0.40, 0.54, 0.68, 0.82, 1.0 };
        double[] deg = { 0, -9, 8, -6, 4, -2, 1, 0 };
        for (var i = 0; i < at.Length; i++)
            k.KeyFrames.Add(new EasingDoubleKeyFrame(deg[i], KeyTime.FromPercent(at[i]), new SineEase { EasingMode = EasingMode.EaseInOut }));
        _tilt.BeginAnimation(RotateTransform.AngleProperty, k);
    }

    private void StopWiggle()
    {
        _wiggle.Stop();
        _tilt.BeginAnimation(RotateTransform.AngleProperty, null);
        _tilt.Angle = 0;
    }

    // ------------------------------------------------------------------ drawing

    private static ControlTemplate BareTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        root.AppendChild(content);
        t.VisualTree = root;
        return t;
    }

    private static (Canvas Art, UIElement Lid) DrawPresent()
    {
        var box = Frozen(Color.FromRgb(0xE0, 0x4E, 0x7A));     // berry
        var boxShade = Frozen(Color.FromRgb(0xB8, 0x36, 0x60));
        var ribbon = Frozen(Color.FromRgb(0xFF, 0xD5, 0x80));  // the Sparkles gold
        var edge = Frozen(Color.FromArgb(0x66, 0x1A, 0x10, 0x24));

        var art = new Canvas { Width = 22, Height = 22, IsHitTestVisible = false, SnapsToDevicePixels = true };
        // Body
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

    private static Path Loop(Brush fill, Brush edge, double cx, double cy, int side)
    {
        // A bow loop: from the knot out and back, mirrored by side.
        // Invariant: an Italian or German culture writes 5,5 and breaks the path syntax.
        var g = Geometry.Parse(FormattableString.Invariant($"M {cx},{cy - 0.5} C {cx + side * 2},{cy - 5} {cx + side * 7},{cy - 4} {cx + side * 4.5},{cy - 0.5} Z"));
        g.Freeze();
        return new Path { Data = g, Fill = fill, Stroke = edge, StrokeThickness = 0.6 };
    }

    private static T At<T>(T e, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
