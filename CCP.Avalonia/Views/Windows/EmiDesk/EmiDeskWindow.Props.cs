using System;
using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

public partial class EmiDeskWindow
{
    private string? _propKey;
    private string _lastPropKey = string.Empty;
    private Bitmap? _propBitmap;
    private DispatcherTimer? _propTimer;
    private CancellationTokenSource? _propAnimation;
    private LockdownService? _propLockdown;
    public bool PropUp => _propKey != null;
    internal string? PropKey => _propKey;
    internal bool PropHasPendingWork => _propTimer?.IsEnabled == true || _propAnimation != null;
    internal Func<int, int> PropRoll = AliveRng.Next;

    // WPF EmiDeskWindow.Props.cs:56-108, anchored to the current body box.
    private void LayoutProp()
    {
        try
        {
            var prop = EmiProps.Get(_propKey);
            if (prop == null) return;
            double bw = _bodyWidth, bh = bw * BodyAspect;
            double aspect = PropPlateWidthOverHeight(prop.Key);
            double w = prop.Sizing == EmiProps.Fit.Height ? bh * prop.Frac * aspect : bw * prop.Frac;
            double h = prop.Sizing == EmiProps.Fit.Height ? bh * prop.Frac : w / aspect;
            _propImage.Width = Math.Max(1, w);
            _propImage.Height = Math.Max(1, h);
            _propImage.Margin = new Thickness(0, 0, bw * (1 - EmiProps.RightFrac), bh * (1 - EmiProps.BottomFrac));
            ((RotateTransform)((TransformGroup)_propImage.RenderTransform!).Children[0]).Angle = prop.TiltDeg;
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] prop layout failed for {Key}", _propKey); }
    }

    private double PropPlateWidthOverHeight(string key)
    {
        if (_propBitmap != null && _propBitmap.PixelSize.Height > 0)
            return (double)_propBitmap.PixelSize.Width / _propBitmap.PixelSize.Height;
        return key switch
        {
            "phone" => 98.0 / 170.0,
            "clipboard" => 170.0 / 226.0,
            "punchcard" => 214.0 / 118.0,
            _ => 1.0
        };
    }

    private void HookPropLockdown()
    {
        var current = LockdownService.Current;
        if (ReferenceEquals(_propLockdown, current)) return;
        UnhookPropLockdown();
        if (current == null) return;
        _propLockdown = current;
        _propLockdown.LockdownActivated += OnPropLockdownActivated;
    }

    private void UnhookPropLockdown()
    {
        if (_propLockdown == null) return;
        _propLockdown.LockdownActivated -= OnPropLockdownActivated;
        _propLockdown = null;
    }

    private void OnPropLockdownActivated()
    {
        if (_closingForGood) return;
        if (Dispatcher.UIThread.CheckAccess()) ClearPropForLockdown();
        else Dispatcher.UIThread.Post(ClearPropForLockdown);
    }

    private void ClearPropForLockdown()
    {
        HideProp(animate: false);
        if (_closingForGood || !string.Equals(_player.Current?.Id, "prop", StringComparison.Ordinal)) return;
        CancelChain();
        DrawFace(EmiChains.RestFace);
        RestartIdleBeats();
    }

    // WPF Props.cs:118: unavailable art declines without disturbing an existing plate.
    public void ShowProp(string? key, int holdMs = 0)
    {
        if (_closingForGood || MainShellWindow.LockdownActive) return;
        var prop = EmiProps.Get(key);
        if (prop == null) return;
        Bitmap? loaded = null;
        try
        {
            var path = EmiProps.Path(prop.Key);
            if (path == null)
            {
                Log.Debug("[EmiDesk] prop art missing for {Key}", prop.Key);
                return;
            }
            loaded = new Bitmap(path);
            StopPropTimer();
            CancelPropAnimation();
            var old = _propBitmap;
            _propBitmap = loaded;
            loaded = null;
            _propKey = prop.Key;
            _propImage.Source = _propBitmap;
            old?.Dispose();
            LayoutProp();
            _propImage.IsVisible = true;
            HookPropLockdown();
            RunPropRise(true);
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(holdMs > 0 ? holdMs : EmiProps.HoldMs)
            };
            timer.Tick += OnPropHoldOver;
            _propTimer = timer;
            timer.Start();
        }
        catch (Exception ex)
        {
            loaded?.Dispose();
            Log.Debug(ex, "[EmiDesk] ShowProp failed for {Key}", key);
        }
    }

    private void OnPropHoldOver(object? sender, EventArgs e)
    {
        try
        {
            if (_propTimer == null || !ReferenceEquals(sender, _propTimer)) return;
            StopPropTimer();
            if (_closingForGood) { HideProp(animate: false); return; }
            HideProp();
        }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] prop hold expiry failed"); }
    }

    private void StopPropTimer()
    {
        if (_propTimer == null) return;
        _propTimer.Stop();
        _propTimer.Tick -= OnPropHoldOver;
        _propTimer = null;
    }

    // WPF Props.cs:184: interruption is idempotent, teardown drops without a slide.
    public void HideProp(bool animate = true)
    {
        try
        {
            StopPropTimer();
            CancelPropAnimation();
            bool wasUp = _propKey != null;
            _propKey = null;
            if (wasUp && animate && !_closingForGood && AliveMotionOk)
                RunPropRise(false);
            else ClearProp();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[EmiDesk] HideProp failed");
            try { ClearProp(); }
            catch (Exception inner) { Log.Debug(inner, "[EmiDesk] prop stand-down failed"); }
        }
    }

    private void CancelPropAnimation()
    {
        if (_propAnimation == null) return;
        try { _propAnimation.Cancel(); } catch (ObjectDisposedException) { }
        _propAnimation.Dispose();
        _propAnimation = null;
    }

    private void ClearProp()
    {
        ((TranslateTransform)((TransformGroup)_propImage.RenderTransform!).Children[1]).Y = 0;
        _propImage.IsVisible = false;
        _propImage.Source = null;
        _propBitmap?.Dispose();
        _propBitmap = null;
    }

    private void RunPropRise(bool up)
    {
        try
        {
            CancelPropAnimation();
            var rise = (TranslateTransform)((TransformGroup)_propImage.RenderTransform!).Children[1];
            if (_closingForGood || !AliveMotionOk)
            {
                rise.Y = 0;
                if (!up) ClearProp();
                return;
            }
            double travel = _propImage.Height * EmiProps.RiseFrac;
            if (double.IsNaN(travel) || travel <= 0) travel = 20;
            var cts = new CancellationTokenSource();
            _propAnimation = cts;
            Tween(EmiProps.RiseMs, cts.Token, p =>
            {
                rise.Y = travel * (up ? 1 - Math.Sin(p * Math.PI / 2) : 1 - Math.Cos(p * Math.PI / 2));
                if (p >= 1)
                {
                    if (ReferenceEquals(_propAnimation, cts))
                    {
                        _propAnimation = null;
                        cts.Dispose();
                    }
                    if (!up && _propKey == null) ClearProp();
                }
            });
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[EmiDesk] prop rise failed");
            if (!up) ClearProp();
        }
    }

    // WPF EmiDeskWindow.Props.cs:299-332: idle prop beat with no-repeat key selection.
    private bool RunPropBeat()
    {
        if (PropBeatOverride is { } testOverride) return testOverride();
        try
        {
            if (_closingForGood || PresentationActive || _dismissPending || MainShellWindow.LockdownActive) return false;
            if (EmiProps.All.Count == 0) return false;

            string key = _lastPropKey;
            for (int guard = 0; guard < 8 && key == _lastPropKey; guard++)
                key = EmiProps.All[PropRoll(EmiProps.All.Count)].Key;
            _lastPropKey = key;

            ShowProp(key);
            if (!PropUp) return false;

            PlayChain(new EmiChain(
                "prop", "IDLE BEAT (checks something)",
                new[]
                {
                    new EmiFrame(EmiProps.Face, EmiProps.HoldMs),
                    new EmiFrame(EmiProps.DoneFace, 420)
                },
                BodyFrame: "idle"), done: () => HideProp());
            if (!ChainLive)
            {
                HideProp(animate: false);
                return false;
            }
            Log.Debug("[EmiDesk] prop beat: {Prop}", key);
            return true;
        }
        catch (Exception ex)
        {
            HideProp(animate: false);
            Log.Debug(ex, "[EmiDesk] prop beat failed");
            return false;
        }
    }
}
